using FlyBrain.Visualization;
using Xunit;

namespace FlyBrain.Visualization.Tests;

public sealed class LevelOfDetailTests
{
    private static readonly long[] Roots = [50, 10, 40, 20, 30];
    private static readonly float[] Baseline = [-52f, -52f, -52f, -52f, -52f];

    private static readonly ActivityFrame[] Frames =
    [
        new(1, [-51f, -52f, -52.5f, -52f, -52f], []),
        new(2, [-52f, -50f, -52f, -51f, -52f], [0]),
        new(3, [], [4]), // spikes-only frames carry no membrane change
    ];

    [Fact]
    public void ScoresAreTheLargestAbsoluteChange()
    {
        Assert.Equal(new[] { 1f, 2f, 0.5f, 1f, 0f }, LevelOfDetail.MaxAbsoluteChange(Baseline, Frames));
    }

    [Fact]
    public void TopKOrdersByChangeThenByRootId()
    {
        // Scores: 50->1, 10->2, 40->0.5, 20->1, 30->0. Tie between 20 and 50 goes to the lower root id.
        Assert.Equal(new[] { 1, 3, 0 }, LevelOfDetail.SelectTopK(Roots, Baseline, Frames, 3));
        Assert.Equal(new[] { 1, 3, 0, 2, 4 }, LevelOfDetail.SelectTopK(Roots, Baseline, Frames, 99));
        Assert.Empty(LevelOfDetail.SelectTopK(Roots, Baseline, Frames, 0));
    }

    [Fact]
    public void SelectionIsDeterministicRegardlessOfInputOrder()
    {
        var reversedRoots = Roots.Reverse().ToArray();
        var reversedFrames = Frames.Select(f => new ActivityFrame(f.Step, f.Membrane.Reverse().ToArray(), [])).ToArray();

        var original = LevelOfDetail.SelectTopK(Roots, Baseline, Frames, 4).Select(i => Roots[i]);
        var reversed = LevelOfDetail.SelectTopK(reversedRoots, Baseline, reversedFrames, 4).Select(i => reversedRoots[i]);

        Assert.Equal(new long[] { 10, 20, 50, 40 }, original);
        Assert.Equal(original, reversed);
        Assert.Equal(original, LevelOfDetail.SelectTopK(Roots, Baseline, Frames, 4).Select(i => Roots[i]));
    }

    [Fact]
    public void AllEqualScoresFallBackToRootIdOrder()
    {
        var unchanged = new[] { new ActivityFrame(1, Baseline.ToArray(), []) };
        Assert.Equal(new[] { 1, 3, 4 }, LevelOfDetail.SelectTopK(Roots, Baseline, unchanged, 3));
    }

    [Fact]
    public void WorksOnARecordingAndValidatesInputs()
    {
        var recording = new ActivityRecording(Roots, Baseline);
        recording.AppendRange(Frames);
        Assert.Equal(new[] { 1, 3 }, LevelOfDetail.SelectTopK(recording, 2));
        Assert.Throws<InvalidOperationException>(() => LevelOfDetail.SelectTopK(new ActivityRecording(Roots), 2));
        Assert.Throws<ArgumentException>(() => LevelOfDetail.SelectTopK(Roots, [1f], Frames, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => LevelOfDetail.SelectTopK(Roots, Baseline, Frames, -1));
    }
}
