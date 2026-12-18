using System.Text.RegularExpressions;
using FlyBrain.BrainClient;
using FlyBrain.Common;
using FlyBrain.TestSupport;
using FlyBrain.Visualization.Recording;
using Xunit;

namespace FlyBrain.Exploration.Tests;

/// <summary>Sprint V4: exploration presets, validation against service limits and the sandbox runner (fake brain).</summary>
public sealed class ExplorationTests
{
    private static readonly string Root = RepositoryLocator.FindRoot(AppContext.BaseDirectory);

    private static ExplorationPresetFile Presets() => ExplorationPresetFile.LoadFromFile(ExplorationPresetFile.DefaultPath(Root));

    [Fact]
    public void ShippedPresetsLoadAndFitTheDefaultServiceLimits()
    {
        var file = Presets();
        Assert.Equal(["single-root", "topo-token", "cell-type-burst", "strong-propagation", "glomerulus-channel", "calibrated-odour"], file.Presets.Select(p => p.Id));
        Assert.Contains("never applied to Topo or Trader", file.ModellingNote);
        foreach (var preset in file.Presets)
        {
            var domains = preset.Kind is ExplorationKinds.GlomerulusChannel or ExplorationKinds.CalibratedOdour ? new[] { "mushroom_body" } : new[] { "reference", "whole", "mushroom_body" };
            foreach (var domain in domains)
            {
                var plan = ExplorationPlan.Create(preset, domain, Enumerable.Range(1, 41).Select(i => (long)i).ToArray(), file.Defaults);
                Assert.Empty(ExplorationValidator.Validate(plan, BrainServiceLimits.Defaults));
            }
        }

        var strong = file.Presets.Single(p => p.Id == "strong-propagation");
        Assert.Equal(("ORN_DA1", 100.0, 50, 50), (strong.CellType, strong.Amplitude, strong.PulseSteps, strong.SettleSteps));
    }

    [Fact]
    public void PresetFileRejectsUnknownFormatsKindsAndDuplicates()
    {
        Assert.Throws<InvalidOperationException>(() => ExplorationPresetFile.Load("""{"format":"x","version":1,"presets":[]}"""));
        Assert.Throws<InvalidOperationException>(() => ExplorationPresetFile.Load("""{"format":"flybrain-exploration-presets","version":1,"presets":[{"id":"a","name":"a","kind":"laser","amplitude":1,"pulse_steps":1}]}"""));
        Assert.Throws<InvalidOperationException>(() => ExplorationPresetFile.Load("""{"format":"flybrain-exploration-presets","version":1,"presets":[{"id":"a","name":"a","kind":"cell_type","cell_type":"x","amplitude":1,"pulse_steps":1},{"id":"a","name":"b","kind":"cell_type","cell_type":"x","amplitude":1,"pulse_steps":1}]}"""));
        Assert.Throws<InvalidOperationException>(() => ExplorationPresetFile.Load("""{"format":"flybrain-exploration-presets","version":1,"presets":[{"id":"a","name":"a","kind":"single_root","amplitude":1,"pulse_steps":1}]}"""));
    }

    [Fact]
    public void ValidationNamesTheLimitThatWouldBeExceeded()
    {
        var limits = BrainServiceLimits.Defaults;
        var preset = Presets().Presets.Single(p => p.Id == "cell-type-burst");

        Assert.Contains("max_abs_external_current_mV_per_ms = 100", Problems(preset with { Amplitude = 150 }, "reference", 41, limits));
        Assert.Contains("max_stimulus_entries = 256", Problems(preset, "reference", 300, limits));
        Assert.Contains("max_record_roots = 5", Problems(preset, "whole", 41, limits with { MaxRecordRoots = 5 }));
        Assert.Contains("max_whole_brain_sessions = 0", Problems(preset, "whole", 41, limits with { MaxWholeBrainSessions = 0 }));
        Assert.Contains("no stimulus roots", Problems(preset, "reference", 0, limits));
        Assert.Contains("amplitude must be", Problems(preset with { Amplitude = double.NaN }, "reference", 1, limits));
        Assert.Contains("sandbox limit", Problems(preset with { PulseSteps = 100_000 }, "whole", 41, limits));
    }

