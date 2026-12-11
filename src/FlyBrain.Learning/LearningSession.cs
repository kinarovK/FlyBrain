using System.Globalization;
using FlyBrain.BrainClient;
using FlyBrain.Modules;
using FlyBrain.Visualization.Recording;
using FlyBrain.Visualization.Viewer;

namespace FlyBrain.Learning;

/// <summary>What a plastic session's weights belong to: domain, calibration, plasticity rule and its parameters.</summary>
public sealed record LearningIdentity(
    string DomainFingerprint,
    string? CalibrationFingerprint,
    string Rule,
    IReadOnlyDictionary<string, double> Parameters,
    int PlasticityConfigVersion,
    string PlasticityConfigSha256)
{
    /// <summary>The rule name of a frozen (plasticity-off) session's identity.</summary>
    public const string FrozenRule = "none (plasticity off)";

    /// <summary>The identity of a frozen session: domain and calibration only, no rule.</summary>
    public static LearningIdentity Frozen(string domainFingerprint, string? calibrationFingerprint) =>
        new(domainFingerprint, calibrationFingerprint, FrozenRule, new SortedDictionary<string, double>(StringComparer.Ordinal), 0, string.Empty);

    public bool IsFrozen => Rule == FrozenRule;

    internal static LearningIdentity From(PlasticWeights weights) => new(
        weights.DomainFingerprint, weights.CalibrationFingerprint, weights.Rule,
        new SortedDictionary<string, double>(weights.Parameters, StringComparer.Ordinal), weights.PlasticityConfigVersion, weights.PlasticityConfigSha256);

    /// <summary>Names of the fields that differ from <paramref name="other"/> (empty when they match).</summary>
    public IReadOnlyList<string> Differences(LearningIdentity other)
    {
        ArgumentNullException.ThrowIfNull(other);
        var fields = new List<string>();
        if (DomainFingerprint != other.DomainFingerprint) fields.Add("domain_fingerprint");
        if (CalibrationFingerprint != other.CalibrationFingerprint) fields.Add("calibration_fingerprint");
        if (Rule != other.Rule) fields.Add("rule");
        if (!Parameters.OrderBy(p => p.Key, StringComparer.Ordinal).SequenceEqual(other.Parameters.OrderBy(p => p.Key, StringComparer.Ordinal))) fields.Add("parameters");
        if (PlasticityConfigVersion != other.PlasticityConfigVersion) fields.Add("plasticity_config_version");
        if (PlasticityConfigSha256 != other.PlasticityConfigSha256) fields.Add("plasticity_config_sha256");
        return fields;
    }
}

/// <summary>The result of one trial: which odour, the MBON readout (approach/avoid, V, compartments) and activity totals.</summary>
public sealed record LearningTrialResult(
    int TrialIndex,
    string OdourId,
    ValenceResponse Response,
    int DriveSpikes,
    int SettleSpikes,
    double EngineWallSeconds)
{
    public double Valence => Response.Valence;
}

/// <summary>Refused fingerprints: the service's domain or calibration (or a stored run) do not match.</summary>
public sealed class LearningFingerprintMismatchException(string message, IReadOnlyList<string> fields) : Exception(message)
{
    public IReadOnlyList<string> Fields { get; } = fields;
}

/// <summary>
/// Owns one plastic <c>mushroom_body</c> session (task 0011 L4). A trial (<see cref="TrialAsync"/>) resets the dynamic
/// state and traces (weights kept), drives the odour's PN roots with its calibrated amplitude for the calibrated drive
/// steps, settles without input for the calibrated settle steps, then reads every MBON in one readout batch and
/// evaluates the <see cref="ValenceReadout"/>. <see cref="RewardAsync"/> applies a reward to the traces of the last
/// trial. Weights can be snapshotted and restored; <see cref="DisposeAsync"/> deletes the session.
/// <para>
/// Optional recording: with an <see cref="IActivityRecorder"/>, or with <see cref="IsRecordingEnabled"/> set (BRAIN VIEW
/// via <see cref="IBrainActivitySource"/>), each trial is also recorded (every <see cref="LearningOptions.RecordEverySteps"/>
/// steps, all session roots) as segments "drive odour-xx" and "settle"; recording never changes the trial result.
/// </para>
/// </summary>
public sealed class LearningSession : IBrainActivitySource, IAsyncDisposable
{
    public const string DomainName = "mushroom_body";

