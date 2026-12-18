namespace FlyBrain.Visualization;

/// <summary>Chooses which roots to draw when a domain is too large to draw every neuron.</summary>
public static class LevelOfDetail
{
    /// <summary>
    /// Largest absolute membrane change against the baseline over all frames, per recorded root.
    /// Frames without membrane data are ignored; NaN counts as no change.
    /// </summary>
    public static float[] MaxAbsoluteChange(float[] baselineMembrane, IEnumerable<ActivityFrame> frames)
    {
        ArgumentNullException.ThrowIfNull(baselineMembrane);
        ArgumentNullException.ThrowIfNull(frames);
        var scores = new float[baselineMembrane.Length];
        foreach (var frame in frames)
        {
            if (!frame.HasMembrane)
            {
                continue;
            }

            if (frame.Membrane.Length != baselineMembrane.Length)
            {
                throw new ArgumentException("Frame and baseline sizes differ.", nameof(frames));
            }

            for (var index = 0; index < scores.Length; index++)
            {
                var change = Math.Abs(frame.Membrane[index] - baselineMembrane[index]);
                if (change > scores[index])
                {
                    scores[index] = change;
                }
            }
        }

        return scores;
    }

    /// <summary>
    /// Indices (into <paramref name="rootIds"/>) of the <paramref name="k"/> roots with the largest absolute
    /// membrane change, largest first. Ties are broken by ascending root id, so the result is deterministic.
    /// </summary>
    public static int[] SelectTopK(IReadOnlyList<long> rootIds, float[] baselineMembrane, IEnumerable<ActivityFrame> frames, int k)
    {
        ArgumentNullException.ThrowIfNull(rootIds);
        ArgumentOutOfRangeException.ThrowIfNegative(k);
        if (rootIds.Count != baselineMembrane.Length)
        {
            throw new ArgumentException("Root ids and baseline sizes differ.", nameof(baselineMembrane));
        }

        var scores = MaxAbsoluteChange(baselineMembrane, frames);
        var order = Enumerable.Range(0, rootIds.Count).ToArray();
        Array.Sort(order, (left, right) =>
        {
            var byScore = scores[right].CompareTo(scores[left]);
            return byScore != 0 ? byScore : rootIds[left].CompareTo(rootIds[right]);
        });
        return order.Take(Math.Min(k, order.Length)).ToArray();
    }

    public static int[] SelectTopK(ActivityRecording recording, int k)
    {
        ArgumentNullException.ThrowIfNull(recording);
        var baseline = recording.BaselineMembrane ?? throw new InvalidOperationException("The recording has no baseline membrane.");
        return SelectTopK(recording.RootIds, baseline, recording.Frames(), k);
    }
}
