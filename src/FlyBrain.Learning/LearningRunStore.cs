using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using FlyBrain.BrainClient;
using FlyBrain.Common;

namespace FlyBrain.Learning;

/// <summary>metadata.json of a learning run: what the weights belong to, the protocol and the counters at the last checkpoint.</summary>
public sealed record LearningRunMetadata
{
    public const string FormatName = "flybrain-learning-run";

    [JsonPropertyName("format")] public string Format { get; init; } = FormatName;
    [JsonPropertyName("version")] public int Version { get; init; } = 1;
    [JsonPropertyName("module")] public required string Module { get; init; }
    [JsonPropertyName("run_id")] public required string RunId { get; init; }
    [JsonPropertyName("protocol")] public required string Protocol { get; init; }
    [JsonPropertyName("seed")] public long? Seed { get; init; }
    [JsonPropertyName("domain_fingerprint")] public required string DomainFingerprint { get; init; }
    [JsonPropertyName("calibration_fingerprint")] public required string? CalibrationFingerprint { get; init; }
    [JsonPropertyName("rule")] public required string Rule { get; init; }
    [JsonPropertyName("parameters")] public required SortedDictionary<string, double> Parameters { get; init; }
    [JsonPropertyName("plasticity_config_version")] public required int PlasticityConfigVersion { get; init; }
    [JsonPropertyName("plasticity_config_sha256")] public required string PlasticityConfigSha256 { get; init; }
    [JsonPropertyName("spike_weight_mV")] public required double SpikeWeightMillivolts { get; init; }
    [JsonPropertyName("mixed_compartments")] public required string MixedCompartments { get; init; }

    /// <summary>Trials recorded in trials.jsonl at the last checkpoint.</summary>
    [JsonPropertyName("trial_count")] public required int TrialCount { get; init; }

    /// <summary>Reward calls behind the stored weights.</summary>
    [JsonPropertyName("reward_count")] public required int RewardCount { get; init; }

    /// <summary>The service's trial counter of the stored weights.</summary>
    [JsonPropertyName("service_trial_count")] public required int ServiceTrialCount { get; init; }

    [JsonPropertyName("weights_sha256")] public required string WeightsSha256 { get; init; }
    [JsonPropertyName("created_utc")] public required DateTimeOffset CreatedUtc { get; init; }
    [JsonPropertyName("updated_utc")] public required DateTimeOffset UpdatedUtc { get; init; }

    internal LearningIdentity Identity => new(DomainFingerprint, CalibrationFingerprint, Rule, Parameters, PlasticityConfigVersion, PlasticityConfigSha256);
}

/// <summary>One line of trials.jsonl.</summary>
public sealed record LearningTrialRecord
{
    [JsonPropertyName("trial_index")] public required int TrialIndex { get; init; }
    [JsonPropertyName("odour_id")] public required string OdourId { get; init; }
    [JsonPropertyName("phase")] public string? Phase { get; init; }
    [JsonPropertyName("approach")] public required double Approach { get; init; }
    [JsonPropertyName("avoid")] public required double Avoid { get; init; }
    [JsonPropertyName("valence")] public required double Valence { get; init; }
    [JsonPropertyName("approach_spikes")] public required int ApproachSpikes { get; init; }
    [JsonPropertyName("avoid_spikes")] public required int AvoidSpikes { get; init; }

    /// <summary>Mean MBON response per compartment (score units).</summary>
    [JsonPropertyName("compartments")] public required SortedDictionary<string, double> Compartments { get; init; }

    /// <summary>The reward applied after this trial, or null for no reward call.</summary>
    [JsonPropertyName("reward")] public double? Reward { get; init; }
    [JsonPropertyName("pairs_changed")] public int? PairsChanged { get; init; }

    /// <summary>Weights checksum after this trial's reward call (null without one).</summary>
    [JsonPropertyName("weights_sha256")] public string? WeightsSha256 { get; init; }
    [JsonPropertyName("utc")] public required DateTimeOffset Utc { get; init; }

