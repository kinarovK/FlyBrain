using System.Globalization;
using System.Net.Http;
using FlyBrain.BrainClient;
using FlyBrain.Modules;
using FlyBrain.Visualization.Recording;
using FlyBrain.Visualization.Viewer;

namespace FlyBrain.App.ViewModels;

/// <summary>
/// The shell's BRAIN VIEW panel: follows the active module (<see cref="IBrainActivitySource"/>), turns its recording
/// on only while the panel is open, loads the layout of the run's session (cached per session), colours the
/// module's roles and shows the latest recorded run. Runs that arrive faster than
/// <see cref="MinimumRunInterval"/> are coalesced (the latest wins). Switching modules or stopping the brain clears
/// the view. The 3D page itself is driven through <see cref="BrainViewerViewModel"/>, attached by the view.
/// </summary>
/// <summary>How BRAIN VIEW treats runs that arrive while one is playing (e.g. a Trader replay).</summary>
public enum RunPresentationMode
{
    /// <summary>Show the newest run (at most every <see cref="BrainViewViewModel.MinimumRunInterval"/>); intermediate runs are dropped.</summary>
    FollowLatest,

    /// <summary>Play the shown run to its last frame before taking the newest waiting run.</summary>
    Hold,
}

public sealed class BrainViewViewModel : ObservableObject
{
    public static readonly TimeSpan DefaultMinimumRunInterval = TimeSpan.FromSeconds(1.5);

    private readonly Func<string, CancellationToken, Task<IReadOnlyList<NeuronLayoutEntry>>> _loadLayout;
    private readonly Action<Action> _dispatch;
    private readonly Func<TimeSpan, Task> _delay;
    private readonly Dictionary<string, IReadOnlyList<NeuronLayoutEntry>> _layouts = new(StringComparer.Ordinal);
    private IBrainActivitySource? _source;
    private string _sourceName = string.Empty;
    private BrainViewerViewModel? _viewer;
    private string? _shownLayoutSession;
    private RecordedRun? _pending;
    private Task _pump = Task.CompletedTask;
    private bool _pumping;
    private int _generation;
    private bool _isOpen;
    private string _status = "Open BRAIN VIEW, then run an evaluation.";
    private string? _runDescription;
    private RunPresentationMode _presentationMode = RunPresentationMode.FollowLatest;
    private TaskCompletionSource? _holdWait;

    public BrainViewViewModel(
        Func<string, CancellationToken, Task<IReadOnlyList<NeuronLayoutEntry>>> loadLayout,
        Action<Action>? dispatch = null,
        TimeSpan? minimumRunInterval = null,
        Func<TimeSpan, Task>? delay = null)
    {
        _loadLayout = loadLayout ?? throw new ArgumentNullException(nameof(loadLayout));
        _dispatch = dispatch ?? (action => action());
        MinimumRunInterval = minimumRunInterval ?? DefaultMinimumRunInterval;
        _delay = delay ?? (interval => Task.Delay(interval));
    }

    /// <summary>Layouts come from the brain service through <paramref name="client"/>, cached on disk when a cache is given.</summary>
    public BrainViewViewModel(IBrainServiceClient client, Action<Action>? dispatch = null, LayoutDiskCache? diskCache = null)
        : this(
            (sessionId, token) => diskCache is null
                ? client.GetFullSessionLayoutAsync(sessionId, cancellationToken: token)
                : diskCache.GetOrLoadAsync(client, sessionId, token),
            dispatch)
    {
    }

    public TimeSpan MinimumRunInterval { get; }

    /// <summary>The panel is open. Recording of the active module is on exactly while this is true.</summary>
    public bool IsOpen
    {
        get => _isOpen;
        set
        {
            if (!Set(ref _isOpen, value))
            {
                return;
            }

            UpdateRecording();
            if (value && _source?.LatestRun is { } latest)
            {
                Enqueue(latest);
            }
        }
    }

