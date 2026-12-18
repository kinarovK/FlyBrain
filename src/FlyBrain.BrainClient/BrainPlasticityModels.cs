using System.Security.Cryptography;
using System.Text.Json.Serialization;

namespace FlyBrain.BrainClient;

// Task 0011 L3/L4: plastic mushroom_body sessions (learning spec section 6 and 8; docs/brain-service-integration.md).

/// <summary>POST /api/v1/brain/sessions/{id}/reset body: <c>reset_weights</c> also sets every plastic weight back to w0.</summary>
public sealed class BrainResetRequest
{
    [JsonPropertyName("reset_weights")] public bool ResetWeights { get; init; }
}

/// <summary>POST /api/v1/brain/sessions/{id}/reward body.</summary>
public sealed class BrainRewardRequest
{
    /// <summary>Reward r in [-1, 1]: positive = reward (PAM compartments), negative = punishment (PPL1 compartments).</summary>
    [JsonPropertyName("value")] public required double Value { get; init; }

    /// <summary>Optional explicit dopamine D_c in [0, 1] per compartment (experiments); null = computed from <see cref="Value"/>.</summary>
    [JsonPropertyName("compartments")] public IReadOnlyDictionary<string, double>? Compartments { get; init; }
}

/// <summary>w/w0 over all plastic KC->MBON pairs of a session.</summary>
public sealed class PlasticWeightSummary
{
    [JsonPropertyName("min_ratio")] public required double MinRatio { get; init; }
    [JsonPropertyName("mean_ratio")] public required double MeanRatio { get; init; }
    [JsonPropertyName("max_ratio")] public required double MaxRatio { get; init; }
    [JsonPropertyName("pairs_below_w0")] public required int PairsBelowW0 { get; init; }
}

/// <summary>Result of one reward call: dopamine per compartment, changed pairs, weight summary and counters.</summary>
public sealed class BrainRewardResult
{
    [JsonPropertyName("session_id")] public required string SessionId { get; init; }
    [JsonPropertyName("value")] public required double Value { get; init; }
    [JsonPropertyName("dopamine")] public required Dictionary<string, double> Dopamine { get; init; }
    [JsonPropertyName("pairs_changed")] public required int PairsChanged { get; init; }
    [JsonPropertyName("sum_abs_dw")] public required double SumAbsDw { get; init; }
    [JsonPropertyName("weights")] public required PlasticWeightSummary Weights { get; init; }
    [JsonPropertyName("weights_sha256")] public required string WeightsSha256 { get; init; }
    [JsonPropertyName("reward_count")] public required int RewardCount { get; init; }
    [JsonPropertyName("trial_count")] public required int TrialCount { get; init; }
    [JsonPropertyName("reward_wall_seconds")] public required double RewardWallSeconds { get; init; }
}

/// <summary>
/// GET/PUT /api/v1/brain/sessions/{id}/plastic-weights: the plastic KC->MBON weights (little-endian float32, base64)
/// with every identity field the service checks on import. Send an exported body back unchanged to import it.
/// </summary>
public sealed class PlasticWeights
{
    public const string FormatName = "flybrain-plastic-weights";

    [JsonPropertyName("format")] public required string Format { get; init; }
    [JsonPropertyName("version")] public required int Version { get; init; }
    [JsonPropertyName("rule")] public required string Rule { get; init; }
    [JsonPropertyName("parameters")] public required Dictionary<string, double> Parameters { get; init; }
    [JsonPropertyName("plasticity_config_version")] public required int PlasticityConfigVersion { get; init; }
    [JsonPropertyName("plasticity_config_sha256")] public required string PlasticityConfigSha256 { get; init; }
    [JsonPropertyName("domain_fingerprint")] public required string DomainFingerprint { get; init; }

    /// <summary>sha256 of the calibration file the service uses, or null without one (always sent, also when null).</summary>
    [JsonPropertyName("calibration_fingerprint")]
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public required string? CalibrationFingerprint { get; init; }

    [JsonPropertyName("pair_count")] public required int PairCount { get; init; }
    [JsonPropertyName("pairs_order")] public required string PairsOrder { get; init; }
    [JsonPropertyName("w0_sha256")] public required string W0Sha256 { get; init; }
    [JsonPropertyName("weights_f32_b64")] public required string WeightsFloat32Base64 { get; init; }
    [JsonPropertyName("weights_sha256")] public required string WeightsSha256 { get; init; }
    [JsonPropertyName("reward_count")] public required int RewardCount { get; init; }
    [JsonPropertyName("trial_count")] public required int TrialCount { get; init; }
    [JsonPropertyName("note")] public string Note { get; init; } = string.Empty;

    /// <summary>The decoded weights, one per plastic pair in <see cref="PairsOrder"/>.</summary>
    public float[] DecodeWeights()
    {
        var bytes = Convert.FromBase64String(WeightsFloat32Base64);
        if (bytes.Length % 4 != 0)
        {
            throw new FormatException("The weight payload is not a whole number of float32 values.");
        }

        var values = new float[bytes.Length / 4];
        for (var index = 0; index < values.Length; index++)
        {
            values[index] = System.Buffers.Binary.BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(index * 4, 4));
        }

        return values;
    }

    /// <summary>True when <see cref="WeightsSha256"/> is the sha256 of the decoded payload.</summary>
    public bool ChecksumMatches() =>
        string.Equals(Convert.ToHexStringLower(SHA256.HashData(Convert.FromBase64String(WeightsFloat32Base64))), WeightsSha256, StringComparison.Ordinal);
}

/// <summary>Result of a weight import (<c>status</c> "imported") or of reset-weights (<c>status</c> "weights_reset").</summary>
public sealed class PlasticWeightsImportResult
{
    [JsonPropertyName("session_id")] public required string SessionId { get; init; }
    [JsonPropertyName("status")] public required string Status { get; init; }
    [JsonPropertyName("weights")] public required PlasticWeightSummary Weights { get; init; }
    [JsonPropertyName("weights_sha256")] public required string WeightsSha256 { get; init; }
    [JsonPropertyName("reward_count")] public required int RewardCount { get; init; }
    [JsonPropertyName("trial_count")] public required int TrialCount { get; init; }
}

/// <summary>w/w0 of one compartment's KC->MBON pairs.</summary>
public sealed class CompartmentWeightSummary
{
    [JsonPropertyName("compartment")] public required string Compartment { get; init; }
    [JsonPropertyName("share_pam")] public required double SharePam { get; init; }
    [JsonPropertyName("share_ppl1")] public required double SharePpl1 { get; init; }
    [JsonPropertyName("pairs")] public required int Pairs { get; init; }
    [JsonPropertyName("mean_ratio")] public required double MeanRatio { get; init; }
    [JsonPropertyName("min_ratio")] public required double MinRatio { get; init; }
    [JsonPropertyName("pairs_below_w0")] public required int PairsBelowW0 { get; init; }
}

/// <summary>GET /api/v1/brain/sessions/{id}/plastic-weights/compartments (task 0011 L4, read-only).</summary>
public sealed class CompartmentWeights
{
    [JsonPropertyName("session_id")] public required string SessionId { get; init; }
    [JsonPropertyName("weights_sha256")] public required string WeightsSha256 { get; init; }
    [JsonPropertyName("reward_count")] public required int RewardCount { get; init; }
    [JsonPropertyName("trial_count")] public required int TrialCount { get; init; }
    [JsonPropertyName("compartments")] public required List<CompartmentWeightSummary> Compartments { get; init; }
}
