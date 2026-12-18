using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using FlyBrain.BrainClient;
using FlyBrain.Visualization.Recording;

namespace FlyBrain.Learning.Conditioning;

/// <summary>How the random-perturbation control matched the learning run (conditioning.json "perturbation").</summary>
public sealed record ConditioningPerturbationInfo
{
    [JsonPropertyName("learning_run_id")] public required string LearningRunId { get; init; }
    [JsonPropertyName("learning_weights_sha256")] public required string LearningWeightsSha256 { get; init; }
    [JsonPropertyName("perturbation_seed")] public required long PerturbationSeed { get; init; }
    [JsonPropertyName("target_sum_abs_dw")] public required double TargetSumAbsDw { get; init; }
    [JsonPropertyName("realized_sum_abs_dw")] public required double RealizedSumAbsDw { get; init; }
    [JsonPropertyName("pairs_depressed")] public required int PairsDepressed { get; init; }
    [JsonPropertyName("learning_pairs_depressed")] public required int LearningPairsDepressed { get; init; }
    [JsonPropertyName("weights_sha256")] public required string WeightsSha256 { get; init; }
}

/// <summary>conditioning.json of a run directory: which seed, condition and protocol, weight checksums, timings.</summary>
public sealed record ConditioningRunInfo
{
    public const string FileName = "conditioning.json";
    public const string FormatName = "flybrain-conditioning-run";

    [JsonPropertyName("format")] public string Format { get; init; } = FormatName;
    [JsonPropertyName("version")] public int Version { get; init; } = 1;
    [JsonPropertyName("protocol_id")] public required string ProtocolId { get; init; }
    [JsonPropertyName("protocol_sha256")] public required string ProtocolSha256 { get; init; }
    [JsonPropertyName("run_id")] public required string RunId { get; init; }
    [JsonPropertyName("seed")] public required long Seed { get; init; }
    [JsonPropertyName("condition")] public required string Condition { get; init; }
    [JsonPropertyName("pre_registered")] public required bool PreRegistered { get; init; }
    [JsonPropertyName("odour_a")] public required string OdourA { get; init; }
    [JsonPropertyName("odour_b")] public required string OdourB { get; init; }
    [JsonPropertyName("training_order")] public required string TrainingOrder { get; init; }
    [JsonPropertyName("plastic")] public required bool Plastic { get; init; }
    [JsonPropertyName("session_id")] public string? SessionId { get; init; }
    [JsonPropertyName("step_count")] public required int StepCount { get; init; }
    [JsonPropertyName("trial_count")] public required int TrialCount { get; init; }
    [JsonPropertyName("reward_calls")] public int RewardCalls { get; init; }

    /// <summary>Weights at the start (w0 of a fresh plastic session); empty for a frozen session.</summary>
    [JsonPropertyName("initial_weights_sha256")] public required string InitialWeightsSha256 { get; init; }
    [JsonPropertyName("final_weights_sha256")] public string? FinalWeightsSha256 { get; init; }

    /// <summary>Every recorded weight checksum (after each reward call and at the end) equals the initial one.</summary>
    [JsonPropertyName("weights_bit_identical")] public bool? WeightsBitIdentical { get; init; }
    [JsonPropertyName("perturbation")] public ConditioningPerturbationInfo? Perturbation { get; init; }
    [JsonPropertyName("completed")] public bool Completed { get; init; }
    [JsonPropertyName("started_utc")] public required DateTimeOffset StartedUtc { get; init; }
    [JsonPropertyName("completed_utc")] public DateTimeOffset? CompletedUtc { get; init; }

    /// <summary>Wall time spent in this run's steps (all resumed segments).</summary>
    [JsonPropertyName("active_seconds")] public double ActiveSeconds { get; init; }

    /// <summary>Engine time of the simulated steps (service measurement).</summary>
    [JsonPropertyName("engine_seconds")] public double EngineSeconds { get; init; }
    [JsonPropertyName("di")] public double? DiscriminationIndex { get; init; }

    internal static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
}

/// <summary>What one step did.</summary>
public sealed record ConditioningStepResult(ConditioningStep Step, LearningTrialResult? Trial, BrainRewardResult? Reward, LearningTrialRecord? Record, WeightPerturbation? Perturbation);

