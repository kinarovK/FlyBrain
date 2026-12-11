namespace FlyBrain.BrainClient;

public interface IBrainServiceClient
{
    Task<BrainReadiness> GetReadinessAsync(CancellationToken cancellationToken = default);

    Task<BrainInfo> GetBrainInfoAsync(CancellationToken cancellationToken = default);

    Task<BrainSession> CreateSessionAsync(
        CreateBrainSessionRequest request,
        CancellationToken cancellationToken = default);

    Task<BrainStepResult> StepAsync(
        string sessionId,
        BrainStepRequest request,
        CancellationToken cancellationToken = default);

    Task<BrainSessionState> GetSessionStateAsync(
        string sessionId,
        CancellationToken cancellationToken = default);

    Task<SessionRootsPage> GetSessionRootsAsync(
        string sessionId,
        int offset = 0,
        int limit = 64,
        CancellationToken cancellationToken = default);

    /// <summary>One page of neuron positions (um) and classes, in the order of <see cref="GetSessionRootsAsync"/>.</summary>
    Task<SessionLayoutPage> GetSessionLayoutAsync(
        string sessionId,
        int offset = 0,
        int limit = 1024,
        CancellationToken cancellationToken = default);

    Task<NeuronDiagnostic> GetNeuronDiagnosticAsync(
        string sessionId,
        long rootId,
        CancellationToken cancellationToken = default);

    Task<BrainReadoutSnapshot> ReadoutAsync(
        string sessionId,
        IReadOnlyList<long> rootIds,
        CancellationToken cancellationToken = default);

    Task<BrainResetResult> ResetSessionAsync(
        string sessionId,
        CancellationToken cancellationToken = default);

    Task DeleteSessionAsync(string sessionId, CancellationToken cancellationToken = default);

    // ---- Plastic mushroom_body sessions (task 0011 L3/L4). Clients without support throw NotSupportedException. ----

    /// <summary>
    /// Resets the dynamic state and clears the eligibility traces. A plastic session keeps its weights unless
    /// <paramref name="resetWeights"/> is true (on a frozen session that throws <see cref="PlasticityNotEnabledException"/>).
    /// </summary>
    Task<BrainResetResult> ResetSessionAsync(string sessionId, bool resetWeights, CancellationToken cancellationToken = default) =>
        resetWeights
            ? throw new NotSupportedException("This brain client does not support plastic sessions.")
            : ResetSessionAsync(sessionId, cancellationToken);

    /// <summary>Applies one reward r in [-1, 1] to a plastic session; the dynamic state is not touched.</summary>
    Task<BrainRewardResult> RewardAsync(string sessionId, BrainRewardRequest request, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This brain client does not support plastic sessions.");

    /// <summary>Exports the plastic weights with checksum, fingerprints, rule parameters and counters.</summary>
    Task<PlasticWeights> ExportPlasticWeightsAsync(string sessionId, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This brain client does not support plastic sessions.");

    /// <summary>Imports exported weights; the service checks every fingerprint, the checksum and the [0, w0] bounds.</summary>
    Task<PlasticWeightsImportResult> ImportPlasticWeightsAsync(string sessionId, PlasticWeights weights, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This brain client does not support plastic sessions.");

    /// <summary>Sets every plastic weight back to w0 (dynamic state and traces untouched).</summary>
    Task<PlasticWeightsImportResult> ResetPlasticWeightsAsync(string sessionId, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This brain client does not support plastic sessions.");

    /// <summary>w/w0 summary per compartment of a plastic session (read-only, task 0011 L4).</summary>
    Task<CompartmentWeights> GetCompartmentWeightsAsync(string sessionId, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This brain client does not support plastic sessions.");

    /// <summary>Directed graph distance from source roots (read-only, sprint V4). Clients without support throw.</summary>
    Task<BrainHops> GetHopsAsync(string sessionId, BrainHopsRequest request, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This brain client does not support hop queries.");

    /// <summary>Glomerulus channels of the mushroom_body domain (read-only, task 0011 L1). Clients without support throw.</summary>
    Task<MushroomBodyChannels> GetMushroomBodyChannelsAsync(CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This brain client does not support mushroom-body channels.");

    /// <summary>
    /// Calibrated odour channels of the mushroom_body domain (read-only, task 0011 L2). The service answers
    /// 503 CALIBRATION_NOT_READY without an artifact and 409 CALIBRATION_MISMATCH when it belongs to another domain.
    /// Clients without support throw.
    /// </summary>
    Task<MushroomBodyOdours> GetMushroomBodyOdoursAsync(CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This brain client does not support calibrated mushroom-body odours.");

    /// <summary>Counts, compartments and preparation cost of the mushroom_body domain (prepares it on first use).</summary>
    Task<MushroomBodyDomainInfo> GetMushroomBodyDomainAsync(CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This brain client does not support mushroom-body domain metadata.");
}