    private readonly IBrainServiceClient _client;
    private readonly IActivityRecorder? _recorder;
    private readonly double[] _baselineMembrane;
    private readonly BrainServiceLimits _limits;
    private IReadOnlyList<long>? _sessionRoots;
    private bool _disposed;
    private bool _hasSteps;

    private LearningSession(IBrainServiceClient client, string sessionId, LearningCalibration calibration, ValenceReadout readout, LearningIdentity identity,
        double[] baselineMembrane, BrainServiceLimits limits, IActivityRecorder? recorder, PlasticWeights? initialWeights)
    {
        _client = client;
        SessionId = sessionId;
        Calibration = calibration;
        Readout = readout;
        Identity = identity;
        _baselineMembrane = baselineMembrane;
        _limits = limits;
        _recorder = recorder;
        IsPlastic = initialWeights is not null;
        RewardCount = initialWeights?.RewardCount ?? 0;
        ServiceTrialCount = initialWeights?.TrialCount ?? 0;
        Roles = new BrainRoleSets([], readout.MbonRootIds, [], []);
    }

    public string SessionId { get; }

    string? IBrainActivitySource.SessionId => _disposed ? null : SessionId;

    public string? Domain => DomainName;

    public LearningCalibration Calibration { get; }

    public ValenceReadout Readout { get; }

    public LearningIdentity Identity { get; }

    /// <summary>False for a frozen session (<see cref="OpenFrozenAsync"/>): no plastic weights, no reward calls.</summary>
    public bool IsPlastic { get; }

    /// <summary>Trials run by this object (the service's trial counter is <see cref="ServiceTrialCount"/>).</summary>
    public int TrialCount { get; private set; }

    /// <summary>Reward calls of the session's current weights (from the service; restored with imported weights).</summary>
    public int RewardCount { get; private set; }

    /// <summary>The service's trial counter for the current weights (a reset after simulated steps counts one trial).</summary>
    public int ServiceTrialCount { get; private set; }

    public LearningTrialResult? LastTrial { get; private set; }

    /// <summary>Input roots (odour PNs of the last trial) and readout roots (every MBON) for the viewer.</summary>
    public BrainRoleSets Roles { get; private set; }

    public bool IsRecordingEnabled { get; set; }

    public RecordedRun? LatestRun { get; private set; }

    public event EventHandler<RecordedRun>? RecordedRunAvailable;

    /// <summary>
    /// Creates a plastic mushroom_body session and checks that the service's domain and calibration fingerprints are
    /// the calibration's (otherwise <see cref="LearningFingerprintMismatchException"/>, and the session is deleted).
    /// </summary>
    public static Task<LearningSession> OpenAsync(
        IBrainServiceClient client,
        LearningCalibration calibration,
        LearningOptions? options = null,
        IActivityRecorder? recorder = null,
        CancellationToken cancellationToken = default) =>
        OpenCoreAsync(client, calibration, options, recorder, plastic: true, cancellationToken);

    /// <summary>
    /// Creates a frozen (plasticity-off) mushroom_body session that runs the same trials and readout (task 0011 L5
    /// control). Its identity holds the domain fingerprint served with the calibrated odours and the calibration
    /// checksum; reward and weight calls are refused.
    /// </summary>
    public static Task<LearningSession> OpenFrozenAsync(
        IBrainServiceClient client,
        LearningCalibration calibration,
        LearningOptions? options = null,
        IActivityRecorder? recorder = null,
        CancellationToken cancellationToken = default) =>
        OpenCoreAsync(client, calibration, options, recorder, plastic: false, cancellationToken);

