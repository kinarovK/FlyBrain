using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using FlyBrain.Learning;
using Trader.Core;

namespace Trader.Learning;

/// <summary>One strategy's backtest over one half (backtests.json).</summary>
public sealed record TraderBacktestRecord
{
    [JsonPropertyName("half")] public required string Half { get; init; }
    [JsonPropertyName("strategy")] public required string Strategy { get; init; }
    [JsonPropertyName("condition")] public required string Condition { get; init; }
    [JsonPropertyName("seed")] public long? Seed { get; init; }
    [JsonPropertyName("hours")] public required int Hours { get; init; }
    [JsonPropertyName("final_equity")] public required decimal FinalEquity { get; init; }
    [JsonPropertyName("return_percent")] public required double ReturnPercent { get; init; }
    [JsonPropertyName("max_drawdown_percent")] public required double MaxDrawdownPercent { get; init; }
    [JsonPropertyName("trades")] public required int Trades { get; init; }
    [JsonPropertyName("fees")] public required decimal Fees { get; init; }
    [JsonPropertyName("hourly_sharpe")] public required double HourlySharpe { get; init; }
    [JsonPropertyName("buy_signals")] public required int BuySignals { get; init; }
    [JsonPropertyName("sell_signals")] public required int SellSignals { get; init; }
    [JsonPropertyName("hold_signals")] public required int HoldSignals { get; init; }
}

/// <summary>backtests.json: every strategy and control over both halves, plus the inputs they came from.</summary>
public sealed record TraderBacktestReport
{
    public const string FormatName = "flybrain-trader-learning-backtests";

    [JsonPropertyName("format")] public string Format { get; init; } = FormatName;
    [JsonPropertyName("version")] public int Version { get; init; } = 1;
    [JsonPropertyName("protocol_id")] public required string ProtocolId { get; init; }
    [JsonPropertyName("protocol_sha256")] public required string ProtocolSha256 { get; init; }
    [JsonPropertyName("created_utc")] public required DateTimeOffset CreatedUtc { get; init; }
    [JsonPropertyName("train_hours")] public required int TrainHours { get; init; }
    [JsonPropertyName("test_hours")] public required int TestHours { get; init; }
    [JsonPropertyName("train_first_hour")] public required DateTimeOffset TrainFirstHour { get; init; }
    [JsonPropertyName("test_first_hour")] public required DateTimeOffset TestFirstHour { get; init; }
    [JsonPropertyName("test_state_counts")] public required IReadOnlyList<int> TestStateCounts { get; init; }
    [JsonPropertyName("results")] public required IReadOnlyList<TraderBacktestRecord> Results { get; init; }

    internal static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
}

/// <summary>A fly whose backtests are evaluated: its run info and trial records.</summary>
public sealed record TraderFlyRun(TraderJob Job, TraderRunInfo Info, IReadOnlyList<LearningTrialRecord> Records);

/// <summary>
/// Backtests of the L6 walk-forward with the frozen Trader's paper-trading rules (<see cref="Backtester"/>): each half
/// starts with the protocol's cash. Train half: the plastic flies' logged online decisions, the zero-reward fly's state
/// table and the baselines. Test half: every fly's frozen state table (or the frozen fly's token table) and the
/// baselines. The verdict is computed by scripts/analyze_trader_learning.py from backtests.json.
/// </summary>
public static class TraderLearningEvaluation
{
    public const string TrainHalf = "train";
    public const string TestHalf = "test";

