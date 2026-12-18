using System.Globalization;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using FlyBrain.Common;
using FlyBrain.Learning;
using Trader.Core;

namespace Trader.Learning;

/// <summary>The fly conditions of the L6 protocol that run on the learning domain or the frozen Trader.</summary>
public enum TraderFlyCondition
{
    Learning,
    ShuffledReward,
    ZeroReward,
    FrozenFly,
}

/// <summary>One job of the official run: a condition (and the shuffled control's seed).</summary>
public sealed record TraderJob(TraderFlyCondition Condition, long? Seed = null)
{
    public string ConditionId => Condition switch
    {
        TraderFlyCondition.Learning => "learning",
        TraderFlyCondition.ShuffledReward => "shuffled_reward",
        TraderFlyCondition.ZeroReward => "zero_reward",
        TraderFlyCondition.FrozenFly => "frozen_fly",
        _ => throw new ArgumentOutOfRangeException(nameof(Condition)),
    };

    /// <summary>Plastic train phase (learning and shuffled reward).</summary>
    public bool Trains => Condition is TraderFlyCondition.Learning or TraderFlyCondition.ShuffledReward;

    public string RunId(string protocolId) => Condition == TraderFlyCondition.ShuffledReward
        ? string.Create(CultureInfo.InvariantCulture, $"{protocolId}-shuffled_reward-s{Seed}")
        : $"{protocolId}-{ConditionId}";

    public string DisplayName => Condition switch
    {
        TraderFlyCondition.Learning => "Learning fly",
        TraderFlyCondition.ShuffledReward => string.Create(CultureInfo.InvariantCulture, $"Shuffled-reward fly (seed {Seed})"),
        TraderFlyCondition.ZeroReward => "Zero-reward fly",
        TraderFlyCondition.FrozenFly => "Fly brain (frozen)",
        _ => throw new ArgumentOutOfRangeException(nameof(Condition)),
    };
}

/// <summary>
/// The pre-registered L6 protocol (<c>modules/learning/experiments/trader-v1/protocol.json</c>, written by
/// <see cref="TraderLearningProtocolWriter"/>). <see cref="Sha256"/> (of the file bytes) is stored with every run, so a
/// changed protocol cannot resume or join an older run.
/// </summary>
public sealed class TraderLearningProtocol
{
    public const string FormatName = "flybrain-trader-learning-protocol";
    public const string StoreModule = "trader";