    private static async Task<LearningSession> OpenCoreAsync(
        IBrainServiceClient client,
        LearningCalibration calibration,
        LearningOptions? options,
        IActivityRecorder? recorder,
        bool plastic,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(calibration);
        BrainServiceLimits limits;
        try
        {
            limits = (await client.GetBrainInfoAsync(cancellationToken)).ServiceLimits ?? BrainServiceLimits.Defaults;
        }
        catch (NotSupportedException)
        {
            limits = BrainServiceLimits.Defaults;
        }

        var session = await client.CreateSessionAsync(new CreateBrainSessionRequest
        {
            ExecutionMode = BrainExecutionMode.MushroomBody,
            TransmitterMode = BrainTransmitterMode.Transmitter,
            Plasticity = plastic ? true : null,
        }, cancellationToken);
        try
        {
            if (session.Plasticity != plastic)
            {
                throw new InvalidOperationException(plastic
                    ? "The brain service created a frozen session; it is older than task 0011 L3."
                    : "The brain service created a plastic session where a frozen one was requested.");
            }

            var domain = await client.GetMushroomBodyDomainAsync(cancellationToken);
            var readout = new ValenceReadout(domain.Compartments, options);
            PlasticWeights? weights = null;
            LearningIdentity identity;
            if (plastic)
            {
                weights = await client.ExportPlasticWeightsAsync(session.SessionId, cancellationToken);
                identity = LearningIdentity.From(weights);
            }
            else
            {
                var odours = await client.GetMushroomBodyOdoursAsync(cancellationToken);
                identity = LearningIdentity.Frozen(odours.DomainFingerprint, calibration.Sha256);
            }

            var mismatch = new List<string>();
            if (identity.DomainFingerprint != calibration.DomainFingerprint) mismatch.Add("domain_fingerprint");
            if (identity.CalibrationFingerprint != calibration.Sha256) mismatch.Add("calibration_fingerprint");
            if (mismatch.Count > 0)
            {
                throw new LearningFingerprintMismatchException(
                    $"The brain service's mushroom_body domain or calibration differs from {calibration.Path} ({string.Join(", ", mismatch)}).", mismatch);
            }

            // The state after a reset is fixed, so the membrane read now is every trial's starting membrane.
            var baseline = await client.ReadoutAsync(session.SessionId, readout.MbonRootIds, cancellationToken);
            return new LearningSession(client, session.SessionId, calibration, readout, identity,
                baseline.Neurons.Select(n => n.MembraneMillivolts).ToArray(), limits, recorder, weights);
        }
        catch
        {
            await TryDeleteAsync(client, session.SessionId);
            throw;
        }
    }

