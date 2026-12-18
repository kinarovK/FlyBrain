using FlyBrain.BrainClient;
using FlyBrain.Visualization;
using Xunit;

namespace FlyBrain.Visualization.Tests;

public sealed class RecordingDecoderTests
{
    private static readonly long[] SessionRoots = [101, 102, 103];

    private static BrainStepRecording Recording(
        BrainRecordRoots? roots = null,
        int count = 3,
        List<string>? fields = null,
        string? baseline = null,
        List<BrainRecordingFrame>? frames = null,
        string encoding = BrainRecordingEncodings.MembraneDelta) => new()
    {
        EverySteps = 1,
        RootIdsOrder = roots ?? BrainRecordRoots.Session,
        RecordedRootCount = count,
        Fields = fields ?? [BrainRecordFields.Membrane, BrainRecordFields.Spikes],
        MembraneUnit = "mV",
        MembraneEncoding = encoding,
        MembraneBaselineEncoding = BrainRecordingEncodings.Baseline,
        BaselineStep = 10,
        BaselineMembraneF32Base64 = baseline ?? Float32Codec.EncodeBase64([-52f, -52f, -52f]),
        Frames = frames ??
        [
            new BrainRecordingFrame { Step = 11, MembraneDeltaF16Base64 = Float16Codec.EncodeBase64([0f, 2f, 0f]), SpikeIndices = [0] },
            new BrainRecordingFrame { Step = 12, MembraneDeltaF16Base64 = Float16Codec.EncodeBase64([0f, 1f, 0.5f]), SpikeIndices = [] },
        ],
    };

    [Fact]
    public void DecodesSessionOrderRecording()
    {
        var decoded = RecordingDecoder.Decode(Recording(), SessionRoots);

        Assert.Equal(SessionRoots, decoded.RootIds);
        Assert.Equal(10, decoded.BaselineStep);
        Assert.Equal(new[] { -52f, -52f, -52f }, decoded.BaselineMembrane);
        Assert.Equal(new[] { 11, 12 }, decoded.Frames.Select(f => f.Step));
        Assert.Equal(new[] { -52f, -50f, -52f }, decoded.Frames[0].Membrane);
        Assert.Equal(new[] { 0 }, decoded.Frames[0].SpikingIndices);
        Assert.Empty(decoded.Frames[1].SpikingIndices);
    }

    [Fact]
    public void UsesTheExplicitRootListAndSupportsSpikesOnly()
    {
        var recording = Recording(
            roots: BrainRecordRoots.FromRootIds([7, 3]),
            count: 2,
            fields: [BrainRecordFields.Spikes],
            frames: [new BrainRecordingFrame { Step = 13, SpikeIndices = [1] }]);
        recording = new BrainStepRecording
        {
            EverySteps = recording.EverySteps, RootIdsOrder = recording.RootIdsOrder, RecordedRootCount = 2, Fields = recording.Fields,
            MembraneUnit = "mV", MembraneEncoding = recording.MembraneEncoding, MembraneBaselineEncoding = recording.MembraneBaselineEncoding, BaselineStep = 10, Frames = recording.Frames,
        };

        var decoded = RecordingDecoder.Decode(recording);

        Assert.Equal(new long[] { 7, 3 }, decoded.RootIds);
        Assert.Null(decoded.BaselineMembrane);
        Assert.False(decoded.Frames[0].HasMembrane);
        Assert.Equal(new[] { 1 }, decoded.Frames[0].SpikingIndices);
    }