    private TraderLearningProtocol(string path, string sha256, JsonElement root)
    {
        Path = path;
        Sha256 = sha256;
        Id = root.GetProperty("id").GetString()!;
        var inputs = root.GetProperty("inputs");
        CalibrationSha256 = inputs.GetProperty("calibration").GetProperty("sha256").GetString()!;
        DomainFingerprint = inputs.GetProperty("calibration").GetProperty("domain_fingerprint").GetString()!;
        ReadoutConfigSha256 = inputs.GetProperty("readout_config").GetProperty("sha256").GetString()!;
        FrozenTraderConfigSha256 = inputs.GetProperty("frozen_trader_config").GetProperty("sha256").GetString()!;
        var market = inputs.GetProperty("market_data");
        Symbol = market.GetProperty("symbol").GetString()!;
        Interval = market.GetProperty("interval").GetString()!;
        MarketFiles = market.GetProperty("files").EnumerateArray()
            .Select(f => (f.GetProperty("name").GetString()!, f.GetProperty("sha256").GetString()!)).ToArray();
        var readout = root.GetProperty("readout");
        MixedCompartments = readout.GetProperty("mixed_compartments").GetString()!;
        SpikeWeightMillivolts = readout.GetProperty("spike_weight_mV").GetDouble();
        var split = root.GetProperty("split");
        Split = new TraderSplit(Time(split, "train_from"), Time(split, "test_from"), Time(split, "test_to"));
        var schedule = root.GetProperty("schedule");
        TrainTrials = schedule.GetProperty("train_trials").GetInt32();
        RewardedTrials = schedule.GetProperty("rewarded_trials").GetInt32();
        TestHours = schedule.GetProperty("test_hours").GetInt32();
        TrainScheduleSha256 = schedule.GetProperty("train_schedule_sha256").GetString()!;
        TrainStateCounts = schedule.GetProperty("train_state_counts").EnumerateArray().Select(e => e.GetInt32()).ToArray();
        DeadZoneFraction = root.GetProperty("action_rule").GetProperty("dead_zone_fraction").GetDouble();
        var trading = root.GetProperty("trading");
        InitialCash = trading.GetProperty("initial_cash_usdt").GetDecimal();
        FeeRate = trading.GetProperty("fee_rate").GetDecimal();
        var conditions = root.GetProperty("conditions");
        ShuffledSeeds = conditions.GetProperty("shuffled_reward").GetProperty("seeds").EnumerateArray()
            .Select(e => (e.GetProperty("seed").GetInt64(), e.GetProperty("rewards_sha256").GetString()!)).ToArray();
        RandomSeeds = conditions.GetProperty("random").GetProperty("seeds").EnumerateArray().Select(e => e.GetInt32()).ToArray();
        RandomTradeProbability = conditions.GetProperty("random").GetProperty("trade_probability").GetDouble();
        var execution = root.GetProperty("execution");
        Instances = execution.GetProperty("instances").GetInt32();
        Ports = execution.GetProperty("ports").EnumerateArray().Select(e => e.GetInt32()).ToArray();
        CheckpointEvery = execution.GetProperty("checkpoint_every_trials").GetInt32();
        SmokeTrainTrials = root.GetProperty("smoke_test").GetProperty("train_trials").GetInt32();
        PassCriteria = root.GetProperty("pass_criteria").EnumerateArray().Select(e => (e.GetProperty("id").GetString()!, e.GetProperty("rule").GetString()!)).ToArray();
    }

    public string Path { get; }

    public string Sha256 { get; }

    public string Id { get; }

    public string Tag => $"{Id}@{Sha256}";

    public string CalibrationSha256 { get; }

    public string DomainFingerprint { get; }

    public string ReadoutConfigSha256 { get; }

    public string FrozenTraderConfigSha256 { get; }

    public string Symbol { get; }

    public string Interval { get; }

    public IReadOnlyList<(string Name, string Sha256)> MarketFiles { get; }

    public string MixedCompartments { get; }

    public double SpikeWeightMillivolts { get; }

    public TraderSplit Split { get; }

    public int TrainTrials { get; }

    public int RewardedTrials { get; }

    public int TestHours { get; }

    public string TrainScheduleSha256 { get; }

    public IReadOnlyList<int> TrainStateCounts { get; }

    public double DeadZoneFraction { get; }

    public decimal InitialCash { get; }

    public decimal FeeRate { get; }

    public IReadOnlyList<(long Seed, string RewardsSha256)> ShuffledSeeds { get; }

    public IReadOnlyList<int> RandomSeeds { get; }

    public double RandomTradeProbability { get; }

    public int Instances { get; }

    public IReadOnlyList<int> Ports { get; }

    public int CheckpointEvery { get; }

    public int SmokeTrainTrials { get; }

    public IReadOnlyList<(string Id, string Rule)> PassCriteria { get; }

    public BacktestSettings Backtest => new() { InitialCash = InitialCash, FeeRate = FeeRate };

    /// <summary>The fly jobs of the official run, longest first: learning, shuffled 1-5, zero reward, frozen fly.</summary>
    public IReadOnlyList<TraderJob> Jobs =>
    [
        new(TraderFlyCondition.Learning),
        .. ShuffledSeeds.Select(s => new TraderJob(TraderFlyCondition.ShuffledReward, s.Seed)),
        new(TraderFlyCondition.ZeroReward),
        new(TraderFlyCondition.FrozenFly),
    ];

