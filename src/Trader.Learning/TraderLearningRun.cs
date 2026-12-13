using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using FlyBrain.BrainClient;
using FlyBrain.Learning;
using FlyBrain.Visualization.Recording;
using Trader.Core;

namespace Trader.Learning;

/// <summary>One state of a run's frozen action table, as stored in trader.json.</summary>
public sealed record TraderStateRecord
{
    [JsonPropertyName("state_index")] public required int StateIndex { get; init; }
    [JsonPropertyName("label")] public required string Label { get; init; }
    [JsonPropertyName("odour_id")] public required string OdourId { get; init; }
    [JsonPropertyName("approach")] public required double Approach { get; init; }
    [JsonPropertyName("avoid")] public required double Avoid { get; init; }
    [JsonPropertyName("valence")] public required double Valence { get; init; }
    [JsonPropertyName("delta")] public required double Delta { get; init; }
    [JsonPropertyName("action")] public required string Action { get; init; }

    public static TraderStateRecord From(TraderStateAction state) => new()
    {
        StateIndex = state.StateIndex, Label = state.Label, OdourId = state.OdourId, Approach = state.Approach, Avoid = state.Avoid,
        Valence = state.Valence, Delta = state.Delta, Action = state.Action.ToString().ToUpperInvariant(),
    };

    public TraderStateAction ToStateAction() => new(StateIndex, OdourId, Approach, Avoid, Valence, Delta, Enum.Parse<TradeAction>(Action, ignoreCase: true));
}

/// <summary>A frozen-fly decision per token sequence (trader.json of the frozen_fly job).</summary>
public sealed record FrozenTokenRecord
{
    [JsonPropertyName("tokens")] public required string Tokens { get; init; }
    [JsonPropertyName("buy_score")] public required double BuyScore { get; init; }
    [JsonPropertyName("sell_score")] public required double SellScore { get; init; }
    [JsonPropertyName("action")] public required string Action { get; init; }
}

/// <summary>trader.json of a run directory: protocol, condition, weight checksums, the frozen action table, timings.</summary>
public sealed record TraderRunInfo
{
    public const string FileName = "trader.json";
    public const string FormatName = "flybrain-trader-learning-run";

    [JsonPropertyName("format")] public string Format { get; init; } = FormatName;
    [JsonPropertyName("version")] public int Version { get; init; } = 1;
    [JsonPropertyName("protocol_id")] public required string ProtocolId { get; init; }
    [JsonPropertyName("protocol_sha256")] public required string ProtocolSha256 { get; init; }
    [JsonPropertyName("run_id")] public required string RunId { get; init; }
    [JsonPropertyName("condition")] public required string Condition { get; init; }
    [JsonPropertyName("seed")] public long? Seed { get; init; }

    /// <summary>False for smoke and app demo runs (never part of the official result).</summary>
    [JsonPropertyName("official")] public required bool Official { get; init; }
    [JsonPropertyName("instance")] public string? Instance { get; init; }
    [JsonPropertyName("session_id")] public string? SessionId { get; init; }
    [JsonPropertyName("train_trials")] public required int TrainTrials { get; init; }
    [JsonPropertyName("train_schedule_sha256")] public required string TrainScheduleSha256 { get; init; }
    [JsonPropertyName("rewards_sha256")] public string? RewardsSha256 { get; init; }
    [JsonPropertyName("reward_calls")] public int RewardCalls { get; init; }

    /// <summary>Reward calls with r != 0 after which the weights checksum changed, and with r == 0 after which it did not.</summary>
    [JsonPropertyName("nonzero_rewards_changed_weights")] public int NonzeroRewardsChangedWeights { get; init; }
    [JsonPropertyName("zero_rewards_kept_weights")] public int ZeroRewardsKeptWeights { get; init; }

    /// <summary>Reward calls that broke the rule "weights change exactly when r != 0".</summary>
    [JsonPropertyName("reward_weight_violations")] public int RewardWeightViolations { get; init; }
    [JsonPropertyName("initial_weights_sha256")] public string InitialWeightsSha256 { get; init; } = string.Empty;
    [JsonPropertyName("trained_weights_sha256")] public string? TrainedWeightsSha256 { get; init; }
    [JsonPropertyName("final_weights_sha256")] public string? FinalWeightsSha256 { get; init; }

