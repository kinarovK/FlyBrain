using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using FlyBrain.BrainClient;
using FlyBrain.Learning;
using Trader.Brain;
using Trader.Core;

namespace Trader.Learning;

/// <summary>A brain-service instance the experiment can run jobs on (decision 16: one job per instance at a time).</summary>
public sealed record TraderWorker(string Name, IBrainServiceClient Client);

/// <summary>
/// The frozen fly (the existing Trader strategy): every distinct token sequence of the train and test hours is evaluated
/// once on the frozen Trader brain (reference domain, unchanged configuration) and stored in trader.json, so the
/// backtests replay exactly its decisions without a brain session.
/// </summary>
public static class TraderFrozenFlyJob
{
    public static async Task<TraderRunInfo> RunAsync(
        ITraderBrain brain,
        TraderLearningSchedule schedule,
        string protocolId,
        string protocolSha256,
        string? directory,
        string? instance,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(brain);
        ArgumentNullException.ThrowIfNull(schedule);
        var started = DateTimeOffset.UtcNow;
        var stopwatch = Stopwatch.StartNew();
        if (!brain.IsConnected)
        {
            var status = await brain.ConnectAsync(null, cancellationToken);
            if (!status.IsConnected)
            {
                throw new InvalidOperationException($"The frozen Trader brain did not connect: {status.Detail}");
            }
        }

        var records = new SortedDictionary<string, FrozenTokenRecord>(StringComparer.Ordinal);
        foreach (var snapshot in schedule.TrainSnapshots.Concat(schedule.TestSnapshots))
        {
            var key = TokenTableStrategy.Key(snapshot.Tokens);
            if (records.ContainsKey(key))
            {
                continue;
            }

            var evaluation = await brain.EvaluateAsync(snapshot.Tokens, cancellationToken);
            records[key] = new FrozenTokenRecord
            {
                Tokens = key, BuyScore = evaluation.Response.BuyScore, SellScore = evaluation.Response.SellScore, Action = evaluation.Action.ToString().ToUpperInvariant(),
            };
        }

        var info = new TraderRunInfo
        {
            ProtocolId = protocolId, ProtocolSha256 = protocolSha256, RunId = new TraderJob(TraderFlyCondition.FrozenFly).RunId(protocolId),
            Condition = "frozen_fly", Official = true, Instance = instance, TrainTrials = 0, TrainScheduleSha256 = schedule.Sha256(),
            FrozenTokens = records.Values.ToArray(), Completed = true, StartedUtc = started, CompletedUtc = DateTimeOffset.UtcNow,
            ActiveSeconds = stopwatch.Elapsed.TotalSeconds,
        };
        if (directory is not null)
        {
            await TraderRunInfo.WriteAsync(directory, info, cancellationToken);
        }

        return info;
    }

    public static IReadOnlyDictionary<string, TradeAction> Actions(TraderRunInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        return (info.FrozenTokens ?? throw new InvalidDataException($"{info.RunId} has no frozen-fly decisions."))
            .ToDictionary(r => r.Tokens, r => Enum.Parse<TradeAction>(r.Action, ignoreCase: true), StringComparer.Ordinal);
    }
}

