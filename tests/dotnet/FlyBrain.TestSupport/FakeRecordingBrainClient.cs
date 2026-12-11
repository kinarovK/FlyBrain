using System.Net;
using FlyBrain.BrainClient;

namespace FlyBrain.TestSupport;

/// <summary>
/// Deterministic in-memory stand-in for the brain service that also answers the step <c>record</c> option
/// with the real wire format (float32 baseline + float16 delta, spike indices), so producers and the viewer
/// can be tested without a brain. Each stimulated root spikes on the first step of the request and nudges
/// three "downstream" roots; membrane relaxes slowly toward rest. Every step request is kept in
/// <see cref="StepRequests"/>.
/// </summary>
public sealed class FakeRecordingBrainClient : IBrainServiceClient
{
    public const double RestMillivolts = -52;

    private readonly long[] _roots;
    private readonly Dictionary<long, int> _index;
    private readonly double[] _membrane;
    private readonly int[] _spikes;
    private int _step;
    private int _sessionCounter;

    public FakeRecordingBrainClient(IReadOnlyList<long> rootIds)
    {
        _roots = rootIds.ToArray();
        _index = _roots.Select((root, index) => (root, index)).ToDictionary(pair => pair.root, pair => pair.index);
        _membrane = new double[_roots.Length];
        _spikes = new int[_roots.Length];
        Reset();
    }

    public FakeRecordingBrainClient(int rootCount, long firstRoot = 1000)
        : this(Enumerable.Range(0, rootCount).Select(i => firstRoot + (i * 3L)).ToArray())
    {
    }

    public IReadOnlyList<long> RootIds => _roots;

    public List<BrainStepRequest> StepRequests { get; } = [];

    public List<string> DeletedSessions { get; } = [];

    public string? LastSessionId { get; private set; }

    /// <summary>Reported in layout pages (null = a service without positions checksum).</summary>
    public string? PositionsChecksum { get; set; }

    public int LayoutPageRequests { get; private set; }

    public BrainExecutionMode? LastExecutionMode { get; private set; }

    public BrainTransmitterMode? LastTransmitterMode { get; private set; }

    /// <summary>Returned by <see cref="GetMushroomBodyChannelsAsync"/>; null = a client without channel support.</summary>
    public MushroomBodyChannels? MushroomBodyChannels { get; set; }

    public int ChannelRequests { get; private set; }

    public Task<MushroomBodyChannels> GetMushroomBodyChannelsAsync(CancellationToken cancellationToken = default)
    {
        ChannelRequests++;
        return MushroomBodyChannels is null ? throw new NotSupportedException() : Task.FromResult(MushroomBodyChannels);
    }

    /// <summary>Returned by <see cref="GetMushroomBodyOdoursAsync"/>; null = a client without odour support.</summary>
    public MushroomBodyOdours? MushroomBodyOdours { get; set; }

    public int OdourRequests { get; private set; }

    public Task<MushroomBodyOdours> GetMushroomBodyOdoursAsync(CancellationToken cancellationToken = default)
    {
        OdourRequests++;
        return MushroomBodyOdours is null ? throw new NotSupportedException() : Task.FromResult(MushroomBodyOdours);
    }

    /// <summary>Returned by <see cref="GetMushroomBodyDomainAsync"/>; null = a client without domain metadata.</summary>
    public MushroomBodyDomainInfo? MushroomBodyDomain { get; set; }

    public Task<MushroomBodyDomainInfo> GetMushroomBodyDomainAsync(CancellationToken cancellationToken = default) =>
        MushroomBodyDomain is null ? throw new NotSupportedException() : Task.FromResult(MushroomBodyDomain);

    /// <summary>Domain metadata whose compartments (PAM, PPL1, mixed) own the given fake roots as MBONs (task 0011 L4).</summary>
    public static MushroomBodyDomainInfo DomainOver(params (string Compartment, string Label, double Pam, double Ppl1, long[] Mbons)[] compartments)
    {
        using var summary = System.Text.Json.JsonDocument.Parse("{\"neurons_by_group\":{}}");
        return new MushroomBodyDomainInfo
        {
            Domain = "mushroom_body", RuleVersion = "mushroom-body-domain-v1", RequiredTransmitterMode = "transmitter", Summary = summary.RootElement.Clone(),
            Compartments = compartments.Select(c => new MushroomBodyCompartment
            {
                Compartment = c.Compartment, MbonCount = c.Mbons.Length, KcMbonSynapses = 1, DanMbonSynapses = 1, SharePam = c.Pam, SharePpl1 = c.Ppl1, SharePpl2 = 0,
                Label = c.Label, MainDanTypes = [], MbonRootIds = [.. c.Mbons],
            }).ToList(),
            PreparationSeconds = 0, PreflightRequiredBytes = 0,
        };
    }

