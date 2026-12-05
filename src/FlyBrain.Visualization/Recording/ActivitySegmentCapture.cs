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
    private readonly List<ActivityFrame> _frames = [];
    private float[]? _baseline;

    /// <param name="sessionRootIds">All roots of the session in <c>GET .../roots</c> order.</param>
    public ActivitySegmentCapture(IBrainServiceClient client, string sessionId, IReadOnlyList<long> sessionRootIds)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        _sessionId = sessionId;
        _sessionRootIds = sessionRootIds ?? throw new ArgumentNullException(nameof(sessionRootIds));
    }

    /// <summary>Steps the session with recording and keeps the decoded frames for the current segment.</summary>
    public async Task<BrainStepResult> StepAsync(BrainStepRequest request, CancellationToken cancellationToken = default)
    {
        var (result, recording) = await _client.StepWithRecordingAsync(_sessionId, request, EveryStepAllRoots, cancellationToken);
        var decoded = RecordingDecoder.Decode(recording, _sessionRootIds);
        _baseline ??= decoded.BaselineMembrane;
        _frames.AddRange(decoded.Frames);
        return result;
    }

    /// <summary>Returns the frames since the last call as one segment and starts a new one.</summary>
    public ActivitySegment Complete(string label)
    {
        ArgumentNullException.ThrowIfNull(label);
        var segment = new ActivitySegment(label, _sessionRootIds, _baseline, _frames.ToArray());
        _frames.Clear();
        _baseline = null;
        return segment;
    }
}
