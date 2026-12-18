using FlyBrain.Visualization;
using Xunit;

namespace FlyBrain.Visualization.Tests;

public sealed class ActivityRecordingTests
{
    private static readonly long[] Roots = [10, 20, 30];

    private static ActivityFrame Frame(int step, params int[] spikes) => new(step, [step, step, step], spikes);

    [Fact]
    public void DefaultCapacityIs2000()
    {
        Assert.Equal(2000, ActivityRecording.DefaultCapacity);
        Assert.Equal(2000, new ActivityRecording(Roots).Capacity);
    }

    [Fact]
    public void AppendKeepsStepOrderAndIndexesFromOldest()
    {
        var recording = new ActivityRecording(Roots, capacity: 4);
        recording.AppendRange([Frame(1), Frame(2), Frame(5)]);

        Assert.Equal(3, recording.Count);
        Assert.Equal(new[] { 1, 2, 5 }, recording.Frames().Select(f => f.Step));
        Assert.Equal(5, recording.Latest!.Step);
        Assert.Throws<ArgumentOutOfRangeException>(() => recording[3]);
    }

    [Fact]
    public void RingBufferDropsTheOldestFramesWhenFull()
    {
        var recording = new ActivityRecording(Roots, capacity: 3);
        for (var step = 1; step <= 7; step++)
        {
            recording.Append(Frame(step));
        }

        Assert.Equal(3, recording.Count);
        Assert.Equal(4, recording.DroppedFrameCount);
        Assert.Equal(new[] { 5, 6, 7 }, recording.Frames().Select(f => f.Step));
        Assert.Equal(5, recording[0].Step);
        Assert.Equal(7, recording[2].Step);
    }

    [Fact]
    public void SeekFindsTheLatestFrameAtOrBeforeAStep()
    {
        var recording = new ActivityRecording(Roots, capacity: 4);
        for (var step = 2; step <= 14; step += 2)
        {
            recording.Append(Frame(step)); // keeps 8, 10, 12, 14 after wrapping
        }

        Assert.Equal(-1, recording.SeekStep(7));
        Assert.Equal(0, recording.SeekStep(8));
        Assert.Equal(0, recording.SeekStep(9));
        Assert.Equal(2, recording.SeekStep(13));
        Assert.Equal(3, recording.SeekStep(100));
        Assert.Equal(1, recording.IndexOfStep(10));
        Assert.Equal(-1, recording.IndexOfStep(11));
        Assert.Equal(-1, new ActivityRecording(Roots).SeekStep(1));
    }

    [Fact]
    public void ClearRemovesFramesButKeepsRootsAndBaseline()
    {
        var recording = new ActivityRecording(Roots, [-52f, -52f, -52f], capacity: 2);
        recording.AppendRange([Frame(1), Frame(2), Frame(3)]);

        recording.Clear();

        Assert.Equal(0, recording.Count);
        Assert.Equal(0, recording.DroppedFrameCount);
        Assert.Null(recording.Latest);
        Assert.Equal(Roots, recording.RootIds);
        Assert.NotNull(recording.BaselineMembrane);
        recording.Append(Frame(1));
        Assert.Equal(1, recording[0].Step);
    }

    [Fact]
    public void AppendRejectsInconsistentFrames()
    {
        var recording = new ActivityRecording(Roots);
        recording.Append(Frame(5));

        Assert.Throws<ArgumentException>(() => recording.Append(Frame(5)));
        Assert.Throws<ArgumentException>(() => recording.Append(new ActivityFrame(6, [1f, 2f], [])));
        Assert.Throws<ArgumentException>(() => recording.Append(new ActivityFrame(6, [], [3])));
        recording.Append(new ActivityFrame(6, [], [2])); // spikes-only frame
        Assert.Throws<ArgumentException>(() => new ActivityRecording(Roots, [1f]));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ActivityRecording(Roots, capacity: 0));
    }

    [Fact]
    public void FrameValidatesSpikeIndices()
    {
        Assert.Throws<ArgumentException>(() => new ActivityFrame(1, [], [2, 1]));
        Assert.Throws<ArgumentException>(() => new ActivityFrame(1, [], [1, 1]));
        Assert.Throws<ArgumentException>(() => new ActivityFrame(1, [], [-1]));
        var frame = new ActivityFrame(1, [], [0, 4]);
        Assert.True(frame.IsSpiking(4));
        Assert.False(frame.IsSpiking(2));
    }
}