    public static string DefaultPath(string? repositoryRoot = null) =>
        System.IO.Path.Combine(repositoryRoot ?? RepositoryLocator.FindRoot(AppContext.BaseDirectory), "modules", "learning", "experiments", "trader-v1", "protocol.json");

    public static TraderLearningProtocol Load(string? path = null)
    {
        path ??= DefaultPath();
        return Parse(File.ReadAllBytes(path), path);
    }

    public static TraderLearningProtocol Parse(byte[] bytes, string path)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        using var document = JsonDocument.Parse(bytes);
        var root = document.RootElement;
        if (root.GetProperty("format").GetString() != FormatName || root.GetProperty("version").GetInt32() != 1)
        {
            throw new FormatException($"{path} is not a {FormatName} v1 file.");
        }

        var protocol = new TraderLearningProtocol(path, Convert.ToHexStringLower(SHA256.HashData(bytes)), root);
        var problems = new List<string>();
        if (protocol.TrainStateCounts.Count != TraderLearningStates.Count) problems.Add("train_state_counts needs 15 entries");
        if (protocol.TrainStateCounts.Sum() != protocol.TrainTrials) problems.Add("train_state_counts must sum to train_trials");
        if (protocol.ShuffledSeeds.Select(s => s.Seed).Distinct().Count() != protocol.ShuffledSeeds.Count) problems.Add("shuffled seeds repeat");
        if (protocol.RandomSeeds.Distinct().Count() != protocol.RandomSeeds.Count) problems.Add("random seeds repeat");
        if (protocol.Ports.Count != protocol.Instances) problems.Add("execution.ports needs one port per instance");
        if (protocol.CheckpointEvery < 1) problems.Add("checkpoint_every_trials must be positive");
        if (!(protocol.Split.TrainFrom < protocol.Split.TestFrom && protocol.Split.TestFrom < protocol.Split.TestTo)) problems.Add("split dates out of order");
        return problems.Count == 0 ? protocol : throw new FormatException($"{path}: {string.Join("; ", problems)}.");
    }

    public string RunId(TraderJob job) => job.RunId(Id);

    /// <summary>Refuses a calibration or readout that differs from the pre-registered inputs.</summary>
    public void CheckInputs(LearningCalibration calibration, LearningOptions options)
    {
        ArgumentNullException.ThrowIfNull(calibration);
        ArgumentNullException.ThrowIfNull(options);
        var fields = new List<string>();
        if (calibration.Sha256 != CalibrationSha256) fields.Add("calibration sha256");
        if (calibration.DomainFingerprint != DomainFingerprint) fields.Add("domain fingerprint");
        if (MixedName(options.MixedCompartments) != MixedCompartments) fields.Add("mixed_compartments");
        if (options.SpikeWeightMillivolts != SpikeWeightMillivolts) fields.Add("spike_weight_mV");
        if (fields.Count > 0)
        {
            throw new LearningFingerprintMismatchException($"The calibration or readout differs from the pre-registered protocol {Id} ({string.Join(", ", fields)}).", fields);
        }
    }

    /// <summary>Refuses a schedule (market data, split, rewards, shuffles) that differs from the pre-registered one.</summary>
    public void CheckSchedule(TraderLearningSchedule schedule)
    {
        ArgumentNullException.ThrowIfNull(schedule);
        var fields = new List<string>();
        if (schedule.Split != Split) fields.Add("split");
        if (schedule.TrainTrials.Count != TrainTrials) fields.Add("train_trials");
        if (schedule.RewardedTrials != RewardedTrials) fields.Add("rewarded_trials");
        if (schedule.TestSnapshots.Count != TestHours) fields.Add("test_hours");
        if (schedule.Sha256() != TrainScheduleSha256) fields.Add("train_schedule_sha256");
        if (!schedule.TrainStateCounts().SequenceEqual(TrainStateCounts)) fields.Add("train_state_counts");
        foreach (var (seed, sha) in ShuffledSeeds)
        {
            if (schedule.RewardsSha256(schedule.ShuffledRewards(seed)) != sha) fields.Add($"shuffled_reward seed {seed}");
        }

        if (fields.Count > 0)
        {
            throw new LearningFingerprintMismatchException($"The market schedule differs from the pre-registered protocol {Id} ({string.Join(", ", fields)}).", fields);
        }
    }

    /// <summary>Refuses market files whose SHA-256 differs from the pre-registered ones (or that are missing).</summary>
    public void CheckMarketData(string directory)
    {
        var fields = new List<string>();
        foreach (var (name, sha) in MarketFiles)
        {
            var path = System.IO.Path.Combine(directory, name);
            if (!File.Exists(path) || Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path))) != sha)
            {
                fields.Add(name);
            }
        }

        if (fields.Count > 0)
        {
            throw new LearningFingerprintMismatchException($"Market data differs from the pre-registered protocol {Id}: {string.Join(", ", fields)}.", fields);
        }
    }

    /// <summary>The rewards of a job's train phase (learning: the schedule's; shuffled: the seed's permutation).</summary>
    public static IReadOnlyList<double?> RewardsFor(TraderJob job, TraderLearningSchedule schedule)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(schedule);
        return job.Condition switch
        {
            TraderFlyCondition.Learning => schedule.LearningRewards(),
            TraderFlyCondition.ShuffledReward => schedule.ShuffledRewards(job.Seed ?? throw new ArgumentException("A shuffled job needs a seed.", nameof(job))),
            _ => [],
        };
    }

    /// <summary>The readout config's name of a mixed-compartment policy ("unused" or "measured_shares").</summary>
    public static string MixedName(MixedCompartmentPolicy policy) => policy == MixedCompartmentPolicy.Unused ? "unused" : "measured_shares";

    private static DateTimeOffset Time(JsonElement parent, string name) =>
        DateTimeOffset.Parse(parent.GetProperty(name).GetString()!, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
}