    /// <summary>The test-state trials left the weights unchanged (frozen).</summary>
    [JsonPropertyName("weights_frozen_in_test")] public bool? WeightsFrozenInTest { get; init; }
    [JsonPropertyName("state_table")] public IReadOnlyList<TraderStateRecord>? StateTable { get; init; }
    [JsonPropertyName("frozen_tokens")] public IReadOnlyList<FrozenTokenRecord>? FrozenTokens { get; init; }
    [JsonPropertyName("completed")] public bool Completed { get; init; }
    [JsonPropertyName("started_utc")] public required DateTimeOffset StartedUtc { get; init; }
    [JsonPropertyName("completed_utc")] public DateTimeOffset? CompletedUtc { get; init; }
    [JsonPropertyName("active_seconds")] public double ActiveSeconds { get; init; }
    [JsonPropertyName("engine_seconds")] public double EngineSeconds { get; init; }

    internal static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static async Task<TraderRunInfo> ReadAsync(string directory, CancellationToken cancellationToken = default)
    {
        var path = Path.Combine(directory, FileName);
        var info = JsonSerializer.Deserialize<TraderRunInfo>(await File.ReadAllBytesAsync(path, cancellationToken), Json)
            ?? throw new InvalidDataException($"Empty {path}.");
        return info.Format == FormatName && info.Version == 1 ? info : throw new InvalidDataException($"{path} is not a {FormatName} v1 file.");
    }

    public static async Task WriteAsync(string directory, TraderRunInfo info, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, FileName);
        await File.WriteAllBytesAsync(path + ".tmp", JsonSerializer.SerializeToUtf8Bytes(info, Json), cancellationToken);
        File.Move(path + ".tmp", path, overwrite: true);
    }
}

/// <summary>What one step of a <see cref="TraderLearningRun"/> did.</summary>
public sealed record TraderStepResult(int StepIndex, bool IsTrain, int StateIndex, TraderTrainTrial? Hour, LearningTrialResult Trial, TradeAction Action, BrainRewardResult? Reward);

/// <summary>Inputs of one learning-Trader run (a plastic job: learning, shuffled reward or zero reward).</summary>
public sealed record TraderLearningRunRequest
{
    public required IBrainServiceClient Client { get; init; }
    public required LearningCalibration Calibration { get; init; }
    public required LearningOptions Options { get; init; }
    public required TraderLearningSchedule Schedule { get; init; }
    public required TraderJob Job { get; init; }
    public required string ProtocolId { get; init; }
    public required string ProtocolSha256 { get; init; }
    public double DeadZoneFraction { get; init; } = TraderValenceRule.DefaultDeadZoneFraction;

    /// <summary>Train trials to run (null: all of the schedule). Smoke and demo runs use fewer and are not official.</summary>
    public int? TrainLimit { get; init; }

    public int CheckpointEvery { get; init; } = 100;

    /// <summary>Run id; defaults to the job's (<c>&lt;protocol&gt;-&lt;condition&gt;[-s&lt;seed&gt;]</c>).</summary>
    public string? RunId { get; init; }

    /// <summary>With a store the run is written to data/learning/trader/&lt;run-id&gt;/ and resumes from its checkpoint.</summary>
    public LearningRunStore? Store { get; init; }

    public string? Instance { get; init; }

    public IActivityRecorder? Recorder { get; init; }

    internal string EffectiveRunId => RunId ?? Job.RunId(ProtocolId);

    internal bool Official => TrainLimit is null;
}

/// <summary>
/// One plastic fly of the L6 walk-forward, step by step (<see cref="StepAsync"/>) or to the end (<see cref="RunAsync"/>).
/// Train steps (learning and shuffled reward) run trial t, log decision t from its V, and only then apply reward r_t,
/// before trial t+1. After the train half the weights are frozen (no further reward call) and each of the 15 states is
/// evaluated once (test steps). With a <see cref="LearningRunStore"/> the run checkpoints every
/// <see cref="TraderLearningRunRequest.CheckpointEvery"/> train trials and resumes from the last checkpoint.
/// </summary>
public sealed class TraderLearningRun : IAsyncDisposable
{
    public const string TrainPhase = "train";
    public const string TestPhase = "test";

