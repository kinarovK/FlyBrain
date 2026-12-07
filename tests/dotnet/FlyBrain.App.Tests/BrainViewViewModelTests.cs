using System.Text.Json;
using FlyBrain.App.ViewModels;
using FlyBrain.BrainClient;
using FlyBrain.Modules;
using FlyBrain.Visualization;
using FlyBrain.Visualization.Recording;
using FlyBrain.Visualization.Viewer;

namespace FlyBrain.App.Tests;

/// <summary>Sprint V3: the shell's BRAIN VIEW controller with fake modules, recordings and page bridge.</summary>
public sealed class BrainViewViewModelTests
{
    private static readonly long[] Roots = [11, 22, 33, 44];

    [Fact]
    public async Task ClosedPanel_DoesNotRecordAndShowsNothing()
    {
        var (brainView, bridge, loads) = Create();
        var source = new FakeSourceModule("topo");
        brainView.SetActiveSource(source, "Topo");

        Assert.False(source.IsRecordingEnabled);
        source.Publish(Run("s1", ("N", 2), ("3", 2)));
        await brainView.WhenIdleAsync();

        Assert.Null(brainView.Viewer!.Run);
        Assert.DoesNotContain("pushFrames", bridge.Types);
        Assert.Empty(loads);
    }

    [Fact]
    public async Task OpenPanel_EnablesRecordingAndShowsTheLatestRunWithLayoutRolesAndSegments()
    {
        var (brainView, bridge, loads) = Create();
        var source = new FakeSourceModule("topo");
        brainView.SetActiveSource(source, "Topo");
        brainView.IsOpen = true;
        Assert.True(source.IsRecordingEnabled);

        var run = Run("s1", ("N", 2), ("3", 2), ("|", 1));
        source.Publish(run);
        await brainView.WhenIdleAsync();

        var viewer = brainView.Viewer!;
        Assert.Same(run, viewer.Run);
        Assert.Equal(["s1"], loads);
        Assert.Equal(Roots, viewer.Layout!.Select(entry => entry.RootId));
        Assert.Equal(["N", "3", "|"], viewer.Segments.Select(segment => segment.Label));
        Assert.True(viewer.IsPlaying);
        Assert.Equal(new[] { 1, 2, 0, 0 }, bridge.LastRoles()); // input 11, readout 22
        Assert.Contains("N 3 |", brainView.RunDescription);
        Assert.Equal("Topo: run N 3 |", brainView.Status);

        // A second run of the same session reuses the cached layout.
        source.Publish(Run("s1", ("W", 2)));
        await brainView.WhenIdleAsync();
        Assert.Equal(["s1"], loads);
        Assert.Equal(["W"], viewer.Segments.Select(segment => segment.Label));
        Assert.Equal(1, bridge.Types.Count(type => type == "setLayout"));

        // Closing the panel turns recording off; reopening shows the module's latest run again.
        brainView.IsOpen = false;
        Assert.False(source.IsRecordingEnabled);
        source.Publish(Run("s1", ("E", 1)));
        await brainView.WhenIdleAsync();
        Assert.Equal(["W"], viewer.Segments.Select(segment => segment.Label));
        brainView.IsOpen = true;
        await brainView.WhenIdleAsync();
        Assert.Equal(["E"], viewer.Segments.Select(segment => segment.Label));
    }

