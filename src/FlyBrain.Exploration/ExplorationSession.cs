using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using FlyBrain.BrainClient;
using FlyBrain.Common;
using FlyBrain.Learning;
using FlyBrain.Visualization;
using FlyBrain.Visualization.Recording;
using FlyBrain.Visualization.Viewer;

namespace FlyBrain.Exploration;

/// <summary>Activity of the recorded roots at one hop distance from the stimulus.</summary>
public sealed record HopActivity(
    int Hop,
    int DomainRoots,
    int RecordedRoots,
    int SpikingRoots,
    int Spikes,
    int? FirstSpikeStep,
    double MaxAbsDeltaMillivolts);

public sealed record ExplorationResult(
    RecordedRun Run,
    ExplorationPlan Plan,
    IReadOnlyList<HopActivity> Hops,
    string HopSource,
    string? UnsafeStatus,
    TimeSpan Elapsed,
    TimeSpan? SelectionPassElapsed)
{
    /// <summary>Hops (from 0) at which at least one recorded root spiked.</summary>
    public IReadOnlyList<int> HopsWithSpikes => Hops.Where(h => h.Hop >= 0 && h.SpikingRoots > 0).Select(h => h.Hop).ToArray();
}

/// <summary>A refused or failed exploration (limit, unknown root, busy service); the message names the cause.</summary>
public sealed class ExplorationException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// The EXPLORE sandbox's own brain session: created for the chosen domain on the first run, replaced when the
/// domain changes, deleted by <see cref="ReleaseAsync"/>. It never touches Topo or Trader sessions.
/// </summary>
public sealed class ExplorationSession(IBrainServiceClient client, LayoutDiskCache? layoutCache = null, string? repositoryRoot = null) : IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public string? SessionId { get; private set; }

    public string? Domain { get; private set; }

    public IReadOnlyList<NeuronLayoutEntry>? Layout { get; private set; }

    public BrainServiceLimits Limits { get; private set; } = BrainServiceLimits.Defaults;

    /// <summary>Glomerulus channels of the mushroom_body domain (loaded with a mushroom_body session), or null.</summary>
    public MushroomBodyChannels? Channels { get; private set; }

    /// <summary>Calibrated odours of the mushroom_body domain (L2 artifact via the service), or null.</summary>
    public MushroomBodyOdours? Odours { get; private set; }

    /// <summary>Why <see cref="Odours"/> is null in a mushroom_body session (no artifact, other domain, old service).</summary>
    public string? OdoursUnavailableReason { get; private set; }

    /// <summary>
    /// MBON approach/avoid readout of the mushroom_body domain (task 0011 L4), for the LEARNING overlay of sandbox runs;
    /// null in other domains or with a service that does not list the MBONs of each compartment.
    /// </summary>
    public ValenceReadout? Readout { get; private set; }

    /// <summary>Creates (or reuses) the sandbox session for <paramref name="domain"/> and loads its layout.</summary>
    public async Task EnsureSessionAsync(string domain, IProgress<string>? progress = null, CancellationToken cancellationToken = default)
    {
        if (SessionId is not null && Domain == domain && Layout is not null)
        {
            return;
        }

        await ReleaseAsync();
        try
        {
            var info = await client.GetBrainInfoAsync(cancellationToken);
            Limits = info.ServiceLimits ?? BrainServiceLimits.Defaults;
        }
        catch (Exception exception) when (exception is BrainServiceException or HttpRequestException or NotSupportedException)
        {
            Limits = BrainServiceLimits.Defaults; // older service: validate against the shipped defaults
        }

        progress?.Report(domain switch
        {
            ExplorationDomains.Whole => "Creating a whole-brain session (139,255 neurons; the first one prepares the whole domain, which can take a while)...",
            ExplorationDomains.MushroomBody => "Creating a mushroom-body session (5,837 neurons, transmitter mode; the first one prepares the domain in about 10 s)...",
            _ => "Creating a reference session...",
        });
        BrainSession session;
        try
        {
            // The mushroom_body domain needs signed transmitters (APL inhibition); the other sandbox domains stay unsigned.
            session = await client.CreateSessionAsync(new CreateBrainSessionRequest
            {
                ExecutionMode = domain switch
                {
                    ExplorationDomains.Whole => BrainExecutionMode.Whole,
                    ExplorationDomains.MushroomBody => BrainExecutionMode.MushroomBody,
                    _ => BrainExecutionMode.Reference,
                },
                TransmitterMode = domain == ExplorationDomains.MushroomBody ? BrainTransmitterMode.Transmitter : BrainTransmitterMode.Unsigned,
            }, cancellationToken);
        }
        catch (BrainServiceException exception)
        {
            throw new ExplorationException($"The brain service refused the sandbox session: {exception.Code} ({exception.Message}).", exception);
        }

        SessionId = session.SessionId;
        Domain = domain;
        if (domain == ExplorationDomains.MushroomBody)
        {
            try
            {
                Channels = await client.GetMushroomBodyChannelsAsync(cancellationToken);
            }
            catch (Exception exception) when (exception is BrainServiceException or NotSupportedException)
            {
                throw new ExplorationException($"The mushroom-body channels could not be loaded: {exception.Message}", exception);
            }

            try
            {
                Odours = await client.GetMushroomBodyOdoursAsync(cancellationToken);
            }
            catch (BrainServiceException exception)
            {
                // Optional: glomerulus channels still work without a calibration.
                OdoursUnavailableReason = $"{exception.Code}: {exception.Message}";
            }
            catch (NotSupportedException)
            {
                OdoursUnavailableReason = "this brain client does not serve calibrated odours";
            }

            try
            {
                var domainInfo = await client.GetMushroomBodyDomainAsync(cancellationToken);
                Readout = domainInfo.Compartments.All(c => c.MbonRootIds.Count > 0) ? new ValenceReadout(domainInfo.Compartments, ReadoutOptions()) : null;
            }
            catch (Exception exception) when (exception is BrainServiceException or NotSupportedException or InvalidOperationException)
            {
                Readout = null; // optional: the sandbox runs without the LEARNING overlay
            }
        }

        progress?.Report($"Loading positions of {session.NeuronCount:N0} neurons...");
        Layout = layoutCache is null
            ? await client.GetFullSessionLayoutAsync(session.SessionId, cancellationToken: cancellationToken)
            : await layoutCache.GetOrLoadAsync(client, session.SessionId, cancellationToken);
    }

    private LearningOptions ReadoutOptions()
    {
        var root = repositoryRoot ?? RepositoryLocator.TryFindRoot(AppContext.BaseDirectory);
        var path = root is null ? null : LearningOptions.DefaultPath(root);
        return path is not null && File.Exists(path) ? LearningOptions.Load(path) : new LearningOptions();
    }

    /// <summary>The roots a preset stimulates in the current domain (layout order).</summary>
    public IReadOnlyList<long> ResolveStimulusRoots(ExplorationPreset preset)
    {
        var layout = Layout ?? throw new InvalidOperationException("No sandbox session.");
        switch (preset.Kind)
        {
            case ExplorationKinds.SingleRoot:
                var root = preset.RootId ?? 0;
                return layout.Any(entry => entry.RootId == root) ? [root] : throw new ExplorationException($"Root {root} is not in the {Domain} domain.");
            case ExplorationKinds.TopoToken:
                var channels = TopoChannels(preset.Token ?? string.Empty);
                var inDomain = layout.Select(entry => entry.RootId).ToHashSet();
                return channels.Where(inDomain.Contains).ToArray();
            case ExplorationKinds.CellType:
                return layout.Where(entry => string.Equals(entry.CellType, preset.CellType, StringComparison.Ordinal)).Select(entry => entry.RootId).ToArray();
            case ExplorationKinds.GlomerulusChannel:
                var channel = Channels?.Find(preset.Glomerulus ?? string.Empty)
                    ?? throw new ExplorationException(Channels is null
                        ? "Glomerulus channels exist only in the mushroom_body domain."
                        : $"No glomerulus channel '{preset.Glomerulus}'. Channels: {string.Join(", ", Channels.Channels.Select(c => c.Glomerulus))}.");
                var inLayout = layout.Select(entry => entry.RootId).ToHashSet();
                return channel.RootIds.Where(inLayout.Contains).ToArray();
            case ExplorationKinds.CalibratedOdour:
                var odour = FindOdour(preset.Odour);
                var layoutRoots = layout.Select(entry => entry.RootId).ToHashSet();
                return odour.PnRootIds.Where(layoutRoots.Contains).ToArray();
            default:
                throw new ExplorationException($"Unknown preset kind '{preset.Kind}'.");
        }
    }

    /// <summary>
    /// The preset as it runs: a calibrated odour always uses its calibrated drive (amplitude x factor, drive steps,
    /// one pulse, settle steps) from the L2 artifact; every other kind is returned unchanged.
    /// </summary>
    public ExplorationPreset Effective(ExplorationPreset preset)
    {
        ArgumentNullException.ThrowIfNull(preset);
        if (preset.Kind != ExplorationKinds.CalibratedOdour)
        {
            return preset;
        }

        var odour = FindOdour(preset.Odour);
        return preset with
        {
            Odour = odour.OdourId,
            Amplitude = odour.AmplitudeMillivoltsPerMs,
            PulseSteps = Odours!.DriveSteps,
            Repetitions = 1,
            GapSteps = 0,
            SettleSteps = Odours.SettleSteps,
        };
    }

    private CalibratedOdour FindOdour(string? idOrRank)
    {
        if (Odours is null)
        {
            throw new ExplorationException(Domain != ExplorationDomains.MushroomBody
                ? "Calibrated odours exist only in the mushroom_body domain."
                : $"No calibrated odours are available ({OdoursUnavailableReason ?? "unknown reason"}).");
        }

        return Odours.Find(idOrRank ?? string.Empty)
            ?? throw new ExplorationException($"No calibrated odour '{idOrRank}'. Use an id or rank 1-{Odours.OdourCount}: {string.Join(", ", Odours.Odours.Select(o => o.OdourId))}.");
    }

    /// <summary>
    /// Runs a validated plan in the sandbox session and records it. Reference: every step of every root. Whole:
    /// a fast selection pass (one frame per request, top_changed k) picks one fixed set of the k most changed roots
    /// for the whole run, then the session is reset and the run is recorded for those roots every k steps; the
    /// dynamics are deterministic, so both passes compute the same activity. Unsafe dynamics stop the run and are
    /// reported with the frames recorded so far.
    /// </summary>
    public async Task<ExplorationResult> RunAsync(ExplorationPlan plan, IProgress<string>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await EnsureSessionAsync(plan.Domain, progress, cancellationToken);
            var problems = ExplorationValidator.Validate(plan, Limits);
            if (problems.Count > 0)
            {
                throw new ExplorationException("Not sent: " + string.Join("; ", problems) + ".");
            }

            var sessionId = SessionId!;
            var layoutRoots = Layout!.Select(entry => entry.RootId).ToArray();
            var stopwatch = Stopwatch.StartNew();
            var requests = plan.Requests(Limits);
            TimeSpan? selectionElapsed = null;
            BrainRecordRequest record;
            if (plan.TopChanged is { } k)
            {
                progress?.Report($"Selection pass: finding the {k:N0} most changed neurons...");
                var selection = await SelectTopChangedAsync(sessionId, plan, requests, k, cancellationToken);
                selectionElapsed = stopwatch.Elapsed;
                record = new BrainRecordRequest { EverySteps = plan.RecordEverySteps, Roots = BrainRecordRoots.FromRootIds(selection) };
            }
            else
            {
                record = new BrainRecordRequest { EverySteps = plan.RecordEverySteps, Roots = BrainRecordRoots.Session };
            }

            await Call(() => client.ResetSessionAsync(sessionId, cancellationToken));
            var capture = new ActivitySegmentCapture(client, sessionId, layoutRoots, record);
            var builder = new RecordedRunBuilder();
            string? unsafeStatus = null;
            var done = 0;
            for (var index = 0; index < requests.Count; index++)
            {
                var request = requests[index];
                var block = plan.Blocks[request.BlockIndex];
                progress?.Report($"{block.Label}: steps {done + 1}-{done + request.Steps} of {plan.TotalSteps}...");
                try
                {
                    await capture.StepAsync(StepRequest(plan, request), cancellationToken);
                }
                catch (BrainServiceException exception) when (exception.Code is "RUNAWAY_ACTIVITY" or "NUMERICAL_FAILURE")
                {
                    unsafeStatus = $"{exception.Code}: {exception.Message}";
                    if (capture.PendingFrameCount > 0)
                    {
                        builder.AddSegment(capture.Complete(block.Label + " (stopped)"));
                    }

                    break;
                }
                catch (BrainServiceException exception)
                {
                    throw new ExplorationException($"The brain service refused a step: {exception.Code} ({exception.Message}).", exception);
                }

                done += request.Steps;
                var lastOfBlock = index == requests.Count - 1 || requests[index + 1].BlockIndex != request.BlockIndex;
                if (lastOfBlock)
                {
                    builder.AddSegment(capture.Complete(block.Label));
                }
            }

            if (builder.Segments.Count == 0)
            {
                throw new ExplorationException(unsafeStatus is null ? "Nothing was recorded." : $"The run stopped before the first frame: {unsafeStatus}.");
            }

            progress?.Report("Hop distances...");
            var (hops, hopSource) = await HopsAsync(sessionId, plan, cancellationToken);
            var roles = new BrainRoleSets(plan.StimulusRoots, [], [], []);
            var draft = builder.Build("draft", sessionId, plan.Domain, roles);
            var activity = HopActivityOf(draft, layoutRoots, hops, plan.MaxHops);
            var reached = activity.Where(h => h.Hop >= 0 && h.SpikingRoots > 0).Select(h => h.Hop.ToString(CultureInfo.InvariantCulture)).ToArray();
            var spiking = activity.Sum(h => h.SpikingRoots);
            var summary = string.Create(CultureInfo.InvariantCulture,
                $"{(reached.Length == 0 ? "no spikes" : $"spikes at hops {string.Join(", ", reached)}")} ({hopSource}) · {spiking:N0} recorded neurons spiked · {done} steps · {stopwatch.Elapsed.TotalSeconds:0.0} s{(unsafeStatus is null ? string.Empty : $" · STOPPED: {unsafeStatus}")}");
            var run = builder.Build($"Explore: {plan.Preset.Name} ({plan.Domain})", sessionId, plan.Domain, roles, summary);
            if (plan.Domain == ExplorationDomains.MushroomBody && Readout is { } readout)
            {
                // The sandbox session is frozen: the LEARNING overlay shows w/w0 = 1 and the run's MBON approach/avoid response.
                run = run.WithLearning(LearningOverlays.FromFrozenRun(run, readout, $"EXPLORE {plan.Preset.Name}"));
            }

            return new ExplorationResult(run, plan, activity, hopSource, unsafeStatus, stopwatch.Elapsed, selectionElapsed);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Deletes the sandbox session (if any).</summary>
    public async Task ReleaseAsync()
    {
        var sessionId = SessionId;
        SessionId = null;
        Domain = null;
        Layout = null;
        Channels = null;
        Odours = null;
        OdoursUnavailableReason = null;
        Readout = null;
        if (sessionId is null)
        {
            return;
        }

        try
        {
            await client.DeleteSessionAsync(sessionId, CancellationToken.None);
        }
        catch (Exception exception) when (exception is BrainServiceException or HttpRequestException or TaskCanceledException)
        {
            // The service may already be gone.
        }
    }

    public async ValueTask DisposeAsync()
    {
        await ReleaseAsync();
        _gate.Dispose();
    }

    internal static IReadOnlyList<HopActivity> HopActivityOf(RecordedRun run, IReadOnlyList<long> layoutRoots, sbyte[] hops, int maxHops)
    {
        var layoutIndex = layoutRoots.Select((root, index) => (root, index)).ToDictionary(pair => pair.root, pair => pair.index);
        var recordedHop = run.RootIds.Select(root => layoutIndex.TryGetValue(root, out var i) && i < hops.Length ? (int)hops[i] : -1).ToArray();
        var spikes = new int[run.RootIds.Count];
        var firstSpike = new int?[run.RootIds.Count];
        var maxDelta = new double[run.RootIds.Count];
        foreach (var frame in run.Frames)
        {
            for (var k = 0; k < frame.SpikingIndices.Length; k++)
            {
                var i = frame.SpikingIndices[k];
                spikes[i] += frame.SpikeCounts.Length > 0 ? frame.SpikeCounts[k] : 1;
                firstSpike[i] ??= frame.Step;
            }

            if (frame.HasMembrane && run.BaselineMembrane is { } baseline)
            {
                for (var i = 0; i < maxDelta.Length; i++)
                {
                    maxDelta[i] = Math.Max(maxDelta[i], Math.Abs(frame.Membrane[i] - baseline[i]));
                }
            }
        }

        var result = new List<HopActivity>();
        foreach (var hop in Enumerable.Range(0, maxHops + 1).Append(-1))
        {
            var members = Enumerable.Range(0, recordedHop.Length).Where(i => recordedHop[i] == hop).ToArray();
            var domainRoots = hops.Count(value => value == hop);
            if (domainRoots == 0 && members.Length == 0)
            {
                continue;
            }

            var spiking = members.Where(i => spikes[i] > 0).ToArray();
            result.Add(new HopActivity(
                hop,
                domainRoots,
                members.Length,
                spiking.Length,
                spiking.Sum(i => spikes[i]),
                spiking.Length == 0 ? null : spiking.Min(i => firstSpike[i]),
                members.Length == 0 ? 0 : members.Max(i => maxDelta[i])));
        }

        return result;
    }

    private async Task<(sbyte[] Hops, string Source)> HopsAsync(string sessionId, ExplorationPlan plan, CancellationToken cancellationToken)
    {
        var sources = plan.StimulusRoots.Take(Limits.MaxStimulusEntries).ToArray();
        var result = await Call(() => client.GetHopsAsync(sessionId, new BrainHopsRequest { SourceRootIds = sources, MaxHops = plan.MaxHops }, cancellationToken));
        var domainHops = result.DomainHops();
        if (domainHops is not null)
        {
            // Domain metadata hops count from the domain's own inputs; use them only when the stimulus is among them.
            var layoutIndex = Layout!.Select((entry, index) => (entry.RootId, index)).ToDictionary(pair => pair.RootId, pair => pair.index);
            if (sources.All(root => layoutIndex.TryGetValue(root, out var i) && domainHops[i] == 0))
            {
                return (domainHops, "hops from the domain metadata");
            }
        }

        return (result.GraphHops(), "graph distance from the stimulated roots");
    }

    private async Task<long[]> SelectTopChangedAsync(string sessionId, ExplorationPlan plan, IReadOnlyList<ExplorationRequest> requests, int k, CancellationToken cancellationToken)
    {
        await Call(() => client.ResetSessionAsync(sessionId, cancellationToken));
        var spiked = new HashSet<long>();
        var change = new Dictionary<long, float>();
        foreach (var request in requests)
        {
            var record = new BrainRecordRequest { EverySteps = request.Steps, Roots = BrainRecordRoots.TopChangedRoots(k) };
            BrainStepRecording recording;
            try
            {
                (_, recording) = await client.StepWithRecordingAsync(sessionId, StepRequest(plan, request), record, cancellationToken);
            }
            catch (BrainServiceException exception) when (exception.Code is "RUNAWAY_ACTIVITY" or "NUMERICAL_FAILURE")
            {
                break; // the recording pass will stop at the same step and report it
            }
            catch (BrainServiceException exception)
            {
                throw new ExplorationException($"The brain service refused the selection pass: {exception.Code} ({exception.Message}).", exception);
            }

            var decoded = RecordingDecoder.Decode(recording);
            var frame = decoded.Frames[^1];
            for (var i = 0; i < decoded.RootIds.Count; i++)
            {
                var root = decoded.RootIds[i];
                if (frame.IsSpiking(i))
                {
                    spiked.Add(root);
                }

                var delta = decoded.BaselineMembrane is null ? 0f : Math.Abs(frame.Membrane[i] - decoded.BaselineMembrane[i]);
                change[root] = Math.Max(change.GetValueOrDefault(root), delta);
            }
        }

        // Same ranking as the service: spiked first, then the largest change, ties by root id.
        return change.Keys
            .OrderByDescending(spiked.Contains)
            .ThenByDescending(root => change[root])
            .ThenBy(root => root)
            .Take(k)
            .Order()
            .ToArray();
    }

    private static BrainStepRequest StepRequest(ExplorationPlan plan, ExplorationRequest request) => new()
    {
        Steps = request.Steps,
        Stimulus = request.Stimulated ? plan.StimulusRoots.Select(root => new BrainStimulus(root, plan.Preset.Amplitude)).ToArray() : [],
        MaxReturnedEvents = 1,
    };

    private IReadOnlyList<long> TopoChannels(string token)
    {
        var root = repositoryRoot ?? RepositoryLocator.FindRoot();
        var path = Path.Combine(RepositoryLocator.ModuleDirectory(root, "topo"), "config", "brain-channels.json");
        using var document = JsonDocument.Parse(File.ReadAllText(path)); // read-only: Topo's frozen channel map
        return document.RootElement.GetProperty("channels").TryGetProperty(token, out var channel)
            ? channel.EnumerateArray().Select(value => value.GetInt64()).ToArray()
            : throw new ExplorationException($"Topo has no token '{token}'.");
    }

    private static async Task<T> Call<T>(Func<Task<T>> call)
    {
        try
        {
            return await call();
        }
        catch (BrainServiceException exception)
        {
            throw new ExplorationException($"The brain service refused the request: {exception.Code} ({exception.Message}).", exception);
        }
    }
}
