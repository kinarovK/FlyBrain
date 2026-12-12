using FlyBrain.BrainClient;
using FlyBrain.TestSupport;
using FlyBrain.Visualization.Recording;
using FlyBrain.Visualization.Viewer;
using Xunit;

namespace FlyBrain.Visualization.Tests.Recording;

public sealed class RecordedRunTests
{
    [Fact]
    public async Task Capture_RecordsEveryStepOfTheSegmentAndKeepsTheStepResult()
    {
        var client = new FakeRecordingBrainClient(10);
        var roots = await client.GetAllSessionRootsAsync("s");
        var capture = new ActivitySegmentCapture(client, "s", roots);
        var stimulus = new BrainStepRequest { Steps = 1, Stimulus = [new BrainStimulus(roots[2], 100)], MaxReturnedEvents = 1 };

        var result = await capture.StepAsync(stimulus);
        await capture.StepAsync(new BrainStepRequest { Steps = 22 });
        var segment = capture.Complete("N");

        Assert.Equal(1, result.TotalSpikes);
        Assert.Equal("N", segment.Label);
        Assert.Equal(23, segment.Frames.Count);
        Assert.Equal(Enumerable.Range(1, 23), segment.Frames.Select(frame => frame.Step));
        Assert.True(segment.Frames[0].IsSpiking(2));
        Assert.All(segment.BaselineMembrane!, value => Assert.Equal(FakeRecordingBrainClient.RestMillivolts, value));

        // Every request carried the record option and nothing else changed.
        Assert.All(client.StepRequests, request => Assert.Same(ActivitySegmentCapture.EveryStepAllRoots, request.Record));
        Assert.Equal(1, client.StepRequests[0].MaxReturnedEvents);
        Assert.Same(stimulus.Stimulus, client.StepRequests[0].Stimulus);

        // The last frame equals the session state.
        var readout = await client.ReadoutAsync("s", roots);
        for (var index = 0; index < roots.Count; index++)
        {
            Assert.InRange(Math.Abs(segment.Frames[^1].Membrane[index] - readout.Neurons[index].MembraneMillivolts), 0, 0.001);
        }

        // The next segment starts empty, with the membrane before its first step as baseline.
        await capture.StepAsync(new BrainStepRequest { Steps = 2 });
        var next = capture.Complete("3");
        Assert.Equal(2, next.Frames.Count);
        Assert.Equal(24, next.Frames[0].Step);
        Assert.InRange(Math.Abs(next.BaselineMembrane![roots.Count - 1] - segment.Frames[^1].Membrane[roots.Count - 1]), 0, 0.001);
    }

    [Fact]
    public void Builder_ConcatenatesSegmentsWithLabelsAndBaseline()
    {
        var roots = new long[] { 1, 2, 3 };
        var builder = new RecordedRunBuilder();
        builder.AddSegment(Segment("N", roots, 1, 3, baseline: [-52, -52, -52]));
        builder.AddSegment(Segment("3", roots, 4, 2, baseline: [-51, -52, -52]));
        builder.AddSegment(Segment("|", roots, 6, 1, baseline: [-50, -52, -52]));
        var roles = new BrainRoleSets([1], [2, 3], [], []);

        var run = builder.Build("Topo decode", "s1", "reference", roles, "decoded N3");

        Assert.Equal("N 3 |", run.Labels);
        Assert.Equal(6, run.Frames.Count);
        Assert.Equal([new("N", 0, 3), new("3", 3, 2), new RecordedRunSegment("|", 5, 1)], run.Segments);
        Assert.Equal([-52f, -52f, -52f], run.BaselineMembrane!);
        Assert.Equal(0, run.SegmentIndexAt(2));
        Assert.Equal(1, run.SegmentIndexAt(3));
        Assert.Equal(2, run.SegmentIndexAt(5));
        Assert.Equal(-1, run.SegmentIndexAt(6));
        Assert.Equal("reference", run.Domain);
        Assert.Equal("decoded N3", run.Summary);
        Assert.Equal([ViewerRole.Input, ViewerRole.Readout, ViewerRole.Readout], run.Roles.Assign(roots));
        Assert.Equal((3 * 4) + (6 * 3 * 4) + (6 * 4), run.EstimatedBytes); // baseline + membrane + one spike per frame

        var recording = run.ToActivityRecording();
        Assert.Equal(6, recording.Count);
        Assert.Equal(run.BaselineMembrane, recording.BaselineMembrane);
        Assert.Equal(run.Frames.Select(frame => frame.Step), recording.Frames().Select(frame => frame.Step));
    }

    [Fact]
    public void Builder_RejectsMismatchedRootsOverlappingStepsAndEmptyRuns()
    {
        var builder = new RecordedRunBuilder();
        Assert.Throws<InvalidOperationException>(() => builder.Build("x", "s", "reference", BrainRoleSets.None));
        builder.AddSegment(Segment("N", [1, 2], 1, 2));
        Assert.Throws<ArgumentException>(() => builder.AddSegment(Segment("3", [1, 3], 3, 1)));
        Assert.Throws<ArgumentException>(() => builder.AddSegment(Segment("3", [1, 2], 2, 1)));
    }

    [Fact]
    public void Run_RejectsSegmentsThatDoNotCoverTheFrames()
    {
        var frames = Segment("N", [1], 1, 2).Frames;
        Assert.Throws<ArgumentException>(() => new RecordedRun("x", "s", "reference", [1L], null, frames, [new RecordedRunSegment("N", 0, 1)], BrainRoleSets.None));
        Assert.Throws<ArgumentException>(() => new RecordedRun("x", "s", "reference", [1L], null, frames, [new RecordedRunSegment("N", 1, 2)], BrainRoleSets.None));
        Assert.Throws<ArgumentException>(() => new RecordedRun("x", "s", "reference", [1L], [1f, 2f], frames, [new RecordedRunSegment("N", 0, 2)], BrainRoleSets.None));
    }

    internal static ActivitySegment Segment(string label, long[] roots, int firstStep, int count, float[]? baseline = null) =>
        new(
            label,
            roots,
            baseline ?? roots.Select(_ => -52f).ToArray(),
            Enumerable.Range(firstStep, count).Select(step => new ActivityFrame(step, roots.Select((_, i) => -52f + (step * 0.01f * (i + 1))).ToArray(), [0])).ToArray());
}

public sealed class RecordedRunHistoryTests
{
    [Fact]
    public void History_KeepsTheLatestRunsUpToItsCapacity()
    {
        var history = new RecordedRunHistory(capacity: 2);
        Assert.Null(history.Latest);
        var runs = Enumerable.Range(0, 3).Select(i =>
        {
            var builder = new RecordedRunBuilder();
            builder.AddSegment(RecordedRunTests.Segment("N", [1], 1, 1));
            return builder.Build($"run {i}", "s", "reference", BrainRoleSets.None);
        }).ToArray();

        foreach (var run in runs)
        {
            history.Add(run);
        }

        Assert.Equal([runs[1], runs[2]], history.Runs);
        Assert.Same(runs[2], history.Latest);
        history.Clear();
        Assert.Empty(history.Runs);
        Assert.Null(history.Latest);
    }
}
