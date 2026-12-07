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

    public Task<BrainReadiness> GetReadinessAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(new BrainReadiness(HttpStatusCode.OK, new BrainReadyResult { Status = "ready", StartupTimings = new(), ServiceVersion = "fake" }));

    public Task<BrainInfo> GetBrainInfoAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<BrainSession> CreateSessionAsync(CreateBrainSessionRequest request, CancellationToken cancellationToken = default)
    {
        LastSessionId = $"fake-{++_sessionCounter}";
        LastExecutionMode = request.ExecutionMode;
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

    public Task<BrainStepResult> StepAsync(string sessionId, BrainStepRequest request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        StepRequests.Add(request);
        var baseline = _membrane.Select(value => (float)value).ToArray();
        var frames = new List<BrainRecordingFrame>();
        var startingStep = _step;
        var totalSpikes = 0;
        var spiking = new HashSet<long>();
        for (var s = 0; s < request.Steps; s++)
        {
            var spikedNow = new SortedSet<int>();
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
                    spikedNow.Add(index);
                    _spikes[index]++;
                    spiking.Add(stimulus.RootId);
                    for (var k = 1; k <= 3; k++)
                    {
                        var target = (int)((stimulus.RootId * k) % _roots.Length);
                        _membrane[target] += 0.01 * stimulus.Amplitude * k / 10;
                    }
                }
            }

            _step++;
            totalSpikes += spikedNow.Count;
            if (request.Record is not null)
            {
                var deltas = _membrane.Select((value, i) => (float)(value - baseline[i])).ToArray();
                frames.Add(new BrainRecordingFrame
                {
                    Step = _step,
                    MembraneDeltaF16Base64 = Float16Codec.EncodeBase64(deltas),
                    SpikeIndices = [.. spikedNow],
                });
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
            Recording = request.Record is null ? null : new BrainStepRecording
            {
                EverySteps = request.Record.EverySteps,
                RootIdsOrder = BrainRecordRoots.Session,
                RecordedRootCount = _roots.Length,
                Fields = [.. BrainRecordFields.All],
                MembraneUnit = "mV",
                MembraneEncoding = BrainRecordingEncodings.MembraneDelta,
                MembraneBaselineEncoding = BrainRecordingEncodings.Baseline,
                BaselineStep = startingStep,
                BaselineMembraneF32Base64 = Float32Codec.EncodeBase64(baseline),
                Frames = frames,
            },
        });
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
