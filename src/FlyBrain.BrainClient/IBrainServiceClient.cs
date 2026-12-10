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
