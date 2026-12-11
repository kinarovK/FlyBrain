using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using FlyBrain.BrainClient;
using FlyBrain.Visualization.Recording;

namespace FlyBrain.Visualization.Viewer;

/// <summary>
/// State of the 3D brain viewer: layout, roles, the <see cref="ActivityRecording"/> and playback
/// (play/pause, seek, speed). Messages are queued until the page reports <c>ready</c>. The page owns the
/// playback clock while playing and reports each frame it shows; <see cref="CurrentIndex"/> follows it.
/// No WPF dependency, so it is unit-testable with a fake bridge.
/// </summary>
public sealed class BrainViewerViewModel : INotifyPropertyChanged
{
    public const double MinFramesPerSecond = 0.5;
    public const double MaxFramesPerSecond = 60;
    public const double DefaultColourRangeMv = 0.25;

    private readonly IBrainViewerBridge _bridge;
    private readonly List<string> _pending = [];
    private readonly double _stepMilliseconds;
    private IReadOnlyList<NeuronLayoutEntry>? _layout;
    private Dictionary<long, int>? _layoutIndex;
    private ActivityRecording? _recording;
    private int _currentIndex;
    private bool _isPlaying;
    private bool _isReady;
    private bool _loop = true;
    private double _framesPerSecond = 8;
    private double _colourRangeMv = DefaultColourRangeMv;
    private string _status = "Waiting for the viewer page...";
    private string? _selectedNeuron;
    private IReadOnlyList<ViewerTimelineSegment> _segments = [];
    private IReadOnlyList<PoolMeans>? _poolMeans;
    private RecordedRun? _run;
    private LearningOverlay? _learning;
    private int[]? _subset; // layout index of each recorded root when the recording covers a subset (level of detail)
    private Dictionary<int, int>? _recordingIndexOfLayout;

    public BrainViewerViewModel(IBrainViewerBridge bridge, double stepMilliseconds = 0.1)
    {
        _bridge = bridge ?? throw new ArgumentNullException(nameof(bridge));
        _stepMilliseconds = stepMilliseconds;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Raised for every parsed page message (after the view model has handled it).</summary>
    public event EventHandler<ViewerPageMessage>? PageMessageReceived;

    public bool IsReady { get => _isReady; private set => Set(ref _isReady, value); }

    public bool IsPlaying
    {
        get => _isPlaying;
        private set
        {
            if (Set(ref _isPlaying, value))
            {
                OnPropertyChanged(nameof(PlayButtonText));
            }
        }
    }

    public string PlayButtonText => IsPlaying ? "Pause" : "Play";

    public bool Loop
    {
        get => _loop;
        set
        {
            if (Set(ref _loop, value) && IsPlaying)
            {
                Send(ViewerProtocol.Play(FramesPerSecond, Loop));
            }
        }
    }

    public double FramesPerSecond
    {
        get => _framesPerSecond;
        set
        {
            var clamped = double.IsFinite(value) ? Math.Clamp(value, MinFramesPerSecond, MaxFramesPerSecond) : _framesPerSecond;
            if (Set(ref _framesPerSecond, clamped) && IsPlaying)
            {
                Send(ViewerProtocol.Play(FramesPerSecond, Loop));
            }
        }
    }

    /// <summary>Half-width of the colour ramp in mV (membrane change at which a neuron is fully coloured).</summary>
    public double ColourRangeMv
    {
        get => _colourRangeMv;
        set
        {
            if (!double.IsFinite(value) || value <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(value), "The colour range must be positive.");
            }

            if (Set(ref _colourRangeMv, value))
            {
                Send(ViewerProtocol.SetColourRange(-value, value));
            }
        }
    }

    public ActivityRecording? Recording => _recording;

    public IReadOnlyList<NeuronLayoutEntry>? Layout => _layout;

    public int FrameCount => _recording?.Count ?? 0;

    public int MaxFrameIndex => Math.Max(0, FrameCount - 1);

    /// <summary>Shown frame. Setting it seeks (clamped to the recorded frames).</summary>
    public int CurrentIndex
    {
        get => _currentIndex;
        set => Seek(value);
    }