    /// <summary>Runs one trial of <paramref name="odourId"/> (id or rank); weights are kept, traces start empty.</summary>
    public async Task<LearningTrialResult> TrialAsync(string odourId, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var odour = Calibration.Odour(odourId);
        if (odour.PnRootIds.Count > _limits.MaxStimulusEntries)
        {
            throw new InvalidOperationException($"{odour.OdourId} drives {odour.PnRootIds.Count} roots; the service accepts {_limits.MaxStimulusEntries}.");
        }

        await _client.ResetSessionAsync(SessionId, resetWeights: false, cancellationToken);
        if (_hasSteps)
        {
            ServiceTrialCount++; // the service counts a reset after simulated steps as one trial
            _hasSteps = false;
        }

        var record = IsRecordingEnabled || _recorder is not null;
        ActivitySegmentCapture? capture = null;
        if (record)
        {
            _sessionRoots ??= await _client.GetAllSessionRootsAsync(SessionId, cancellationToken);
            capture = new ActivitySegmentCapture(_client, SessionId, _sessionRoots,
                new BrainRecordRequest { EverySteps = Readout.Options.RecordEverySteps, Roots = BrainRecordRoots.Session });
        }

        var stimulus = odour.PnRootIds.Select(root => new BrainStimulus(root, odour.AmplitudeMillivoltsPerMs)).ToArray();
        var wall = 0.0;
        var (driveSpikes, driveWall) = await RunStepsAsync(Calibration.DriveSteps, stimulus, capture, cancellationToken);
        var segments = new List<ActivitySegment>();
        if (capture is not null)
        {
            segments.Add(capture.Complete($"drive {odour.OdourId}"));
        }

        var (settleSpikes, settleWall) = await RunStepsAsync(Calibration.SettleSteps, [], capture, cancellationToken);
        if (capture is not null)
        {
            segments.Add(capture.Complete("settle"));
        }

        wall += driveWall + settleWall;
        var readout = await _client.ReadoutAsync(SessionId, Readout.MbonRootIds, cancellationToken);
        if (readout.Neurons.Count != Readout.MbonRootIds.Count || readout.Neurons.Select(n => n.RootId).SequenceEqual(Readout.MbonRootIds) is false)
        {
            throw new InvalidOperationException("The MBON readout did not return the requested roots in order.");
        }

        var response = Readout.Evaluate(
            readout.Neurons.Select(n => n.CumulativeSpikeCount).ToArray(),
            readout.Neurons.Select((n, index) => n.MembraneMillivolts - _baselineMembrane[index]).ToArray());
        var result = new LearningTrialResult(TrialCount, odour.OdourId, response, driveSpikes, settleSpikes, wall);
        TrialCount++;
        LastTrial = result;
        Roles = new BrainRoleSets(odour.PnRootIds, Readout.MbonRootIds, [], []);
        if (segments.Count > 0)
        {
            foreach (var segment in segments)
            {
                _recorder?.AddSegment(segment);
            }

            if (IsRecordingEnabled)
            {
                await PublishRunAsync(result, segments, cancellationToken);
            }
        }

        return result;
    }

    /// <summary>Applies reward r in [-1, 1] to the traces of the last trial (the service rejects other values).</summary>
    public async Task<BrainRewardResult> RewardAsync(double value, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        RequirePlastic();
        var result = await _client.RewardAsync(SessionId, new BrainRewardRequest { Value = value }, cancellationToken);
        RewardCount = result.RewardCount;
        ServiceTrialCount = result.TrialCount;
        return result;
    }

