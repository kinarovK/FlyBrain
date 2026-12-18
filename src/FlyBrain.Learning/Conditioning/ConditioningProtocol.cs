using System.Security.Cryptography;
using System.Text.Json;
using FlyBrain.Common;

namespace FlyBrain.Learning.Conditioning;

/// <summary>The five conditions of the L5 protocol (learning spec 9.2).</summary>
public enum ConditioningCondition
{
    Learning,
    ShuffledReward,
    ZeroReward,
    PlasticityOff,
    RandomPerturbation,
}

public static class ConditioningConditions
{
    public static IReadOnlyList<ConditioningCondition> All { get; } = Enum.GetValues<ConditioningCondition>();

    /// <summary>The four controls, in protocol order.</summary>
    public static IReadOnlyList<ConditioningCondition> Controls { get; } = All.Skip(1).ToArray();

    public static string Id(this ConditioningCondition condition) => condition switch
    {
        ConditioningCondition.Learning => "learning",
        ConditioningCondition.ShuffledReward => "shuffled_reward",
        ConditioningCondition.ZeroReward => "zero_reward",
        ConditioningCondition.PlasticityOff => "plasticity_off",
        ConditioningCondition.RandomPerturbation => "random_perturbation",
        _ => throw new ArgumentOutOfRangeException(nameof(condition)),
    };

    public static string DisplayName(this ConditioningCondition condition) => condition switch
    {
        ConditioningCondition.Learning => "Learning (A rewarded)",
        ConditioningCondition.ShuffledReward => "Shuffled reward",
        ConditioningCondition.ZeroReward => "Zero reward",
        ConditioningCondition.PlasticityOff => "Plasticity off",
        ConditioningCondition.RandomPerturbation => "Random weight perturbation",
        _ => throw new ArgumentOutOfRangeException(nameof(condition)),
    };

    public static ConditioningCondition Parse(string id)
    {
        foreach (var condition in All)
        {
            if (condition.Id() == id)
            {
                return condition;
            }
        }

        throw new FormatException($"Unknown conditioning condition '{id}'. Known: {string.Join(", ", All.Select(c => c.Id()))}.");
    }

    /// <summary>True when the condition runs on a plastic session.</summary>
    public static bool IsPlastic(this ConditioningCondition condition) => condition != ConditioningCondition.PlasticityOff;
}

/// <summary>
/// The seeded draws of one seed (materialised in protocol.json by scripts/conditioning_protocol.py): odours A and B,
/// the training order (a string of 'A' and 'B'), the training trials that get r = +1 in the shuffled-reward control,
/// and the seed of the random weight perturbation.
/// </summary>
public sealed record ConditioningSeedPlan(
    long Seed,
    string OdourA,
    string OdourB,
    double KcJaccard,
    string TrainingOrder,
    IReadOnlyList<int> ShuffledRewardedTrials,
    long PerturbationSeed,
    bool PreRegistered = true)
{
    public int TrainingTrials => TrainingOrder.Length;

    public string Odour(char role) => role switch
    {
        'A' => OdourA,
        'B' => OdourB,
        _ => throw new ArgumentOutOfRangeException(nameof(role)),
    };

    /// <summary>Checks the draw's shape against the calibration; returns the problems (empty when valid).</summary>
    public IReadOnlyList<string> Validate(LearningCalibration? calibration = null)
    {
        var problems = new List<string>();
        if (OdourA == OdourB) problems.Add($"seed {Seed}: A and B are the same odour");
        var a = TrainingOrder.Count(c => c == 'A');
        var b = TrainingOrder.Count(c => c == 'B');
        if (a + b != TrainingOrder.Length || a != b || a == 0) problems.Add($"seed {Seed}: the training order must hold equally many A and B trials and nothing else");
        if (ShuffledRewardedTrials.Count != a) problems.Add($"seed {Seed}: the shuffled control must reward as many trials as A has ({a})");
        if (ShuffledRewardedTrials.Distinct().Count() != ShuffledRewardedTrials.Count || ShuffledRewardedTrials.Any(i => i < 0 || i >= TrainingOrder.Length))
        {
            problems.Add($"seed {Seed}: shuffled-reward trials must be distinct training-trial indices");
        }

        if (calibration is not null)
        {
            foreach (var odour in new[] { OdourA, OdourB })
            {
                if (calibration.Odours.All(o => o.OdourId != odour)) problems.Add($"seed {Seed}: {odour} is not a calibrated odour");
            }
        }

        return problems;
    }

    /// <summary>
    /// A custom (not pre-registered) plan for the app: any two odours, a training order and shuffled trials drawn with
    /// SplitMix64(seed) (Fisher-Yates). Never part of the official result.
    /// </summary>
    public static ConditioningSeedPlan Custom(long seed, string odourA, string odourB, int trialsPerOdour, LearningCalibration calibration)
    {
        ArgumentNullException.ThrowIfNull(calibration);
        ArgumentOutOfRangeException.ThrowIfLessThan(trialsPerOdour, 1);
        var rng = new SplitMix64(unchecked((ulong)seed));
        var order = Enumerable.Repeat('A', trialsPerOdour).Concat(Enumerable.Repeat('B', trialsPerOdour)).ToArray();
        rng.Shuffle(order);
        var indices = Enumerable.Range(0, 2 * trialsPerOdour).ToArray();
        rng.Shuffle(indices);
        var a = calibration.Odour(odourA).OdourId;
        var b = calibration.Odour(odourB).OdourId;
        return new ConditioningSeedPlan(seed, a, b, a == b ? 1.0 : calibration.Jaccard(a, b), new string(order), indices.Take(trialsPerOdour).Order().ToArray(),
            (long)(rng.Next() >> 33), PreRegistered: false);
    }
}