    /// <summary>The record of <paramref name="trial"/> and the reward applied after it (if any).</summary>
    public static LearningTrialRecord Create(int index, LearningTrialResult trial, string? phase = null, BrainRewardResult? reward = null)
    {
        ArgumentNullException.ThrowIfNull(trial);
        return new LearningTrialRecord
        {
            TrialIndex = index,
            OdourId = trial.OdourId,
            Phase = phase,
            Approach = trial.Response.Approach,
            Avoid = trial.Response.Avoid,
            Valence = trial.Response.Valence,
            ApproachSpikes = trial.Response.ApproachSpikes,
            AvoidSpikes = trial.Response.AvoidSpikes,
            Compartments = new SortedDictionary<string, double>(trial.Response.Compartments.ToDictionary(c => c.Compartment, c => c.Score), StringComparer.Ordinal),
            Reward = reward?.Value,
            PairsChanged = reward?.PairsChanged,
            WeightsSha256 = reward?.WeightsSha256,
            Utc = DateTimeOffset.UtcNow,
        };
    }
}

/// <summary>
/// Local learned state (never committed): <c>data/learning/&lt;module&gt;/&lt;run-id&gt;/</c> with
/// <c>metadata.json</c> (fingerprints of domain, calibration and plasticity config, rule parameters, protocol, seed,
/// counters, timestamps), <c>weights.json</c> (the service's export body, checksummed) and <c>trials.jsonl</c> (one
/// line per trial). <see cref="LearningRun.CheckpointAsync"/> writes weights and metadata together; a resume restores
/// the checkpoint and drops trial lines written after it. A resume is refused when any fingerprint differs.
/// </summary>
public sealed class LearningRunStore
{
    public const string MetadataFile = "metadata.json";
    public const string WeightsFile = "weights.json";
    public const string TrialsFile = "trials.jsonl";

    internal static readonly JsonSerializerOptions Json = new() { WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.Never };
    internal static readonly JsonSerializerOptions JsonLine = new() { WriteIndented = false, DefaultIgnoreCondition = JsonIgnoreCondition.Never };
    private static readonly Regex Name = new("^[A-Za-z0-9][A-Za-z0-9._-]{0,99}$", RegexOptions.CultureInvariant);

    public LearningRunStore(string? root = null)
    {
        Root = root ?? DefaultRoot();
    }

    public string Root { get; }

    /// <summary><c>data/learning</c> of the repository (git-ignored).</summary>
    public static string DefaultRoot(string? repositoryRoot = null) =>
        Path.Combine(repositoryRoot ?? RepositoryLocator.FindRoot(AppContext.BaseDirectory), "data", "learning");

    public string RunDirectory(string module, string runId)
    {
        Validate(module, nameof(module));
        Validate(runId, nameof(runId));
        return Path.Combine(Root, module, runId);
    }

    public bool Exists(string module, string runId) => File.Exists(Path.Combine(RunDirectory(module, runId), MetadataFile));

    /// <summary>Starts a new run for <paramref name="session"/>'s current weights; the run directory must not hold a run yet.</summary>
    public async Task<LearningRun> CreateAsync(string module, string runId, string protocol, long? seed, LearningSession session, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(protocol);
        ArgumentNullException.ThrowIfNull(session);
        var directory = RunDirectory(module, runId);
        if (Exists(module, runId))
        {
            throw new IOException($"Learning run {module}/{runId} already exists; resume it or choose another run id.");
        }

        Directory.CreateDirectory(directory);
        var now = DateTimeOffset.UtcNow;
        var identity = session.Identity;
        var metadata = new LearningRunMetadata
        {
            Module = module,
            RunId = runId,
            Protocol = protocol,
            Seed = seed,
            DomainFingerprint = identity.DomainFingerprint,
            CalibrationFingerprint = identity.CalibrationFingerprint,
            Rule = identity.Rule,
            Parameters = new SortedDictionary<string, double>(identity.Parameters.ToDictionary(p => p.Key, p => p.Value), StringComparer.Ordinal),
            PlasticityConfigVersion = identity.PlasticityConfigVersion,
            PlasticityConfigSha256 = identity.PlasticityConfigSha256,
            SpikeWeightMillivolts = session.Readout.Options.SpikeWeightMillivolts,
            MixedCompartments = MixedName(session.Readout.Options.MixedCompartments),
            TrialCount = 0,
            RewardCount = 0,
            ServiceTrialCount = 0,
            WeightsSha256 = string.Empty,
            CreatedUtc = now,
            UpdatedUtc = now,
        };
        await File.WriteAllTextAsync(Path.Combine(directory, TrialsFile), string.Empty, cancellationToken);
        var run = new LearningRun(directory, metadata, []);
        await run.CheckpointAsync(session, cancellationToken);
        return run;
    }