    /// <summary>Calibrated odours over consecutive fake roots: odour i owns <paramref name="rootsPerOdour"/> roots.</summary>
    public static MushroomBodyOdours OdoursOver(IReadOnlyList<long> roots, int odourCount, int rootsPerOdour, double amplitude = 20.0, int driveSteps = 300, int settleSteps = 500)
    {
        var odours = Enumerable.Range(0, odourCount).Select(i => new CalibratedOdour
        {
            OdourId = $"odour-{i + 1:00}", Rank = i + 1, Glomeruli = ["DA1", "VA2", "DL1", "DM2"], ChannelIds = ["glom-DA1", "glom-VA2", "glom-DL1", "glom-DM2"],
            PnRootIds = roots.Skip(i * rootsPerOdour).Take(rootsPerOdour).ToList(), AmplitudeFactor = 1.0, AmplitudeMillivoltsPerMs = amplitude, KcFraction = 0.05, KcActive = 259,
        }).ToList();
        return new MushroomBodyOdours
        {
            Domain = "mushroom_body", RuleVersion = "mushroom-body-domain-v1", DomainFingerprint = new string('a', 64), CalibrationArtifact = "modules/learning/config/mb-calibration-v1.json",
            DriveMs = driveSteps / 10.0, DriveSteps = driveSteps, SettleSteps = settleSteps, MeanJaccard = 0.08, MaxJaccard = 0.25, OdourCount = odours.Count, Odours = odours,
        };
    }

    /// <summary>Channels with the given glomeruli, each owning consecutive fake roots (first root of the fake first).</summary>
    public static MushroomBodyChannels ChannelsOver(IReadOnlyList<long> roots, params (string Glomerulus, int Count)[] channels)
    {
        var next = 0;
        var list = new List<GlomerulusChannel>();
        foreach (var (glomerulus, count) in channels)
        {
            list.Add(new GlomerulusChannel { ChannelId = $"glom-{glomerulus}", Rank = list.Count + 1, Glomerulus = glomerulus, PnCellTypes = [$"{glomerulus}_adPN"], RootIds = roots.Skip(next).Take(count).ToList(), PnKcSynapses = 100 - list.Count, KcsContacted = 10 });
            next += count;
        }

        return new MushroomBodyChannels { Domain = "mushroom_body", RuleVersion = "mushroom-body-domain-v1", Order = "fake", ChannelCount = list.Count, Channels = list };
    }

    public Task<BrainReadiness> GetReadinessAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(new BrainReadiness(HttpStatusCode.OK, new BrainReadyResult { Status = "ready", StartupTimings = new(), ServiceVersion = "fake" }));

    public Task<BrainInfo> GetBrainInfoAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<BrainSession> CreateSessionAsync(CreateBrainSessionRequest request, CancellationToken cancellationToken = default)
    {
        LastSessionId = $"fake-{++_sessionCounter}";
        LastExecutionMode = request.ExecutionMode;
        LastTransmitterMode = request.TransmitterMode;
        Reset();
        return Task.FromResult(new BrainSession
        {
            ApiVersion = "v1",
            SessionId = LastSessionId,
            Status = "ready",
            ExecutionMode = request.ExecutionMode,
            NeuronCount = _roots.Length,
            TransmitterMode = "unsigned",
            ResolvedConfiguration = new BrainResolvedConfiguration
            {
                NeuralFormat = "fake",
                NeuralVersion = 1,
                TransmitterMode = request.TransmitterMode,
                ExecutionMode = request.ExecutionMode,
            },
        });
    }

    /// <summary>When set, the step that reaches this simulation step fails with RUNAWAY_ACTIVITY (409), like the service's safety stop.</summary>
    public int? RunawayAtStep { get; set; }

