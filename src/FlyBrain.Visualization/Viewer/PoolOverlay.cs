namespace FlyBrain.Visualization.Viewer;

/// <summary>Mean response of the BUY and SELL pools in one frame (mV).</summary>
public readonly record struct PoolMeans(double Buy, double Sell);

/// <summary>
/// Pool overlay for Trader runs: per frame, the mean over each pool of (membrane change since the run baseline
/// + spikeWeight × spikes since the baseline). This is the Trader decision score
/// (TraderDecisionRule.Score) evaluated at every frame, so the last frame shows the pool scores of the decision.
/// </summary>
public static class PoolOverlay
{
    /// <param name="roles">Viewer role of each recorded root (recording order).</param>
    public static PoolMeans[] Compute(ActivityRecording recording, IReadOnlyList<ViewerRole> roles, double spikeWeightMillivolts)
    {
        ArgumentNullException.ThrowIfNull(recording);
        ArgumentNullException.ThrowIfNull(roles);
        if (roles.Count != recording.RootIds.Count)
        {
            throw new ArgumentException("One role per recorded root is required.", nameof(roles));
        }

        var baseline = recording.BaselineMembrane ?? throw new InvalidOperationException("The pool overlay needs a baseline membrane.");
        var buy = Indices(roles, ViewerRole.BuyPool);
        var sell = Indices(roles, ViewerRole.SellPool);
        var spikes = new long[roles.Count];
        var result = new PoolMeans[recording.Count];
        for (var f = 0; f < recording.Count; f++)
        {
            var frame = recording[f];
            for (var k = 0; k < frame.SpikingIndices.Length; k++)
            {
                spikes[frame.SpikingIndices[k]] += frame.SpikeCounts.Length > 0 ? frame.SpikeCounts[k] : 1;
            }

            double Mean(int[] pool)
            {
                if (pool.Length == 0 || !frame.HasMembrane)
                {
                    return 0;
                }

                var sum = 0.0;
                foreach (var i in pool)
                {
                    sum += (frame.Membrane[i] - baseline[i]) + (spikeWeightMillivolts * spikes[i]);
                }

                return sum / pool.Length;
            }

            result[f] = new PoolMeans(Mean(buy), Mean(sell));
        }

        return result;
    }

    private static int[] Indices(IReadOnlyList<ViewerRole> roles, ViewerRole role) =>
        Enumerable.Range(0, roles.Count).Where(i => roles[i] == role).ToArray();
}