    /// <summary>
    /// Opens run <paramref name="runId"/> and restores its weights into <paramref name="session"/>. Refused with
    /// <see cref="LearningFingerprintMismatchException"/> when the domain, calibration, plasticity config, rule,
    /// readout settings (or a given protocol/seed) differ, or when the weights file does not match its checksum.
    /// </summary>
    public async Task<LearningRun> ResumeAsync(string module, string runId, LearningSession session, string? protocol = null, long? seed = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        var directory = RunDirectory(module, runId);
        if (!Exists(module, runId))
        {
            throw new FileNotFoundException($"Learning run {module}/{runId} does not exist.", Path.Combine(directory, MetadataFile));
        }

        var metadata = JsonSerializer.Deserialize<LearningRunMetadata>(await File.ReadAllBytesAsync(Path.Combine(directory, MetadataFile), cancellationToken), Json)
            ?? throw new InvalidDataException("Empty metadata.json.");
        if (metadata.Format != LearningRunMetadata.FormatName || metadata.Version != 1 || metadata.Module != module || metadata.RunId != runId)
        {
            throw new InvalidDataException($"{directory} does not hold a {LearningRunMetadata.FormatName} v1 run {module}/{runId}.");
        }

        var fields = metadata.Identity.Differences(session.Identity).ToList();
        if (metadata.SpikeWeightMillivolts != session.Readout.Options.SpikeWeightMillivolts) fields.Add("spike_weight_mV");
        if (metadata.MixedCompartments != MixedName(session.Readout.Options.MixedCompartments)) fields.Add("mixed_compartments");
        if (protocol is not null && metadata.Protocol != protocol) fields.Add("protocol");
        if (seed is not null && metadata.Seed != seed) fields.Add("seed");
        PlasticWeights? weights = null;
        if (session.IsPlastic && !metadata.Identity.IsFrozen)
        {
            weights = JsonSerializer.Deserialize<PlasticWeights>(await File.ReadAllBytesAsync(Path.Combine(directory, WeightsFile), cancellationToken))
                ?? throw new InvalidDataException("Empty weights.json.");
            if (!weights.ChecksumMatches() || weights.WeightsSha256 != metadata.WeightsSha256) fields.Add("weights_sha256");
            fields.AddRange(LearningIdentity.From(weights).Differences(metadata.Identity).Select(field => "weights." + field));
        }

        if (fields.Count > 0)
        {
            throw new LearningFingerprintMismatchException($"Learning run {module}/{runId} cannot be resumed here: {string.Join(", ", fields.Distinct())} differ.", fields.Distinct().ToArray());
        }

        if (weights is not null)
        {
            await session.RestoreAsync(weights, cancellationToken);
        }
        var trials = ReadTrials(Path.Combine(directory, TrialsFile));
        if (trials.Count > metadata.TrialCount)
        {
            // Trials after the last checkpoint belong to weights that were not saved: drop them.
            trials = trials.Take(metadata.TrialCount).ToList();
            await File.WriteAllLinesAsync(Path.Combine(directory, TrialsFile), trials.Select(t => JsonSerializer.Serialize(t, JsonLine)), new UTF8Encoding(false), cancellationToken);
        }
        else if (trials.Count < metadata.TrialCount)
        {
            throw new InvalidDataException($"trials.jsonl of {module}/{runId} has {trials.Count} trials, metadata.json expects {metadata.TrialCount}.");
        }

        return new LearningRun(directory, metadata, trials);
    }

    /// <summary>Reads a run without a session: its metadata and the trials up to the last checkpoint.</summary>
    public async Task<(LearningRunMetadata Metadata, IReadOnlyList<LearningTrialRecord> Trials)> ReadAsync(string module, string runId, CancellationToken cancellationToken = default)
    {
        var directory = RunDirectory(module, runId);
        var metadata = JsonSerializer.Deserialize<LearningRunMetadata>(await File.ReadAllBytesAsync(Path.Combine(directory, MetadataFile), cancellationToken), Json)
            ?? throw new InvalidDataException("Empty metadata.json.");
        return (metadata, ReadTrials(Path.Combine(directory, TrialsFile)).Take(metadata.TrialCount).ToArray());
    }

