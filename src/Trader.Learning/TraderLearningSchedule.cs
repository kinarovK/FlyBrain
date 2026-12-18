using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using FlyBrain.Learning;
using FlyBrain.Learning.Conditioning;
using Trader.Core;

namespace Trader.Learning;

/// <summary>
/// The learning Trader's 15 states (owner decision 14): state = (return token, trend token), state index =
/// 3 x return index + trend index in the order of <see cref="MarketToken"/>. The volatility token is not used.
/// </summary>
public static class TraderLearningStates
{
    public const int Count = 15;

    public static int StateIndex(IReadOnlyList<MarketToken> tokens)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        var returnToken = tokens.FirstOrDefault(t => t <= MarketToken.ReturnStrongUp, (MarketToken)(-1));
        var trendToken = tokens.FirstOrDefault(t => t is >= MarketToken.TrendDown and <= MarketToken.TrendUp, (MarketToken)(-1));
        if ((int)returnToken < 0 || (int)trendToken < 0)
        {
            throw new ArgumentException("The tokens need one return token and one trend token.", nameof(tokens));
        }

        return StateIndex((int)returnToken - (int)MarketToken.ReturnStrongDown, (int)trendToken - (int)MarketToken.TrendDown);
    }

    public static int StateIndex(int returnIndex, int trendIndex)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(returnIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(returnIndex, 4);
        ArgumentOutOfRangeException.ThrowIfNegative(trendIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(trendIndex, 2);
        return (3 * returnIndex) + trendIndex;
    }

    /// <summary>Short label, e.g. "R-- T+".</summary>
    public static string Label(int stateIndex) =>
        $"{MarketTokenText.Short(MarketToken.ReturnStrongDown + (stateIndex / 3))} {MarketTokenText.Short(MarketToken.TrendDown + (stateIndex % 3))}";

    /// <summary>The calibrated odour of a state (calibration "trader_learning_states").</summary>
    public static string OdourId(LearningCalibration calibration, int stateIndex)
    {
        ArgumentNullException.ThrowIfNull(calibration);
        return calibration.OdourForTraderState(stateIndex / 3, stateIndex % 3).OdourId;
    }
}

/// <summary>The walk-forward split: train hours in [TrainFrom, TestFrom), test hours in [TestFrom, TestTo) (UTC open times).</summary>
public sealed record TraderSplit(DateTimeOffset TrainFrom, DateTimeOffset TestFrom, DateTimeOffset TestTo)
{
    public bool IsTrain(DateTimeOffset hourOpen) => hourOpen >= TrainFrom && hourOpen < TestFrom;

    public bool IsTest(DateTimeOffset hourOpen) => hourOpen >= TestFrom && hourOpen < TestTo;
}

/// <summary>
/// One train trial: the market hour t (the candle that closed at the decision time), its state, and the reward applied
/// after the trial. <see cref="Reward"/> is <c>clip(R_{t+1} / (2 sigma24_t), -1, 1)</c> with R_{t+1} the log return of
/// hour t+1 (its open to its close) and sigma24_t the 24 h hourly volatility known at the close of t; it is null when
/// hour t+1 does not close inside the train half (the last train hour), so no test-half price is ever used in training.
/// </summary>
public sealed record TraderTrainTrial(
    int Position,
    int SnapshotIndex,
    int CandleIndex,
    DateTimeOffset HourOpen,
    int StateIndex,
    double Sigma,
    double? NextHourLogReturn,
    double? Reward);

/// <summary>
/// The schedule of the learning Trader (learning spec 9.3): train trials in time order with their rewards, the test
/// hours, and the per-state train counts. Built from past data only: the state of hour t comes from the snapshot at the
/// close of t (the frozen Trader's tokens), and its reward from hour t+1, which closes exactly when decision t+1 is made.
/// The runner applies reward t after trial t and before trial t+1 (<see cref="TraderLearningRun"/>).
/// </summary>
public sealed class TraderLearningSchedule
{
    private TraderLearningSchedule(TraderSplit split, IReadOnlyList<MarketSnapshot> train, IReadOnlyList<MarketSnapshot> test, IReadOnlyList<TraderTrainTrial> trials)
    {
        Split = split;
        TrainSnapshots = train;
        TestSnapshots = test;
        TrainTrials = trials;
    }

    public TraderSplit Split { get; }

    public IReadOnlyList<MarketSnapshot> TrainSnapshots { get; }

    public IReadOnlyList<MarketSnapshot> TestSnapshots { get; }

    public IReadOnlyList<TraderTrainTrial> TrainTrials { get; }

    public int RewardedTrials => TrainTrials.Count(t => t.Reward is not null);