    private readonly TraderLearningRunRequest _request;
    private readonly IReadOnlyList<double?> _rewards;
    private readonly List<LearningTrialRecord> _memoryRecords = [];
    private readonly LearningRun? _storedRun;
    private readonly IReadOnlyList<LearningTrialRecord>? _completedRecords;
    private TraderRunInfo _info;
    private string _currentWeightsSha256;

    private TraderLearningRun(TraderLearningRunRequest request, LearningSession? session, LearningRun? storedRun, TraderRunInfo info, int next,
        IReadOnlyList<LearningTrialRecord>? completedRecords, string currentWeights)
    {
        _request = request;
        Session = session;
        _storedRun = storedRun;
        _info = info;
        NextStepIndex = next;
        _completedRecords = completedRecords;
        _currentWeightsSha256 = currentWeights;
        _rewards = TraderLearningProtocol.RewardsFor(request.Job, request.Schedule);
        TrainSteps = request.Job.Trains ? Math.Min(request.TrainLimit ?? int.MaxValue, request.Schedule.TrainTrials.Count) : 0;
    }

    public TraderJob Job => _request.Job;

    public string RunId => _request.EffectiveRunId;

    public int TrainSteps { get; }

    public int StepCount => TrainSteps + TraderLearningStates.Count;

    public int NextStepIndex { get; private set; }

    public bool IsComplete => NextStepIndex >= StepCount;

    public bool IsTraining => NextStepIndex < TrainSteps;

    public LearningSession? Session { get; private set; }

    public TraderRunInfo Info => _info;

    public IReadOnlyList<LearningTrialRecord> Records => _completedRecords ?? _storedRun?.Trials ?? _memoryRecords;

    public string? Directory => _request.Store?.RunDirectory(TraderLearningProtocol.StoreModule, RunId);

    /// <summary>The reward the step's train trial gets (null for test steps and for an unrewarded hour).</summary>
    public double? RewardForStep(int step) => step < TrainSteps ? _rewards[step] : null;

    /// <summary>Opens (or resumes, or reads back) the run.</summary>
    public static async Task<TraderLearningRun> OpenAsync(TraderLearningRunRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Job.Condition == TraderFlyCondition.FrozenFly)
        {
            throw new ArgumentException("The frozen fly is not a learning run (see TraderFrozenFlyJob).", nameof(request));
        }

        var store = request.Store;
        var runId = request.EffectiveRunId;
        var tag = $"{request.ProtocolId}@{request.ProtocolSha256}";
        var rewards = TraderLearningProtocol.RewardsFor(request.Job, request.Schedule);
        var rewardsSha = request.Job.Trains ? request.Schedule.RewardsSha256(rewards) : null;
        if (store is not null && store.Exists(TraderLearningProtocol.StoreModule, runId))
        {
            var directory = store.RunDirectory(TraderLearningProtocol.StoreModule, runId);
            var info = await TraderRunInfo.ReadAsync(directory, cancellationToken);
            if (info.ProtocolSha256 != request.ProtocolSha256 || info.ProtocolId != request.ProtocolId || info.Condition != request.Job.ConditionId
                || info.Seed != request.Job.Seed || info.RewardsSha256 != rewardsSha || info.Official != request.Official)
            {
                throw new LearningFingerprintMismatchException($"Run {runId} belongs to another protocol, condition, seed or reward sequence.", ["protocol"]);
            }

            var placeholder = new TraderLearningRun(request, null, null, info, 0, null, string.Empty);
            if (info.Completed)
            {
                var (_, trials) = await store.ReadAsync(TraderLearningProtocol.StoreModule, runId, cancellationToken);
                return new TraderLearningRun(request, null, null, info, placeholder.StepCount, trials, info.FinalWeightsSha256 ?? string.Empty);
            }

            var resumedSession = await LearningSession.OpenAsync(request.Client, request.Calibration, request.Options, request.Recorder, cancellationToken);
            try
            {
                var run = await store.ResumeAsync(TraderLearningProtocol.StoreModule, runId, resumedSession, tag, request.Job.Seed, cancellationToken);
                if (run.Trials.Count > placeholder.StepCount)
                {
                    throw new InvalidDataException($"Run {runId}: {run.Trials.Count} stored trials do not fit the schedule.");
                }

                info = info with
                {
                    SessionId = resumedSession.SessionId, Instance = request.Instance,
                    RewardCalls = run.Trials.Count(t => t.Reward is not null),
                };
                return new TraderLearningRun(request, resumedSession, run, info, run.Trials.Count, null, run.Metadata.WeightsSha256);
            }
            catch
            {
                await resumedSession.DisposeAsync();
                throw;
            }
        }

