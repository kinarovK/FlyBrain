using System.Text.Json;
using FlyBrain.BrainClient;
using FlyBrain.Visualization.Recording;
using FlyBrain.Visualization.Viewer;
using Xunit;

namespace FlyBrain.Visualization.Tests.Viewer;

public sealed class BrainViewerViewModelTests
{
    private sealed class FakeBridge : IBrainViewerBridge
    {
        public List<string> Sent { get; } = [];

        public IEnumerable<string> Types => Sent.Select(json => JsonDocument.Parse(json).RootElement.GetProperty("type").GetString()!);

        public JsonElement Last(string type) => Sent.Select(json => JsonDocument.Parse(json).RootElement).Last(e => e.GetProperty("type").GetString() == type);

        public void Post(string json) => Sent.Add(json);
    }

    private static readonly NeuronLayoutEntry[] Layout =
    [
        new() { RootId = 30, X = 0, Y = 0, Z = 0, HasPosition = true, SuperClass = "central", CellClass = "ALPN", CellType = "DA1_lPN", Side = "right" },
        new() { RootId = 10, X = 1, Y = 1, Z = 1, HasPosition = false, SuperClass = null, CellClass = null, CellType = null, Side = null },
    ];

    private static ActivityRecording Recording(int frames)
    {
        var recording = new ActivityRecording([30, 10], [-52f, -52f]);
        for (var step = 1; step <= frames; step++)
        {
            recording.Append(new ActivityFrame(step, [-52f + (0.01f * step), -52f], step == 1 ? [0] : []));
        }

        return recording;
    }

    private static (BrainViewerViewModel ViewModel, FakeBridge Bridge) Ready(int frames = 5)
    {
        var bridge = new FakeBridge();
        var viewModel = new BrainViewerViewModel(bridge);
        viewModel.HandlePageMessage("""{"v":1,"type":"ready","webgl":true}""");
        viewModel.LoadLayout(Layout);
        viewModel.SetRoles([ViewerRole.Input, ViewerRole.Other]);
        viewModel.ShowRecording(Recording(frames));
        bridge.Sent.Clear();
        return (viewModel, bridge);
    }

    [Fact]
    public void MessagesAreQueuedUntilThePageIsReadyAndFlushedInOrder()
    {
        var bridge = new FakeBridge();
        var viewModel = new BrainViewerViewModel(bridge);
        viewModel.LoadLayout(Layout);
        viewModel.SetRoles([ViewerRole.Input, ViewerRole.Other]);
        viewModel.ShowRecording(Recording(3));
        Assert.Empty(bridge.Sent);
        Assert.False(viewModel.IsReady);

        viewModel.HandlePageMessage("""{"v":1,"type":"ready","webgl":true}""");

        Assert.True(viewModel.IsReady);
        Assert.Equal(new[] { "setLayout", "setColourRange", "setRoles", "clear", "setSubset", "pushFrames", "seek" }, bridge.Types);
        Assert.Equal(3, bridge.Last("pushFrames").GetProperty("frames").GetArrayLength());
        Assert.Equal(0, bridge.Last("seek").GetProperty("index").GetInt32());
    }

    [Fact]
    public void SeekClampsToTheRecordedFrames()
    {
        var (viewModel, bridge) = Ready(frames: 5);

        viewModel.Seek(3);
        Assert.Equal(3, viewModel.CurrentIndex);
        viewModel.Seek(99);
        Assert.Equal(4, viewModel.CurrentIndex);
        viewModel.CurrentIndex = -7;
        Assert.Equal(0, viewModel.CurrentIndex);

        Assert.Equal(new[] { 3, 4, 0 }, bridge.Sent.Select(json => JsonDocument.Parse(json).RootElement.GetProperty("index").GetInt32()));
        Assert.Equal(4, viewModel.MaxFrameIndex);
        Assert.Equal("Frame 1 / 5 · step 1 · 0.1 ms", viewModel.FrameLabel);
    }