    public string FrameLabel
    {
        get
        {
            if (FrameCount == 0)
            {
                return "No recording";
            }

            var step = _recording![_currentIndex].Step;
            return string.Create(CultureInfo.InvariantCulture, $"Frame {_currentIndex + 1} / {FrameCount} · step {step} · {step * _stepMilliseconds:0.0#} ms");
        }
    }

    public string Status { get => _status; set => Set(ref _status, value); }

    /// <summary>Description of the last clicked neuron, or null.</summary>
    public string? SelectedNeuron { get => _selectedNeuron; private set => Set(ref _selectedNeuron, value); }

    public long? SelectedRootId { get; private set; }

    public void LoadLayout(IReadOnlyList<NeuronLayoutEntry> layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        _layout = layout;
        _layoutIndex = layout.Select((entry, index) => (entry.RootId, index)).ToDictionary(pair => pair.RootId, pair => pair.index);
        Send(ViewerProtocol.SetLayout(layout));
        Send(ViewerProtocol.SetColourRange(-ColourRangeMv, ColourRangeMv));
    }

    public void SetRoles(IReadOnlyList<ViewerRole> roles)
    {
        ArgumentNullException.ThrowIfNull(roles);
        if (_layout is null || roles.Count != _layout.Count)
        {
            throw new InvalidOperationException("Roles need a loaded layout with the same number of roots.");
        }

        Send(ViewerProtocol.SetRoles(roles));
    }

    /// <summary>Labelled parts of the shown run (empty for a plain recording).</summary>
    public IReadOnlyList<ViewerTimelineSegment> Segments { get => _segments; private set => Set(ref _segments, value); }

    /// <summary>Index into <see cref="Segments"/> of the shown frame, or -1.</summary>
    public int CurrentSegmentIndex => FindSegment(_currentIndex);

    /// <summary>Label of the segment of the shown frame ("N", "3", "R+"...), or empty.</summary>
    public string CurrentSegmentLabel => CurrentSegmentIndex is var index and >= 0 ? _segments[index].Label : string.Empty;

    /// <summary>Title and result line of the shown run, or null.</summary>
    public RecordedRun? Run { get => _run; private set => Set(ref _run, value); }

    /// <summary>
    /// Shows a recorded run (roots in layout order): its frames, with the membrane before the run as colour baseline,
    /// and its segments on the timeline. Replaces any previous recording and seeks to frame 0.
    /// </summary>
    public void ShowRun(RecordedRun run)
    {
        ArgumentNullException.ThrowIfNull(run);
        var recording = run.ToActivityRecording();
        IReadOnlyList<PoolMeans>? pools = null;
        if (run.PoolSpikeWeightMillivolts is { } weight && (run.Roles.BuyPool.Count > 0 || run.Roles.SellPool.Count > 0) && recording.BaselineMembrane is not null)
        {
            pools = PoolOverlay.Compute(recording, run.Roles.Assign(run.RootIds), weight);
        }

        ShowRecording(recording, pools);
        ShowLearning(run.Learning);
        Run = run;
        PoolMeans = pools;
        var total = Math.Max(1, run.Frames.Count);
        Segments = run.Segments
            .Select((segment, index) => new ViewerTimelineSegment(index, segment.Label, segment.FirstFrame, segment.FrameCount, (double)segment.FirstFrame / total, (double)segment.FrameCount / total))
            .ToArray();
        RaiseFrameProperties();
    }

    /// <summary>Seeks to the first frame of segment <paramref name="segmentIndex"/>.</summary>
    public void SeekSegment(int segmentIndex)
    {
        if (segmentIndex >= 0 && segmentIndex < _segments.Count)
        {
            Pause();
            Seek(_segments[segmentIndex].FirstFrame);
        }
    }

    /// <summary>LEARNING overlay of the shown run (mushroom_body runs, task 0011 L4), or null.</summary>
    public LearningOverlay? Learning { get => _learning; private set => Set(ref _learning, value); }

