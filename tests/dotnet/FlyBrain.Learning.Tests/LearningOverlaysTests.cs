using FlyBrain.Visualization;
using FlyBrain.Visualization.Recording;
using Xunit;

namespace FlyBrain.Learning.Tests;

/// <summary>Task 0011 L4: the frozen-run LEARNING overlay used by EXPLORE mushroom_body runs.</summary>
public sealed class LearningOverlaysTests
{
    [Fact]
    public async Task FromFrozenRun_SumsRecordedMbonSpikesAndUsesTheLastFrameMembrane()
    {
        var fake = new FakeLearningBrainClient();
        var readout = new ValenceReadout((await fake.GetMushroomBodyDomainAsync()).Compartments);
        var roots = fake.AllMbons.Append(1L).ToArray(); // six MBONs and one other root
        var baseline = roots.Select(_ => -52f).ToArray();
        var frames = new[]
        {
            new ActivityFrame(5, roots.Select(_ => -51f).ToArray(), [0, 2], [2, 1]),   // MBON01 #1: 2 spikes, MBON11 #1: 1
            new ActivityFrame(10, roots.Select(_ => -51.5f).ToArray(), [0, 6], [1, 4]), // MBON01 #1: +1; the other root does not count
        };
        var builder = new RecordedRunBuilder();
        builder.AddSegment(new ActivitySegment("drive", roots, baseline, frames));
        var run = builder.Build("Explore: odour", "s", "mushroom_body", BrainRoleSets.None);

        var overlay = LearningOverlays.FromFrozenRun(run, readout)!;

        var expected = readout.Evaluate([3, 0, 1, 0, 0, 0], [0.5, 0.5, 0.5, 0.5, 0.5, 0.5]);
        Assert.False(overlay.Plastic);
        Assert.Equal((expected.Approach, expected.Avoid, expected.Valence), (overlay.Approach, overlay.Avoid, overlay.Valence));
        Assert.All(overlay.Compartments, c => Assert.Equal((1.0, 1.0, 0), (c.MeanRatio, c.MinRatio, c.PairsBelowW0)));
        Assert.Equal(expected.Compartments.Select(c => c.Score), overlay.Compartments.Select(c => c.Response));
        Assert.All(overlay.Compartments, c => Assert.Equal(0.0, overlay.TintStrength(c)));

        var withOverlay = run.WithLearning(overlay);
        Assert.Same(overlay, withOverlay.Learning);
        Assert.Equal(run.Frames, withOverlay.Frames);

        var missing = new RecordedRunBuilder();
        missing.AddSegment(new ActivitySegment("drive", [1L], [-52f], [new ActivityFrame(1, [-51f], [])]));
        Assert.Null(LearningOverlays.FromFrozenRun(missing.Build("x", "s", "mushroom_body", BrainRoleSets.None), readout)); // MBONs not recorded
    }
}