    [Fact]
    public void WithoutFramesSeekAndPlayDoNothing()
    {
        var bridge = new FakeBridge();
        var viewModel = new BrainViewerViewModel(bridge);
        viewModel.HandlePageMessage("""{"v":1,"type":"ready"}""");

        viewModel.Seek(2);
        viewModel.Play();

        Assert.Empty(bridge.Sent);
        Assert.False(viewModel.IsPlaying);
        Assert.Equal("No recording", viewModel.FrameLabel);
    }

    [Fact]
    public void PlayPauseAndSpeedAreSentAndSpeedIsClamped()
    {
        var (viewModel, bridge) = Ready();

        viewModel.Play();
        Assert.True(viewModel.IsPlaying);
        Assert.Equal("Pause", viewModel.PlayButtonText);
        viewModel.FramesPerSecond = 1000;
        Assert.Equal(BrainViewerViewModel.MaxFramesPerSecond, viewModel.FramesPerSecond);
        Assert.Equal(60, bridge.Last("play").GetProperty("fps").GetDouble());
        viewModel.FramesPerSecond = 0;
        Assert.Equal(BrainViewerViewModel.MinFramesPerSecond, viewModel.FramesPerSecond);
        viewModel.Loop = false;
        Assert.False(bridge.Last("play").GetProperty("loop").GetBoolean());
        viewModel.TogglePlay();
        Assert.False(viewModel.IsPlaying);

        Assert.Equal(new[] { "play", "play", "play", "play", "pause" }, bridge.Types);
        viewModel.FramesPerSecond = 5; // not playing: nothing sent
        Assert.Equal(5, bridge.Sent.Count);
    }

    [Fact]
    public void FrameShownFromThePageUpdatesTheCurrentFrame()
    {
        var (viewModel, _) = Ready(frames: 5);
        var changed = new List<string?>();
        viewModel.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        viewModel.HandlePageMessage("""{"v":1,"type":"frameShown","index":2,"step":3}""");
        Assert.Equal(2, viewModel.CurrentIndex);
        Assert.Equal("Frame 3 / 5 · step 3 · 0.3 ms", viewModel.FrameLabel);
        Assert.Contains(nameof(BrainViewerViewModel.FrameLabel), changed);

        viewModel.HandlePageMessage("""{"v":1,"type":"frameShown","index":9}""");
        viewModel.HandlePageMessage("""{"v":2,"type":"frameShown","index":4}""");
        Assert.Equal(2, viewModel.CurrentIndex);
    }

    [Fact]
    public void StepByPausesAndMovesOneFrame()
    {
        var (viewModel, bridge) = Ready(frames: 5);
        viewModel.Play();

        viewModel.StepBy(1);
        viewModel.StepBy(-5);

        Assert.False(viewModel.IsPlaying);
        Assert.Equal(0, viewModel.CurrentIndex);
        Assert.Equal(new[] { "play", "pause", "seek", "seek" }, bridge.Types);
    }

    [Fact]
    public void ClickedNeuronIsDescribedForTheShownFrame()
    {
        var (viewModel, _) = Ready(frames: 5);
        viewModel.Seek(0);

        viewModel.HandlePageMessage("""{"v":1,"type":"neuronClicked","rootId":"30"}""");

        Assert.Equal(30, viewModel.SelectedRootId);
        Assert.Equal("30 · DA1_lPN · right · Δ +0.0100 mV · spiked", viewModel.SelectedNeuron);
        Assert.Equal("10 · unknown type · side unknown · placeholder position · Δ 0 mV · no spike", viewModel.DescribeNeuron(10));
        Assert.Equal("77", viewModel.DescribeNeuron(77));
    }

    [Fact]
    public void ClearRemovesFramesAndRejectsMismatchedData()
    {
        var (viewModel, bridge) = Ready();

        viewModel.Clear();

        Assert.Equal(0, viewModel.FrameCount);
        Assert.Contains("clear", bridge.Types);
        Assert.Throws<InvalidOperationException>(() => viewModel.SetRoles([ViewerRole.Input]));
        Assert.Throws<ArgumentException>(() => viewModel.ShowRecording(new ActivityRecording([10, 99]))); // 99 is not in the layout
        Assert.Throws<ArgumentOutOfRangeException>(() => viewModel.ColourRangeMv = 0);
        Assert.Throws<InvalidOperationException>(() => new BrainViewerViewModel(new FakeBridge()).ShowRecording(Recording(1)));
    }