    /// <summary>The 3D viewer state, once the panel's view has been created.</summary>
    public BrainViewerViewModel? Viewer
    {
        get => _viewer;
        private set => Set(ref _viewer, value);
    }

    public IBrainActivitySource? ActiveSource => _source;

    public RunPresentationMode PresentationMode
    {
        get => _presentationMode;
        set
        {
            if (Set(ref _presentationMode, value) && value == RunPresentationMode.FollowLatest)
            {
                _holdWait?.TrySetResult(); // stop holding the current run
            }
        }
    }

    public IReadOnlyList<RunPresentationMode> PresentationModes { get; } = Enum.GetValues<RunPresentationMode>();

    /// <summary>True when the active module records searches (Topo); the panel then offers <see cref="SearchRecording"/>.</summary>
    public bool SupportsSearchRecording => _source is ISearchRecordingOptions;

    public IReadOnlyList<SearchRecordingMode> SearchRecordingModes { get; } = Enum.GetValues<SearchRecordingMode>();

    /// <summary>Search recording of the active module (only improvements by default).</summary>
    public SearchRecordingMode SearchRecording
    {
        get => (_source as ISearchRecordingOptions)?.SearchRecording ?? SearchRecordingMode.OnlyImprovements;
        set
        {
            if (_source is ISearchRecordingOptions options && options.SearchRecording != value)
            {
                options.SearchRecording = value;
                Raise();
            }
        }
    }

    public string Status { get => _status; private set => Set(ref _status, value); }

    /// <summary>Title, segment labels, size and result of the shown run, or null.</summary>
    public string? RunDescription { get => _runDescription; private set => Set(ref _runDescription, value); }

    /// <summary>Number of cached session layouts.</summary>
    public int CachedLayoutCount => _layouts.Count;

    /// <summary>Completes when no run is waiting to be shown (for tests).</summary>
    public Task WhenIdleAsync() => _pump;

    public void AttachViewer(BrainViewerViewModel viewer)
    {
        Viewer = viewer ?? throw new ArgumentNullException(nameof(viewer));
        _shownLayoutSession = null;
        if (IsOpen && (_pending ?? _source?.LatestRun) is { } run)
        {
            Enqueue(run);
        }
    }

    /// <summary>Called by the shell when the visible module changes (null when it is not an activity source).</summary>
    public void SetActiveSource(IBrainActivitySource? source, string? displayName = null)
    {
        if (ReferenceEquals(source, _source))
        {
            return;
        }

        if (_source is not null)
        {
            _source.RecordedRunAvailable -= OnRecordedRunAvailable;
            _source.IsRecordingEnabled = false;
        }

        _source = source;
        _sourceName = displayName ?? string.Empty;
        _layouts.Clear();
        Raise(nameof(CachedLayoutCount));
        Raise(nameof(ActiveSource));
        Raise(nameof(SupportsSearchRecording));
        Raise(nameof(SearchRecording));
        if (source is not null)
        {
            source.RecordedRunAvailable += OnRecordedRunAvailable;
        }

        UpdateRecording();
        ClearView(source is null
            ? "This module has no brain view."
            : $"Run an evaluation in {(_sourceName.Length > 0 ? _sourceName : "the module")} to see it here.");
    }

    /// <summary>Called by the shell when the brain stops: sessions are gone, so are their layouts.</summary>
    public void OnBrainStopped()
    {
        _layouts.Clear();
        Raise(nameof(CachedLayoutCount));
        ClearView("Brain is off.");
    }

    private void UpdateRecording()
    {
        if (_source is not null)
        {
            _source.IsRecordingEnabled = IsOpen;
        }
    }

    private void ClearView(string status)
    {
        _generation++;
        _pending = null;
        _holdWait?.TrySetResult();
        RunDescription = null;
        Status = status;
        if (_viewer is not null)
        {
            _viewer.Clear();
            if (_viewer.Layout is { } layout)
            {
                _viewer.SetRoles(new ViewerRole[layout.Count]);
            }
        }
    }

