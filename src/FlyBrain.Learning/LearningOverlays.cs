using System.Globalization;
using FlyBrain.Visualization.Recording;
using FlyBrain.Visualization.Viewer;

namespace FlyBrain.Learning;

/// <summary>Builds LEARNING overlays for runs that were not produced by a <see cref="LearningSession"/>.</summary>
public static class LearningOverlays
{
    /// <summary>
    /// The overlay of a recorded mushroom_body run of a frozen session (EXPLORE): every weight at w0, and the MBON
    /// responses of the run (membrane change from the run baseline to its last frame + spike weight x recorded spikes),
    /// evaluated with <paramref name="readout"/>. Null when the run lacks a baseline, membrane or any readout MBON.
    /// </summary>
    public static LearningOverlay? FromFrozenRun(RecordedRun run, ValenceReadout readout, string? title = null)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(readout);
        if (run.BaselineMembrane is null || run.Frames.Count == 0 || !run.Frames[^1].HasMembrane)
        {
            return null;
        }

        var index = run.RootIds.Select((root, i) => (root, i)).ToDictionary(pair => pair.root, pair => pair.i);
        if (!readout.MbonRootIds.All(index.ContainsKey))
        {
            return null;
        }

        var spikesPerRoot = new int[run.RootIds.Count];
        foreach (var frame in run.Frames)
        {
            for (var k = 0; k < frame.SpikingIndices.Length; k++)
            {
                spikesPerRoot[frame.SpikingIndices[k]] += frame.SpikeCounts.Length > 0 ? frame.SpikeCounts[k] : 1;
            }
        }

        var last = run.Frames[^1].Membrane;
        var spikes = readout.MbonRootIds.Select(root => spikesPerRoot[index[root]]).ToArray();
        var deltas = readout.MbonRootIds.Select(root => (double)last[index[root]] - run.BaselineMembrane[index[root]]).ToArray();
        var response = readout.Evaluate(spikes, deltas);
        var scores = response.Compartments.ToDictionary(c => c.Compartment, c => c.Score, StringComparer.Ordinal);
        return new LearningOverlay(
            title ?? string.Create(CultureInfo.InvariantCulture, $"{run.Title} · {response.AvoidSpikes + response.ApproachSpikes} MBON spikes"),
            Plastic: false,
            response.Approach,
            response.Avoid,
            response.Valence,
            readout.Compartments.Select(c => new LearningOverlayCompartment(c.Compartment, c.Label, 1.0, 1.0, 0, scores[c.Compartment], c.MbonRootIds)).ToArray());
    }

    /// <summary>A copy of <paramref name="run"/> carrying <paramref name="overlay"/>.</summary>
    public static RecordedRun WithLearning(this RecordedRun run, LearningOverlay? overlay)
    {
        ArgumentNullException.ThrowIfNull(run);
        return new RecordedRun(run.Title, run.SessionId, run.Domain, run.RootIds, run.BaselineMembrane, run.Frames, run.Segments, run.Roles, run.Summary, run.PoolSpikeWeightMillivolts)
        {
            Learning = overlay,
        };
    }
}
