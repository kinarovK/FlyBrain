using FlyBrain.TestSupport;
using FlyBrain.Visualization.Recording;
using Trader.Brain;
using Trader.Core;

namespace Trader.Tests;

/// <summary>Sprint V3: the optional recorder of the Trader evaluation, with a fake brain.</summary>
public sealed class BrainRecordingTests
{
    private static readonly MarketToken[] State = [MarketToken.ReturnUp, MarketToken.TrendDown, MarketToken.VolatilityLow];

    [Fact]
    public async Task Evaluate_WithRecorder_GivesOneSegmentPerTokenAndTheSameAnswer()
    {
        var (plainClient, plain) = await ConnectAsync();
        var (recordedClient, recorded) = await ConnectAsync();
        var recorder = new RecordedRunBuilder();

        var plainSteps = plainClient.StepRequests.Count;
        var expected = await plain.EvaluateAsync(State);
        var recordedSteps = recordedClient.StepRequests.Count;
        var actual = await recorded.EvaluateAsync(State, recorder);

        Assert.Equal(expected.Action, actual.Action);
        Assert.Equal(expected.Response, actual.Response);
        Assert.Equal(expected.TotalSpikes, actual.TotalSpikes);
        Assert.Equal(expected.MaximumMembraneDelta, actual.MaximumMembraneDelta);
        Assert.Null(expected.Recording);

        Assert.Equal(["R+", "T-", "Vlo"], recorder.Segments.Select(segment => segment.Label));
        Assert.All(recorder.Segments, segment => Assert.Equal(23, segment.Frames.Count));
        var run = actual.Recording!;
        Assert.Equal("R+ T- Vlo", run.Labels);
        Assert.Equal(69, run.Frames.Count);
        Assert.Equal("reference", run.Domain);
        Assert.Equal(recorded.SessionId, run.SessionId);
        Assert.Equal(10, run.Roles.InputRoots.Count);
        Assert.Equal(recorded.Layout!.BuyPool, run.Roles.BuyPool);
        Assert.Equal(recorded.Layout.SellPool, run.Roles.SellPool);
        Assert.StartsWith(actual.Action.ToString().ToUpperInvariant(), run.Summary);

        // The recorded evaluation sent the same steps, each with the record option.
        var newPlain = plainClient.StepRequests.Skip(plainSteps).ToArray();
        var newRecorded = recordedClient.StepRequests.Skip(recordedSteps).ToArray();
        Assert.Equal(6, newRecorded.Length);
        Assert.All(newPlain, request => Assert.Null(request.Record));
        Assert.All(newRecorded, request => Assert.NotNull(request.Record));
        Assert.Equal(newPlain.Select(r => (r.Steps, r.MaxReturnedEvents, string.Join(',', r.Stimulus!))), newRecorded.Select(r => (r.Steps, r.MaxReturnedEvents, string.Join(',', r.Stimulus!))));
    }

    [Fact]
    public async Task Cache_KeepsTheRecordingOfTheFirstEvaluationAndReplaysIt()
    {
        var (client, session) = await ConnectAsync();
        var first = await session.EvaluateAsync(State, new RecordedRunBuilder());
        var stepsAfterFirst = client.StepRequests.Count;

        var recorder = new RecordedRunBuilder();
        var second = await session.EvaluateAsync(State, recorder);

        Assert.Equal(stepsAfterFirst, client.StepRequests.Count); // no brain call
        Assert.True(second.FromCache);
        Assert.Same(first.Recording, second.Recording);
        Assert.Equal(["R+", "T-", "Vlo"], recorder.Segments.Select(segment => segment.Label));
        Assert.Equal(first.Recording!.Frames, recorder.Segments.SelectMany(segment => segment.Frames));
        Assert.Equal(first.Recording.BaselineMembrane, recorder.Segments[0].BaselineMembrane);
        Assert.Equal(first.Recording.Frames[22].Membrane, recorder.Segments[1].BaselineMembrane);

        // Without a recorder the cached answer is returned as before.
        var third = await session.EvaluateAsync(State);
        Assert.True(third.FromCache);
        Assert.Equal(first.Action, third.Action);
        Assert.Equal(stepsAfterFirst, client.StepRequests.Count);
    }

    [Fact]
    public async Task Cache_RecordsAStateFirstEvaluatedWithoutRecorderOnceAndKeepsItsAnswer()
    {
        var (client, session) = await ConnectAsync();
        var first = await session.EvaluateAsync(State);
        Assert.Null(first.Recording);
        var cacheSize = session.CacheSize;

        var recorder = new RecordedRunBuilder();
        var second = await session.EvaluateAsync(State, recorder);
        var steps = client.StepRequests.Count;
        var third = await session.EvaluateAsync(State, new RecordedRunBuilder());

        Assert.True(second.FromCache);
        Assert.Equal(first.Action, second.Action);
        Assert.Equal(first.Response, second.Response);
        Assert.NotNull(second.Recording);
        Assert.Equal(3, recorder.Segments.Count);
        Assert.Same(second.Recording, third.Recording);
        Assert.Equal(steps, client.StepRequests.Count); // recorded only once
        Assert.Equal(cacheSize, session.CacheSize);
    }

    [Fact]
    public async Task Evaluate_WithoutRecorder_SendsNoRecordOption()
    {
        var (client, session) = await ConnectAsync();
        var before = client.StepRequests.Count;
        await session.EvaluateAsync(State);
        Assert.Equal(6, client.StepRequests.Count - before);
        Assert.All(client.StepRequests, request => Assert.Null(request.Record));
        Assert.Equal(10, session.Roles.InputRoots.Count);
        Assert.Empty(session.Roles.ReadoutRoots);
    }

    private static async Task<(FakeRecordingBrainClient Client, TraderBrainSession Session)> ConnectAsync()
    {
        var client = new FakeRecordingBrainClient(60);
        var session = new TraderBrainSession(client, new TraderBrainConfiguration());
        var status = await session.ConnectAsync();
        Assert.True(status.IsConnected, status.Detail);
        return (client, session);
    }
}

public sealed class PoolOverlayDecisionTests
{
    [Fact]
    public async Task PoolOverlay_LastFrameEqualsTheDecisionPoolScores()
    {
        var client = new FakeRecordingBrainClient(60);
        var session = new TraderBrainSession(client, new TraderBrainConfiguration());
        Assert.True((await session.ConnectAsync()).IsConnected);

        var evaluation = await session.EvaluateAsync([MarketToken.ReturnStrongUp, MarketToken.TrendUp, MarketToken.VolatilityHigh], new RecordedRunBuilder());
        var run = evaluation.Recording!;
        Assert.Equal(1.0, run.PoolSpikeWeightMillivolts);
        var recording = run.ToActivityRecording();
        var means = FlyBrain.Visualization.Viewer.PoolOverlay.Compute(recording, run.Roles.Assign(run.RootIds), run.PoolSpikeWeightMillivolts!.Value);

        Assert.InRange(Math.Abs(means[^1].Buy - evaluation.Response.BuyScore), 0, 1e-3);
        Assert.InRange(Math.Abs(means[^1].Sell - evaluation.Response.SellScore), 0, 1e-3);
    }
}