    [Fact]
    public async Task ModuleSwitchInTheShell_ClearsTheViewAndMovesRecording()
    {
        var (brainView, bridge, _) = Create();
        var topo = new FakeSourceModule("topo");
        var trader = new FakeSourceModule("trader");
        var shell = new ShellViewModel(new ShellViewModelTests.FakeHost(), [topo, trader], brainView: brainView);
        await shell.InitializeAsync();
        brainView.IsOpen = true;
        Assert.Same(topo, brainView.ActiveSource);
        Assert.True(topo.IsRecordingEnabled);

        topo.Publish(Run("s1", ("N", 2)));
        await brainView.WhenIdleAsync();
        Assert.NotNull(brainView.Viewer!.Run);

        await shell.SelectModuleAsync(trader);
        Assert.Same(trader, brainView.ActiveSource);
        Assert.False(topo.IsRecordingEnabled);
        Assert.True(trader.IsRecordingEnabled);
        Assert.Null(brainView.Viewer.Run);
        Assert.Equal(0, brainView.Viewer.FrameCount);
        Assert.Equal(0, brainView.CachedLayoutCount);
        Assert.Equal(new[] { 0, 0, 0, 0 }, bridge.LastRoles());

        // Late runs of the inactive module are ignored.
        topo.Publish(Run("s1", ("S", 1)));
        await brainView.WhenIdleAsync();
        Assert.Null(brainView.Viewer.Run);

        trader.Publish(Run("s2", ("R+", 2), ("T-", 2), ("Vlo", 2)));
        await brainView.WhenIdleAsync();
        Assert.Equal("R+ T- Vlo", brainView.Viewer.Run!.Labels);
    }

    [Fact]
    public async Task BrainStop_ClearsTheViewAndTheLayoutCache()
    {
        var (brainView, _, loads) = Create();
        var host = new ShellViewModelTests.FakeHost();
        var topo = new FakeSourceModule("topo");
        var shell = new ShellViewModel(host, [topo], brainView: brainView);
        await shell.InitializeAsync();
        await shell.ToggleBrainAsync();
        brainView.IsOpen = true;
        topo.Publish(Run("s1", ("N", 2)));
        await brainView.WhenIdleAsync();
        Assert.Equal(1, brainView.CachedLayoutCount);

        await shell.ToggleBrainAsync(); // stop
        Assert.Null(brainView.Viewer!.Run);
        Assert.Equal(0, brainView.CachedLayoutCount);
        Assert.Equal("Brain is off.", brainView.Status);

        topo.Publish(Run("s1", ("N", 2)));
        await brainView.WhenIdleAsync();
        Assert.Equal(["s1", "s1"], loads); // reloaded after the stop
    }

    [Fact]
    public async Task RunsArrivingFasterThanTheMinimumInterval_AreCoalescedToTheLatest()
    {
        var gate = new TaskCompletionSource();
        var delays = 0;
        var (brainView, bridge, _) = Create(TimeSpan.FromSeconds(1), _ => { delays++; return gate.Task; });
        var source = new FakeSourceModule("trader");
        brainView.SetActiveSource(source, "Trader");
        brainView.IsOpen = true;

        source.Publish(Run("s1", ("R+", 1)));
        source.Publish(Run("s1", ("R-", 1)));
        source.Publish(Run("s1", ("R0", 1)));
        source.Publish(Run("s1", ("R++", 1)));
        Assert.Equal(1, delays);
        gate.SetResult();
        await brainView.WhenIdleAsync();

        Assert.Equal("R++", brainView.Viewer!.Run!.Labels);
        Assert.Equal(2, bridge.Types.Count(type => type == "pushFrames")); // first and last only
    }

    [Fact]
    public void HoldMode_PlaysTheCurrentRunToItsEndBeforeTakingTheNewestWaitingRun() => FlyBrain.TestSupport.SingleThreadContext.Run(HoldModeAsync);

