using System.Globalization;
using FlyBrain.BrainClient;
using FlyBrain.Common;
using FlyBrain.Learning;
using FlyBrain.TestSupport;
using Trader.Brain;
using Trader.Core;
using Trader.Learning;
using Trader.Market;
using Xunit.Abstractions;

namespace Trader.Tests;

/// <summary>
/// Task 0011 L6 real-brain smoke test (FLYBRAIN_REAL=1, gate step real-tests): the reduced protocol of protocol.json
/// "smoke_test" (the first 24 train hours of the learning fly, then the 15 test states) runs on one instance through
/// the experiment runner and its store. Weights change exactly on the non-zero rewards and not in the test half, and a
/// replay of the first hours in a new session gives identical readouts and weights. Not the official result.
/// </summary>
public sealed class TraderLearningRealBrainTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _store = Path.Combine(Path.GetTempPath(), "flybrain-l6-smoke-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_store))
        {
            Directory.Delete(_store, recursive: true);
        }
    }

    [Fact]
    [Trait("Category", "RealBrain")]
    public async Task SmokeProtocol_CompletesAndWeightsChangeOnlyOnNonzeroRewards()
    {
        if (!RealBrainGate.IsEnabled())
        {
            return;
        }

        var root = RepositoryLocator.FindRoot(AppContext.BaseDirectory);
        var marketDirectory = BinanceKlineLoader.DefaultDirectory(root);
        Assert.True(Directory.Exists(marketDirectory), $"The L6 smoke test needs the 2024 market data in {marketDirectory}.");
        var protocol = TraderLearningProtocol.Load(TraderLearningProtocol.DefaultPath(root));
        var calibration = LearningCalibration.Load(LearningCalibration.DefaultPath(root));
        var options = LearningOptions.Load(LearningOptions.DefaultPath(root));
        protocol.CheckMarketData(marketDirectory);
        var candles = new BinanceKlineLoader().LoadDirectory(marketDirectory).Candles;
        var schedule = TraderLearningSchedule.Build(candles, new MarketFeatureExtractor().Extract(candles), protocol.Split);
        protocol.CheckSchedule(schedule);

        using var http = new HttpClient { BaseAddress = BrainServiceClientOptions.FromEnvironment().BaseAddress, Timeout = TimeSpan.FromMinutes(10) };
        var client = new BrainServiceClient(http);
        var store = new LearningRunStore(_store);
        var experiment = new TraderLearningExperiment(protocol, calibration, options, schedule, store, c => new TraderBrainSession(c, new TraderBrainConfiguration()))
        {
            TrainLimit = protocol.SmokeTrainTrials,
            RunPrefix = protocol.Id + "-smoke",
        };
        var started = DateTimeOffset.UtcNow;
        var info = (await experiment.RunAsync([new TraderWorker("gate", client)], [new TraderJob(TraderFlyCondition.Learning)])).Single();
        var seconds = (DateTimeOffset.UtcNow - started).TotalSeconds;

        Assert.True(info.Completed);
        Assert.False(info.Official);
        var (_, records) = await store.ReadAsync(TraderLearningProtocol.StoreModule, info.RunId);
        Assert.Equal(protocol.SmokeTrainTrials + 15, records.Count);
        var rewards = schedule.TrainTrials.Take(protocol.SmokeTrainTrials).Select(t => t.Reward).ToArray();
        Assert.All(rewards, r => Assert.NotNull(r)); // all 24 hours are well inside the train half
        Assert.Equal(rewards, records.Take(protocol.SmokeTrainTrials).Select(r => r.Reward));
        Assert.Equal(0, info.RewardWeightViolations);
        Assert.Equal(rewards.Count(r => r != 0), info.NonzeroRewardsChangedWeights);
        Assert.Equal(rewards.Count(r => r == 0), info.ZeroRewardsKeptWeights);
        Assert.NotEqual(info.InitialWeightsSha256, info.TrainedWeightsSha256);
        Assert.True(info.WeightsFrozenInTest);
        Assert.Equal(info.TrainedWeightsSha256, info.FinalWeightsSha256);
        Assert.All(records.Skip(protocol.SmokeTrainTrials), r => Assert.Null(r.Reward));

        // Replay: the first hours again in a new session give the same readouts and the same weights after each reward.
        const int replayHours = 6;
        var replayRequest = new TraderLearningRunRequest
        {
            Client = client, Calibration = calibration, Options = options, Schedule = schedule, Job = new TraderJob(TraderFlyCondition.Learning),
            ProtocolId = protocol.Id + "-smoke-replay", ProtocolSha256 = protocol.Sha256, TrainLimit = protocol.SmokeTrainTrials,
        };
        await using (var replay = await TraderLearningRun.OpenAsync(replayRequest))
        {
            for (var i = 0; i < replayHours; i++)
            {
                var step = (await replay.StepAsync())!;
                Assert.Equal(records[i].Valence, step.Trial.Valence);
                Assert.Equal(records[i].WeightsSha256, step.Reward?.WeightsSha256);
            }
        }

        var table = TraderLearningRun.StateTableFromRecords(records, protocol.SmokeTrainTrials, calibration, protocol.DeadZoneFraction)!;
        var states = schedule.TrainTrials.Take(protocol.SmokeTrainTrials).Select(t => t.StateIndex).Distinct().Order().ToArray();
        var pairs = records.Take(protocol.SmokeTrainTrials).Select(r => r.PairsChanged ?? 0).ToArray();
        var text = string.Create(CultureInfo.InvariantCulture,
            $"hours {schedule.TrainTrials[0].HourOpen:yyyy-MM-dd HH:mm}-{schedule.TrainTrials[protocol.SmokeTrainTrials - 1].HourOpen:HH:mm} UTC, {states.Length} states; " +
            $"rewards {rewards.Min():+0.00;-0.00}..{rewards.Max():+0.00;-0.00} ({rewards.Count(r => r > 0)} positive, {rewards.Count(r => r < 0)} negative, {rewards.Count(r => r == 0)} zero); " +
            $"weights changed on {info.NonzeroRewardsChangedWeights}/{rewards.Count(r => r != 0)} non-zero rewards, pairs changed per reward {pairs.Min()}-{pairs.Max()}; " +
            $"test half frozen: {info.WeightsFrozenInTest}; replay of {replayHours} hours identical; learned actions B/S/H {table.Count(s => s.Action == TradeAction.Buy)}/{table.Count(s => s.Action == TradeAction.Sell)}/{table.Count(s => s.Action == TradeAction.Hold)}; " +
            $"V range {table.Min(s => s.Valence):+0.00;-0.00}..{table.Max(s => s.Valence):+0.00;-0.00}; {seconds:0} s for {records.Count} trials + {replayHours} replay trials ({info.ActiveSeconds / records.Count:0.00} s/trial)");
        output.WriteLine(text);
        GateMeasurements.Record("L6 trader-learning smoke protocol (first 24 train hours + 15 test states, one instance; not the official result)", text);
    }
}
