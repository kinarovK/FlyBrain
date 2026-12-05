using FlyBrain.Modules;
using FlyBrain.TestSupport;
using FlyBrain.Visualization.Recording;
using Trader.Brain;
using Trader.Core;
using Trader.Market;
using Trader.Module.ViewModels;

namespace FlyBrain.App.Tests;

/// <summary>Sprint V3: Trader recording through the view model and TraderModule as IBrainActivitySource (fake brain).</summary>
public sealed class TraderActivitySourceTests
{
    [Fact]
    public void Replay_PublishesOneRecordingPerHourOnlyWhileEnabled() => SingleThreadContext.Run(Replay_PublishesOneRecordingPerHourOnlyWhileEnabledAsync);

    private static async Task Replay_PublishesOneRecordingPerHourOnlyWhileEnabledAsync()
    {
        var (client, brain, viewModel) = await CreateAsync();
        var runs = new List<RecordedRun>();
        viewModel.RecordedRunAvailable += (_, run) => runs.Add(run);

        await viewModel.ReplayAsync();
        Assert.Empty(runs);
        Assert.All(client.StepRequests, request => Assert.Null(request.Record));
        var withoutRecording = viewModel.Results.ToArray();

        viewModel.IsRecordingEnabled = true;
        await viewModel.ReplayAsync();
        Assert.Equal(viewModel.SnapshotCount, runs.Count);
        Assert.All(runs, run => Assert.Equal(3, run.Segments.Count));
        Assert.All(runs, run => Assert.Equal(69, run.Frames.Count));
        Assert.Same(runs[^1], viewModel.LatestRun);
        Assert.Equal(withoutRecording, viewModel.Results.ToArray()); // same trades, equity and signals
        Assert.Equal(brain.CacheSize, runs.Select(run => run.Labels).Distinct().Count());
    }

    [Fact]
    public void Backtest_RecordsOnlyStatesThatAreNewToTheCache() => SingleThreadContext.Run(Backtest_RecordsOnlyStatesThatAreNewToTheCacheAsync);

    private static async Task Backtest_RecordsOnlyStatesThatAreNewToTheCacheAsync()
    {
        var (client, brain, viewModel) = await CreateAsync();
        var runs = new List<RecordedRun>();
        viewModel.RecordedRunAvailable += (_, run) => runs.Add(run);
        viewModel.IsRecordingEnabled = true;

        await viewModel.RunBacktestAsync();
        Assert.Equal(brain.CacheSize, runs.Count);
        Assert.Equal(runs.Count, runs.Select(run => run.Labels).Distinct().Count());
        var recordedSteps = client.StepRequests.Count(request => request.Record is not null);
        Assert.Equal(6 * runs.Count, recordedSteps);

        // A second backtest finds every state in the cache: nothing new is recorded or sent.
        runs.Clear();
        var steps = client.StepRequests.Count;
        await viewModel.RunBacktestAsync();
        Assert.Empty(runs);
        Assert.Equal(steps, client.StepRequests.Count);
    }

    [Fact]
    public void TraderModule_ExposesSessionRolesAndForwardsRecordings() => SingleThreadContext.Run(TraderModule_ExposesSessionRolesAndForwardsRecordingsAsync);

    private static async Task TraderModule_ExposesSessionRolesAndForwardsRecordingsAsync()
    {
        var client = new FakeRecordingBrainClient(60);
        await using var module = new Trader.Module.TraderModule(client, repositoryRoot: null);
        IBrainActivitySource source = module;
        Assert.Null(source.SessionId);
        Assert.Null(source.Domain);

        await module.OnBrainAvailabilityChangedAsync(true);
        Assert.Equal(client.LastSessionId, source.SessionId);
        Assert.Equal("reference", source.Domain);
        Assert.Equal(10, source.Roles.InputRoots.Count);
        Assert.Equal(50, source.Roles.BuyPool.Count + source.Roles.SellPool.Count);
        Assert.Empty(source.Roles.ReadoutRoots);

        source.IsRecordingEnabled = true;
        Assert.True(module.ViewModel.IsRecordingEnabled);
        await module.OnBrainAvailabilityChangedAsync(false);
        Assert.Null(source.SessionId);
        Assert.Same(BrainRoleSets.None, source.Roles);
    }

    private static async Task<(FakeRecordingBrainClient Client, TraderBrainSession Brain, TraderViewModel ViewModel)> CreateAsync()
    {
        var client = new FakeRecordingBrainClient(60);
        var brain = new TraderBrainSession(client, new TraderBrainConfiguration());
        var viewModel = new TraderViewModel(brain, () => new MarketDataSet("BTCUSDT", "1h", Candles(900), [], 0), "synthetic") { ReplayDelayMilliseconds = 0 };
        await viewModel.LoadDataAsync();
        Assert.True(viewModel.SnapshotCount > 0);
        await viewModel.ConnectBrainAsync();
        Assert.True(viewModel.IsBrainConnected);
        return (client, brain, viewModel);
    }

    private static IReadOnlyList<Candle> Candles(int count)
    {
        var random = new Random(11);
        var price = 40_000.0;
        var start = new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var candles = new List<Candle>(count);
        for (var i = 0; i < count; i++)
        {
            var open = price;
            price *= Math.Exp((random.NextDouble() - 0.5) * 0.02);
            candles.Add(new Candle(start.AddHours(i), (decimal)open, (decimal)Math.Max(open, price) * 1.001m, (decimal)Math.Min(open, price) * 0.999m, (decimal)price, 10m));
        }

        return candles;
    }
}
