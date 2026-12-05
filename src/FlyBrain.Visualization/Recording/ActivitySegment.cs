namespace FlyBrain.Visualization.Recording;

/// <summary>
/// The decoded frames of one labelled part of an evaluation, for example one Topo token ("N", "3", "|")
/// or one Trader market token ("R+"): one frame per simulated step, in the order of <see cref="RootIds"/>.
/// <see cref="BaselineMembrane"/> is the membrane before the segment's first step.
/// </summary>
public sealed record ActivitySegment(
    string Label,
    IReadOnlyList<long> RootIds,
    float[]? BaselineMembrane,
    IReadOnlyList<ActivityFrame> Frames);

/// <summary>
/// Optional observer of an evaluation. Producers (Topo decode, Trader evaluation) call it once per segment
/// after the segment's steps have run. Recording never changes what the producer sends besides the step
/// <c>record</c> option, and never changes any result.
/// </summary>
public interface IActivityRecorder
{
    void AddSegment(ActivitySegment segment);
}