/// <summary>
/// The pre-registered L5 protocol (<c>modules/learning/experiments/conditioning-v1/protocol.json</c>, written by
/// scripts/conditioning_protocol.py). The runner reads the seeded draws from it; <see cref="Sha256"/> (of the file
/// bytes) is stored with every run, so a changed protocol cannot resume or join an older run.
/// </summary>
public sealed class ConditioningProtocol
{
    public const string FormatName = "flybrain-conditioning-protocol";
    public const string StoreModule = "conditioning";

    private ConditioningProtocol(string path, string sha256, JsonElement root)
    {
        Path = path;
        Sha256 = sha256;
        Id = root.GetProperty("id").GetString()!;
        var inputs = root.GetProperty("inputs");
        CalibrationSha256 = inputs.GetProperty("calibration").GetProperty("sha256").GetString()!;
        DomainFingerprint = inputs.GetProperty("calibration").GetProperty("domain_fingerprint").GetString()!;
        ReadoutConfigSha256 = inputs.GetProperty("readout_config").GetProperty("sha256").GetString()!;
        var readout = root.GetProperty("readout");
        MixedCompartments = readout.GetProperty("mixed_compartments").GetString()!;
        SpikeWeightMillivolts = readout.GetProperty("spike_weight_mV").GetDouble();
        var training = root.GetProperty("phases").GetProperty("training");
        TrainingTrials = training.GetProperty("trials").GetInt32();
        ConditionOrder = root.GetProperty("condition_order").EnumerateArray().Select(e => ConditioningConditions.Parse(e.GetString()!)).ToArray();
        Alpha = root.GetProperty("statistics").GetProperty("alpha").GetDouble();
        Seeds = root.GetProperty("seeds").EnumerateArray().Select(ParseSeed).ToArray();
        var smoke = root.GetProperty("smoke_test");
        SmokeSeeds = smoke.GetProperty("seeds").EnumerateArray().Select(ParseSeed).ToArray();
        SmokeConditions = smoke.GetProperty("conditions").EnumerateArray().Select(e => ConditioningConditions.Parse(e.GetString()!)).ToArray();
        SmokeTrainingTrials = smoke.GetProperty("training_trials").GetInt32();
        PassCriteria = root.GetProperty("pass_criteria").EnumerateArray().Select(e => (e.GetProperty("id").GetString()!, e.GetProperty("rule").GetString()!)).ToArray();
    }

    public string Path { get; }

    /// <summary>sha256 of the file bytes.</summary>
    public string Sha256 { get; }

    public string Id { get; }

    public string CalibrationSha256 { get; }

    public string DomainFingerprint { get; }

    public string ReadoutConfigSha256 { get; }

    public string MixedCompartments { get; }

    public double SpikeWeightMillivolts { get; }

    public int TrainingTrials { get; }

    public IReadOnlyList<ConditioningCondition> ConditionOrder { get; }

    public double Alpha { get; }

    /// <summary>The official seeds (1-12) with their draws.</summary>
    public IReadOnlyList<ConditioningSeedPlan> Seeds { get; }

    /// <summary>Pilot seeds of the gate smoke test (reduced protocol; not the official result).</summary>
    public IReadOnlyList<ConditioningSeedPlan> SmokeSeeds { get; }

    public IReadOnlyList<ConditioningCondition> SmokeConditions { get; }

    public int SmokeTrainingTrials { get; }

    public IReadOnlyList<(string Id, string Rule)> PassCriteria { get; }

    /// <summary>The protocol tag stored in each run's metadata: <c>id@sha256</c>.</summary>
    public string Tag => $"{Id}@{Sha256}";

    public static string DefaultPath(string? repositoryRoot = null) =>
        System.IO.Path.Combine(repositoryRoot ?? RepositoryLocator.FindRoot(AppContext.BaseDirectory), "modules", "learning", "experiments", "conditioning-v1", "protocol.json");

    public static ConditioningProtocol Load(string? path = null)
    {
        path ??= DefaultPath();
        return Parse(File.ReadAllBytes(path), path);
    }

