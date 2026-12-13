using System.Text.Json;
using FlyBrain.BrainClient;
using FlyBrain.Learning;
using FlyBrain.Visualization.Recording;

namespace Trader.Learning;

/// <summary>A learned fly for the Trader module: its frozen 15-state action table and where it came from.</summary>
public sealed record LearnedFly(string Name, string Source, IReadOnlyList<TraderStateAction> Table, bool Official);

/// <summary>
/// Finds the official trader-v1 learning fly for the Trader module, in this order:
/// <list type="number">
/// <item>its checkpointed weights in data/learning/trader/trader-v1-learning/ and a running brain: the weights are
/// imported into a new plastic session (no reward call) and the 15 states are evaluated live, optionally recorded for
/// BRAIN VIEW with the LEARNING overlay;</item>
/// <item>the same run without a brain: the state table its test half stored in trader.json;</item>
/// <item>the committed summary.json (the official result's learned table) when the raw run is not on this machine.</item>
/// </list>
/// </summary>
public sealed class LearningFlyProvider(string runsRoot, string summaryPath, string protocolId = "trader-v1")
{
    public string RunId => new TraderJob(TraderFlyCondition.Learning).RunId(protocolId);

    public string RunDirectory => Path.Combine(runsRoot, TraderLearningProtocol.StoreModule, RunId);

    public string SummaryPath => summaryPath;

    public static LearningFlyProvider ForRepository(string repositoryRoot) => new(
        LearningRunStore.DefaultRoot(repositoryRoot),
        Path.Combine(repositoryRoot, "modules", "learning", "experiments", "trader-v1", "summary.json"));

    /// <summary>True when a completed official learning run is on this machine.</summary>
    public bool HasRun => TryReadInfo() is { Completed: true, Official: true };

    public bool HasSummary => File.Exists(summaryPath);

    public async Task<LearnedFly?> LoadAsync(
        IBrainServiceClient? client,
        LearningCalibration calibration,
        LearningOptions options,
        double deadZoneFraction = TraderValenceRule.DefaultDeadZoneFraction,
        Action<RecordedRun>? recorded = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(calibration);
        ArgumentNullException.ThrowIfNull(options);
        var info = TryReadInfo();
        if (info is { Completed: true, Official: true })
        {
            if (client is not null)
            {
                var store = new LearningRunStore(runsRoot);
                var weights = await store.ReadWeightsAsync(TraderLearningProtocol.StoreModule, RunId, cancellationToken);
                await using var session = await LearningSession.OpenAsync(client, calibration, options, null, cancellationToken);
                void OnRecorded(object? sender, RecordedRun run) => recorded?.Invoke(run);
                session.IsRecordingEnabled = recorded is not null;
                session.RecordedRunAvailable += OnRecorded;
                try
                {
                    await session.RestoreAsync(weights, cancellationToken);
                    var table = new List<TraderStateAction>();
                    for (var state = 0; state < TraderLearningStates.Count; state++)
                    {
                        var odour = TraderLearningStates.OdourId(calibration, state);
                        var trial = await session.TrialAsync(odour, cancellationToken);
                        table.Add(TraderStateAction.From(state, odour, trial.Response.Approach, trial.Response.Avoid, deadZoneFraction));
                    }

                    var after = await session.SnapshotAsync(cancellationToken);
                    if (after.WeightsSha256 != weights.WeightsSha256)
                    {
                        throw new InvalidOperationException("The learned weights changed during the evaluation.");
                    }

                    return new LearnedFly("Learning fly (trader-v1)", $"weights of {RunId} evaluated live (15 states, frozen)", table, Official: true);
                }
                finally
                {
                    session.RecordedRunAvailable -= OnRecorded;
                }
            }

            var stored = info.StateTable?.Select(s => s.ToStateAction()).ToArray();
            if (stored is { Length: TraderLearningStates.Count })
            {
                return new LearnedFly("Learning fly (trader-v1)", $"state table of {RunId} (data/learning)", stored, Official: true);
            }
        }

        if (HasSummary)
        {
            using var document = JsonDocument.Parse(await File.ReadAllBytesAsync(summaryPath, cancellationToken));
            if (document.RootElement.TryGetProperty("learned_states", out var states) && states.GetArrayLength() == TraderLearningStates.Count)
            {
                var table = states.EnumerateArray().Select(s => TraderStateAction.From(
                    s.GetProperty("state_index").GetInt32(), s.GetProperty("odour_id").GetString()!,
                    s.GetProperty("approach").GetDouble(), s.GetProperty("avoid").GetDouble(), deadZoneFraction)).ToArray();
                return new LearnedFly("Learning fly (trader-v1)", "summary.json of the official result (cached state actions)", table, Official: true);
            }
        }

        return null;
    }

    private TraderRunInfo? TryReadInfo()
    {
        var path = Path.Combine(RunDirectory, TraderRunInfo.FileName);
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            return TraderRunInfo.ReadAsync(RunDirectory).GetAwaiter().GetResult();
        }
        catch (Exception exception) when (exception is JsonException or InvalidDataException or IOException)
        {
            return null;
        }
    }
}