    public Task<BrainStepResult> StepAsync(string sessionId, BrainStepRequest request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        StepRequests.Add(request);
        var baseline = _membrane.Select(value => (float)value).ToArray();
        var snapshots = new List<(int Step, float[] Membrane, int[] Counts)>();
        var counts = new int[_roots.Length];
        var startingStep = _step;
        var totalSpikes = 0;
        var spiking = new HashSet<long>();
        var everySteps = request.Record?.EverySteps ?? int.MaxValue;
        for (var s = 0; s < request.Steps; s++)
        {
            if (RunawayAtStep is { } runaway && _step + 1 >= runaway)
            {
                throw new BrainServiceException(HttpStatusCode.Conflict, new BrainServiceError { Code = "RUNAWAY_ACTIVITY", Message = "repeated high simultaneous spike fraction" });
            }

            for (var i = 0; i < _membrane.Length; i++)
            {
                _membrane[i] = RestMillivolts + ((_membrane[i] - RestMillivolts) * 0.98);
            }

            if (s == 0)
            {
                foreach (var stimulus in request.Stimulus ?? [])
                {
                    var index = _index.TryGetValue(stimulus.RootId, out var found)
                        ? found
                        : throw new BrainServiceException(HttpStatusCode.NotFound, new BrainServiceError { Code = "UNKNOWN_ROOT_ID", Message = $"Unknown root {stimulus.RootId}." });
                    counts[index]++;
                    totalSpikes++;
                    _spikes[index]++;
                    spiking.Add(stimulus.RootId);
                    var targets = Targets(index);
                    for (var k = 1; k <= targets.Length; k++)
                    {
                        _membrane[targets[k - 1]] += 0.01 * stimulus.Amplitude * k / 10;
                    }
                }
            }

            _step++;
            if (request.Record is not null && ((s + 1) % everySteps == 0 || s == request.Steps - 1))
            {
                snapshots.Add((_step, _membrane.Select(value => (float)value).ToArray(), counts));
                counts = new int[_roots.Length];
            }
        }

        var maxEvents = request.MaxReturnedEvents ?? 100;
        var events = spiking.Take(maxEvents).Select(root => new BrainStepEvent(startingStep + 1, root)).ToList();
        return Task.FromResult(new BrainStepResult
        {
            ApiVersion = "v1",
            SessionId = sessionId,
            StartingStep = startingStep,
            EndingStep = _step,
            SimulatedMilliseconds = request.Steps * 0.1,
            StepsExecuted = request.Steps,
            TotalSpikes = totalSpikes,
            UniqueSpikingNeurons = spiking.Count,
            ActiveFraction = (double)spiking.Count / _roots.Length,
            PeakSimultaneousSpikeCount = spiking.Count,
            PeakSimultaneousSpikeFraction = (double)spiking.Count / _roots.Length,
            SafetyStatus = "completed",
            Events = events,
            EventsTruncated = spiking.Count > maxEvents,
            ReturnedEventCount = events.Count,
            EngineWallSeconds = 0,
            Recording = request.Record is null ? null : Recording(request.Record, startingStep, baseline, snapshots),
        });
    }

    /// <summary>Directed fake graph: root i projects to the three roots (rootId * k) % n, k = 1..3 (the stimulus nudge targets).</summary>
    public Task<BrainHops> GetHopsAsync(string sessionId, BrainHopsRequest request, CancellationToken cancellationToken = default)
    {
        var hops = new sbyte[_roots.Length];
        Array.Fill(hops, (sbyte)-1);
        var frontier = request.SourceRootIds.Select(root => _index[root]).ToList();
        frontier.ForEach(i => hops[i] = 0);
        for (var distance = 1; distance <= request.MaxHops && frontier.Count > 0; distance++)
        {
            frontier = frontier.SelectMany(Targets).Distinct().Where(i => hops[i] < 0).ToList();
            frontier.ForEach(i => hops[i] = (sbyte)distance);
        }

        var order = Enumerable.Range(0, _roots.Length).OrderBy(i => _roots[i]).ToArray();
        return Task.FromResult(new BrainHops
        {
            SessionId = sessionId,
            RootIdsOrder = "session",
            MaxHops = request.MaxHops,
            GraphHopsBase64 = Convert.ToBase64String(order.Select(i => (byte)hops[i]).ToArray()),
            HopCounts = Enumerable.Range(0, request.MaxHops + 1).Select(d => hops.Count(h => h == d)).ToList(),
            DomainHopsBase64 = null,
        });
    }

    private int[] Targets(int index) => [.. Enumerable.Range(1, 3).Select(k => (int)((_roots[index] * k) % _roots.Length))];