/// <summary>Inputs of <see cref="TraderLearningProtocolWriter.Build"/>: file checksums and the schedule built from the market data.</summary>
public sealed record TraderProtocolInputs(
    string CalibrationPath,
    LearningCalibration Calibration,
    string ReadoutConfigPath,
    string ReadoutConfigSha256,
    string PlasticityConfigPath,
    string PlasticityConfigSha256,
    string FrozenTraderConfigPath,
    string FrozenTraderConfigSha256,
    string MarketDirectory,
    string Symbol,
    string Interval,
    IReadOnlyList<(string Name, string Sha256)> MarketFiles,
    MarketFeatureSettings FeatureSettings,
    TraderLearningSchedule Schedule,
    LearningOptions Options);

/// <summary>Writes protocol.json of trader-v1 (deterministic: the same inputs give the same bytes).</summary>
public static class TraderLearningProtocolWriter
{
    public static readonly TraderSplit OfficialSplit = new(
        new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero),
        new DateTimeOffset(2024, 7, 1, 0, 0, 0, TimeSpan.Zero),
        new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero));

    public static readonly long[] ShuffledSeeds = [1, 2, 3, 4, 5];
    public static readonly int[] RandomSeeds = Enumerable.Range(1, 20).ToArray();
    public const double RandomTradeProbability = 0.1;
    public const int Instances = 3;
    public static readonly int[] Ports = [8766, 8767, 8768];
    public const int CheckpointEvery = 100;
    public const int SmokeTrainTrials = 24;

    public static string Build(string id, TraderProtocolInputs inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        var schedule = inputs.Schedule;
        var calibration = inputs.Calibration;
        var counts = schedule.TrainStateCounts();
        var first = schedule.TrainTrials.FirstOrDefault();
        var last = schedule.TrainTrials.LastOrDefault();
        var s = inputs.FeatureSettings;
        string Iso(DateTimeOffset t) => t.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
        var root = new JsonObject
        {
            ["format"] = TraderLearningProtocol.FormatName,
            ["version"] = 1,
            ["id"] = id,
            ["status"] = "pre-registered before the first real run; protocol, metrics and pass criteria must not change afterwards",
            ["spec"] = "docs/project/tasks/0011_VIEWER-AND-LEARNING/learning-spec.md sections 7 and 9.3; owner decisions 7, 8 (with the 2026-12-08 clarification), 14, 15, 16 and the owner note of 2026-12-11",
            ["generator"] = "Learning.Experiments trader-protocol (Trader.Learning.TraderLearningProtocolWriter)",
            ["inputs"] = new JsonObject
            {
                ["calibration"] = new JsonObject { ["path"] = inputs.CalibrationPath, ["sha256"] = calibration.Sha256, ["domain_fingerprint"] = calibration.DomainFingerprint },
                ["readout_config"] = new JsonObject { ["path"] = inputs.ReadoutConfigPath, ["sha256"] = inputs.ReadoutConfigSha256 },
                ["plasticity_config"] = new JsonObject { ["path"] = inputs.PlasticityConfigPath, ["sha256"] = inputs.PlasticityConfigSha256, ["rule"] = "kc-mbon-three-factor-v1" },
                ["frozen_trader_config"] = new JsonObject { ["path"] = inputs.FrozenTraderConfigPath, ["sha256"] = inputs.FrozenTraderConfigSha256 },
                ["market_data"] = new JsonObject
                {
                    ["directory"] = inputs.MarketDirectory,
                    ["symbol"] = inputs.Symbol,
                    ["interval"] = inputs.Interval,
                    ["note"] = "the same files as the frozen Trader's 2024 replay (Binance public klines); never committed",
                    ["files"] = new JsonArray(inputs.MarketFiles.Select(f => (JsonNode)new JsonObject { ["name"] = f.Name, ["sha256"] = f.Sha256 }).ToArray()),
                },
            },
            ["readout"] = new JsonObject
            {
                ["mixed_compartments"] = TraderLearningProtocol.MixedName(inputs.Options.MixedCompartments),
                ["spike_weight_mV"] = inputs.Options.SpikeWeightMillivolts,
                ["groups"] = "avoid = MBONs of PAM-labelled compartments, approach = MBONs of PPL1-labelled compartments, mixed unused (decisions 6 and 15)",
                ["valence"] = "V = score(approach) - score(avoid); MBON response = membrane change since the trial start + spike_weight x spikes; group score = mean over the group",
            },
            ["trial"] = new JsonObject
            {
                ["steps"] = new JsonArray("reset (weights kept; membrane, current, refractory and eligibility cleared)", "drive every PN root of the state's odour at its calibrated amplitude for drive_steps",
                    "settle without input for settle_steps", "one readout of all 96 MBONs; V over the trial", "train phase only: the reward call for this hour (see reward), before the next trial"),
                ["drive_steps"] = calibration.DriveSteps,
                ["settle_steps"] = calibration.SettleSteps,
                ["amplitude"] = "per odour, from the calibration file (40 mV/ms for all 16)",
            },
            ["tokens"] = new JsonObject
            {
                ["extractor"] = "Trader.Core.MarketFeatureExtractor (the frozen Trader's tokens; past data only)",
                ["trend_window_h"] = s.TrendWindow,
                ["regime_window_h"] = s.RegimeWindow,
                ["warmup_candles"] = s.WarmupCandles,
                ["strong_z"] = s.StrongZ,
                ["flat_z"] = s.FlatZ,
                ["trend_flat_z"] = s.TrendFlatZ,
                ["state_rule"] = "decision 14: state = 3 x return index + trend index (return: StrongDown, Down, Flat, Up, StrongUp; trend: Down, Flat, Up); the volatility token is not used",
                ["states"] = new JsonArray(Enumerable.Range(0, TraderLearningStates.Count).Select(i => (JsonNode)new JsonObject
                {
                    ["state_index"] = i,
                    ["label"] = TraderLearningStates.Label(i),
                    ["odour_id"] = TraderLearningStates.OdourId(calibration, i),
                }).ToArray()),
            },
            ["split"] = new JsonObject
            {
                ["train_from"] = Iso(schedule.Split.TrainFrom),
                ["test_from"] = Iso(schedule.Split.TestFrom),
                ["test_to"] = Iso(schedule.Split.TestTo),
                ["rule"] = "an hour belongs to the half that contains its candle's open time (UTC). The data start on 2024-01-01, so the 745-hour token warm-up makes the first train hour the first hour with tokens; the train half therefore has fewer trials than the 4,368 hours of Jan-Jun in the compute estimate of spec 9.3",
                ["first_train_hour"] = Iso(first?.HourOpen ?? default),
                ["last_train_hour"] = Iso(last?.HourOpen ?? default),
            },
            ["schedule"] = new JsonObject
            {
                ["train_trials"] = schedule.TrainTrials.Count,
                ["rewarded_trials"] = schedule.RewardedTrials,
                ["test_hours"] = schedule.TestSnapshots.Count,
                ["train_schedule_sha256"] = schedule.Sha256(),
                ["train_schedule_hash_format"] = "SHA-256 of the lines 'position,candle index,hour open (UTC),state,reward' (reward in .NET round-trip format R, '-' for none), joined with newlines",
                ["train_state_counts"] = new JsonArray(counts.Select(c => (JsonNode)c).ToArray()),
                ["rare_state_threshold"] = 20,
                ["rare_states"] = new JsonArray(counts.Select((c, i) => (c, i)).Where(x => x.c < 20).Select(x => (JsonNode)TraderLearningStates.Label(x.i)).ToArray()),
            },
            ["reward"] = new JsonObject
            {
                ["formula"] = "r_t = clip(R_{t+1} / (2 sigma24_t), -1, 1); 0 when sigma24_t <= 0",
                ["next_hour_return"] = "R_{t+1} = ln(close / open) of hour t+1 (the hour in which decision t is executed; it closes when decision t+1 is made)",
                ["sigma"] = "sigma24_t = MarketSnapshot.Volatility at the close of hour t (population std of the last 24 hourly close-to-close log returns)",
                ["action_independent"] = "the reward is the state's market outcome; it does not depend on the action (owner clarification 2026-12-08)",
                ["order"] = "per hour: reset (weights kept) -> trial t -> read V and log decision t -> reward r_t -> reset -> trial t+1",
                ["last_train_hour"] = "no reward call: hour t+1 closes in the test half, and no test-half price is used in training",
            },
            ["action_rule"] = new JsonObject
            {
                ["rule"] = "BUY if V > +delta, SELL if V < -delta, otherwise HOLD (spec section 7)",
                ["delta"] = "dead_zone_fraction x (|score(approach)| + |score(avoid)|)",
                ["dead_zone_fraction"] = TraderValenceRule.DefaultDeadZoneFraction,
                ["train_half"] = "plastic flies: the online V of trial t (before reward r_t) gives decision t; the zero-reward fly uses its state table",
                ["test_half"] = "weights frozen after the train half: they are checkpointed (weights.json) and stay in the same session, which gets no further reward call; weights change only on a reward call (L3), and the final weights checksum must equal the trained one. Each of the 15 states is evaluated once (reset before the trial) and its action cached",
            },
            ["trading"] = new JsonObject
            {
                ["initial_cash_usdt"] = 10_000m,
                ["fee_rate"] = 0.001m,
                ["rules"] = "Trader.Core.Backtester and PaperPortfolio, as the frozen Trader: all-in/all-out, decision at the close of hour t executed at the open of hour t+1; each half starts with 10,000 USDT in cash",
            },
            ["conditions"] = new JsonObject
            {
                ["learning"] = "plastic session; train half with r_t after every train trial but the last; weights frozen; 15 test-state trials",
                ["shuffled_reward"] = new JsonObject
                {
                    ["rule"] = "the learning rewards permuted across the rewarded train hours: SplitMix64(seed), Fisher-Yates from the last element down (as in L5); the unrewarded last hour stays unrewarded",
                    ["seeds"] = new JsonArray(ShuffledSeeds.Select(seed => (JsonNode)new JsonObject
                    {
                        ["seed"] = seed,
                        ["rewards_sha256"] = schedule.RewardsSha256(schedule.ShuffledRewards(seed)),
                    }).ToArray()),
                },
                ["zero_reward"] = "the 15 state trials on a fresh plastic session (w0); reward 0 leaves weights bit-identical (L3), so these 15 cached trials stand for a zero-reward fly in both halves (owner note 2026-12-11)",
                ["frozen_fly"] = "the existing frozen Trader strategy (spec 9.3: Trader.Brain.BrainTradingStrategy on the reference domain, modules/trader/config/brain-trader.json, 30 token states), unchanged; each distinct token sequence is evaluated once and replayed. A mushroom-body fly with plasticity off keeps w0, so it equals the zero-reward fly",
                ["random"] = new JsonObject
                {
                    ["rule"] = "Trader.Core.RandomStrategy(seed, trade_probability); the median of the test returns over the seeds",
                    ["trade_probability"] = RandomTradeProbability,
                    ["seeds"] = new JsonArray(RandomSeeds.Select(x => (JsonNode)x).ToArray()),
                },
                ["buy_and_hold"] = "Trader.Core.BuyAndHoldStrategy",
                ["momentum_24h"] = "long if the 24 h log return (MarketSnapshot.TrendReturn) > 0 (BUY), out if < 0 (SELL), else HOLD",
                ["reported_only"] = "Trader.Core.MomentumStrategy (trend token), as shown in the Trader module",
            },
            ["metrics"] = new JsonObject
            {
                ["net_return_percent"] = "(final equity - 10,000) / 10,000 x 100 at the close of the half's last hour",
                ["max_drawdown_percent"] = "Trader.Core.Backtester.MaxDrawdownPercent over the hourly equity",
                ["trades"] = "executed buys + sells",
                ["hourly_sharpe"] = "mean / population std of the hourly equity returns (no annualisation); 0 when the std is 0",
                ["verdict_half"] = "test (Jul-Dec 2024); the train half is reported separately and not used for the verdict",
                ["also_reported"] = "per-state train counts (states with < 20 train trials listed), the learned V and action per state, the action table of every fly",
            },
            ["pass_criteria"] = new JsonArray(
                Criterion("frozen_fly", "test net return of the learning fly > that of the frozen fly"),
                Criterion("zero_reward", "test net return of the learning fly > that of the zero-reward fly"),
                Criterion("shuffled_reward", "test net return of the learning fly > that of every one of the 5 shuffled-reward flies"),
                Criterion("random_median", "test net return of the learning fly > the median test net return of the 20 random strategies")),
            ["verdict"] = "POSITIVE only if all four criteria hold, otherwise NEGATIVE. Beating buy & hold is reported, not required. A positive result is 'this rule on this graph beat its controls in this period', never evidence of market skill.",
            ["execution"] = new JsonObject
            {
                ["instances"] = Instances,
                ["ports"] = new JsonArray(Ports.Select(p => (JsonNode)p).ToArray()),
                ["rule"] = "decision 16: independent brain-service instances on localhost, default limits; one job per instance at a time; jobs in order learning, shuffled 1-5, zero reward, frozen fly",
                ["checkpoint_every_trials"] = CheckpointEvery,
            },
            ["smoke_test"] = new JsonObject
            {
                ["note"] = "gate smoke test of the runner (one instance): the first train_trials train hours of the learning fly, then the 15 test states; not the official result",
                ["train_trials"] = SmokeTrainTrials,
            },
        };
        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true, NewLine = "\n", Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) + "\n";
    }

    private static JsonNode Criterion(string id, string rule) => new JsonObject { ["id"] = id, ["rule"] = rule };
}