/// <summary>Inputs of one conditioning run.</summary>
public sealed record ConditioningRunRequest
{
    public required IBrainServiceClient Client { get; init; }
    public required LearningCalibration Calibration { get; init; }
    public required LearningOptions Options { get; init; }
    public required ConditioningSeedPlan Plan { get; init; }
    public required ConditioningCondition Condition { get; init; }
    public required string ProtocolId { get; init; }
    public required string ProtocolSha256 { get; init; }

    /// <summary>Run directory name; defaults to <c>&lt;protocol&gt;-s&lt;seed&gt;-&lt;condition&gt;</c>.</summary>
    public string? RunId { get; init; }

    /// <summary>With a store the run is written to data/learning/conditioning/&lt;run-id&gt;/ and resumes from it.</summary>
    public LearningRunStore? Store { get; init; }

    /// <summary>The learning run's final weights of the same seed (required for the random-perturbation control).</summary>
    public Func<CancellationToken, Task<(string RunId, PlasticWeights Weights)>>? LearnedWeights { get; init; }

    public IActivityRecorder? Recorder { get; init; }

    internal string EffectiveRunId => RunId ?? ConditioningProtocol.RunId(ProtocolId, Plan.Seed, Condition);
}

/// <summary>
/// One seed and condition of the L5 protocol, step by step (<see cref="StepAsync"/>) or to the end
/// (<see cref="RunAsync"/>). A step is a trial of A or B (reset keeping weights, calibrated drive and settle, MBON
/// readout) with its reward call, or the perturbation import. With a <see cref="LearningRunStore"/> every step is
/// recorded and checkpointed, so an interrupted run resumes at its next step; a completed run is read back without a
/// brain session.
/// </summary>
public sealed class ConditioningRun : IAsyncDisposable
{
    private readonly ConditioningRunRequest _request;
    private readonly List<LearningTrialRecord> _memoryRecords = [];
    private readonly LearningRun? _storedRun;
    private readonly IReadOnlyList<LearningTrialRecord>? _completedRecords;
    private ConditioningRunInfo _info;

    private ConditioningRun(ConditioningRunRequest request, LearningSession? session, LearningRun? storedRun, ConditioningRunInfo info, int nextStep, IReadOnlyList<LearningTrialRecord>? completedRecords)
    {
        _request = request;
        Session = session;
        _storedRun = storedRun;
        _info = info;
        NextStepIndex = nextStep;
        _completedRecords = completedRecords;
        Steps = ConditioningSchedule.Build(request.Plan, request.Condition);
    }

    public ConditioningSeedPlan Plan => _request.Plan;

    public ConditioningCondition Condition => _request.Condition;

    public string RunId => _request.EffectiveRunId;

    public IReadOnlyList<ConditioningStep> Steps { get; }

    public int NextStepIndex { get; private set; }

    public bool IsComplete => NextStepIndex >= Steps.Count;

    public ConditioningStep? NextStep => IsComplete ? null : Steps[NextStepIndex];

    /// <summary>The brain session; null for a run completed earlier (read from the store) or after disposal.</summary>
    public LearningSession? Session { get; private set; }

    public ConditioningRunInfo Info => _info;

    /// <summary>Trial records so far (from the store when there is one).</summary>
    public IReadOnlyList<LearningTrialRecord> Records => _completedRecords ?? _storedRun?.Trials ?? _memoryRecords;

    /// <summary>Pre/post values and DI once both tests have run.</summary>
    public ConditioningOutcome? Outcome => ConditioningOutcome.FromRecords(Records, Plan.OdourA, Plan.OdourB);

    public string? Directory => _request.Store?.RunDirectory(ConditioningProtocol.StoreModule, RunId);

