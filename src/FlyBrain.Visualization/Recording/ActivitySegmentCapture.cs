using FlyBrain.BrainClient;

namespace FlyBrain.Visualization.Recording;

/// <summary>
/// Producer-side helper: runs step requests with the step <c>record</c> option (every step, all session roots,
/// membrane and spikes), decodes the returned recordings and collects their frames until
/// <see cref="Complete"/> turns them into one <see cref="ActivitySegment"/>. The step request is otherwise sent
/// unchanged, and the returned <see cref="BrainStepResult"/> is the service's result for it.
/// </summary>
public sealed class ActivitySegmentCapture
{
    /// <summary>The record option every producer uses: one frame per step for all session roots.</summary>
    public static BrainRecordRequest EveryStepAllRoots { get; } = new() { EverySteps = 1, Roots = BrainRecordRoots.Session };

    private readonly IBrainServiceClient _client;
    private readonly string _sessionId;
    private readonly IReadOnlyList<long> _sessionRootIds;
    private readonly BrainRecordRequest _record;
    private readonly List<ActivityFrame> _frames = [];
    private float[]? _baseline;
    private IReadOnlyList<long>? _rootIds;

    /// <param name="sessionRootIds">All roots of the session in <c>GET .../roots</c> order (for "session" recordings).</param>
    /// <param name="record">The record option; default <see cref="EveryStepAllRoots"/>. An explicit root list must not change between steps.</param>
    public ActivitySegmentCapture(IBrainServiceClient client, string sessionId, IReadOnlyList<long> sessionRootIds, BrainRecordRequest? record = null)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        _sessionId = sessionId;
        _sessionRootIds = sessionRootIds ?? throw new ArgumentNullException(nameof(sessionRootIds));
        _record = record ?? EveryStepAllRoots;
        if (_record.Roots.TopChanged is not null)
        {
            throw new ArgumentException("A segment needs a fixed root set; record top_changed selections separately.", nameof(record));
        }
    }

    /// <summary>Frames captured for the current segment so far.</summary>
    public int PendingFrameCount => _frames.Count;

    /// <summary>Steps the session with recording and keeps the decoded frames for the current segment.</summary>
    public async Task<BrainStepResult> StepAsync(BrainStepRequest request, CancellationToken cancellationToken = default)
    {
        var (result, recording) = await _client.StepWithRecordingAsync(_sessionId, request, _record, cancellationToken);
        var decoded = RecordingDecoder.Decode(recording, _sessionRootIds);
        _rootIds ??= decoded.RootIds;
        _baseline ??= decoded.BaselineMembrane;
        _frames.AddRange(decoded.Frames);
        return result;
    }

    /// <summary>Returns the frames since the last call as one segment and starts a new one.</summary>
    public ActivitySegment Complete(string label)
    {
        ArgumentNullException.ThrowIfNull(label);
        var segment = new ActivitySegment(label, _rootIds ?? RootsOfRecord(), _baseline, _frames.ToArray());
        _frames.Clear();
        _baseline = null;
        return segment;
    }

    private IReadOnlyList<long> RootsOfRecord() => _record.Roots.RootIds ?? _sessionRootIds;
}