    private static async Task HoldModeAsync()
    {
        var (brainView, _, _) = Create(TimeSpan.FromSeconds(1), _ => new TaskCompletionSource().Task); // follow delay never ends
        var source = new FakeSourceModule("trader");
        brainView.SetActiveSource(source, "Trader");
        brainView.IsOpen = true;
        Assert.Equal(RunPresentationMode.FollowLatest, brainView.PresentationMode); // default
        brainView.PresentationMode = RunPresentationMode.Hold;
        var viewer = brainView.Viewer!;

        source.Publish(Run("s1", ("R+", 3)));
        source.Publish(Run("s1", ("R-", 3)));
        source.Publish(Run("s1", ("R0", 3)));
        Assert.Equal("R+", viewer.Run!.Labels);

        viewer.HandlePageMessage("""{"v":1,"type":"frameShown","index":1,"step":2}""");
        Assert.Equal("R+", viewer.Run!.Labels); // still holding
        viewer.HandlePageMessage("""{"v":1,"type":"frameShown","index":2,"step":3}""");
        await WaitUntil(() => viewer.Run?.Labels == "R0");
        Assert.Equal("R0", viewer.Run!.Labels); // R- was dropped

        // Switching back to follow-latest releases a held run at once.
        source.Publish(Run("s1", ("R++", 3)));
        brainView.PresentationMode = RunPresentationMode.FollowLatest;
        await WaitUntil(() => viewer.Run?.Labels == "R++");
    }