    [Fact]
    public void RejectsInvalidRecordings()
    {
        Assert.Throws<ArgumentException>(() => RecordingDecoder.Decode(Recording()));
        Assert.Throws<FormatException>(() => RecordingDecoder.Decode(Recording(), [1, 2]));
        Assert.Throws<FormatException>(() => RecordingDecoder.Decode(Recording(encoding: "float32"), SessionRoots));
        Assert.Throws<FormatException>(() => RecordingDecoder.Decode(Recording(baseline: Float32Codec.EncodeBase64([-52f])), SessionRoots));
        Assert.Throws<FormatException>(() => RecordingDecoder.Decode(Recording(encoding: "float16-le-base64"), SessionRoots));
        Assert.Throws<FormatException>(() => RecordingDecoder.Decode(
            Recording(frames: [new BrainRecordingFrame { Step = 11, MembraneDeltaF16Base64 = Float16Codec.EncodeBase64([1f, 2f]), SpikeIndices = [] }]), SessionRoots));
        Assert.Throws<FormatException>(() => RecordingDecoder.Decode(
            Recording(frames: [new BrainRecordingFrame { Step = 11, MembraneDeltaF16Base64 = Float16Codec.EncodeBase64([1f, 2f, 3f]), SpikeIndices = [3] }]), SessionRoots));
        Assert.Throws<FormatException>(() => RecordingDecoder.Decode(
            Recording(frames: [new BrainRecordingFrame { Step = 10, MembraneDeltaF16Base64 = Float16Codec.EncodeBase64([1f, 2f, 3f]), SpikeIndices = [] }]), SessionRoots));
        Assert.Throws<FormatException>(() => RecordingDecoder.Decode(
            Recording(frames: [new BrainRecordingFrame { Step = 11, SpikeIndices = [] }]), SessionRoots));
    }

    [Fact]
    public void SmallChangesAreReconstructedWithin1Microvolt()
    {
        var recording = Recording(
            baseline: Float32Codec.EncodeBase64([-52f, -47.3f, -60f]),
            frames: [new BrainRecordingFrame { Step = 11, MembraneDeltaF16Base64 = Float16Codec.EncodeBase64([0.01f, -0.01f, 0f]), SpikeIndices = [] }]);

        var decoded = RecordingDecoder.Decode(recording, SessionRoots);

        Assert.InRange(Math.Abs(decoded.Frames[0].Membrane[0] - (-51.99f)), 0f, 0.001f);
        Assert.InRange(Math.Abs(decoded.Frames[0].Membrane[1] - (-47.31f)), 0f, 0.001f);
        Assert.InRange(Math.Abs((decoded.Frames[0].Membrane[0] - decoded.BaselineMembrane![0]) - 0.01f), 0f, 0.001f);
        Assert.Equal(-60f, decoded.Frames[0].Membrane[2]);
    }

    [Fact]
    public void AppendToConcatenatesRequestsAndKeepsTheFirstBaseline()
    {
        var target = new ActivityRecording(SessionRoots);
        RecordingDecoder.AppendTo(target, Recording(), SessionRoots);
        var next = Recording(
            baseline: Float32Codec.EncodeBase64([-51f, -51f, -51f]),
            frames: [new BrainRecordingFrame { Step = 13, MembraneDeltaF16Base64 = Float16Codec.EncodeBase64([-1f, -1f, -1f]), SpikeIndices = [2] }]);
        RecordingDecoder.AppendTo(target, next, SessionRoots);

        Assert.Equal(new[] { 11, 12, 13 }, target.Frames().Select(f => f.Step));
        Assert.Equal(new[] { -52f, -52f, -52f }, target[2].Membrane); // second request: its own baseline -51 plus delta -1
        Assert.Equal(new[] { -52f, -52f, -52f }, target.BaselineMembrane);
        Assert.Throws<ArgumentException>(() => RecordingDecoder.AppendTo(new ActivityRecording([1, 2, 3]), Recording(), SessionRoots));
    }

    [Fact]
    public void DecodesATopChangedRecordingWithItsRootsAndSpikeCounts()
    {
        var recording = Recording(
            roots: BrainRecordRoots.FromRootIds([4, 9, 20]),
            frames:
            [
                new BrainRecordingFrame { Step = 15, MembraneDeltaF16Base64 = Float16Codec.EncodeBase64([0f, 2f, 0f]), SpikeIndices = [0, 2], SpikeCounts = [1, 3] },
            ]);

        var decoded = RecordingDecoder.Decode(recording);

        Assert.Equal(new long[] { 4, 9, 20 }, decoded.RootIds);
        Assert.Equal(new[] { 1, 3 }, decoded.Frames[0].SpikeCounts);
        Assert.Equal(3, decoded.Frames[0].SpikeCountOf(2));
        Assert.Equal(0, decoded.Frames[0].SpikeCountOf(1));
        var mismatched = Recording(frames: [new BrainRecordingFrame { Step = 11, MembraneDeltaF16Base64 = Float16Codec.EncodeBase64([0f, 0f, 0f]), SpikeIndices = [0], SpikeCounts = [1, 2] }]);
        Assert.Throws<FormatException>(() => RecordingDecoder.Decode(mismatched, [1, 2, 3]));
    }
}