    public static ConditioningProtocol Parse(byte[] bytes, string path)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        using var document = JsonDocument.Parse(bytes);
        var root = document.RootElement;
        if (root.GetProperty("format").GetString() != FormatName || root.GetProperty("version").GetInt32() != 1)
        {
            throw new FormatException($"{path} is not a {FormatName} v1 file.");
        }

        var protocol = new ConditioningProtocol(path, Convert.ToHexStringLower(SHA256.HashData(bytes)), root);
        var problems = protocol.Seeds.Concat(protocol.SmokeSeeds).SelectMany(s => s.Validate()).ToList();
        if (protocol.Seeds.Any(s => s.TrainingTrials != protocol.TrainingTrials)) problems.Add("an official seed's training order does not have phases.training.trials trials");
        if (protocol.SmokeSeeds.Any(s => s.TrainingTrials != protocol.SmokeTrainingTrials)) problems.Add("a smoke seed's training order does not have smoke_test.training_trials trials");
        if (protocol.Seeds.Select(s => s.Seed).Distinct().Count() != protocol.Seeds.Count) problems.Add("seeds repeat");
        if (protocol.ConditionOrder.Count != ConditioningConditions.All.Count || protocol.ConditionOrder[0] != ConditioningCondition.Learning
            || protocol.ConditionOrder.Distinct().Count() != ConditioningConditions.All.Count)
        {
            problems.Add("condition_order must list all five conditions, learning first (the perturbation needs the learning run)");
        }

        return problems.Count == 0 ? protocol : throw new FormatException($"{path}: {string.Join("; ", problems)}.");
    }

    /// <summary>The run id of one seed and condition, e.g. <c>conditioning-v1-s01-learning</c>.</summary>
    public string RunId(long seed, ConditioningCondition condition) => RunId(Id, seed, condition);

    public static string RunId(string protocolId, long seed, ConditioningCondition condition) =>
        $"{protocolId}-s{seed:00}-{condition.Id()}";

    /// <summary>Refuses a calibration or readout that differs from the pre-registered inputs.</summary>
    public void CheckInputs(LearningCalibration calibration, LearningOptions options)
    {
        ArgumentNullException.ThrowIfNull(calibration);
        ArgumentNullException.ThrowIfNull(options);
        var fields = new List<string>();
        if (calibration.Sha256 != CalibrationSha256) fields.Add("calibration sha256");
        if (calibration.DomainFingerprint != DomainFingerprint) fields.Add("domain fingerprint");
        if (LearningRunStore.MixedName(options.MixedCompartments) != MixedCompartments) fields.Add("mixed_compartments");
        if (options.SpikeWeightMillivolts != SpikeWeightMillivolts) fields.Add("spike_weight_mV");
        if (fields.Count > 0)
        {
            throw new LearningFingerprintMismatchException($"The calibration or readout differs from the pre-registered protocol {Id} ({string.Join(", ", fields)}).", fields);
        }
    }

    public ConditioningSeedPlan Seed(long seed) =>
        Seeds.Concat(SmokeSeeds).FirstOrDefault(s => s.Seed == seed) ?? throw new ArgumentOutOfRangeException(nameof(seed), $"Seed {seed} is not in {Id}.");

    private static ConditioningSeedPlan ParseSeed(JsonElement e) => new(
        e.GetProperty("seed").GetInt64(),
        e.GetProperty("odour_a").GetString()!,
        e.GetProperty("odour_b").GetString()!,
        e.GetProperty("kc_jaccard").GetDouble(),
        e.GetProperty("training_order").GetString()!,
        e.GetProperty("shuffled_rewarded_trials").EnumerateArray().Select(i => i.GetInt32()).ToArray(),
        e.GetProperty("perturbation_seed").GetInt64());
}

/// <summary>SplitMix64 (Steele, Lea, Flood 2014): a small, fully specified generator for the seeded perturbation.</summary>
public sealed class SplitMix64(ulong seed)
{
    private ulong _state = seed;

    public ulong Next()
    {
        var z = _state += 0x9E3779B97F4A7C15UL;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }

    /// <summary>Uniform integer in [0, bound) by rejection (no modulo bias).</summary>
    public int NextBelow(int bound)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(bound, 1);
        var limit = ulong.MaxValue - (ulong.MaxValue % (ulong)bound);
        ulong value;
        do
        {
            value = Next();
        }
        while (value >= limit);
        return (int)(value % (ulong)bound);
    }

    /// <summary>Fisher-Yates shuffle (from the last element down).</summary>
    public void Shuffle<T>(T[] items)
    {
        ArgumentNullException.ThrowIfNull(items);
        for (var i = items.Length - 1; i > 0; i--)
        {
            var j = NextBelow(i + 1);
            (items[i], items[j]) = (items[j], items[i]);
        }
    }
}