    /// <summary>Opens (or resumes, or reads back) the run.</summary>
    public static async Task<ConditioningRun> OpenAsync(ConditioningRunRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var problems = request.Plan.Validate(request.Calibration);
        if (problems.Count > 0)
        {
            throw new ArgumentException(string.Join("; ", problems), nameof(request));
        }

        if (request.Condition == ConditioningCondition.RandomPerturbation && request.LearnedWeights is null)
        {
            throw new ArgumentException("The random-perturbation control needs the learning run's weights of the same seed.", nameof(request));
        }

        var store = request.Store;
        var runId = request.EffectiveRunId;
        var tag = $"{request.ProtocolId}@{request.ProtocolSha256}";
        var steps = ConditioningSchedule.Build(request.Plan, request.Condition);
        if (store is not null && store.Exists(ConditioningProtocol.StoreModule, runId))
        {
            var info = await ReadInfoAsync(store, runId, cancellationToken);
            if (info.ProtocolSha256 != request.ProtocolSha256 || info.ProtocolId != request.ProtocolId || info.Seed != request.Plan.Seed || info.Condition != request.Condition.Id())
            {
                throw new LearningFingerprintMismatchException($"Run {runId} belongs to another protocol, seed or condition.", ["protocol"]);
            }

            if (info.Completed)
            {
                var (_, trials) = await store.ReadAsync(ConditioningProtocol.StoreModule, runId, cancellationToken);
                return new ConditioningRun(request, null, null, info, steps.Count, trials);
            }

            var resumedSession = await OpenSessionAsync(request, cancellationToken);
            try
            {
                var run = await store.ResumeAsync(ConditioningProtocol.StoreModule, runId, resumedSession, tag, request.Plan.Seed, cancellationToken);
                var perturbed = info.Perturbation is { } p && p.WeightsSha256 == run.Metadata.WeightsSha256;
                var next = 0;
                var consumed = 0;
                foreach (var step in steps)
                {
                    if (step.Kind == ConditioningStepKind.Trial ? consumed < run.Trials.Count : perturbed)
                    {
                        consumed += step.Kind == ConditioningStepKind.Trial ? 1 : 0;
                        next++;
                        continue;
                    }

                    break;
                }

                if (consumed != run.Trials.Count)
                {
                    throw new InvalidDataException($"Run {runId}: {run.Trials.Count} stored trials do not fit the schedule.");
                }

                return new ConditioningRun(request, resumedSession, run, info with { SessionId = resumedSession.SessionId }, next, null);
            }
            catch
            {
                await resumedSession.DisposeAsync();
                throw;
            }
        }

        var session = await OpenSessionAsync(request, cancellationToken);
        try
        {
            var initial = session.IsPlastic ? (await session.SnapshotAsync(cancellationToken)).WeightsSha256 : string.Empty;
            var info = new ConditioningRunInfo
            {
                ProtocolId = request.ProtocolId, ProtocolSha256 = request.ProtocolSha256, RunId = runId, Seed = request.Plan.Seed, Condition = request.Condition.Id(),
                PreRegistered = request.Plan.PreRegistered, OdourA = request.Plan.OdourA, OdourB = request.Plan.OdourB, TrainingOrder = request.Plan.TrainingOrder,
                Plastic = session.IsPlastic, SessionId = session.SessionId, StepCount = steps.Count, TrialCount = steps.Count(s => s.Kind == ConditioningStepKind.Trial),
                InitialWeightsSha256 = initial, StartedUtc = DateTimeOffset.UtcNow,
            };
            LearningRun? stored = null;
            if (store is not null)
            {
                stored = await store.CreateAsync(ConditioningProtocol.StoreModule, runId, tag, request.Plan.Seed, session, cancellationToken);
                await WriteInfoAsync(stored.Directory, info, cancellationToken);
            }

            return new ConditioningRun(request, session, stored, info, 0, null);
        }
        catch
        {
            await session.DisposeAsync();
            throw;
        }
    }

