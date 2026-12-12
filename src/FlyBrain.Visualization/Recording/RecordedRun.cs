using FlyBrain.Visualization.Viewer;

namespace FlyBrain.Visualization.Recording;

/// <summary>Neuron groups a module uses in a session (shown as roles in the viewer). Empty lists are allowed.</summary>
public sealed record BrainRoleSets(
    IReadOnlyList<long> InputRoots,
    IReadOnlyList<long> ReadoutRoots,
    IReadOnlyList<long> BuyPool,
    IReadOnlyList<long> SellPool)
{
    public static BrainRoleSets None { get; } = new([], [], [], []);

    /// <summary>One viewer role per root of <paramref name="rootIds"/>.</summary>
    public ViewerRole[] Assign(IReadOnlyList<long> rootIds) => ViewerRoles.Assign(rootIds, InputRoots, ReadoutRoots, BuyPool, SellPool);
}

/// <summary>A labelled part of a <see cref="RecordedRun"/>: frames [<see cref="FirstFrame"/>, FirstFrame + FrameCount).</summary>
public sealed record RecordedRunSegment(string Label, int FirstFrame, int FrameCount)
{
    public int LastFrame => FirstFrame + FrameCount - 1;
}

/// <summary>
/// One recorded evaluation (a Topo decode, a Trader market hour): consecutive segments with labels, their frames
/// in root order <see cref="RootIds"/> (the session's <c>/roots</c> order), the membrane before the first frame,
/// the session it came from and the module's role sets.
/// </summary>
public sealed class RecordedRun
{
    public RecordedRun(
        string title,
        string sessionId,
        string domain,
        IReadOnlyList<long> rootIds,
        float[]? baselineMembrane,
        IReadOnlyList<ActivityFrame> frames,
        IReadOnlyList<RecordedRunSegment> segments,
        BrainRoleSets roles,
        string? summary = null,
        double? poolSpikeWeightMillivolts = null)
    {
        ArgumentNullException.ThrowIfNull(title);
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentNullException.ThrowIfNull(domain);
        ArgumentNullException.ThrowIfNull(rootIds);
        ArgumentNullException.ThrowIfNull(frames);
        ArgumentNullException.ThrowIfNull(segments);
        ArgumentNullException.ThrowIfNull(roles);
        if (baselineMembrane is not null && baselineMembrane.Length != rootIds.Count)
        {
            throw new ArgumentException("The baseline does not match the root count.", nameof(baselineMembrane));
        }

        var expectedFirst = 0;
        foreach (var segment in segments)
        {
            if (segment.FirstFrame != expectedFirst || segment.FrameCount < 0)
            {
                throw new ArgumentException("Segments must cover the frames in order without gaps.", nameof(segments));
            }

            expectedFirst += segment.FrameCount;
        }

        if (expectedFirst != frames.Count)
        {
            throw new ArgumentException($"Segments cover {expectedFirst} frames, the run has {frames.Count}.", nameof(segments));
        }

        Title = title;
        SessionId = sessionId;
        Domain = domain;
        RootIds = rootIds;
        BaselineMembrane = baselineMembrane;
        Frames = frames;
        Segments = segments;
        Roles = roles;
        Summary = summary;
        PoolSpikeWeightMillivolts = poolSpikeWeightMillivolts;
    }

    /// <summary>
    /// Set for runs whose decision reads BUY/SELL pools (Trader): the spike weight of the pool score. The viewer then
    /// shows the pool overlay (<see cref="Viewer.PoolOverlay"/>). Null: no overlay.
    /// </summary>
    public double? PoolSpikeWeightMillivolts { get; }

    /// <summary>
    /// Set for mushroom_body runs (task 0011 L4): the LEARNING overlay (compartment weights, approach/avoid responses).
    /// Null: no overlay.
    /// </summary>
    public Viewer.LearningOverlay? Learning { get; init; }

    /// <summary>What was evaluated, for example "Topo decode N35 W54" or "Trader R+ T- Vlo".</summary>
    public string Title { get; }

    public string SessionId { get; }

    /// <summary>Execution mode of the session ("reference" or "whole").</summary>
    public string Domain { get; }

    public IReadOnlyList<long> RootIds { get; }

    public float[]? BaselineMembrane { get; }

    public IReadOnlyList<ActivityFrame> Frames { get; }

    public IReadOnlyList<RecordedRunSegment> Segments { get; }

    public BrainRoleSets Roles { get; }

    /// <summary>Optional result line, for example the decoded coordinate or the Trader pool scores and action.</summary>
    public string? Summary { get; }

    /// <summary>Segment labels joined by spaces, for example "N 3 5 | W 5 4".</summary>
    public string Labels => string.Join(' ', Segments.Select(segment => segment.Label));

    /// <summary>Approximate managed memory of the frames and baseline (membrane float32 + spike indices).</summary>
    public long EstimatedBytes =>
        (BaselineMembrane?.LongLength ?? 0) * sizeof(float)
        + Frames.Sum(frame => ((long)frame.Membrane.Length * sizeof(float)) + ((long)frame.SpikingIndices.Length * sizeof(int)));

    /// <summary>Index of the segment that contains frame <paramref name="frameIndex"/>, or -1.</summary>
    public int SegmentIndexAt(int frameIndex)
    {
        for (var index = 0; index < Segments.Count; index++)
        {
            var segment = Segments[index];
            if (frameIndex >= segment.FirstFrame && frameIndex < segment.FirstFrame + segment.FrameCount)
            {
                return index;
            }
        }

        return -1;
    }

    /// <summary>
    /// The run split back into its segments (for replaying a stored run into another recorder). A segment's
    /// baseline is the membrane before its first frame: the run baseline, then the previous segment's last frame.
    /// </summary>
    public IReadOnlyList<ActivitySegment> ToSegments()
    {
        var segments = new List<ActivitySegment>(Segments.Count);
        var baseline = BaselineMembrane;
        foreach (var segment in Segments)
        {
            var frames = Frames.Skip(segment.FirstFrame).Take(segment.FrameCount).ToArray();
            segments.Add(new ActivitySegment(segment.Label, RootIds, baseline, frames));
            if (frames.Length > 0 && frames[^1].HasMembrane)
            {
                baseline = frames[^1].Membrane;
            }
        }

        return segments;
    }

    /// <summary>The frames as an <see cref="ActivityRecording"/> (for the viewer), baseline = membrane before the run.</summary>
    public ActivityRecording ToActivityRecording()
    {
        var recording = new ActivityRecording(RootIds, BaselineMembrane, Math.Max(1, Frames.Count));
        recording.AppendRange(Frames);
        return recording;
    }
}
