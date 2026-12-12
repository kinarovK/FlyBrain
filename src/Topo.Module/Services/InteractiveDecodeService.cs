using FlyBrain.BrainClient;
using FlyBrain.Visualization.Recording;
using Topo.Core;
using Topo.Training;

namespace Topo.Module.Services;

public sealed record InteractiveBrainStatus(string State, string Detail, int? NeuronCount, string? ServiceVersion);

public interface IInteractiveDecodeService : IAsyncDisposable
{
    Task<InteractiveBrainStatus> ConnectAsync(CancellationToken cancellationToken = default);
    Task<CoordinateNeuralDecode> DecodeAsync(GeoCoordinate source, IProgress<CoordinateDecodeProgress> progress, CancellationToken cancellationToken = default);
}

/// <summary>
/// Owns at most one interactive reference session for the running desktop application. When
/// <see cref="IsRecordingEnabled"/> is set, every decode (and every search evaluation) is recorded, one segment
/// per token, and published through <see cref="RunRecorded"/>; results are identical either way.
/// </summary>
public sealed class InteractiveDecodeService(IBrainServiceClient client) : IInteractiveDecodeService, ICoordinateCandidateEvaluator
{
    private readonly object _sync = new();
    private OwnedBrainSessionDecodeService? _owned;

    /// <summary>Record the next decodes and search evaluations.</summary>
    public bool IsRecordingEnabled { get; set; }

    /// <summary>Also record search evaluations (when recording is enabled).</summary>
    public bool RecordSearchEvaluations { get; set; } = true;

    /// <summary>Raised after a recorded decode or search evaluation completed.</summary>
    public event EventHandler<RecordedDecodeEventArgs>? RunRecorded;

    public string? SessionId => CurrentOwned?.SessionId;

    public string? Domain => CurrentOwned?.ExecutionMode;

    public BrainRoleSets Roles => CurrentOwned?.Roles ?? BrainRoleSets.None;

    private OwnedBrainSessionDecodeService? CurrentOwned
    {
        get
        {
            lock (_sync)
            {
                return _owned;
            }
        }
    }

    private OwnedBrainSessionDecodeService Owned
    {
        get
        {
            lock (_sync)
            {
                return _owned ??= new OwnedBrainSessionDecodeService(client);
            }
        }
    }

    /// <summary>Deletes the brain session (if any). The next connect creates a fresh one.</summary>
    public async Task ReleaseSessionAsync()
    {
        OwnedBrainSessionDecodeService? owned;
        lock (_sync)
        {
            owned = _owned;
            _owned = null;
        }

        if (owned is not null)
        {
            await owned.DisposeAsync();
        }
    }

    public async Task<InteractiveBrainStatus> ConnectAsync(CancellationToken cancellationToken = default)
    {
        var status = await Owned.ConnectAsync(cancellationToken);
        return new InteractiveBrainStatus(status.State, status.Detail, status.NeuronCount, status.ServiceVersion);
    }

    public async Task<CoordinateNeuralDecode> DecodeAsync(GeoCoordinate source, IProgress<CoordinateDecodeProgress> progress, CancellationToken cancellationToken = default)
    {
        var owned = Owned;
        var recorder = IsRecordingEnabled ? new RecordedRunBuilder() : null;
        var result = await owned.DecodeAsync(source, progress, cancellationToken, recorder);
        Publish(owned, recorder, $"Topo decode {source}", result, null);
        return result;
    }

    public async Task<CandidateEvaluation> EvaluateAsync(GeoCoordinate proposal, IProgress<CoordinateDecodeProgress>? neuralProgress, CancellationToken cancellationToken)
    {
        var owned = Owned;
        var recorder = IsRecordingEnabled && RecordSearchEvaluations ? new RecordedRunBuilder() : null;
        var evaluation = await owned.EvaluateAsync(proposal, neuralProgress, recorder, cancellationToken);
        Publish(owned, recorder, $"Topo search evaluation {proposal}", evaluation.NeuralDecode, proposal);
        return evaluation;
    }

    public async ValueTask DisposeAsync()
    {
        await ReleaseSessionAsync();
    }

    private void Publish(OwnedBrainSessionDecodeService owned, RecordedRunBuilder? recorder, string title, CoordinateNeuralDecode result, GeoCoordinate? searchProposal)
    {
        if (recorder is null || recorder.Segments.Count == 0 || owned.SessionId is not { } sessionId)
        {
            return;
        }

        var decoded = result.Decoding.Coordinate?.ToString() ?? $"invalid ({string.Join(' ', result.PredictedTokens.Select(CoordinateTokenText.Short))})";
        var summary = $"decoded {decoded} · min confidence {result.Predictions.Min(p => p.ConfidenceScore):0.000}";
        RunRecorded?.Invoke(this, new RecordedDecodeEventArgs(recorder.Build(title, sessionId, owned.ExecutionMode ?? "reference", owned.Roles, summary), searchProposal));
    }
}

/// <summary>A recorded decode; <see cref="SearchProposal"/> is set for search evaluations.</summary>
public sealed class RecordedDecodeEventArgs(RecordedRun run, GeoCoordinate? searchProposal) : EventArgs
{
    public RecordedRun Run { get; } = run;

    public GeoCoordinate? SearchProposal { get; } = searchProposal;
}