    /// <summary>Runs the next step; null when the run is complete.</summary>
    public async Task<ConditioningStepResult?> StepAsync(CancellationToken cancellationToken = default)
    {
        if (IsComplete)
        {
            return null;
        }

        var session = Session ?? throw new ObjectDisposedException(nameof(ConditioningRun));
        var stopwatch = Stopwatch.StartNew();
        var step = Steps[NextStepIndex];
        ConditioningStepResult result;
        var engine = 0.0;
        if (step.Kind == ConditioningStepKind.Perturb)
        {
            var perturbation = await PerturbAsync(session, cancellationToken);
            result = new ConditioningStepResult(step, null, null, null, perturbation);
        }
        else
        {
            var trial = await session.TrialAsync(step.OdourId!, cancellationToken);
            engine = trial.EngineWallSeconds;
            BrainRewardResult? reward = null;
            if (step.Reward is { } value)
            {
                reward = await session.RewardAsync(value, cancellationToken);
            }

            LearningTrialRecord record;
            if (_storedRun is not null)
            {
                record = await _storedRun.RecordTrialAsync(trial, step.Phase, reward, cancellationToken);
            }
            else
            {
                record = LearningTrialRecord.Create(_memoryRecords.Count, trial, step.Phase, reward);
                _memoryRecords.Add(record);
            }

            result = new ConditioningStepResult(step, trial, reward, record, null);
        }

        NextStepIndex++;
        _info = _info with
        {
            ActiveSeconds = _info.ActiveSeconds + stopwatch.Elapsed.TotalSeconds,
            EngineSeconds = _info.EngineSeconds + engine,
            RewardCalls = _info.RewardCalls + (result.Reward is null ? 0 : 1),
        };
        if (IsComplete)
        {
            var final = session.IsPlastic ? (await session.SnapshotAsync(cancellationToken)).WeightsSha256 : string.Empty;
            var checksums = Records.Select(r => r.WeightsSha256).Where(sha => sha is not null).Append(final);
            _info = _info with
            {
                FinalWeightsSha256 = final,
                WeightsBitIdentical = session.IsPlastic ? checksums.All(sha => sha == _info.InitialWeightsSha256) : null,
                Completed = true,
                CompletedUtc = DateTimeOffset.UtcNow,
                DiscriminationIndex = Outcome?.DiscriminationIndex,
            };
        }

        if (_storedRun is not null)
        {
            await _storedRun.CheckpointAsync(session, cancellationToken);
            await WriteInfoAsync(_storedRun.Directory, _info, cancellationToken);
        }

        return result;
    }

    /// <summary>Runs every remaining step; returns the outcome.</summary>
    public async Task<ConditioningOutcome> RunAsync(IProgress<ConditioningStepResult>? progress = null, CancellationToken cancellationToken = default)
    {
        while (await StepAsync(cancellationToken) is { } result)
        {
            progress?.Report(result);
        }

        return Outcome ?? throw new InvalidOperationException("The run completed without pre- and post-tests.");
    }

    /// <summary>The session's current weights (plastic runs with a live session only).</summary>
    public Task<PlasticWeights> SnapshotAsync(CancellationToken cancellationToken = default) =>
        (Session ?? throw new InvalidOperationException("The run has no live session.")).SnapshotAsync(cancellationToken);

    public async ValueTask DisposeAsync()
    {
        if (Session is { } session)
        {
            Session = null;
            await session.DisposeAsync();
        }
    }

    public static async Task<ConditioningRunInfo> ReadInfoAsync(LearningRunStore store, string runId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        var path = Path.Combine(store.RunDirectory(ConditioningProtocol.StoreModule, runId), ConditioningRunInfo.FileName);
        var info = JsonSerializer.Deserialize<ConditioningRunInfo>(await File.ReadAllBytesAsync(path, cancellationToken), ConditioningRunInfo.Json)
            ?? throw new InvalidDataException($"Empty {path}.");
        return info.Format == ConditioningRunInfo.FormatName && info.Version == 1 ? info : throw new InvalidDataException($"{path} is not a {ConditioningRunInfo.FormatName} v1 file.");
    }

    private static Task<LearningSession> OpenSessionAsync(ConditioningRunRequest request, CancellationToken cancellationToken) =>
        request.Condition.IsPlastic()
            ? LearningSession.OpenAsync(request.Client, request.Calibration, request.Options, request.Recorder, cancellationToken)
            : LearningSession.OpenFrozenAsync(request.Client, request.Calibration, request.Options, request.Recorder, cancellationToken);

