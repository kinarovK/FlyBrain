using System.IO;
using FlyBrain.Common;
using FlyBrain.Modules;
using FlyBrain.TestSupport;
using FlyBrain.Visualization.Recording;
using Topo.Core;
using Topo.Training;
using Xunit;

namespace Topo.Module.Tests;

/// <summary>Sprint V3: TopoModule as IBrainActivitySource, with a fake brain that has Topo's frozen roots.</summary>
public sealed class TopoActivitySourceTests
{
    [Fact]
    public void Decode_IsRecordedOnlyWhileRecordingIsEnabled() => SingleThreadContext.Run(Decode_IsRecordedOnlyWhileRecordingIsEnabledAsync);

    private static async Task Decode_IsRecordedOnlyWhileRecordingIsEnabledAsync()
    {
        var client = FakeClientWithTopoRoots();
        await using var module = new TopoModule(client);
        IBrainActivitySource source = module;
        var runs = new List<RecordedRun>();
        source.RecordedRunAvailable += (_, run) => runs.Add(run);

        Assert.Null(source.SessionId);
        Assert.Same(BrainRoleSets.None, source.Roles);
        await module.OnBrainAvailabilityChangedAsync(true);
        Assert.Equal(client.LastSessionId, source.SessionId);
        Assert.Equal("reference", source.Domain);
        Assert.Equal(128, source.Roles.ReadoutRoots.Count);
        Assert.Contains(Channels().GetChannel(GeoCoordinateToken.North)[0], source.Roles.InputRoots);

        // Recording off: no record option, no run.
        Assert.False(source.IsRecordingEnabled);
        module.ViewModel.CoordinateText = "N35 W54";
        await module.ViewModel.DecodeForTestAsync();
        Assert.Empty(runs);
        Assert.All(client.StepRequests, request => Assert.Null(request.Record));
        var predictedWithout = module.ViewModel.Tokens.Select(token => (token.Predicted, token.Confidence)).ToArray();

        // Recording on: one run of 7 segments x 23 frames, identical predictions.
        source.IsRecordingEnabled = true;
        await module.ViewModel.DecodeForTestAsync();
        var run = Assert.Single(runs);
        Assert.Same(run, source.LatestRun);
        Assert.Equal("N 3 5 | W 5 4", run.Labels);
        Assert.All(run.Segments, segment => Assert.Equal(23, segment.FrameCount));
        Assert.Equal(161, run.Frames.Count);
        Assert.Equal(client.RootIds, run.RootIds);
        Assert.Equal(source.SessionId, run.SessionId);
        Assert.Equal("Topo decode N35 W54", run.Title);
        Assert.Equal(predictedWithout, module.ViewModel.Tokens.Select(token => (token.Predicted, token.Confidence)).ToArray());

        // Brain off: session released and recordings dropped.
        await module.OnBrainAvailabilityChangedAsync(false);
        Assert.Null(source.SessionId);
        Assert.Null(source.LatestRun);
    }

    [Fact]
    public void SearchEvaluations_AreRecordedOneRunEachAndOnlyTheLatestAreKept() => SingleThreadContext.Run(SearchEvaluations_AreRecordedOneRunEachAndOnlyTheLatestAreKeptAsync);

    private static async Task SearchEvaluations_AreRecordedOneRunEachAndOnlyTheLatestAreKeptAsync()
    {
        var client = FakeClientWithTopoRoots();
        await using var module = new TopoModule(client);
        await module.OnBrainAvailabilityChangedAsync(true);
        module.IsRecordingEnabled = true;
        module.SearchRecording = FlyBrain.Modules.SearchRecordingMode.EveryEvaluation;
        ICoordinateCandidateEvaluator evaluator = module.Decoder; // what AutonomousSearchService evaluates with

        for (var i = 0; i < RecordedRunHistory.DefaultCapacity + 2; i++)
        {
            await evaluator.EvaluateAsync(new GeoCoordinate(i, i), null, CancellationToken.None);
        }

        Assert.Equal(RecordedRunHistory.DefaultCapacity, module.RecentRuns.Count);
        Assert.Equal("Topo search evaluation N9 E9", module.LatestRun!.Title);
        Assert.StartsWith("Topo search evaluation N2 E2", module.RecentRuns[0].Title);
    }

    [Fact]
    public void SearchRecording_OnlyImprovementsPublishesNewBestEvaluationsAndOffRecordsNothing() => SingleThreadContext.Run(SearchRecordingModesAsync);

    private static async Task SearchRecordingModesAsync()
    {
        var client = FakeClientWithTopoRoots();
        await using var module = new TopoModule(client);
        await module.OnBrainAvailabilityChangedAsync(true);
        module.IsRecordingEnabled = true;
        Assert.Equal(FlyBrain.Modules.SearchRecordingMode.OnlyImprovements, module.SearchRecording); // default
        var runs = new List<RecordedRun>();
        module.RecordedRunAvailable += (_, run) => runs.Add(run);
        ICoordinateCandidateEvaluator evaluator = module.Decoder;

        // Iteration 1 is always the first best; iteration 2 does not improve; iteration 3 does.
        async Task Evaluate(int iteration, GeoCoordinate proposal, double reward, double bestReward)
        {
            await evaluator.EvaluateAsync(proposal, null, CancellationToken.None);
            var decoded = proposal;
            module.OnSearchIteration(new SearchIteration(iteration, proposal, decoded, 10, reward, true,
                reward == bestReward ? decoded : new GeoCoordinate(0, 0), bestReward, 10 - bestReward, 5, false, TimeSpan.Zero));
        }

        await Evaluate(1, new GeoCoordinate(1, 1), 0.5, 0.5);
        await Evaluate(2, new GeoCoordinate(2, 2), 0.2, 0.5);
        await Evaluate(3, new GeoCoordinate(3, 3), 0.9, 0.9);
        Assert.Equal(["Topo search evaluation N1 E1", "Topo search evaluation N3 E3"], runs.Select(run => run.Title));

        // Off: search evaluations send no record option at all; a decode is still recorded.
        module.SearchRecording = FlyBrain.Modules.SearchRecordingMode.Off;
        var before = client.StepRequests.Count;
        await Evaluate(1, new GeoCoordinate(4, 4), 1, 1);
        Assert.All(client.StepRequests.Skip(before), request => Assert.Null(request.Record));
        Assert.Equal(2, runs.Count);
    }

    private static FakeRecordingBrainClient FakeClientWithTopoRoots()
    {
        var population = ReadoutPopulationConfiguration.LoadFromFile(Path.Combine(TopoConfig(), "readout-population.json"));
        var roots = Channels().Channels.Values.SelectMany(r => r).Concat(population.RootIds).Distinct().Order().ToArray();
        return new FakeRecordingBrainClient(roots);
    }

    private static BrainChannelConfiguration Channels() => BrainChannelConfiguration.LoadFromFile(Path.Combine(TopoConfig(), "brain-channels.json"));

    private static string TopoConfig() => Path.Combine(RepositoryLocator.ModuleDirectory(RepositoryLocator.FindRoot(AppContext.BaseDirectory), "topo"), "config");
}
