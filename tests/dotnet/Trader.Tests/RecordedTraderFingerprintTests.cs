using FlyBrain.BrainClient;
using FlyBrain.Common;
using FlyBrain.TestSupport;
using FlyBrain.Visualization.Recording;
using Trader.Brain;
using Trader.Core;
using Xunit.Abstractions;

namespace Trader.Tests;

/// <summary>
/// Sprint V3 real-brain check: all 30 market states evaluated with recording on give exactly the golden actions
/// and pool scores (tests/golden/trader-states-v1.json, compared only) and exactly the unrecorded answers; each
/// recording holds 3 segments x 23 frames.
/// </summary>
public sealed class RecordedTraderFingerprintTests(ITestOutputHelper output)
{
    [Fact]
    [Trait("Category", "RealBrain")]
    public async Task All_30_market_states_with_recording_match_golden_and_unrecorded_answers()
    {
        if (!RealBrainGate.IsEnabled())
        {
            return;
        }

        var root = RepositoryLocator.FindRoot(AppContext.BaseDirectory);
        var configuration = TraderBrainConfiguration.LoadFromFile(TraderBrainConfiguration.DefaultPath(root));
        using var http = new HttpClient { BaseAddress = BrainServiceClientOptions.FromEnvironment().BaseAddress };
        await using var brain = new TraderBrainSession(new BrainServiceClient(http), configuration);
        Assert.True((await brain.ConnectAsync()).IsConnected);

        var states = FrozenTraderFingerprintTests.AllStates().ToArray();
        var recorded = new List<BrainMarketEvaluation>();
        foreach (var tokens in states)
        {
            var recorder = new RecordedRunBuilder();
            var evaluation = await brain.EvaluateAsync(tokens, recorder);
            Assert.False(evaluation.FromCache);
            Assert.Equal(3, recorder.Segments.Count);
            Assert.All(recorder.Segments, segment => Assert.Equal(23, segment.Frames.Count));
            Assert.Equal(MarketTokenText.Sequence(tokens), evaluation.Recording!.Labels);
            recorded.Add(evaluation);
        }

        brain.ClearCache();
        var plain = new List<BrainMarketEvaluation>();
        foreach (var tokens in states)
        {
            plain.Add(await brain.EvaluateAsync(tokens));
        }

        for (var i = 0; i < states.Length; i++)
        {
            Assert.Equal(plain[i].Action, recorded[i].Action);
            Assert.Equal(plain[i].Response, recorded[i].Response); // exact doubles
            Assert.Equal(plain[i].TotalSpikes, recorded[i].TotalSpikes);
            Assert.Equal(plain[i].MaximumMembraneDelta, recorded[i].MaximumMembraneDelta);
        }

        var layout = brain.Layout!;
        var fingerprint = new TraderFingerprint(
            layout.InputRoots.ToDictionary(pair => pair.Key.ToString(), pair => pair.Value),
            layout.BuyPool.Count,
            layout.SellPool.Count,
            recorded.Select(e => new TraderStateFingerprint(MarketTokenText.Sequence(e.Tokens), e.Action, Math.Round(e.Response.BuyScore, 10), Math.Round(e.Response.SellScore, 10))).ToArray());
        GoldenFile.AssertMatchesStored("trader-states-v1.json", fingerprint, FrozenTraderFingerprintTests.Compare);

        var run = recorded[0].Recording!;
        Assert.Equal(layout.BuyPool.Count, run.Roles.BuyPool.Count);
        output.WriteLine($"Trader hour recording: {run.Frames.Count} frames x {run.RootIds.Count} roots, {run.EstimatedBytes:N0} bytes ({run.EstimatedBytes / 1048576.0:0.00} MiB)");
    }
}