/// <summary>
/// The official L6 run: the protocol's fly jobs spread over several brain-service instances (decision 16), one job per
/// instance at a time, each written to <c>data/learning/trader/&lt;run-id&gt;/</c>. Completed jobs are read back,
/// interrupted ones resume from their last checkpoint, so a rerun of the same command continues. A failure on one
/// instance cancels the others (their completed checkpoints stay).
/// </summary>
public sealed class TraderLearningExperiment(
    TraderLearningProtocol protocol,
    LearningCalibration calibration,
    LearningOptions options,
    TraderLearningSchedule schedule,
    LearningRunStore store,
    Func<IBrainServiceClient, ITraderBrain> frozenBrainFactory)
{
    /// <summary>Train trials per job (null: the protocol's full train half). Smoke runs set it and are not official.</summary>
    public int? TrainLimit { get; init; }

    /// <summary>Run id prefix (default: the protocol id). The smoke test uses its own prefix.</summary>
    public string? RunPrefix { get; init; }

    /// <summary>Which worker ran which job, in start order (for tests and the report).</summary>
    public ConcurrentQueue<(string Worker, string RunId)> Assignments { get; } = new();

    public async Task<IReadOnlyList<TraderRunInfo>> RunAsync(
        IReadOnlyList<TraderWorker> workers,
        IReadOnlyList<TraderJob>? jobs = null,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(workers);
        if (workers.Count == 0)
        {
            throw new ArgumentException("At least one worker is needed.", nameof(workers));
        }

        protocol.CheckInputs(calibration, options);
        jobs ??= protocol.Jobs;
        var queue = new ConcurrentQueue<TraderJob>(jobs);
        var results = new ConcurrentDictionary<TraderJob, TraderRunInfo>();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        async Task WorkAsync(TraderWorker worker)
        {
            try
            {
                while (queue.TryDequeue(out var job))
                {
                    linked.Token.ThrowIfCancellationRequested();
                    results[job] = await RunJobAsync(worker, job, progress, linked.Token);
                }
            }
            catch
            {
                await linked.CancelAsync();
                throw;
            }
        }

        var tasks = workers.Select(worker => Task.Run(() => WorkAsync(worker), CancellationToken.None)).ToArray();
        try
        {
            await Task.WhenAll(tasks);
        }
        catch
        {
            // Prefer the first real failure over the cancellations it caused on the other workers.
            var failure = tasks.Where(t => t.IsFaulted).SelectMany(t => t.Exception!.InnerExceptions).FirstOrDefault(e => e is not OperationCanceledException);
            if (failure is not null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
            }

            throw;
        }

        return jobs.Select(job => results[job]).ToArray();
    }

    public string RunId(TraderJob job) => job.RunId(RunPrefix ?? protocol.Id);

    private async Task<TraderRunInfo> RunJobAsync(TraderWorker worker, TraderJob job, IProgress<string>? progress, CancellationToken cancellationToken)
    {
        var runId = RunId(job);
        Assignments.Enqueue((worker.Name, runId));
        var directory = store.RunDirectory(TraderLearningProtocol.StoreModule, runId);
        if (job.Condition == TraderFlyCondition.FrozenFly)
        {
            if (File.Exists(Path.Combine(directory, TraderRunInfo.FileName)))
            {
                var stored = await TraderRunInfo.ReadAsync(directory, cancellationToken);
                if (stored.Completed && stored.ProtocolSha256 == protocol.Sha256)
                {
                    progress?.Report($"{runId}: already complete");
                    return stored;
                }
            }

            progress?.Report($"{runId}: start on {worker.Name}");
            var brain = frozenBrainFactory(worker.Client);
            try
            {
                var info = await TraderFrozenFlyJob.RunAsync(brain, schedule, protocol.Id, protocol.Sha256, directory, worker.Name, cancellationToken);
                progress?.Report(string.Create(CultureInfo.InvariantCulture, $"{runId}: {info.FrozenTokens!.Count} token states in {info.ActiveSeconds:0} s"));
                return info;
            }
            finally
            {
                await brain.ReleaseAsync();
            }
        }

        var request = new TraderLearningRunRequest
        {
            Client = worker.Client, Calibration = calibration, Options = options, Schedule = schedule, Job = job, ProtocolId = protocol.Id, ProtocolSha256 = protocol.Sha256,
            DeadZoneFraction = protocol.DeadZoneFraction, TrainLimit = TrainLimit, CheckpointEvery = protocol.CheckpointEvery, RunId = runId, Store = store, Instance = worker.Name,
        };
        await using var run = await TraderLearningRun.OpenAsync(request, cancellationToken);
        if (!run.IsComplete)
        {
            progress?.Report($"{runId}: {(run.NextStepIndex == 0 ? "start" : $"resume at step {run.NextStepIndex + 1}")} of {run.StepCount} on {worker.Name}");
            var started = Stopwatch.StartNew();
            var resumedAt = run.NextStepIndex;
            while (await run.StepAsync(cancellationToken) is { } step)
            {
                if ((step.StepIndex + 1) % 250 == 0)
                {
                    progress?.Report(string.Create(CultureInfo.InvariantCulture,
                        $"{runId}: step {step.StepIndex + 1}/{run.StepCount} ({started.Elapsed.TotalSeconds / (step.StepIndex + 1 - resumedAt):0.00} s/trial)"));
                }
            }
        }

        var done = run.Info;
        progress?.Report(string.Create(CultureInfo.InvariantCulture,
            $"{runId}: complete ({done.RewardCalls} rewards, {done.ActiveSeconds / 60:0.0} min, weights frozen in test: {done.WeightsFrozenInTest})"));
        return done;
    }
}
