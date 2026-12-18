namespace FlyBrain.Visualization.Recording;

/// <summary>
/// <see cref="IActivityRecorder"/> that collects the segments of one evaluation and builds a <see cref="RecordedRun"/>.
/// All segments must share the same roots; their frames must have increasing steps.
/// </summary>
public sealed class RecordedRunBuilder : IActivityRecorder
{
    private readonly List<ActivitySegment> _segments = [];

    public IReadOnlyList<ActivitySegment> Segments => _segments;

    public void AddSegment(ActivitySegment segment)
    {
        ArgumentNullException.ThrowIfNull(segment);
        if (_segments.Count > 0)
        {
            var first = _segments[0];
            if (!ReferenceEquals(first.RootIds, segment.RootIds) && !first.RootIds.SequenceEqual(segment.RootIds))
            {
                throw new ArgumentException("All segments of a run must use the same roots.", nameof(segment));
            }

            var lastStep = _segments.SelectMany(s => s.Frames).LastOrDefault()?.Step;
            if (lastStep is not null && segment.Frames.Count > 0 && segment.Frames[0].Step <= lastStep)
            {
                throw new ArgumentException("Segment frames must come after the previous segment.", nameof(segment));
            }
        }

        _segments.Add(segment);
    }

    /// <summary>Builds the run; the baseline is the first segment's baseline (membrane before the run).</summary>
    public RecordedRun Build(string title, string sessionId, string domain, BrainRoleSets roles, string? summary = null, double? poolSpikeWeightMillivolts = null)
    {
        if (_segments.Count == 0)
        {
            throw new InvalidOperationException("No segments were recorded.");
        }

        var frames = new List<ActivityFrame>(_segments.Sum(segment => segment.Frames.Count));
        var segments = new List<RecordedRunSegment>(_segments.Count);
        foreach (var segment in _segments)
        {
            segments.Add(new RecordedRunSegment(segment.Label, frames.Count, segment.Frames.Count));
            frames.AddRange(segment.Frames);
        }

        return new RecordedRun(title, sessionId, domain, _segments[0].RootIds, _segments[0].BaselineMembrane, frames, segments, roles, summary, poolSpikeWeightMillivolts);
    }
}
