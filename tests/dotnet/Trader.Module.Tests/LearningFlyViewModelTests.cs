using System.IO;
using System.Text.Json;
using FlyBrain.Learning;
using FlyBrain.TestSupport;
using FlyBrain.Visualization.Recording;
using Trader.Brain;
using Trader.Core;
using Trader.Learning;
using Trader.Market;
using Trader.Module.ViewModels;
using Xunit;

namespace Trader.Module.Tests;

/// <summary>Task 0011 L6: the Trader module's "Learning fly" (official run, stored table, summary, demo) on the fake brain.</summary>
public sealed class LearningFlyViewModelTests : IDisposable
{
    // Warm-up 745 h: the first snapshot is 2024-02-01 01:00. Train 11 hours, test 24 hours.
    private static readonly TraderSplit Split = new(
        new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero),
        new DateTimeOffset(2024, 2, 1, 12, 0, 0, TimeSpan.Zero),
        new DateTimeOffset(2024, 2, 2, 12, 0, 0, TimeSpan.Zero));

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "flybrain-l6-module-" + Guid.NewGuid().ToString("N"));

    public LearningFlyViewModelTests() => Directory.CreateDirectory(_directory);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public async Task WithoutRunOrSummary_TheLearningFlyIsNotAvailableAndTheFrozenStrategiesAreUnchanged()
    {
        var (viewModel, _, _) = await CreateAsync(connect: false);
        await using var _ = viewModel;
        await viewModel.LoadLearningFlyAsync();
        Assert.Null(viewModel.LearnedFly);
        Assert.Contains("no official run", viewModel.LearningStatus);

        await viewModel.RunBacktestAsync();
        Assert.Equal(["Buy & hold", "Momentum (trend token)", $"Random (seed {TraderViewModel.RandomSeed})"], viewModel.Results.Select(r => r.Strategy));
    }

    [Fact]
    public async Task FromTheSummary_TheCachedStateActionsGiveAJulDecRowNextToTheOtherStrategies()
    {
        var summary = Path.Combine(_directory, "summary.json");
        var states = Enumerable.Range(0, 15).Select(i => new { state_index = i, odour_id = $"odour-{i + 1:00}", approach = i % 2 == 0 ? 3.0 : 1.0, avoid = 2.0 });
        await File.WriteAllTextAsync(summary, JsonSerializer.Serialize(new { learned_states = states }));
        var (viewModel, _, candles) = await CreateAsync(connect: false, summaryPath: summary);
        await using var _ = viewModel;

        await viewModel.LoadLearningFlyAsync();
        var fly = viewModel.LearnedFly!;
        Assert.Contains("summary.json", fly.Source);
        Assert.Equal(15, viewModel.LearningStates.Count);
        Assert.Equal(["BUY", "SELL", "BUY"], viewModel.LearningStates.Take(3).Select(r => r.Action));
        Assert.Equal("R-- T-", viewModel.LearningStates[0].State);

        await viewModel.RunBacktestAsync();
        var row = viewModel.Results[0];
        Assert.Equal("Learning fly (trader-v1) · Jul-Dec test half", row.Strategy);
        var test = new MarketFeatureExtractor().Extract(candles).Where(s => Split.IsTest(s.Candle.OpenTime)).ToArray();
        var expected = await new Backtester().RunAsync(candles, test, new StateTableStrategy("x", fly.Table));
        Assert.Equal(expected.FinalEquity.ToString("N2", System.Globalization.CultureInfo.InvariantCulture), row.FinalEquity);
        Assert.Equal(3, viewModel.EquitySeries.Count); // whole replay: the Jul-Dec fly is not mixed into the chart

        viewModel.IsTestHalfOnly = true;
        await viewModel.RunBacktestAsync();
        Assert.Equal(4, viewModel.EquitySeries.Count);
        Assert.All(viewModel.EquitySeries, s => Assert.Equal(test.Length, s.Values.Count));
    }

    [Fact]
    public async Task FromTheOfficialRun_ItsWeightsAreEvaluatedLiveWhenTheBrainRunsElseItsStoredTableIsUsed()
    {
        var runs = Path.Combine(_directory, "runs");
        var fake = new FakeLearningBrainClient { Float32Weights = true };
        var candles = Candles();
        var schedule = TraderLearningSchedule.Build(candles, new MarketFeatureExtractor().Extract(candles), Split);
        await using (var run = await TraderLearningRun.OpenAsync(new TraderLearningRunRequest
        {
            Client = fake, Calibration = fake.Calibration, Options = new LearningOptions(), Schedule = schedule, Job = new TraderJob(TraderFlyCondition.Learning),
            ProtocolId = "trader-v1", ProtocolSha256 = new string('a', 64), Store = new LearningRunStore(runs),
        }))
        {
            await run.RunAsync();
        }

        var stored = await TraderRunInfo.ReadAsync(Path.Combine(runs, "trader", "trader-v1-learning"));

        // Brain on: weights imported into a new plastic session, 15 trials, no reward call, recorded for BRAIN VIEW.
        var (live, _, _) = await CreateAsync(connect: true, runsRoot: runs, client: fake);
        await using (live)
        {
            var recorded = new List<RecordedRun>();
            live.RecordedRunAvailable += (_, r) => recorded.Add(r);
            live.IsRecordingEnabled = true;
            fake.Calls.Clear();
            await live.LoadLearningFlyAsync();
            Assert.Contains("evaluated live", live.LearnedFly!.Source);
            Assert.Contains("import", fake.Calls);
            Assert.DoesNotContain("reward", fake.Calls);
            Assert.Equal(stored.StateTable!.Select(s => s.Action), live.LearnedFly.Table.Select(s => s.Action.ToString().ToUpperInvariant()));
            Assert.Equal(15, recorded.Count);
            Assert.All(recorded, r => Assert.NotNull(r.Learning));
        }

        // Brain off: the table the run stored.
        var (offline, _, _) = await CreateAsync(connect: false, runsRoot: runs, client: fake);
        await using (offline)
        {
            await offline.LoadLearningFlyAsync();
            Assert.Contains("state table of trader-v1-learning", offline.LearnedFly!.Source);
            Assert.Equal(stored.StateTable!.Select(s => s.Valence), offline.LearnedFly.Table.Select(s => s.Valence));
        }
    }

    [Fact]
    public async Task DemoTraining_TrainsTheFirstHoursRewardsEachBeforeTheNextTrialAndFreezesTheTable()
    {
        var fake = new FakeLearningBrainClient();
        var (viewModel, _, candles) = await CreateAsync(connect: true, client: fake, demoHours: 5);
        await using var _ = viewModel;
        Assert.True(viewModel.DemoTrainingCommand.CanExecute(null));
        var recorded = new List<RecordedRun>();
        viewModel.RecordedRunAvailable += (_, r) => recorded.Add(r);
        viewModel.IsRecordingEnabled = true;

        await viewModel.DemoTrainingAsync();

        var schedule = TraderLearningSchedule.Build(candles, new MarketFeatureExtractor().Extract(candles), Split);
        Assert.Equal(schedule.TrainTrials.Take(5).Select(t => t.Reward!.Value), fake.Rewards);
        Assert.Equal(5 + 15, recorded.Count);
        Assert.All(recorded, r => Assert.NotNull(r.Learning));
        var fly = viewModel.LearnedFly!;
        Assert.False(fly.Official);
        Assert.Equal("Learning fly (demo)", fly.Name);
        Assert.Equal(15, viewModel.LearningStates.Count);
        Assert.Contains("Frozen test state 15/15", viewModel.DemoText);
        Assert.Null(viewModel.LearningSession);
        Assert.Contains("delete", fake.Calls);

        await viewModel.RunBacktestAsync();
        Assert.Equal("Learning fly (demo) · Jul-Dec test half", viewModel.Results[0].Strategy);
    }

    private static IReadOnlyList<Candle> Candles()
    {
        var random = new Random(11);
        var candles = new List<Candle>();
        var price = 40_000.0;
        var start = new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero);
        for (var i = 0; i < 24 * 33; i++)
        {
            var open = price;
            price *= Math.Exp((random.NextDouble() - 0.5) * 0.01);
            candles.Add(new Candle(start.AddHours(i), (decimal)open, (decimal)Math.Max(open, price) * 1.001m, (decimal)Math.Min(open, price) * 0.999m, (decimal)price, 10m));
        }

        return candles;
    }

    private async Task<(TraderViewModel ViewModel, FakeTraderBrain Brain, IReadOnlyList<Candle> Candles)> CreateAsync(
        bool connect, string? runsRoot = null, string? summaryPath = null, FakeLearningBrainClient? client = null, int demoHours = 336)
    {
        client ??= new FakeLearningBrainClient();
        var candles = Candles();
        var provider = new LearningFlyProvider(runsRoot ?? Path.Combine(_directory, "no-runs"), summaryPath ?? Path.Combine(_directory, "no-summary.json"));
        var learning = new TraderLearningContext(client, client.Calibration, new LearningOptions(), provider, Split, demoHours);
        var brain = new FakeTraderBrain();
        var viewModel = new TraderViewModel(brain, () => new MarketDataSet("BTCUSDT", "1h", candles, [], 0), _directory, learning: learning);
        await viewModel.LoadDataAsync();
        if (connect)
        {
            await viewModel.ConnectBrainAsync();
        }

        return (viewModel, brain, candles);
    }

    internal sealed class FakeTraderBrain : ITraderBrain
    {
        public bool IsConnected { get; private set; }

        public int CacheSize => 0;

        public TraderBrainLayout? Layout => null;

        public Task<TraderBrainStatus> ConnectAsync(IProgress<string>? log = null, CancellationToken cancellationToken = default)
        {
            IsConnected = true;
            return Task.FromResult(new TraderBrainStatus(true, "fake", null));
        }

        public Task<BrainMarketEvaluation> EvaluateAsync(IReadOnlyList<MarketToken> tokens, CancellationToken cancellationToken = default) =>
            Task.FromResult(new BrainMarketEvaluation(tokens, TradeAction.Hold, new PoolResponse(0, 0, 0), 0, 0, false, TimeSpan.Zero));

        public Task ReleaseAsync()
        {
            IsConnected = false;
            return Task.CompletedTask;
        }
    }
}