    private async Task<WeightPerturbation> PerturbAsync(LearningSession session, CancellationToken cancellationToken)
    {
        var current = await session.SnapshotAsync(cancellationToken);
        if (current.RewardCount != 0 || current.WeightsSha256 != _info.InitialWeightsSha256)
        {
            throw new InvalidOperationException("The perturbation must start from w0 (no reward before it).");
        }

        var (learningRunId, learned) = await _request.LearnedWeights!(cancellationToken);
        var differences = session.Identity.Differences(LearningIdentity.From(learned));
        if (differences.Count > 0 || !learned.ChecksumMatches())
        {
            throw new LearningFingerprintMismatchException($"The learning run's weights do not belong to this session ({string.Join(", ", differences.DefaultIfEmpty("checksum"))}).", differences);
        }

        var perturbation = WeightPerturbation.Build(current.DecodeWeights(), learned.DecodeWeights(), Plan.PerturbationSeed);
        var weights = perturbation.ToPlasticWeights(current);
        var imported = await session.RestoreAsync(weights, cancellationToken);
        if (imported.WeightsSha256 != weights.WeightsSha256)
        {
            throw new InvalidOperationException("The service did not keep the perturbed weights.");
        }

        _info = _info with
        {
            Perturbation = new ConditioningPerturbationInfo
            {
                LearningRunId = learningRunId, LearningWeightsSha256 = learned.WeightsSha256, PerturbationSeed = Plan.PerturbationSeed,
                TargetSumAbsDw = perturbation.TargetSumAbsDw, RealizedSumAbsDw = perturbation.RealizedSumAbsDw,
                PairsDepressed = perturbation.PairsDepressed, LearningPairsDepressed = perturbation.LearningPairsDepressed, WeightsSha256 = weights.WeightsSha256,
            },
        };
        return perturbation;
    }

    private static async Task WriteInfoAsync(string directory, ConditioningRunInfo info, CancellationToken cancellationToken)
    {
        var path = Path.Combine(directory, ConditioningRunInfo.FileName);
        await File.WriteAllBytesAsync(path + ".tmp", JsonSerializer.SerializeToUtf8Bytes(info, ConditioningRunInfo.Json), cancellationToken);
        File.Move(path + ".tmp", path, overwrite: true);
    }
}

/// <summary>
/// The whole protocol (console runner and gate smoke test): every seed, every condition in protocol order, each run
/// in <c>data/learning/conditioning/&lt;run-id&gt;/</c>. Completed runs are skipped, interrupted ones resumed. Runs
/// one session at a time (decision 15).
/// </summary>
public sealed class ConditioningExperiment(IBrainServiceClient client, LearningCalibration calibration, LearningOptions options, ConditioningProtocol protocol, LearningRunStore store)
{
    public async Task<IReadOnlyList<ConditioningRunInfo>> RunAsync(
        IEnumerable<ConditioningSeedPlan> seeds,
        IEnumerable<ConditioningCondition> conditions,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        protocol.CheckInputs(calibration, options);
        var ordered = protocol.ConditionOrder.Where(conditions.ToHashSet().Contains).ToArray();
        var results = new List<ConditioningRunInfo>();
        foreach (var plan in seeds)
        {
            foreach (var condition in ordered)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var request = new ConditioningRunRequest
                {
                    Client = client, Calibration = calibration, Options = options, Plan = plan, Condition = condition,
                    ProtocolId = protocol.Id, ProtocolSha256 = protocol.Sha256, Store = store,
                    LearnedWeights = condition == ConditioningCondition.RandomPerturbation ? ct => LearnedAsync(plan, ct) : null,
                };
                await using var run = await ConditioningRun.OpenAsync(request, cancellationToken);
                if (!run.IsComplete)
                {
                    progress?.Report($"seed {plan.Seed} {condition.Id()}: {(run.NextStepIndex == 0 ? "start" : $"resume at step {run.NextStepIndex + 1}")} of {run.Steps.Count}");
                    await run.RunAsync(null, cancellationToken);
                }

                progress?.Report(FormattableString.Invariant($"seed {plan.Seed} {condition.Id()}: DI {run.Outcome?.DiscriminationIndex:+0.000;-0.000;0} ({run.Info.ActiveSeconds:0} s)"));
                results.Add(run.Info);
            }
        }

        return results;
    }

    private async Task<(string RunId, PlasticWeights Weights)> LearnedAsync(ConditioningSeedPlan plan, CancellationToken cancellationToken)
    {
        var runId = protocol.RunId(plan.Seed, ConditioningCondition.Learning);
        if (!store.Exists(ConditioningProtocol.StoreModule, runId) || !(await ConditioningRun.ReadInfoAsync(store, runId, cancellationToken)).Completed)
        {
            throw new InvalidOperationException($"The random-perturbation control of seed {plan.Seed} needs the completed learning run {runId}.");
        }

        return (runId, await store.ReadWeightsAsync(ConditioningProtocol.StoreModule, runId, cancellationToken));
    }
}