    /// <summary>Shows or replaces the LEARNING overlay (null removes it); needs a loaded layout.</summary>
    public void ShowLearning(LearningOverlay? overlay)
    {
        if (_layoutIndex is null)
        {
            throw new InvalidOperationException("Load the layout before a learning overlay.");
        }

        if (overlay is null && Learning is null)
        {
            return;
        }

        Learning = overlay;
        Send(ViewerProtocol.SetLearning(overlay, _layoutIndex));
    }

    /// <summary>Pool overlay means per frame of the shown run (Trader), or null.</summary>
    public IReadOnlyList<PoolMeans>? PoolMeans { get => _poolMeans; private set => Set(ref _poolMeans, value); }

    /// <summary>True when the recording covers only some layout roots (level of detail); the rest is drawn dimmed.</summary>
    public bool IsLevelOfDetail => _subset is not null;

    /// <summary>
    /// Shows a recording; replaces any previous frames and seeks to frame 0. Its roots are either the layout roots in
    /// layout order, or any subset of them (level of detail, e.g. a top_changed recording): then only those roots
    /// are coloured and every other root is drawn dimmed.
    /// </summary>
    public void ShowRecording(ActivityRecording recording, IReadOnlyList<PoolMeans>? pools = null)
    {
        ArgumentNullException.ThrowIfNull(recording);
        if (_layout is null || _layoutIndex is null)
        {
            throw new InvalidOperationException("Load the layout before a recording.");
        }

        int[]? subset = null;
        if (!recording.RootIds.SequenceEqual(_layout.Select(entry => entry.RootId)))
        {
            subset = new int[recording.RootIds.Count];
            for (var index = 0; index < subset.Length; index++)
            {
                if (!_layoutIndex.TryGetValue(recording.RootIds[index], out subset[index]))
                {
                    throw new ArgumentException($"Recorded root {recording.RootIds[index]} is not in the layout.", nameof(recording));
                }
            }
        }

        _recording = recording;
        _subset = subset;
        _recordingIndexOfLayout = subset?.Select((layoutIndex, index) => (layoutIndex, index)).ToDictionary(pair => pair.layoutIndex, pair => pair.index);
        ShowLearning(null);
        Run = null;
        Segments = [];
        PoolMeans = null;
        OnPropertyChanged(nameof(IsLevelOfDetail));
        Send(ViewerProtocol.Clear());
        Send(ViewerProtocol.SetSubset(subset));
        if (recording.Count > 0)
        {
            Send(ViewerProtocol.PushFrames(0, recording.Frames().ToArray(), recording.BaselineMembrane, recording.RootIds.Count, pools));
        }

        _currentIndex = 0;
        RaiseFrameProperties();
        if (recording.Count > 0)
        {
            Send(ViewerProtocol.Seek(0));
        }
    }

    public void Play()
    {
        if (FrameCount == 0)
        {
            return;
        }

        IsPlaying = true;
        Send(ViewerProtocol.Play(FramesPerSecond, Loop));
    }

    public void Pause()
    {
        if (!IsPlaying)
        {
            return;
        }

        IsPlaying = false;
        Send(ViewerProtocol.Pause());
    }

    public void TogglePlay()
    {
        if (IsPlaying)
        {
            Pause();
        }
        else
        {
            Play();
        }
    }

    /// <summary>Shows frame <paramref name="index"/>, clamped to the recorded frames. Does nothing without frames.</summary>
    public void Seek(int index)
    {
        if (FrameCount == 0)
        {
            return;
        }

        var clamped = Math.Clamp(index, 0, FrameCount - 1);
        if (clamped != _currentIndex)
        {
            _currentIndex = clamped;
            RaiseFrameProperties();
        }

        Send(ViewerProtocol.Seek(clamped));
    }

    public void StepBy(int delta)
    {
        Pause();
        Seek(_currentIndex + delta);
    }

    /// <summary>Removes the recording and frames (layout and roles stay).</summary>
    public void Clear()
    {
        Pause();
        _recording = null;
        _subset = null;
        _recordingIndexOfLayout = null;
        Run = null;
        Segments = [];
        PoolMeans = null;
        if (_layoutIndex is not null)
        {
            ShowLearning(null);
        }

        _currentIndex = 0;
        Send(ViewerProtocol.Clear());
        Send(ViewerProtocol.SetSubset(null));
        RaiseFrameProperties();
    }