    [Fact]
    public void LongBlocksAreSplitToRespectStepFrameAndSnapshotLimits()
    {
        var defaults = Presets().Defaults;
        var preset = Presets().Presets.Single(p => p.Id == "cell-type-burst") with { PulseSteps = 2500, Repetitions = 2, GapSteps = 10, SettleSteps = 5 };
        var plan = ExplorationPlan.Create(preset, "reference", [1, 2], defaults);
        Assert.Equal(["pulse 1", "gap 1", "pulse 2", "settle"], plan.Blocks.Select(b => b.Label));

        var requests = plan.Requests(BrainServiceLimits.Defaults);
        Assert.All(requests, request => Assert.InRange(request.Steps, 1, 512)); // every step recorded: 512 frames per request
        Assert.Equal(plan.TotalSteps, requests.Sum(r => r.Steps));
        Assert.Equal(5015, plan.TotalSteps);

        var whole = ExplorationPlan.Create(preset, "whole", [1, 2], defaults);
        var snapshotLimited = whole.Requests(BrainServiceLimits.Defaults with { MaxRecordSnapshotMegabytes = 16 });
        Assert.All(snapshotLimited, request => Assert.True((request.Steps / whole.RecordEverySteps) * ExplorationPlan.WholeDomainRoots * 6L <= 16L * 1024 * 1024));
        Assert.Equal(20000, whole.TopChanged);
    }

    [Fact]
    public async Task ReferenceRun_RecordsEveryRootPerBlockAndReportsHopActivity()
    {
        var client = new FakeRecordingBrainClient(60);
        await using var session = new ExplorationSession(client, repositoryRoot: Root);
        await session.EnsureSessionAsync("reference");
        var preset = Presets().Presets.Single(p => p.Id == "single-root") with { RootId = client.RootIds[7], PulseSteps = 2, Repetitions = 2, GapSteps = 3, SettleSteps = 4 };
        var plan = ExplorationPlan.Create(preset, "reference", session.ResolveStimulusRoots(preset), Presets().Defaults);

        var result = await session.RunAsync(plan);

        Assert.Equal("pulse 1 gap 1 pulse 2 settle", result.Run.Labels);
        Assert.Equal(11, result.Run.Frames.Count);
        Assert.Equal(60, result.Run.RootIds.Count);
        Assert.Equal([client.RootIds[7]], result.Run.Roles.InputRoots);
        Assert.Null(result.UnsafeStatus);
        Assert.Equal("graph distance from the stimulated roots", result.HopSource);
        var hop0 = result.Hops.Single(h => h.Hop == 0);
        Assert.Equal((1, 1, 2), (hop0.RecordedRoots, hop0.SpikingRoots, hop0.Spikes)); // two pulses, one spike each
        Assert.Equal(1, hop0.FirstSpikeStep);
        Assert.True(result.Hops.Single(h => h.Hop == 1).MaxAbsDeltaMillivolts > 0); // nudged targets
        Assert.Equal([0], result.HopsWithSpikes);
        Assert.Contains("spikes at hops 0", result.Run.Summary);
        Assert.All(client.StepRequests, request => Assert.True(request.Record!.Roots.IsSession));
    }

    [Fact]
    public async Task WholeRun_SelectsOneFixedTopChangedSetThenRecordsItAsAnExplicitList()
    {
        var client = new FakeRecordingBrainClient(80);
        await using var session = new ExplorationSession(client, repositoryRoot: Root);
        await session.EnsureSessionAsync("whole");
        Assert.Equal(BrainExecutionMode.Whole, client.LastExecutionMode);
        var preset = Presets().Presets.Single(p => p.Id == "single-root") with { RootId = client.RootIds[3], PulseSteps = 5, SettleSteps = 10 };
        var defaults = Presets().Defaults with { WholeTopChanged = 6 };
        var plan = ExplorationPlan.Create(preset, "whole", session.ResolveStimulusRoots(preset), defaults);

        var result = await session.RunAsync(plan);

        var selection = client.StepRequests.Where(r => r.Record!.Roots.TopChanged is not null).ToArray();
        var recorded = client.StepRequests.Where(r => r.Record!.Roots.RootIds is not null).ToArray();
        Assert.Equal(2, selection.Length);
        Assert.Equal(2, recorded.Length);
        Assert.All(recorded, r => Assert.Equal(result.Run.RootIds, r.Record!.Roots.RootIds));
        Assert.Equal(6, result.Run.RootIds.Count);
        Assert.Contains(client.RootIds[3], result.Run.RootIds); // the spiking stimulated root is always selected
        Assert.Equal(result.Run.RootIds.Order(), result.Run.RootIds);
        Assert.Equal(3, result.Run.Frames.Count); // every 5 steps: 1 frame (pulse) + 2 frames (settle)
        Assert.NotNull(result.SelectionPassElapsed);
    }

