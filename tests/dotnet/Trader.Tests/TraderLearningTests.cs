using System.Security.Cryptography;
using System.Text;
using FlyBrain.BrainClient;
using FlyBrain.Common;
using FlyBrain.Learning;
using FlyBrain.Learning.Conditioning;
using FlyBrain.TestSupport;
using FlyBrain.Visualization.Recording;
using Learning.Experiments;
using Trader.Brain;
using Trader.Core;
using Trader.Learning;
using Trader.Market;

namespace Trader.Tests;

/// <summary>
/// Task 0011 L6 (fake brain): 15-state mapping, reward timing without look-ahead, reward before the next trial,
/// shuffled rewards, test-state caching, the protocol, multi-instance allocation and resume, and the backtests.
/// </summary>
public sealed class TraderLearningTests : IDisposable
{
    // Warm-up 745 h: the first snapshot is candle 745 (2024-02-01 01:00). Train: 11 hours, test: 24 hours.
    private static readonly TraderSplit SmallSplit = new(
        new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero),
        new DateTimeOffset(2024, 2, 1, 12, 0, 0, TimeSpan.Zero),
        new DateTimeOffset(2024, 2, 2, 12, 0, 0, TimeSpan.Zero));

    private readonly string _store = Path.Combine(Path.GetTempPath(), "flybrain-l6-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_store))
        {
            Directory.Delete(_store, recursive: true);
        }
    }

    // ---- states ---------------------------------------------------------------------------------------------------

    [Fact]
    public void States_MapReturnAndTrendTokensToFifteenOdoursAndIgnoreVolatility()
    {
        var fake = new FakeLearningBrainClient();
        var seen = new HashSet<int>();
        for (var r = 0; r < 5; r++)
        {
            for (var t = 0; t < 3; t++)
            {
                var tokens = new[] { MarketToken.ReturnStrongDown + r, MarketToken.TrendDown + t, MarketToken.VolatilityHigh };
                var state = TraderLearningStates.StateIndex(tokens);
                Assert.Equal((3 * r) + t, state);
                Assert.Equal(state, TraderLearningStates.StateIndex([tokens[0], tokens[1], MarketToken.VolatilityLow]));
                Assert.Equal(fake.Calibration.TraderStates[state].OdourId, TraderLearningStates.OdourId(fake.Calibration, state));
                seen.Add(state);
            }
        }

        Assert.Equal(15, seen.Count);
        Assert.Equal(15, Enumerable.Range(0, 15).Select(s => TraderLearningStates.OdourId(fake.Calibration, s)).Distinct().Count());
        Assert.Equal("R-- T+", TraderLearningStates.Label(2));
        Assert.Equal("R++ T-", TraderLearningStates.Label(12));
        Assert.Throws<ArgumentException>(() => TraderLearningStates.StateIndex([MarketToken.TrendUp, MarketToken.VolatilityLow]));
    }

    [Fact]
    public void States_OfTheRealCalibrationFollowTheDocumentedOrder()
    {
        var calibration = LearningCalibration.Load(LearningCalibration.DefaultPath(RepositoryLocator.FindRoot(AppContext.BaseDirectory)));
        string[] expected = ["odour-01", "odour-03", "odour-04", "odour-07", "odour-08", "odour-09", "odour-11", "odour-13", "odour-14", "odour-15", "odour-16", "odour-17", "odour-18", "odour-19", "odour-22"];
        Assert.Equal(expected, Enumerable.Range(0, 15).Select(s => TraderLearningStates.OdourId(calibration, s)));
    }

    // ---- reward timing --------------------------------------------------------------------------------------------

    [Fact]
    public void Schedule_RewardIsTheClippedVolatilityScaledNextHourReturnAndTheLastTrainHourHasNone()
    {
        var (candles, snapshots) = Market();
        var schedule = TraderLearningSchedule.Build(candles, snapshots, SmallSplit);

        Assert.Equal(11, schedule.TrainTrials.Count);
        Assert.Equal(24, schedule.TestSnapshots.Count);
        Assert.Equal(new DateTimeOffset(2024, 2, 1, 1, 0, 0, TimeSpan.Zero), schedule.TrainTrials[0].HourOpen);
        Assert.Equal(10, schedule.RewardedTrials);
        Assert.Null(schedule.TrainTrials[^1].Reward); // hour t+1 (12:00) closes in the test half
        foreach (var trial in schedule.TrainTrials.SkipLast(1))
        {
            var next = candles[trial.CandleIndex + 1];
            var snapshot = snapshots.Single(s => s.Index == trial.CandleIndex);
            var expected = Math.Clamp(Math.Log((double)next.Close / (double)next.Open) / (2 * snapshot.Volatility), -1, 1);
            Assert.Equal(expected, trial.Reward!.Value, 15);
            Assert.True(next.OpenTime.AddHours(1) <= SmallSplit.TestFrom);
            Assert.Equal(TraderLearningStates.StateIndex(snapshot.Tokens), trial.StateIndex);
        }

        Assert.Equal(1.0, TraderLearningSchedule.Reward(0.5, 0.01));
        Assert.Equal(-1.0, TraderLearningSchedule.Reward(-0.5, 0.01));
        Assert.Equal(0.25, TraderLearningSchedule.Reward(0.005, 0.01), 12);
        Assert.Equal(0.0, TraderLearningSchedule.Reward(0.005, 0.0));
    }

    [Fact]
    public void Schedule_HasNoLookAhead_StatesUseDataUpToHourTAndRewardsUpToHourTPlusOne()
    {
        var (candles, snapshots) = Market();
        var full = TraderLearningSchedule.Build(candles, snapshots, SmallSplit);
        var extractor = new MarketFeatureExtractor();
        foreach (var trial in full.TrainTrials)
        {
            // Only candles up to the close of hour t: the state is known, the reward is not.
            var upToT = candles.Take(trial.CandleIndex + 1).ToArray();
            var partial = TraderLearningSchedule.Build(upToT, extractor.Extract(upToT), SmallSplit);
            Assert.Equal(trial with { NextHourLogReturn = null, Reward = null }, partial.TrainTrials[trial.Position]);

            // Up to the close of hour t+1: the reward of hour t exists and equals the full schedule's.
            var upToNext = candles.Take(trial.CandleIndex + 2).ToArray();
            var withNext = TraderLearningSchedule.Build(upToNext, extractor.Extract(upToNext), SmallSplit);
            Assert.Equal(trial, withNext.TrainTrials[trial.Position]);
        }

        // Changing every price after the train half changes no train state and no train reward.
        var changed = candles.Select((c, i) => i < 756 ? c : c with { Open = c.Open * 2, High = c.High * 3, Low = c.Low, Close = c.Close * 3 }).ToArray();
        var other = TraderLearningSchedule.Build(changed, extractor.Extract(changed), SmallSplit);
        Assert.Equal(full.TrainTrials, other.TrainTrials);
        Assert.Equal(full.Sha256(), other.Sha256());
    }

    [Fact]
    public async Task Run_AppliesRewardTAfterTrialTAndBeforeTrialTPlusOne_AndLogsTheDecisionFirst()
    {
        var (candles, snapshots) = Market();
        var schedule = TraderLearningSchedule.Build(candles, snapshots, SmallSplit);
        var fake = new FakeLearningBrainClient();
        await using var run = await TraderLearningRun.OpenAsync(Request(fake, schedule, new TraderJob(TraderFlyCondition.Learning)));
        fake.Calls.Clear();
        var results = new List<TraderStepResult>();
        while (await run.StepAsync() is { } step)
        {
            results.Add(step);
        }

        // Call order per train hour: reset -> steps -> readout -> reward; the next trial's reset only after the reward.
        var sequence = fake.Calls.Where(c => c is "reset" or "readout" or "reward").ToArray();
        var expected = new List<string>();
        foreach (var trial in schedule.TrainTrials)
        {
            expected.AddRange(trial.Reward is null ? ["reset", "readout"] : ["reset", "readout", "reward"]);
        }

        expected.AddRange(Enumerable.Range(0, 15).SelectMany(_ => new[] { "reset", "readout" }));
        Assert.Equal(expected, sequence);
        Assert.Equal(schedule.TrainTrials.Where(t => t.Reward is not null).Select(t => t.Reward!.Value), fake.Rewards);

        // The decision of hour t is the rule applied to trial t's readout (before its reward).
        foreach (var step in results)
        {
            Assert.Equal(TraderValenceRule.Decide(step.Trial.Response), step.Action);
            Assert.Equal(step.IsTrain ? schedule.TrainTrials[step.StepIndex].StateIndex : step.StepIndex - schedule.TrainTrials.Count, step.StateIndex);
            Assert.Equal(step.IsTrain ? schedule.TrainTrials[step.StepIndex].Reward : null, step.Reward?.Value);
        }
    }

    [Fact]
    public void ValenceRule_UsesTheTenPercentDeadZoneOfBothGroups()
    {
        Assert.Equal(TradeAction.Buy, TraderValenceRule.Decide(approach: 3.0, avoid: 2.0));     // V = 1 > 0.5
        Assert.Equal(TradeAction.Hold, TraderValenceRule.Decide(approach: 2.2, avoid: 2.0));    // V = 0.2 < 0.42
        Assert.Equal(TradeAction.Sell, TraderValenceRule.Decide(approach: 1.0, avoid: 2.0));    // V = -1 < -0.3
        Assert.Equal(TradeAction.Hold, TraderValenceRule.Decide(0, 0));
        Assert.Equal(0.5, TraderValenceRule.Delta(-3.0, 2.0), 12);
        var state = TraderStateAction.From(4, "odour-05", 1.0, 3.0);
        Assert.Equal((-2.0, 0.4, TradeAction.Sell), (state.Valence, state.Delta, state.Action));
    }

    // ---- shuffled rewards -----------------------------------------------------------------------------------------

    [Fact]
    public void ShuffledRewards_PermuteTheLearningRewardsAcrossRewardedHoursWithSplitMix64()
    {
        var (candles, snapshots) = Market();
        var schedule = TraderLearningSchedule.Build(candles, snapshots, SmallSplit);
        var learning = schedule.LearningRewards();
        var shuffled = schedule.ShuffledRewards(3);

        Assert.Equal(learning.Count, shuffled.Count);
        Assert.Equal(learning.Select(r => r is null), shuffled.Select(r => r is null));
        Assert.Equal(learning.Where(r => r is not null).Order(), shuffled.Where(r => r is not null).Order());
        Assert.NotEqual(learning, shuffled);
        Assert.Equal(shuffled, schedule.ShuffledRewards(3));
        Assert.NotEqual(shuffled, schedule.ShuffledRewards(4));

        var values = learning.Where(r => r is not null).Select(r => r!.Value).ToArray();
        new SplitMix64(3).Shuffle(values);
        Assert.Equal(values, shuffled.Where(r => r is not null).Select(r => r!.Value));
        Assert.NotEqual(schedule.RewardsSha256(learning), schedule.RewardsSha256(shuffled));
        Assert.Equal(schedule.Sha256(), schedule.RewardsSha256(learning));
    }

    // ---- frozen test half -----------------------------------------------------------------------------------------

    [Fact]
    public async Task TestHalf_EvaluatesEachOfTheFifteenStatesOnceWithFrozenWeights()
    {
        var (candles, snapshots) = Market();
        var schedule = TraderLearningSchedule.Build(candles, snapshots, SmallSplit);
        var fake = new FakeLearningBrainClient();
        await using var run = await TraderLearningRun.OpenAsync(Request(fake, schedule, new TraderJob(TraderFlyCondition.Learning)));
        var info = await run.RunAsync();

        Assert.True(info.Completed);
        Assert.Equal(schedule.TrainTrials.Count + 15, run.Records.Count);
        Assert.Equal(Enumerable.Range(0, 15).Select(s => TraderLearningStates.OdourId(fake.Calibration, s)), run.Records.Skip(schedule.TrainTrials.Count).Select(r => r.OdourId));
        Assert.All(run.Records.Skip(schedule.TrainTrials.Count), r => Assert.Null(r.Reward));
        Assert.True(info.WeightsFrozenInTest);
        Assert.Equal(info.TrainedWeightsSha256, info.FinalWeightsSha256);
        Assert.NotEqual(info.InitialWeightsSha256, info.TrainedWeightsSha256);
        Assert.Equal(schedule.RewardedTrials, info.RewardCalls);
        Assert.Equal(0, info.RewardWeightViolations);
        Assert.Equal(15, info.StateTable!.Count);

        // The test half needs no further trial: every hour's action comes from the cached state table.
        var strategy = new StateTableStrategy("learning", run.StateTable()!);
        foreach (var snapshot in schedule.TestSnapshots)
        {
            var state = TraderLearningStates.StateIndex(snapshot.Tokens);
            Assert.Equal(info.StateTable[state].Action, (await strategy.DecideAsync(snapshot, false, default)).Action.ToString().ToUpperInvariant());
        }
    }

    [Fact]
    public async Task ZeroRewardFly_IsFifteenStateTrialsOnUnchangedWeights()
    {
        var (candles, snapshots) = Market();
        var schedule = TraderLearningSchedule.Build(candles, snapshots, SmallSplit);
        var fake = new FakeLearningBrainClient();
        await using var run = await TraderLearningRun.OpenAsync(Request(fake, schedule, new TraderJob(TraderFlyCondition.ZeroReward)));
        var info = await run.RunAsync();

        Assert.Equal(15, run.Records.Count);
        Assert.Empty(fake.Rewards);
        Assert.Equal(0, info.TrainTrials);
        Assert.True(info.WeightsFrozenInTest);
        Assert.Equal(info.InitialWeightsSha256, info.FinalWeightsSha256);
    }

    [Fact]
    public async Task WeightsChangeExactlyOnNonzeroRewards()
    {
        var (candles, snapshots) = Market();
        var schedule = TraderLearningSchedule.Build(candles, snapshots, SmallSplit);
        var fake = new FakeLearningBrainClient();
        await using var run = await TraderLearningRun.OpenAsync(Request(fake, schedule, new TraderJob(TraderFlyCondition.Learning)));
        var info = await run.RunAsync();

        var nonzero = schedule.TrainTrials.Count(t => t.Reward is { } r && r != 0);
        Assert.Equal(nonzero, info.NonzeroRewardsChangedWeights);
        Assert.Equal(schedule.RewardedTrials - nonzero, info.ZeroRewardsKeptWeights);
        Assert.Equal(0, info.RewardWeightViolations);
    }

    // ---- protocol -------------------------------------------------------------------------------------------------

    [Fact]
    public void Protocol_RoundTripsHashesItsBytesAndRefusesAnotherSchedule()
    {
        var (candles, snapshots) = Market();
        var schedule = TraderLearningSchedule.Build(candles, snapshots, SmallSplit);
        var fake = new FakeLearningBrainClient();
        var bytes = ProtocolBytes(fake, schedule);
        var protocol = TraderLearningProtocol.Parse(bytes, "p.json");

        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(bytes)), protocol.Sha256);
        Assert.Equal(bytes, ProtocolBytes(fake, schedule)); // deterministic
        Assert.Equal(SmallSplit, protocol.Split);
        Assert.Equal((11, 10, 24), (protocol.TrainTrials, protocol.RewardedTrials, protocol.TestHours));
        Assert.Equal([1L, 2, 3, 4, 5], protocol.ShuffledSeeds.Select(s => s.Seed));
        Assert.Equal(Enumerable.Range(1, 20), protocol.RandomSeeds);
        Assert.Equal((3, 100, 24, 0.1), (protocol.Instances, protocol.CheckpointEvery, protocol.SmokeTrainTrials, protocol.DeadZoneFraction));
        Assert.Equal([8766, 8767, 8768], protocol.Ports);
        Assert.Equal(["frozen_fly", "zero_reward", "shuffled_reward", "random_median"], protocol.PassCriteria.Select(c => c.Id));
        Assert.Equal(["learning", "shuffled_reward", "shuffled_reward", "shuffled_reward", "shuffled_reward", "shuffled_reward", "zero_reward", "frozen_fly"],
            protocol.Jobs.Select(j => j.ConditionId));
        Assert.Equal("trader-test-shuffled_reward-s2", protocol.RunId(protocol.Jobs[2]));
        protocol.CheckSchedule(schedule);
        protocol.CheckInputs(fake.Calibration, new LearningOptions());

        var changed = candles.Select((c, i) => i == 750 ? c with { Close = c.Close * 1.01m, High = c.High * 1.01m } : c).ToArray();
        var other = TraderLearningSchedule.Build(changed, new MarketFeatureExtractor().Extract(changed), SmallSplit);
        Assert.Contains("train_schedule_sha256", Assert.Throws<LearningFingerprintMismatchException>(() => protocol.CheckSchedule(other)).Fields);
        Assert.Contains("mixed_compartments", Assert.Throws<LearningFingerprintMismatchException>(() =>
            protocol.CheckInputs(fake.Calibration, new LearningOptions { MixedCompartments = MixedCompartmentPolicy.MeasuredShares })).Fields);
    }

    [Fact]
    public void Protocol_CommittedFileMatchesTheRepositoryInputsAndRegenerates()
    {
        var root = RepositoryLocator.FindRoot(AppContext.BaseDirectory);
        var path = TraderLearningProtocol.DefaultPath(root);
        if (!File.Exists(path))
        {
            return; // before pre-registration
        }

        var protocol = TraderLearningProtocol.Load(path);
        Assert.Equal("trader-v1", protocol.Id);
        Assert.Equal(TraderLearningProtocolWriter.OfficialSplit, protocol.Split);
        var calibration = LearningCalibration.Load(LearningCalibration.DefaultPath(root));
        protocol.CheckInputs(calibration, LearningOptions.Load(LearningOptions.DefaultPath(root)));
        Assert.Equal(protocol.FrozenTraderConfigSha256, Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(TraderBrainConfiguration.DefaultPath(root)))));

        var market = BinanceKlineLoader.DefaultDirectory(root);
        if (!Directory.Exists(market))
        {
            return; // market data are not committed
        }

        protocol.CheckMarketData(market);
        var data = new BinanceKlineLoader().LoadDirectory(market);
        var extractor = new MarketFeatureExtractor();
        var snapshots = extractor.Extract(data.Candles);
        var schedule = TraderLearningSchedule.Build(data.Candles, snapshots, protocol.Split);
        protocol.CheckSchedule(schedule);

        // The generator reproduces the committed bytes from the repository inputs.
        var (json, _) = TraderProgram.BuildProtocol(root, calibration, LearningOptions.Load(LearningOptions.DefaultPath(root)), market, data, extractor, snapshots);
        Assert.Equal(File.ReadAllBytes(path), Encoding.UTF8.GetBytes(json));
    }

    [Fact]
    public void Summary_WhenPresent_BelongsToTheCommittedProtocolAndCalibration()
    {
        var root = RepositoryLocator.FindRoot(AppContext.BaseDirectory);
        var protocolPath = TraderLearningProtocol.DefaultPath(root);
        var summaryPath = Path.Combine(Path.GetDirectoryName(protocolPath)!, "summary.json");
        if (!File.Exists(summaryPath))
        {
            return; // before the official run
        }

        var protocol = TraderLearningProtocol.Load(protocolPath);
        using var summary = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(summaryPath));
        var rootElement = summary.RootElement;
        Assert.Equal(protocol.Sha256, rootElement.GetProperty("protocol").GetProperty("sha256").GetString());
        Assert.Equal(LearningCalibration.Load(LearningCalibration.DefaultPath(root)).Sha256, protocol.CalibrationSha256);
        Assert.Contains(rootElement.GetProperty("verdict").GetString(), new[] { "POSITIVE", "NEGATIVE" });
        Assert.Equal(15, rootElement.GetProperty("learned_states").GetArrayLength());
        Assert.Equal(4, rootElement.GetProperty("criteria").GetArrayLength());
    }

    // ---- multi-instance experiment and resume ---------------------------------------------------------------------

    [Fact]
    public async Task Experiment_SpreadsJobsOverInstancesOnePerInstanceAtATimeAndSkipsCompletedJobsOnRerun()
    {
        var (candles, snapshots) = Market();
        var schedule = TraderLearningSchedule.Build(candles, snapshots, SmallSplit);
        var fakes = Enumerable.Range(0, 3).Select(_ => new FakeLearningBrainClient { StepDelay = TimeSpan.FromMilliseconds(2) }).ToArray();
        var protocol = TraderLearningProtocol.Parse(ProtocolBytes(fakes[0], schedule), "p.json");
        var store = new LearningRunStore(_store);
        var experiment = new TraderLearningExperiment(protocol, fakes[0].Calibration, new LearningOptions(), schedule, store, _ => new FakeFrozenBrain());
        var workers = fakes.Select((f, i) => new TraderWorker($"w{i}", f)).ToArray();

        var infos = await experiment.RunAsync(workers);

        Assert.Equal(protocol.Jobs.Count, infos.Count);
        Assert.All(infos, info => Assert.True(info.Completed));
        Assert.Equal(protocol.Jobs.Select(protocol.RunId), infos.Select(i => i.RunId));
        Assert.Equal(protocol.Jobs.Select(protocol.RunId).Order(), experiment.Assignments.Select(a => a.RunId).Order());
        Assert.True(experiment.Assignments.Select(a => a.Worker).Distinct().Count() > 1, "the jobs should use more than one instance");
        foreach (var fake in fakes)
        {
            // One session at a time per instance: every create is followed by the delete of that session before the next create.
            var open = 0;
            foreach (var call in fake.Calls)
            {
                open += call == "create" ? 1 : call == "delete" ? -1 : 0;
                Assert.InRange(open, 0, 1);
            }

            Assert.Equal(0, open);
        }

        // Shuffled flies got their own permutations; every plastic run froze its weights in the test half.
        var shuffled = infos.Where(i => i.Condition == "shuffled_reward").ToArray();
        Assert.Equal(5, shuffled.Select(i => i.RewardsSha256).Distinct().Count());
        Assert.All(infos.Where(i => i.Condition != "frozen_fly"), i => Assert.True(i.WeightsFrozenInTest));

        // A rerun reads the completed runs back without any brain call.
        var silent = Enumerable.Range(0, 3).Select(_ => new FakeLearningBrainClient()).ToArray();
        var rerun = new TraderLearningExperiment(protocol, fakes[0].Calibration, new LearningOptions(), schedule, store, _ => throw new InvalidOperationException("no brain needed"));
        var again = await rerun.RunAsync(silent.Select((f, i) => new TraderWorker($"w{i}", f)).ToArray());
        Assert.Equal(infos.Select(i => i.FinalWeightsSha256), again.Select(i => i.FinalWeightsSha256));
        Assert.All(silent, f => Assert.DoesNotContain("create", f.Calls));
    }

    [Fact]
    public async Task Run_ResumesFromItsLastCheckpointWithTheSameResult()
    {
        var (candles, snapshots) = Market();
        var schedule = TraderLearningSchedule.Build(candles, snapshots, SmallSplit);
        var job = new TraderJob(TraderFlyCondition.ShuffledReward, 2);

        var reference = new FakeLearningBrainClient { Float32Weights = true };
        await using (var whole = await TraderLearningRun.OpenAsync(Request(reference, schedule, job)))
        {
            await whole.RunAsync();
            var expected = whole.Info;

            var store = new LearningRunStore(_store);
            var fake = new FakeLearningBrainClient { Float32Weights = true };
            await using (var first = await TraderLearningRun.OpenAsync(Request(fake, schedule, job) with { Store = store, CheckpointEvery = 3 }))
            {
                for (var i = 0; i < 8; i++)
                {
                    await first.StepAsync(); // checkpoints after steps 3 and 6; steps 7 and 8 are lost
                }
            }

            var second = new FakeLearningBrainClient { Float32Weights = true };
            await using var resumed = await TraderLearningRun.OpenAsync(Request(second, schedule, job) with { Store = store, CheckpointEvery = 3 });
            Assert.Equal(6, resumed.NextStepIndex);
            Assert.Contains("import", second.Calls);
            var info = await resumed.RunAsync();

            Assert.Equal(expected.TrainedWeightsSha256, info.TrainedWeightsSha256);
            Assert.Equal(expected.FinalWeightsSha256, info.FinalWeightsSha256);
            Assert.Equal(expected.StateTable!.Select(s => (s.Action, s.Valence)), info.StateTable!.Select(s => (s.Action, s.Valence)));
            Assert.Equal(whole.Records.Select(r => (r.OdourId, r.Valence, r.Reward)), resumed.Records.Select(r => (r.OdourId, r.Valence, r.Reward)));

            // Another reward sequence cannot resume this run.
            await Assert.ThrowsAsync<LearningFingerprintMismatchException>(() =>
                TraderLearningRun.OpenAsync(Request(new FakeLearningBrainClient { Float32Weights = true }, schedule, new TraderJob(TraderFlyCondition.ShuffledReward, 3)) with { Store = store, RunId = resumed.RunId }));
        }
    }

    // ---- backtests ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Evaluation_BacktestsEveryFlyAndBaselineOverBothHalves()
    {
        var (candles, snapshots) = Market();
        var schedule = TraderLearningSchedule.Build(candles, snapshots, SmallSplit);
        var fake = new FakeLearningBrainClient();
        var protocol = TraderLearningProtocol.Parse(ProtocolBytes(fake, schedule), "p.json");
        var store = new LearningRunStore(_store);
        var experiment = new TraderLearningExperiment(protocol, fake.Calibration, new LearningOptions(), schedule, store, _ => new FakeFrozenBrain());
        var infos = await experiment.RunAsync([new TraderWorker("w0", fake)]);
        var flies = new List<TraderFlyRun>();
        foreach (var (job, info) in protocol.Jobs.Zip(infos))
        {
            flies.Add(new TraderFlyRun(job, info, job.Condition == TraderFlyCondition.FrozenFly ? [] : (await store.ReadAsync("trader", info.RunId)).Trials));
        }

        var (report, curves) = await TraderLearningEvaluation.RunAsync(protocol, fake.Calibration, candles, schedule, flies);

        // 8 flies + buy & hold + 2 momentum + 20 random, per half.
        Assert.Equal(2 * (8 + 3 + 20), report.Results.Count);
        Assert.Equal(24, report.TestHours);
        Assert.Equal(15, report.TestStateCounts.Count);
        var buyAndHold = await new Backtester().RunAsync(candles, schedule.TestSnapshots, new BuyAndHoldStrategy(), protocol.Backtest);
        var test = report.Results.Where(r => r.Half == "test").ToArray();
        Assert.Equal(buyAndHold.ReturnPercent, test.Single(r => r.Condition == "buy_and_hold").ReturnPercent);
        Assert.Equal(20, test.Count(r => r.Condition == "random"));
        Assert.Equal(11, report.Results.Single(r => r.Half == "train" && r.Condition == "learning").Hours);
        Assert.Contains("Learning fly", curves.Keys);

        await TraderLearningEvaluation.WriteAsync(Path.Combine(_store, "bt"), report, curves);
        var csv = File.ReadAllLines(Path.Combine(_store, "bt", "equity-test.csv"));
        Assert.Equal(25, csv.Length);
        Assert.StartsWith("time_utc,close,", csv[0]);
    }

    [Fact]
    public void HourlySharpe_IsMeanOverPopulationStdOfHourlyReturns()
    {
        var t = DateTimeOffset.UnixEpoch;
        var equity = new[] { 100m, 110m, 99m, 108.9m }.Select((e, i) => new EquityPoint(t.AddHours(i), 1, e)).ToArray();
        double[] r = [0.1, -0.1, 0.1];
        var mean = r.Average();
        var std = Math.Sqrt(r.Select(x => (x - mean) * (x - mean)).Average());
        Assert.Equal(mean / std, TraderLearningEvaluation.HourlySharpe(equity), 9);
        Assert.Equal(0, TraderLearningEvaluation.HourlySharpe(equity.Select(e => e with { Equity = 5m }).ToArray()));
    }

    // ---- command line ---------------------------------------------------------------------------------------------

    [Fact]
    public void Command_ParsesTheTraderOptions()
    {
        var command = TraderCommand.Parse(["trader", "--protocol", "p.json", "--instances", "2", "--jobs", "learning,zero_reward", "--runs", "out"]);
        Assert.Equal(("trader", "p.json", "out", (int?)2), (command.Name, command.ProtocolPath, command.RunsRoot, command.Instances));
        Assert.Equal(["learning", "zero_reward"], command.Jobs!);
        Assert.Equal("trader-protocol", TraderCommand.Parse(["trader-protocol", "--protocol", "x.json"]).Name);
        Assert.Throws<ArgumentException>(() => TraderCommand.Parse(["trader", "--protocol", "p", "--instances", "4"]));
        Assert.Throws<ArgumentException>(() => TraderCommand.Parse(["trader"]));
        Assert.Throws<ArgumentException>(() => TraderCommand.Parse(["trader-protocol", "--protocol", "p", "--instances", "2"]));
        Assert.Throws<ArgumentException>(() => TraderCommand.Parse(["conditioning", "--protocol", "p"]));
    }

    // ---- helpers --------------------------------------------------------------------------------------------------

    internal static (IReadOnlyList<Candle> Candles, IReadOnlyList<MarketSnapshot> Snapshots) Market()
    {
        var candles = SyntheticMarket.Create(24 * 33, seed: 11);
        return (candles, new MarketFeatureExtractor().Extract(candles));
    }

    private static TraderLearningRunRequest Request(FakeLearningBrainClient fake, TraderLearningSchedule schedule, TraderJob job) => new()
    {
        Client = fake, Calibration = fake.Calibration, Options = new LearningOptions(), Schedule = schedule, Job = job,
        ProtocolId = "trader-test", ProtocolSha256 = new string('a', 64),
    };

    internal static byte[] ProtocolBytes(FakeLearningBrainClient fake, TraderLearningSchedule schedule) =>
        Encoding.UTF8.GetBytes(TraderLearningProtocolWriter.Build("trader-test", new TraderProtocolInputs(
            "fake-calibration.json", fake.Calibration, "readout.json", new string('1', 64), "plasticity.json", new string('2', 64), "brain-trader.json", new string('3', 64),
            "data/market/binance", "BTCUSDT", "1h", [("BTCUSDT-1h-2024-01.zip", new string('4', 64))], new MarketFeatureSettings(), schedule, new LearningOptions())));

    /// <summary>A frozen Trader stand-in: BUY on an up-trend, SELL on a down-trend, otherwise HOLD.</summary>
    internal sealed class FakeFrozenBrain : ITraderBrain
    {
        public bool IsConnected { get; private set; }

        public int CacheSize => 0;

        public TraderBrainLayout? Layout => null;

        public int Evaluations { get; private set; }

        public Task<TraderBrainStatus> ConnectAsync(IProgress<string>? log = null, CancellationToken cancellationToken = default)
        {
            IsConnected = true;
            return Task.FromResult(new TraderBrainStatus(true, "fake", null));
        }

        public Task<BrainMarketEvaluation> EvaluateAsync(IReadOnlyList<MarketToken> tokens, CancellationToken cancellationToken = default)
        {
            Evaluations++;
            var action = tokens.Contains(MarketToken.TrendUp) ? TradeAction.Buy : tokens.Contains(MarketToken.TrendDown) ? TradeAction.Sell : TradeAction.Hold;
            return Task.FromResult(new BrainMarketEvaluation(tokens, action, new PoolResponse(1, 0.5, 1), 0, 0, false, TimeSpan.Zero));
        }

        public Task ReleaseAsync()
        {
            IsConnected = false;
            return Task.CompletedTask;
        }
    }
}