    [Fact]
    public void ColourRangeIsSentSymmetrically()
    {
        var (viewModel, bridge) = Ready();

        viewModel.ColourRangeMv = 0.5;

        var message = bridge.Last("setColourRange");
        Assert.Equal((-0.5, 0.5), (message.GetProperty("minDeltaMv").GetDouble(), message.GetProperty("maxDeltaMv").GetDouble()));
    }

    [Fact]
    public void ErrorsFromThePageAreShownInTheStatus()
    {
        var (viewModel, _) = Ready();
        ViewerPageMessage? received = null;
        viewModel.PageMessageReceived += (_, message) => received = message;

        viewModel.HandlePageMessage("""{"v":1,"type":"error","message":"bad frame"}""");

        Assert.Equal("Viewer error: bad frame", viewModel.Status);
        Assert.Equal("error", received!.Type);
    }

    private static RecordedRun Run(params (string Label, int Frames)[] segments)
    {
        var builder = new RecordedRunBuilder();
        var step = 1;
        foreach (var (label, count) in segments)
        {
            var frames = Enumerable.Range(step, count).Select(s => new ActivityFrame(s, [-52f + (0.01f * s), -52f], [])).ToArray();
            builder.AddSegment(new ActivitySegment(label, [30L, 10L], [-52f, -52f], frames));
            step += count;
        }

        return builder.Build("Topo decode N3", "s1", "reference", BrainRoleSets.None, "decoded N3");
    }

    [Fact]
    public void ShowRun_ShowsAllFramesWithSegmentLabelsOnTheTimeline()
    {
        var (viewModel, bridge) = Ready();
        var run = Run(("N", 2), ("3", 3), ("|", 1));

        viewModel.ShowRun(run);

        Assert.Same(run, viewModel.Run);
        Assert.Equal(6, viewModel.FrameCount);
        Assert.Equal(["clear", "setSubset", "pushFrames", "seek"], bridge.Types);
        Assert.Equal(["N", "3", "|"], viewModel.Segments.Select(segment => segment.Label));
        Assert.Equal([0, 2, 5], viewModel.Segments.Select(segment => segment.FirstFrame));
        Assert.Equal(2.0 / 6, viewModel.Segments[1].Start, 9);
        Assert.Equal(3.0 / 6, viewModel.Segments[1].Width, 9);
        Assert.Equal("N", viewModel.CurrentSegmentLabel);

        viewModel.Seek(4);
        Assert.Equal(1, viewModel.CurrentSegmentIndex);
        Assert.Equal("3", viewModel.CurrentSegmentLabel);

        // Page playback reports frames; the segment label follows.
        viewModel.HandlePageMessage("""{"v":1,"type":"frameShown","index":5,"step":6}""");
        Assert.Equal("|", viewModel.CurrentSegmentLabel);

        viewModel.Play();
        viewModel.SeekSegment(1);
        Assert.False(viewModel.IsPlaying);
        Assert.Equal(2, viewModel.CurrentIndex);
        viewModel.SeekSegment(7); // ignored
        Assert.Equal(2, viewModel.CurrentIndex);
    }

    [Fact]
    public void ClearAndShowRecording_DropTheRunAndItsSegments()
    {
        var (viewModel, _) = Ready();
        viewModel.ShowRun(Run(("R+", 2), ("T-", 2)));
        viewModel.Clear();
        Assert.Null(viewModel.Run);
        Assert.Empty(viewModel.Segments);
        Assert.Equal(string.Empty, viewModel.CurrentSegmentLabel);

        viewModel.ShowRun(Run(("R+", 2)));
        viewModel.ShowRecording(Recording(3));
        Assert.Null(viewModel.Run);
        Assert.Empty(viewModel.Segments);
        Assert.Equal(-1, viewModel.CurrentSegmentIndex);
    }
}