    /// <summary>The checkpointed weights of a run (checksum and metadata checked).</summary>
    public async Task<PlasticWeights> ReadWeightsAsync(string module, string runId, CancellationToken cancellationToken = default)
    {
        var (metadata, _) = await ReadAsync(module, runId, cancellationToken);
        var weights = JsonSerializer.Deserialize<PlasticWeights>(await File.ReadAllBytesAsync(Path.Combine(RunDirectory(module, runId), WeightsFile), cancellationToken))
            ?? throw new InvalidDataException("Empty weights.json.");
        if (!weights.ChecksumMatches() || weights.WeightsSha256 != metadata.WeightsSha256)
        {
            throw new InvalidDataException($"weights.json of {module}/{runId} does not match its checksum or metadata.json.");
        }

        return weights;
    }

    internal static List<LearningTrialRecord> ReadTrials(string path) =>
        File.Exists(path)
            ? File.ReadLines(path).Where(line => line.Length > 0).Select(line => JsonSerializer.Deserialize<LearningTrialRecord>(line, JsonLine)!).ToList()
            : [];

    internal static string MixedName(MixedCompartmentPolicy policy) => policy == MixedCompartmentPolicy.Unused ? "unused" : "measured_shares";

    private static void Validate(string name, string parameter)
    {
        if (name is null || !Name.IsMatch(name))
        {
            throw new ArgumentException("Use 1-100 characters: letters, digits, '.', '_' or '-' (first a letter or digit).", parameter);
        }
    }
}

/// <summary>An open learning run: append trials, checkpoint weights and counters.</summary>
public sealed class LearningRun
{
    private readonly List<LearningTrialRecord> _trials;

    internal LearningRun(string directory, LearningRunMetadata metadata, List<LearningTrialRecord> trials)
    {
        Directory = directory;
        Metadata = metadata;
        _trials = trials;
    }

    public string Directory { get; }

    /// <summary>The metadata of the last checkpoint.</summary>
    public LearningRunMetadata Metadata { get; private set; }

    public IReadOnlyList<LearningTrialRecord> Trials => _trials;

    /// <summary>Appends one trial (and the reward applied after it, if any) to trials.jsonl.</summary>
    public async Task<LearningTrialRecord> RecordTrialAsync(LearningTrialResult trial, string? phase = null, BrainRewardResult? reward = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(trial);
        var record = LearningTrialRecord.Create(_trials.Count, trial, phase, reward);
        await File.AppendAllTextAsync(Path.Combine(Directory, LearningRunStore.TrialsFile), JsonSerializer.Serialize(record, LearningRunStore.JsonLine) + "\n", new UTF8Encoding(false), cancellationToken);
        _trials.Add(record);
        return record;
    }

    /// <summary>Exports the session's weights into weights.json and updates metadata.json (both written atomically).</summary>
    public async Task<LearningRunMetadata> CheckpointAsync(LearningSession session, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        var differences = Metadata.Identity.Differences(session.Identity);
        if (differences.Count > 0)
        {
            throw new LearningFingerprintMismatchException($"The session does not belong to this run ({string.Join(", ", differences)}).", differences);
        }

        if (session.IsPlastic)
        {
            var weights = await session.SnapshotAsync(cancellationToken);
            await WriteAtomicAsync(Path.Combine(Directory, LearningRunStore.WeightsFile), JsonSerializer.SerializeToUtf8Bytes(weights, LearningRunStore.Json), cancellationToken);
            Metadata = Metadata with
            {
                TrialCount = _trials.Count,
                RewardCount = weights.RewardCount,
                ServiceTrialCount = weights.TrialCount,
                WeightsSha256 = weights.WeightsSha256,
                UpdatedUtc = DateTimeOffset.UtcNow,
            };
        }
        else
        {
            // A frozen session has no plastic weights: no weights.json, an empty checksum.
            Metadata = Metadata with { TrialCount = _trials.Count, RewardCount = 0, ServiceTrialCount = session.ServiceTrialCount, WeightsSha256 = string.Empty, UpdatedUtc = DateTimeOffset.UtcNow };
        }

        await WriteAtomicAsync(Path.Combine(Directory, LearningRunStore.MetadataFile), JsonSerializer.SerializeToUtf8Bytes(Metadata, LearningRunStore.Json), cancellationToken);
        return Metadata;
    }

    /// <summary>The run's learning curve (per-odour valence over trials).</summary>
    public LearningCurve Curve() => LearningCurve.FromRecords(_trials);

    private static async Task WriteAtomicAsync(string path, byte[] bytes, CancellationToken cancellationToken)
    {
        var temporary = path + ".tmp";
        await File.WriteAllBytesAsync(temporary, bytes, cancellationToken);
        File.Move(temporary, path, overwrite: true);
    }
}