    public static TraderLearningSchedule Build(IReadOnlyList<Candle> candles, IReadOnlyList<MarketSnapshot> snapshots, TraderSplit split)
    {
        ArgumentNullException.ThrowIfNull(candles);
        ArgumentNullException.ThrowIfNull(snapshots);
        ArgumentNullException.ThrowIfNull(split);
        var train = snapshots.Where(s => split.IsTrain(s.Candle.OpenTime)).ToArray();
        var test = snapshots.Where(s => split.IsTest(s.Candle.OpenTime)).ToArray();
        var trials = new List<TraderTrainTrial>(train.Length);
        foreach (var snapshot in train)
        {
            var i = snapshot.Index;
            double? next = null, reward = null;
            if (i + 1 < candles.Count && candles[i + 1].OpenTime.AddHours(1) <= split.TestFrom)
            {
                var nextHour = candles[i + 1];
                next = Math.Log((double)nextHour.Close / (double)nextHour.Open);
                reward = Reward(next.Value, snapshot.Volatility);
            }

            // SnapshotIndex: the position in the train snapshot list (the same as Position).
            trials.Add(new TraderTrainTrial(trials.Count, trials.Count, i, snapshot.Candle.OpenTime,
                TraderLearningStates.StateIndex(snapshot.Tokens), snapshot.Volatility, next, reward));
        }

        return new TraderLearningSchedule(split, train, test, trials);
    }

    /// <summary><c>clip(R / (2 sigma), -1, 1)</c>; 0 when sigma is not positive (no volatility, no information).</summary>
    public static double Reward(double nextHourLogReturn, double sigma) =>
        sigma > 0 && double.IsFinite(nextHourLogReturn) ? Math.Clamp(nextHourLogReturn / (2 * sigma), -1.0, 1.0) : 0.0;

    /// <summary>The learning condition's rewards per train trial (null = no reward call).</summary>
    public IReadOnlyList<double?> LearningRewards() => TrainTrials.Select(t => t.Reward).ToArray();

    /// <summary>
    /// The shuffled-reward control of <paramref name="seed"/>: the learning rewards permuted across the rewarded train
    /// hours with SplitMix64(seed) Fisher-Yates; the hour without a reward (the last) keeps none.
    /// </summary>
    public IReadOnlyList<double?> ShuffledRewards(long seed)
    {
        var values = TrainTrials.Where(t => t.Reward is not null).Select(t => t.Reward!.Value).ToArray();
        new SplitMix64(unchecked((ulong)seed)).Shuffle(values);
        var result = new double?[TrainTrials.Count];
        var next = 0;
        for (var i = 0; i < TrainTrials.Count; i++)
        {
            result[i] = TrainTrials[i].Reward is null ? null : values[next++];
        }

        return result;
    }

    /// <summary>Train trials per state (index 0-14).</summary>
    public int[] TrainStateCounts()
    {
        var counts = new int[TraderLearningStates.Count];
        foreach (var trial in TrainTrials)
        {
            counts[trial.StateIndex]++;
        }

        return counts;
    }

    public int[] TestStateCounts()
    {
        var counts = new int[TraderLearningStates.Count];
        foreach (var snapshot in TestSnapshots)
        {
            counts[TraderLearningStates.StateIndex(snapshot.Tokens)]++;
        }

        return counts;
    }

    /// <summary>
    /// SHA-256 of the train schedule: one line per trial "position,candle index,open time,state,reward" (reward with
    /// the round-trip format "R", "-" for none), joined with '\n'.
    /// </summary>
    public string Sha256() => Hash(TrainTrials.Select((t, i) => Line(t, t.Reward)));

    /// <summary>SHA-256 of a reward sequence over this schedule (same line format as <see cref="Sha256"/>).</summary>
    public string RewardsSha256(IReadOnlyList<double?> rewards)
    {
        ArgumentNullException.ThrowIfNull(rewards);
        if (rewards.Count != TrainTrials.Count)
        {
            throw new ArgumentException("One reward (or null) per train trial.", nameof(rewards));
        }

        return Hash(TrainTrials.Select((t, i) => Line(t, rewards[i])));
    }

    private static string Line(TraderTrainTrial t, double? reward) => string.Create(CultureInfo.InvariantCulture,
        $"{t.Position},{t.CandleIndex},{t.HourOpen.UtcDateTime:yyyy-MM-ddTHH:mm:ssZ},{t.StateIndex},{(reward is { } r ? r.ToString("R", CultureInfo.InvariantCulture) : "-")}");

    private static string Hash(IEnumerable<string> lines) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', lines))));
}