        var session = await LearningSession.OpenAsync(request.Client, request.Calibration, request.Options, request.Recorder, cancellationToken);
        try
        {
            var initial = (await session.SnapshotAsync(cancellationToken)).WeightsSha256;
            var info = new TraderRunInfo
            {
                ProtocolId = request.ProtocolId, ProtocolSha256 = request.ProtocolSha256, RunId = runId, Condition = request.Job.ConditionId, Seed = request.Job.Seed,
                Official = request.Official, Instance = request.Instance, SessionId = session.SessionId,
                TrainTrials = request.Job.Trains ? Math.Min(request.TrainLimit ?? int.MaxValue, request.Schedule.TrainTrials.Count) : 0,
                TrainScheduleSha256 = request.Schedule.Sha256(), RewardsSha256 = rewardsSha, InitialWeightsSha256 = initial,
                TrainedWeightsSha256 = request.Job.Trains ? null : initial, StartedUtc = DateTimeOffset.UtcNow,
            };
            LearningRun? stored = null;
            if (store is not null)
            {
                stored = await store.CreateAsync(TraderLearningProtocol.StoreModule, runId, tag, request.Job.Seed, session, cancellationToken);
                await TraderRunInfo.WriteAsync(stored.Directory, info, cancellationToken);
            }

            return new TraderLearningRun(request, session, stored, info, 0, null, initial);
        }
        catch
        {
            await session.DisposeAsync();
            throw;
        }
    }

    /// <summary>Runs the next step; null when the run is complete.</summary>
    public async Task<TraderStepResult?> StepAsync(CancellationToken cancellationToken = default)
    {
        if (IsComplete)
        {
            return null;
        }

        var session = Session ?? throw new ObjectDisposedException(nameof(TraderLearningRun));
        var stopwatch = Stopwatch.StartNew();
        var step = NextStepIndex;
        var isTrain = step < TrainSteps;
        var hour = isTrain ? _request.Schedule.TrainTrials[step] : null;
        var state = hour?.StateIndex ?? (step - TrainSteps);
        var odour = TraderLearningStates.OdourId(_request.Calibration, state);

        // 1-3. Reset (weights kept), trial t, read V and log decision t: all before the reward of hour t.
        var trial = await session.TrialAsync(odour, cancellationToken);
        var action = TraderValenceRule.Decide(trial.Response, _request.DeadZoneFraction);

        // 4. The reward of hour t (its outcome, hour t+1), applied before trial t+1. Test steps never get one.
        BrainRewardResult? reward = null;
        var info = _info;
        if (isTrain && _rewards[step] is { } value)
        {
            reward = await session.RewardAsync(value, cancellationToken);
            var changed = reward.WeightsSha256 != _currentWeightsSha256;
            info = info with
            {
                RewardCalls = info.RewardCalls + 1,
                NonzeroRewardsChangedWeights = info.NonzeroRewardsChangedWeights + (value != 0 && changed ? 1 : 0),
                ZeroRewardsKeptWeights = info.ZeroRewardsKeptWeights + (value == 0 && !changed ? 1 : 0),
                RewardWeightViolations = info.RewardWeightViolations + ((value != 0) != changed ? 1 : 0),
            };
            _currentWeightsSha256 = reward.WeightsSha256;
        }

        var phase = isTrain ? TrainPhase : TestPhase;
        LearningTrialRecord record;
        if (_storedRun is not null)
        {
            record = await _storedRun.RecordTrialAsync(trial, phase, reward, cancellationToken);
        }
        else
        {
            record = LearningTrialRecord.Create(_memoryRecords.Count, trial, phase, reward);
            _memoryRecords.Add(record);
        }

        NextStepIndex++;
        info = info with { ActiveSeconds = info.ActiveSeconds + stopwatch.Elapsed.TotalSeconds, EngineSeconds = info.EngineSeconds + trial.EngineWallSeconds };
        var checkpoint = false;
        if (isTrain && NextStepIndex == TrainSteps)
        {
            // End of the train half: the weights that are frozen for the test half.
            info = info with { TrainedWeightsSha256 = _currentWeightsSha256 };
            checkpoint = true;
        }
        else if (isTrain && NextStepIndex % Math.Max(1, _request.CheckpointEvery) == 0)
        {
            checkpoint = true;
        }

        if (IsComplete)
        {
            var final = (await session.SnapshotAsync(cancellationToken)).WeightsSha256;
            var table = StateTable() ?? throw new InvalidOperationException("The test phase did not cover the 15 states.");
            info = info with
            {
                FinalWeightsSha256 = final,
                WeightsFrozenInTest = final == (info.TrainedWeightsSha256 ?? info.InitialWeightsSha256),
                StateTable = table.Select(TraderStateRecord.From).ToArray(),
                Completed = true,
                CompletedUtc = DateTimeOffset.UtcNow,
            };
            checkpoint = true;
        }

        _info = info;
        if (checkpoint && _storedRun is not null)
        {
            await _storedRun.CheckpointAsync(session, cancellationToken);
            await TraderRunInfo.WriteAsync(_storedRun.Directory, _info, cancellationToken);
        }

        return new TraderStepResult(step, isTrain, state, hour, trial, action, reward);
    }

    /// <summary>Runs every remaining step.</summary>
    public async Task<TraderRunInfo> RunAsync(IProgress<TraderStepResult>? progress = null, CancellationToken cancellationToken = default)
    {
        while (await StepAsync(cancellationToken) is { } result)
        {
            progress?.Report(result);
        }

        return _info;
    }

    /// <summary>The frozen action table from the 15 test trials (null until all of them ran).</summary>
    public IReadOnlyList<TraderStateAction>? StateTable() => StateTableFromRecords(Records, TrainSteps, _request.Calibration, _request.DeadZoneFraction);

    /// <summary>The online decisions of the train trials so far, by candle index.</summary>
    public IReadOnlyDictionary<int, TradeAction> TrainDecisions() => TrainDecisionsFromRecords(Records, _request.Schedule, _request.DeadZoneFraction);

    public static IReadOnlyList<TraderStateAction>? StateTableFromRecords(IReadOnlyList<LearningTrialRecord> records, int trainSteps, LearningCalibration calibration, double deadZoneFraction)
    {
        ArgumentNullException.ThrowIfNull(records);
        ArgumentNullException.ThrowIfNull(calibration);
        if (records.Count < trainSteps + TraderLearningStates.Count)
        {
            return null;
        }

        return Enumerable.Range(0, TraderLearningStates.Count).Select(state =>
        {
            var record = records[trainSteps + state];
            var odour = TraderLearningStates.OdourId(calibration, state);
            if (record.Phase != TestPhase || record.OdourId != odour)
            {
                throw new InvalidDataException($"Test trial {trainSteps + state} is not state {state} ({odour}).");
            }

            return TraderStateAction.From(state, odour, record.Approach, record.Avoid, deadZoneFraction);
        }).ToArray();
    }

    public static IReadOnlyDictionary<int, TradeAction> TrainDecisionsFromRecords(IReadOnlyList<LearningTrialRecord> records, TraderLearningSchedule schedule, double deadZoneFraction)
    {
        ArgumentNullException.ThrowIfNull(records);
        ArgumentNullException.ThrowIfNull(schedule);
        var decisions = new Dictionary<int, TradeAction>();
        for (var i = 0; i < records.Count && records[i].Phase == TrainPhase; i++)
        {
            decisions[schedule.TrainTrials[i].CandleIndex] = TraderValenceRule.Decide(records[i].Approach, records[i].Avoid, deadZoneFraction);
        }

        return decisions;
    }

    public async ValueTask DisposeAsync()
    {
        if (Session is { } session)
        {
            Session = null;
            await session.DisposeAsync();
        }
    }
}