    [Fact]
    public async Task UnsafeDynamicsStopTheRunAndAreReportedWithThePartialRecording()
    {
        var client = new FakeRecordingBrainClient(40) { RunawayAtStep = 8 };
        await using var session = new ExplorationSession(client, repositoryRoot: Root);
        await session.EnsureSessionAsync("reference");
        var preset = Presets().Presets.Single(p => p.Id == "single-root") with { RootId = client.RootIds[1], PulseSteps = 5, SettleSteps = 10 };
        var plan = ExplorationPlan.Create(preset, "reference", session.ResolveStimulusRoots(preset), Presets().Defaults);

        var result = await session.RunAsync(plan);

        Assert.StartsWith("RUNAWAY_ACTIVITY", result.UnsafeStatus);
        Assert.Equal("pulse", result.Run.Labels); // the settle request failed before returning frames
        Assert.Contains("STOPPED: RUNAWAY_ACTIVITY", result.Run.Summary);
    }

    [Fact]
    public async Task ViewModelDoesNotSendAPresetOverTheLimitsAndShowsTheLimit()
    {
        var client = new FakeRecordingBrainClient(40);
        await using var viewModel = new ExploreViewModel(client, Presets(), repositoryRoot: Root);
        viewModel.SelectedPreset = viewModel.Presets.Single(p => p.Id == "single-root");
        viewModel.RootIdText = client.RootIds[2].ToString(System.Globalization.CultureInfo.InvariantCulture);
        viewModel.Amplitude = 250;
        Assert.Contains("max_abs_external_current_mV_per_ms = 100", viewModel.Validation);

        await viewModel.RunAsync();
        Assert.StartsWith("Not sent:", viewModel.Status);
        Assert.Empty(client.StepRequests);

        viewModel.Amplitude = 80;
        Assert.Equal(string.Empty, viewModel.Validation);
        RecordedRun? published = null;
        viewModel.RecordedRunAvailable += (_, run) => published = run;
        await viewModel.RunAsync();
        Assert.NotNull(published);
        Assert.Same(published, viewModel.LatestRun);
        Assert.StartsWith("Done:", viewModel.Status);
        Assert.Equal(client.LastSessionId, viewModel.SessionId);

        await viewModel.ReleaseAsync();
        Assert.Null(viewModel.SessionId);
        Assert.Contains(client.LastSessionId!, client.DeletedSessions);
    }

    [Fact]
    public void TopoAndTraderNeverReferenceTheExplorationSandbox()
    {
        var src = Path.Combine(Root, "src");
        foreach (var project in Directory.EnumerateFiles(src, "*.csproj", SearchOption.AllDirectories))
        {
            var name = Path.GetFileNameWithoutExtension(project);
            var referencesExploration = File.ReadAllText(project).Contains("FlyBrain.Exploration.csproj", StringComparison.Ordinal);
            Assert.True(!referencesExploration || name == "FlyBrain.App", $"{name} must not reference FlyBrain.Exploration");
        }

        var frozenSources = Directory.EnumerateDirectories(src).Where(d => Regex.IsMatch(Path.GetFileName(d), "^(Topo|Trader)\\."))
            .SelectMany(d => Directory.EnumerateFiles(d, "*.cs", SearchOption.AllDirectories))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal));
        Assert.All(frozenSources, file => Assert.DoesNotContain("exploration-presets", File.ReadAllText(file), StringComparison.OrdinalIgnoreCase));
    }

    private static string Problems(ExplorationPreset preset, string domain, int roots, BrainServiceLimits limits) =>
        string.Join("\n", ExplorationValidator.Validate(ExplorationPlan.Create(preset, domain, Enumerable.Range(1, roots).Select(i => (long)i).ToArray(), Presets().Defaults), limits));
}