    [Fact]
    public void SearchRecordingOption_IsOfferedOnlyForModulesThatSupportIt()
    {
        var (brainView, _, _) = Create();
        var plain = new FakeSourceModule("trader");
        var search = new FakeSearchModule("topo");
        brainView.SetActiveSource(plain, "Trader");
        Assert.False(brainView.SupportsSearchRecording);
        brainView.SearchRecording = SearchRecordingMode.Off; // ignored
        brainView.SetActiveSource(search, "Topo");
        Assert.True(brainView.SupportsSearchRecording);
        Assert.Equal(SearchRecordingMode.OnlyImprovements, brainView.SearchRecording);
        brainView.SearchRecording = SearchRecordingMode.EveryEvaluation;
        Assert.Equal(SearchRecordingMode.EveryEvaluation, search.SearchRecording);
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++)
        {
            await Task.Delay(10);
        }
    }

    [Fact]
    public async Task RunsBeforeTheViewerExists_AreShownWhenItIsAttached()
    {
        var bridge = new FakeBridge();
        var brainView = new BrainViewViewModel((id, _) => Task.FromResult(Layout()), minimumRunInterval: TimeSpan.Zero);
        var source = new FakeSourceModule("topo");
        brainView.SetActiveSource(source, "Topo");
        brainView.IsOpen = true;
        source.Publish(Run("s1", ("N", 2)));
        await brainView.WhenIdleAsync();

        var viewer = new BrainViewerViewModel(bridge);
        brainView.AttachViewer(viewer);
        await brainView.WhenIdleAsync();
        Assert.Equal("N", viewer.Run!.Labels);
        Assert.Empty(bridge.Sent); // queued until the page is ready
        viewer.HandlePageMessage("""{"v":1,"type":"ready","webgl":true}""");
        Assert.Contains("pushFrames", bridge.Types);
    }

    [Fact]
    public async Task RootMismatch_IsReportedInsteadOfShown()
    {
        var (brainView, _, _) = Create();
        var source = new FakeSourceModule("topo");
        brainView.SetActiveSource(source, "Topo");
        brainView.IsOpen = true;
        source.Publish(Run("s1", [11, 99], ("N", 1)));
        await brainView.WhenIdleAsync();
        Assert.Null(brainView.Viewer!.Run);
        Assert.Contains("do not match", brainView.Status);
    }

    [Fact]
    public async Task ASubsetRun_IsShownAsLevelOfDetailWithLayoutRoles()
    {
        var (brainView, bridge, _) = Create();
        var source = new FakeSourceModule("explore");
        brainView.SetActiveSource(source, "Explore");
        brainView.IsOpen = true;
        source.Publish(Run("s1", [11, 33], ("pulse", 2)));
        await brainView.WhenIdleAsync();
        Assert.True(brainView.Viewer!.IsLevelOfDetail);
        Assert.Equal(new[] { 1, 2, 0, 0 }, bridge.LastRoles()); // roles stay in layout order
    }

    private static (BrainViewViewModel BrainView, FakeBridge Bridge, List<string> Loads) Create(TimeSpan? interval = null, Func<TimeSpan, Task>? delay = null)
    {
        var loads = new List<string>();
        var bridge = new FakeBridge();
        var brainView = new BrainViewViewModel(
            (sessionId, _) =>
            {
                loads.Add(sessionId);
                return Task.FromResult(Layout());
            },
            minimumRunInterval: interval ?? TimeSpan.Zero,
            delay: delay);
        var viewer = new BrainViewerViewModel(bridge);
        viewer.HandlePageMessage("""{"v":1,"type":"ready","webgl":true}""");
        brainView.AttachViewer(viewer);
        return (brainView, bridge, loads);
    }

    private static IReadOnlyList<NeuronLayoutEntry> Layout() =>
        Roots.Select((root, i) => new NeuronLayoutEntry { RootId = root, X = i * 10, Y = 5, Z = 1, HasPosition = true, Side = "left" }).ToArray();

    private static RecordedRun Run(string sessionId, params (string Label, int Frames)[] segments) => Run(sessionId, Roots, segments);

    private static RecordedRun Run(string sessionId, long[] roots, params (string Label, int Frames)[] segments)
    {
        var builder = new RecordedRunBuilder();
        var step = 1;
        foreach (var (label, count) in segments)
        {
            var frames = Enumerable.Range(step, count).Select(s => new ActivityFrame(s, roots.Select(_ => -52f + (0.01f * s)).ToArray(), [0])).ToArray();
            builder.AddSegment(new ActivitySegment(label, roots, roots.Select(_ => -52f).ToArray(), frames));
            step += count;
        }

        return builder.Build($"run {string.Join(' ', segments.Select(s => s.Label))}", sessionId, "reference", new BrainRoleSets([11], [22], [], []), "summary");
    }

    private sealed class FakeBridge : IBrainViewerBridge
    {
        public List<string> Sent { get; } = [];

        public IEnumerable<string> Types => Sent.Select(json => JsonDocument.Parse(json).RootElement.GetProperty("type").GetString()!);

        public int[] LastRoles()
        {
            var message = Sent.Select(json => JsonDocument.Parse(json).RootElement).Last(e => e.GetProperty("type").GetString() == "setRoles");
            return message.GetProperty("roles").EnumerateArray().Select(value => value.GetInt32()).ToArray();
        }

        public void Post(string json) => Sent.Add(json);
    }

    private sealed class FakeSearchModule(string id) : IBrainModule, IBrainActivitySource, ISearchRecordingOptions
    {
        public event EventHandler<RecordedRun>? RecordedRunAvailable { add { } remove { } }

        public SearchRecordingMode SearchRecording { get; set; } = SearchRecordingMode.OnlyImprovements;

        public string Id => id;

        public string DisplayName => id;

        public string Description => id;

        public object View { get; } = new object();

        public string? SessionId => "s1";

        public string? Domain => "reference";

        public BrainRoleSets Roles => BrainRoleSets.None;

        public bool IsRecordingEnabled { get; set; }

        public RecordedRun? LatestRun => null;

        public Task ActivateAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task DeactivateAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task OnBrainAvailabilityChangedAsync(bool isReady, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakeSourceModule(string id) : IBrainModule, IBrainActivitySource
    {
        public event EventHandler<RecordedRun>? RecordedRunAvailable;

        public string Id => id;

        public string DisplayName => id;

        public string Description => id;

        public object View { get; } = new object();

        public string? SessionId => "s1";

        public string? Domain => "reference";

        public BrainRoleSets Roles => BrainRoleSets.None;

        public bool IsRecordingEnabled { get; set; }

        public RecordedRun? LatestRun { get; private set; }

        public void Publish(RecordedRun run)
        {
            LatestRun = run;
            RecordedRunAvailable?.Invoke(this, run);
        }

        public Task ActivateAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task DeactivateAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task OnBrainAvailabilityChangedAsync(bool isReady, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
