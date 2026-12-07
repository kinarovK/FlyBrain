using System.Globalization;
using System.Net.Http;
using System.IO;
using FlyBrain.BrainClient;
using FlyBrain.Exploration;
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
    private bool _isExploreActive;
    private IBrainActivitySource? _moduleSource;
    private string? _moduleName;
    private string _exportFolder = RecordedRunExport.DefaultFolder;
    private string? _exportStatus;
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
            if (!value && Explore is not null && IsExploreActive)
            {
                _ = Explore.ReleaseAsync(); // closing the panel deletes the sandbox session
            }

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
        viewer.PageMessageReceived += (_, message) =>
        {
            if (message.Type == ViewerProtocol.Types.NeuronClicked && message.RootId is { } root && Explore is { } explore)
            {
                explore.ClickedRootId = root; // "use clicked neuron" for single-root explorations
            }
        };
        _shownLayoutSession = null;
        if (IsOpen && (_pending ?? _source?.LatestRun) is { } run)
        {
            Enqueue(run);
        }
    }

    /// <summary>The EXPLORE sandbox (null when presets are unavailable).</summary>
    public ExploreViewModel? Explore { get; init; }

    /// <summary>
    /// The EXPLORE tab is selected: the view follows the sandbox instead of the module, whose recording is off.
    /// Leaving the tab deletes the sandbox session.
    /// </summary>
    public bool IsExploreActive
    {
        get => _isExploreActive;
        set
        {
            if (Explore is null || !Set(ref _isExploreActive, value))
            {
                return;
            }

            if (value)
            {
                SetActiveSource(Explore, "Explore");
            }
            else
            {
                SetActiveSource(_moduleSource, _moduleName);
                _ = Explore.ReleaseAsync();
            }
        }
    }

    /// <summary>Called by the shell when the visible module changes (null when it is not an activity source).</summary>
    public void SetModuleSource(IBrainActivitySource? source, string? displayName = null)
    {
        _moduleSource = source;
        _moduleName = displayName;
        if (!IsExploreActive)
        {
            SetActiveSource(source, displayName);
        }
    }

    /// <summary>Folder for PNG and JSON exports (default Documents\FlyBrain\exports).</summary>
    public string ExportFolder { get => _exportFolder; set => Set(ref _exportFolder, string.IsNullOrWhiteSpace(value) ? RecordedRunExport.DefaultFolder : value); }

    /// <summary>Result of the last export (file paths or the error).</summary>
    public string? ExportStatus { get => _exportStatus; set => Set(ref _exportStatus, value); }

    /// <summary>Writes the shown run as JSON (with provenance) into <see cref="ExportFolder"/>; returns the path, or null without a run.</summary>
    public string? ExportRunJson(DateTimeOffset? now = null)
    {
        var run = _viewer?.Run;
        if (run is null)
        {
            ExportStatus = "Nothing to export: show a run first.";
            return null;
        }

        var time = now ?? DateTimeOffset.Now;
        Directory.CreateDirectory(ExportFolder);
        var path = Path.Combine(ExportFolder, RecordedRunExport.FileStem(run, time) + ".json");
        var provenance = new Dictionary<string, object?>
        {
            ["source"] = IsExploreActive ? "EXPLORE sandbox" : _sourceName,
            ["preset"] = IsExploreActive ? Explore?.LastResult?.Plan.Preset : null,
            ["hops"] = IsExploreActive ? Explore?.LastResult?.Hops : null,
            ["hop_source"] = IsExploreActive ? Explore?.LastResult?.HopSource : null,
        };
        using (var stream = File.Create(path))
        {
            RecordedRunExport.Write(run, stream, provenance, time);
        }

        ExportStatus = $"Exported {Path.GetFileName(path)}";
        return path;
    }

    /// <summary>Activates a source directly (tests and the shell's EXPLORE tab use <see cref="SetModuleSource"/> / <see cref="IsExploreActive"/>).</summary>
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
        if (Explore is not null)
        {
            _ = Explore.ReleaseAsync(); // the sandbox session is gone with the brain
        }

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