    public static async Task<(TraderBacktestReport Report, IReadOnlyDictionary<string, BacktestResult> TestCurves)> RunAsync(
        TraderLearningProtocol protocol,
        LearningCalibration calibration,
        IReadOnlyList<Candle> candles,
        TraderLearningSchedule schedule,
        IReadOnlyList<TraderFlyRun> flies,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(protocol);
        ArgumentNullException.ThrowIfNull(flies);
        var settings = protocol.Backtest;
        var backtester = new Backtester();
        var results = new List<TraderBacktestRecord>();
        var curves = new Dictionary<string, BacktestResult>(StringComparer.Ordinal);

        async Task Add(string half, IReadOnlyList<MarketSnapshot> snapshots, ITradingStrategy strategy, string condition, long? seed)
        {
            var result = await backtester.RunAsync(candles, snapshots, strategy, settings, cancellationToken: cancellationToken);
            if (!result.Completed)
            {
                throw new OperationCanceledException(cancellationToken);
            }

            results.Add(new TraderBacktestRecord
            {
                Half = half, Strategy = strategy.Name, Condition = condition, Seed = seed, Hours = snapshots.Count, FinalEquity = result.FinalEquity,
                ReturnPercent = result.ReturnPercent, MaxDrawdownPercent = result.MaxDrawdownPercent, Trades = result.TradeCount, Fees = result.FeesPaid,
                HourlySharpe = HourlySharpe(result.Equity), BuySignals = result.BuySignals, SellSignals = result.SellSignals, HoldSignals = result.HoldSignals,
            });
            if (half == TestHalf && condition != "random")
            {
                curves[strategy.Name] = result;
            }
        }

        foreach (var (half, snapshots) in new[] { (TrainHalf, schedule.TrainSnapshots), (TestHalf, schedule.TestSnapshots) })
        {
            foreach (var fly in flies)
            {
                var name = fly.Job.DisplayName;
                ITradingStrategy strategy = fly.Job.Condition switch
                {
                    TraderFlyCondition.FrozenFly => new TokenTableStrategy(name, TraderFrozenFlyJob.Actions(fly.Info)),
                    TraderFlyCondition.ZeroReward => new StateTableStrategy(name, Table(fly, 0, calibration, protocol.DeadZoneFraction)),
                    _ when half == TrainHalf => new LoggedDecisionStrategy(name, TraderLearningRun.TrainDecisionsFromRecords(fly.Records, schedule, protocol.DeadZoneFraction)),
                    _ => new StateTableStrategy(name, Table(fly, fly.Info.TrainTrials, calibration, protocol.DeadZoneFraction)),
                };
                await Add(half, snapshots, strategy, fly.Job.ConditionId, fly.Job.Seed);
            }

            await Add(half, snapshots, new BuyAndHoldStrategy(), "buy_and_hold", null);
            await Add(half, snapshots, new Momentum24hStrategy(), "momentum_24h", null);
            await Add(half, snapshots, new MomentumStrategy(), "momentum_trend_token", null);
            foreach (var seed in protocol.RandomSeeds)
            {
                await Add(half, snapshots, new RandomStrategy(seed, protocol.RandomTradeProbability), "random", seed);
            }
        }

        var report = new TraderBacktestReport
        {
            ProtocolId = protocol.Id, ProtocolSha256 = protocol.Sha256, CreatedUtc = DateTimeOffset.UtcNow,
            TrainHours = schedule.TrainSnapshots.Count, TestHours = schedule.TestSnapshots.Count,
            TrainFirstHour = schedule.TrainSnapshots[0].Candle.OpenTime, TestFirstHour = schedule.TestSnapshots[0].Candle.OpenTime,
            TestStateCounts = schedule.TestStateCounts(), Results = results,
        };
        return (report, curves);
    }

    /// <summary>Mean / population std of the hourly equity returns (0 when the std is 0).</summary>
    public static double HourlySharpe(IReadOnlyList<EquityPoint> equity)
    {
        ArgumentNullException.ThrowIfNull(equity);
        if (equity.Count < 3)
        {
            return 0;
        }

        var returns = new double[equity.Count - 1];
        for (var i = 1; i < equity.Count; i++)
        {
            returns[i - 1] = (double)(equity[i].Equity / equity[i - 1].Equity) - 1.0;
        }

        var mean = returns.Average();
        var std = Math.Sqrt(returns.Select(r => (r - mean) * (r - mean)).Average());
        return std > 0 ? mean / std : 0;
    }

    public static async Task WriteAsync(string directory, TraderBacktestReport report, IReadOnlyDictionary<string, BacktestResult> testCurves, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(testCurves);
        Directory.CreateDirectory(directory);
        await File.WriteAllBytesAsync(Path.Combine(directory, "backtests.json"), JsonSerializer.SerializeToUtf8Bytes(report, TraderBacktestReport.Json), cancellationToken);
        var names = testCurves.Keys.ToArray();
        var builder = new StringBuilder();
        builder.Append("time_utc,close,").AppendJoin(',', names.Select(n => "\"" + n.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"")).Append('\n');
        var first = testCurves[names[0]].Equity;
        for (var i = 0; i < first.Count; i++)
        {
            builder.Append(first[i].Time.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture)).Append(',')
                .Append(first[i].Close.ToString(CultureInfo.InvariantCulture));
            foreach (var name in names)
            {
                builder.Append(',').Append(testCurves[name].Equity[i].Equity.ToString("0.####", CultureInfo.InvariantCulture));
            }

            builder.Append('\n');
        }

        await File.WriteAllTextAsync(Path.Combine(directory, "equity-test.csv"), builder.ToString(), new UTF8Encoding(false), cancellationToken);
    }

    private static IReadOnlyList<TraderStateAction> Table(TraderFlyRun fly, int trainSteps, LearningCalibration calibration, double deadZoneFraction) =>
        TraderLearningRun.StateTableFromRecords(fly.Records, trainSteps, calibration, deadZoneFraction)
        ?? throw new InvalidDataException($"{fly.Info.RunId} has no complete test-state table.");
}