    private void OnRecordedRunAvailable(object? sender, RecordedRun run) =>
        _dispatch(() =>
        {
            if (ReferenceEquals(sender, _source))
            {
                Enqueue(run);
            }
        });

    private void Enqueue(RecordedRun run)
    {
        if (!IsOpen)
        {
            return;
        }

        _pending = run;
        if (!_pumping)
        {
            _pumping = true;
            _pump = PumpAsync();
        }
    }

    private async Task PumpAsync()
    {
        try
        {
            while (_viewer is not null && _pending is { } run)
            {
                _pending = null;
                var shown = await ShowAsync(run, _generation);
                if (shown && PresentationMode == RunPresentationMode.Hold)
                {
                    await WaitForPlaybackEndAsync();
                }
                else if (MinimumRunInterval > TimeSpan.Zero)
                {
                    // Give each shown run some screen time; runs arriving meanwhile replace each other.
                    await _delay(MinimumRunInterval);
                }
            }
        }
        finally
        {
            _pumping = false;
        }
    }

    /// <summary>Hold mode: completes when the viewer has shown the last frame, was paused or cleared (or after a safety timeout).</summary>
    private async Task WaitForPlaybackEndAsync()
    {
        var viewer = _viewer;
        if (viewer is null || viewer.FrameCount <= 1)
        {
            return;
        }

        var wait = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _holdWait = wait;
        void Check(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (viewer.CurrentIndex >= viewer.MaxFrameIndex || !viewer.IsPlaying)
            {
                wait.TrySetResult();
            }
        }

        viewer.PropertyChanged += Check;
        try
        {
            var timeout = TimeSpan.FromSeconds((viewer.FrameCount / viewer.FramesPerSecond) + 5);
            await Task.WhenAny(wait.Task, _delay(timeout));
        }
        finally
        {
            viewer.PropertyChanged -= Check;
            _holdWait = null;
        }
    }

    private async Task<bool> ShowAsync(RecordedRun run, int generation)
    {
        var viewer = _viewer!;
        try
        {
            if (!_layouts.TryGetValue(run.SessionId, out var layout))
            {
                Status = "Loading neuron positions...";
                layout = await _loadLayout(run.SessionId, CancellationToken.None);
                if (generation != _generation)
                {
                    return false; // cleared while loading
                }

                _layouts[run.SessionId] = layout;
                Raise(nameof(CachedLayoutCount));
            }

            if (generation != _generation)
            {
                return false;
            }

            var layoutRoots = layout.Select(entry => entry.RootId).ToHashSet();
            if (!run.RootIds.All(layoutRoots.Contains))
            {
                Status = "The recorded neurons do not match the session layout.";
                return false;
            }

            if (!string.Equals(_shownLayoutSession, run.SessionId, StringComparison.Ordinal) || viewer.Layout is null)
            {
                viewer.LoadLayout(layout);
                _shownLayoutSession = run.SessionId;
            }

            viewer.SetRoles(run.Roles.Assign(layout.Select(entry => entry.RootId).ToArray()));
            viewer.ShowRun(run);
            viewer.Play();
            RunDescription = Describe(run);
            Status = _sourceName.Length == 0 || run.Title.StartsWith(_sourceName, StringComparison.OrdinalIgnoreCase)
                ? run.Title
                : $"{_sourceName}: {run.Title}";
            return true;
        }
        catch (Exception exception) when (exception is BrainServiceException or HttpRequestException or InvalidOperationException or ArgumentException)
        {
            Status = $"Brain view: {exception.Message}";
            return false;
        }
    }

    internal static string Describe(RecordedRun run)
    {
        var text = string.Create(
            CultureInfo.InvariantCulture,
            $"{run.Labels} · {run.Frames.Count} frames × {run.RootIds.Count:N0} neurons ({run.Domain}) · {run.EstimatedBytes / 1048576.0:0.00} MB");
        return run.Summary is null ? text : $"{text}\n{run.Summary}";
    }
}