    private BrainStepRecording Recording(BrainRecordRequest record, int startingStep, float[] baseline, List<(int Step, float[] Membrane, int[] Counts)> snapshots)
    {
        int[] indices;
        IReadOnlyList<long>? explicitOrder = null;
        if (record.Roots.TopChanged is { } k)
        {
            var spiked = new bool[_roots.Length];
            var change = new float[_roots.Length];
            foreach (var (_, membrane, counts) in snapshots)
            {
                for (var i = 0; i < _roots.Length; i++)
                {
                    spiked[i] |= counts[i] > 0;
                    change[i] = Math.Max(change[i], Math.Abs(membrane[i] - baseline[i]));
                }
            }

            indices = [.. Enumerable.Range(0, _roots.Length).OrderByDescending(i => spiked[i]).ThenByDescending(i => change[i]).ThenBy(i => _roots[i]).Take(k).OrderBy(i => _roots[i])];
            explicitOrder = indices.Select(i => _roots[i]).ToArray();
        }
        else if (record.Roots.RootIds is { } list)
        {
            indices = [.. list.Select(root => _index[root])];
            explicitOrder = list;
        }
        else
        {
            indices = [.. Enumerable.Range(0, _roots.Length)]; // the fake's roots are already in ascending order
        }

        var frames = snapshots.Select(snapshot =>
        {
            var spikeIndices = Enumerable.Range(0, indices.Length).Where(j => snapshot.Counts[indices[j]] > 0).ToList();
            return new BrainRecordingFrame
            {
                Step = snapshot.Step,
                MembraneDeltaF16Base64 = Float16Codec.EncodeBase64(indices.Select(i => snapshot.Membrane[i] - baseline[i]).ToArray()),
                SpikeIndices = spikeIndices,
                SpikeCounts = record.EverySteps > 1 ? spikeIndices.Select(j => snapshot.Counts[indices[j]]).ToList() : null,
            };
        }).ToList();
        return new BrainStepRecording
        {
            EverySteps = record.EverySteps,
            RootIdsOrder = explicitOrder is null ? BrainRecordRoots.Session : BrainRecordRoots.FromRootIds(explicitOrder),
            RootsSelection = record.Roots.TopChanged is not null ? "top_changed" : explicitOrder is null ? "session" : "list",
            RecordedRootCount = indices.Length,
            Fields = [.. BrainRecordFields.All],
            MembraneUnit = "mV",
            MembraneEncoding = BrainRecordingEncodings.MembraneDelta,
            MembraneBaselineEncoding = BrainRecordingEncodings.Baseline,
            BaselineStep = startingStep,
            BaselineMembraneF32Base64 = Float32Codec.EncodeBase64(indices.Select(i => baseline[i]).ToArray()),
            Frames = frames,
        };
    }

    public Task<BrainSessionState> GetSessionStateAsync(string sessionId, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<SessionRootsPage> GetSessionRootsAsync(string sessionId, int offset = 0, int limit = 64, CancellationToken cancellationToken = default)
    {
        var page = _roots.Skip(offset).Take(Math.Min(limit, 256)).ToList();
        return Task.FromResult(new SessionRootsPage
        {
            SessionId = sessionId,
            Offset = offset,
            Limit = limit,
            ReturnedCount = page.Count,
            TotalRootCount = _roots.Length,
            RootIds = page,
        });
    }

    public Task<SessionLayoutPage> GetSessionLayoutAsync(string sessionId, int offset = 0, int limit = 1024, CancellationToken cancellationToken = default)
    {
        LayoutPageRequests++;
        var entries = _roots.Skip(offset).Take(limit).Select((root, i) => new NeuronLayoutEntry
        {
            RootId = root,
            X = 300 + ((offset + i) % 40 * 10),
            Y = 200 + ((offset + i) / 40 * 5),
            Z = 100,
            HasPosition = true,
            CellType = "fake",
            Side = (offset + i) % 2 == 0 ? "left" : "right",
        }).ToList();
        return Task.FromResult(new SessionLayoutPage
        {
            SessionId = sessionId,
            Offset = offset,
            Limit = limit,
            ReturnedCount = entries.Count,
            TotalRootCount = _roots.Length,
            CoordinateUnit = "um",
            Entries = entries,
            PositionsChecksum = PositionsChecksum,
        });
    }

    public Task<NeuronDiagnostic> GetNeuronDiagnosticAsync(string sessionId, long rootId, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<BrainReadoutSnapshot> ReadoutAsync(string sessionId, IReadOnlyList<long> rootIds, CancellationToken cancellationToken = default) =>
        Task.FromResult(new BrainReadoutSnapshot
        {
            SessionId = sessionId,
            SimulationStep = _step,
            SimulatedMilliseconds = _step * 0.1,
            ReturnedCount = rootIds.Count,
            Neurons = rootIds.Select(root => new BrainReadoutNeuron
            {
                RootId = root,
                MembraneMillivolts = _membrane[_index[root]],
                RefractorySteps = 0,
                CumulativeSpikeCount = _spikes[_index[root]],
                Note = "fake",
            }).ToList(),
        });

    public Task<BrainResetResult> ResetSessionAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Reset();
        return Task.FromResult(new BrainResetResult { SessionId = sessionId, Status = "reset", SimulationStep = 0, ResetWallSeconds = 0 });
    }

    public Task DeleteSessionAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        DeletedSessions.Add(sessionId);
        return Task.CompletedTask;
    }

    private void Reset()
    {
        Array.Fill(_membrane, RestMillivolts);
        Array.Clear(_spikes);
        _step = 0;
    }
}