    /// <summary>The current weights (export body: checksum, fingerprints, counters).</summary>
    public async Task<PlasticWeights> SnapshotAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        RequirePlastic();
        var weights = await _client.ExportPlasticWeightsAsync(SessionId, cancellationToken);
        RewardCount = weights.RewardCount;
        ServiceTrialCount = weights.TrialCount;
        return weights;
    }

    /// <summary>Imports <paramref name="weights"/> (the service checks fingerprints, checksum and bounds).</summary>
    public async Task<PlasticWeightsImportResult> RestoreAsync(PlasticWeights weights, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(weights);
        RequirePlastic();
        var differences = Identity.Differences(LearningIdentity.From(weights));
        if (differences.Count > 0)
        {
            throw new LearningFingerprintMismatchException($"The weights belong to another domain, calibration or rule ({string.Join(", ", differences)}).", differences);
        }

        var result = await _client.ImportPlasticWeightsAsync(SessionId, weights, cancellationToken);
        RewardCount = result.RewardCount;
        ServiceTrialCount = result.TrialCount;
        return result;
    }

    /// <summary>Sets every weight back to w0 (counters 0).</summary>
    public async Task<PlasticWeightsImportResult> ResetWeightsAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        RequirePlastic();
        var result = await _client.ResetPlasticWeightsAsync(SessionId, cancellationToken);
        RewardCount = result.RewardCount;
        ServiceTrialCount = result.TrialCount;
        return result;
    }

    /// <summary>w/w0 per compartment (for the LEARNING overlay).</summary>
    public Task<CompartmentWeights> GetCompartmentWeightsAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!IsPlastic)
        {
            // Frozen: every weight is w0 (the overlay shows w/w0 = 1).
            return Task.FromResult(new CompartmentWeights { SessionId = SessionId, WeightsSha256 = string.Empty, RewardCount = 0, TrialCount = ServiceTrialCount, Compartments = [] });
        }

        return _client.GetCompartmentWeightsAsync(SessionId, cancellationToken);
    }

    private void RequirePlastic()
    {
        if (!IsPlastic)
        {
            throw new InvalidOperationException("This learning session is frozen (plasticity off): rewards and weight calls are not available.");
        }
    }

    /// <summary>The LEARNING overlay of a trial with the given compartment weights.</summary>
    public LearningOverlay BuildOverlay(LearningTrialResult trial, CompartmentWeights weights)
    {
        ArgumentNullException.ThrowIfNull(trial);
        ArgumentNullException.ThrowIfNull(weights);
        var byName = weights.Compartments.ToDictionary(c => c.Compartment, StringComparer.Ordinal);
        var responses = trial.Response.Compartments.ToDictionary(c => c.Compartment, StringComparer.Ordinal);
        var compartments = Readout.Compartments.Select(c =>
        {
            var w = byName.TryGetValue(c.Compartment, out var found) ? found : null;
            return new LearningOverlayCompartment(c.Compartment, c.Label, w?.MeanRatio ?? 1.0, w?.MinRatio ?? 1.0, w?.PairsBelowW0 ?? 0, responses[c.Compartment].Score, c.MbonRootIds);
        }).ToArray();
        var title = string.Create(CultureInfo.InvariantCulture, $"Trial {trial.TrialIndex + 1} · {trial.OdourId} · rewards so far {weights.RewardCount}");
        return new LearningOverlay(title, Plastic: IsPlastic, trial.Response.Approach, trial.Response.Avoid, trial.Valence, compartments);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        await TryDeleteAsync(_client, SessionId);
    }

    private async Task<(int Spikes, double Wall)> RunStepsAsync(int steps, IReadOnlyList<BrainStimulus> stimulus, ActivitySegmentCapture? capture, CancellationToken cancellationToken)
    {
        var chunkLimit = capture is null ? _limits.MaxStepsPerRequest : Math.Min(_limits.MaxStepsPerRequest, _limits.MaxRecordFrames * Readout.Options.RecordEverySteps);
        var spikes = 0;
        var wall = 0.0;
        for (var done = 0; done < steps;)
        {
            var chunk = Math.Min(chunkLimit, steps - done);
            var request = new BrainStepRequest { Steps = chunk, Stimulus = stimulus, MaxReturnedEvents = 1 };
            var result = capture is null
                ? await _client.StepAsync(SessionId, request, cancellationToken)
                : await capture.StepAsync(request, cancellationToken);
            spikes += result.TotalSpikes;
            wall += result.EngineWallSeconds;
            done += chunk;
            _hasSteps = true;
        }

        return (spikes, wall);
    }

    private async Task PublishRunAsync(LearningTrialResult trial, IReadOnlyList<ActivitySegment> segments, CancellationToken cancellationToken)
    {
        var builder = new RecordedRunBuilder();
        foreach (var segment in segments)
        {
            builder.AddSegment(segment);
        }

        var weights = await GetCompartmentWeightsAsync(cancellationToken);
        var summary = string.Create(CultureInfo.InvariantCulture,
            $"approach {trial.Response.Approach:0.###} · avoid {trial.Response.Avoid:0.###} · V {trial.Valence:+0.###;-0.###;0}");
        var run = builder.Build($"Learning trial {trial.TrialIndex + 1}: {trial.OdourId}", SessionId, DomainName, Roles, summary);
        LatestRun = run.WithLearning(BuildOverlay(trial, weights));
        RecordedRunAvailable?.Invoke(this, LatestRun);
    }

    private static async Task TryDeleteAsync(IBrainServiceClient client, string sessionId)
    {
        try
        {
            await client.DeleteSessionAsync(sessionId, CancellationToken.None);
        }
        catch (Exception exception) when (exception is BrainServiceException or HttpRequestException or TaskCanceledException)
        {
            // The session is gone or the service is down; nothing else to release.
        }
    }
}