    /// <summary>Handles a JSON message from the page. Unknown or malformed messages are ignored.</summary>
    public void HandlePageMessage(string json)
    {
        var message = ViewerProtocol.ParsePageMessage(json);
        if (message is null)
        {
            return;
        }

        switch (message.Type)
        {
            case ViewerProtocol.Types.Ready:
                IsReady = true;
                Status = message.WebGl == false ? "WebGL is not available in this viewer." : "Viewer ready.";
                foreach (var pending in _pending)
                {
                    _bridge.Post(pending);
                }

                _pending.Clear();
                break;
            case ViewerProtocol.Types.FrameShown when message.Index is { } index && index >= 0 && index < FrameCount:
                if (index != _currentIndex)
                {
                    _currentIndex = index;
                    RaiseFrameProperties();
                }

                break;
            case ViewerProtocol.Types.NeuronClicked when message.RootId is { } rootId:
                SelectedRootId = rootId;
                SelectedNeuron = DescribeNeuron(rootId);
                break;
            case ViewerProtocol.Types.Error:
                Status = $"Viewer error: {message.Message}";
                break;
        }

        PageMessageReceived?.Invoke(this, message);
    }

    /// <summary>Root id, cell type, side, membrane change and spike flag of a root in the current frame.</summary>
    public string DescribeNeuron(long rootId)
    {
        var text = rootId.ToString(CultureInfo.InvariantCulture);
        if (_layoutIndex is null || !_layoutIndex.TryGetValue(rootId, out var index))
        {
            return text;
        }

        var entry = _layout![index];
        text += $" · {(string.IsNullOrEmpty(entry.CellType) ? "unknown type" : entry.CellType)} · {entry.Side ?? "side unknown"}";
        if (!entry.HasPosition)
        {
            text += " · placeholder position";
        }

        if (FrameCount > 0 && _recordingIndexOfLayout is not null)
        {
            if (!_recordingIndexOfLayout.TryGetValue(index, out var recordingIndex))
            {
                return text + " · not in the recorded subset";
            }

            index = recordingIndex;
        }

        if (FrameCount > 0)
        {
            var frame = _recording![_currentIndex];
            if (frame.HasMembrane && _recording.BaselineMembrane is { } baseline)
            {
                text += string.Create(CultureInfo.InvariantCulture, $" · Δ {frame.Membrane[index] - baseline[index]:+0.0000;-0.0000;0} mV");
            }

            text += frame.IsSpiking(index) ? " · spiked" : " · no spike";
        }

        return text;
    }

    private void Send(string json)
    {
        if (IsReady)
        {
            _bridge.Post(json);
        }
        else
        {
            _pending.Add(json);
        }
    }

    private void RaiseFrameProperties()
    {
        OnPropertyChanged(nameof(CurrentIndex));
        OnPropertyChanged(nameof(FrameCount));
        OnPropertyChanged(nameof(MaxFrameIndex));
        OnPropertyChanged(nameof(FrameLabel));
        OnPropertyChanged(nameof(CurrentSegmentIndex));
        OnPropertyChanged(nameof(CurrentSegmentLabel));
    }

    private int FindSegment(int frameIndex)
    {
        if (FrameCount == 0)
        {
            return -1;
        }

        for (var index = 0; index < _segments.Count; index++)
        {
            var segment = _segments[index];
            if (frameIndex >= segment.FirstFrame && frameIndex < segment.FirstFrame + segment.FrameCount)
            {
                return index;
            }
        }

        return -1;
    }

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(name);
        return true;
    }

    private void OnPropertyChanged(string? name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>A run segment on the viewer timeline: frames [FirstFrame, FirstFrame + FrameCount), and its share of the timeline (0..1).</summary>
public sealed record ViewerTimelineSegment(int Index, string Label, int FirstFrame, int FrameCount, double Start, double Width);
