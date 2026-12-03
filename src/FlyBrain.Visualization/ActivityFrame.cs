namespace FlyBrain.Visualization;

/// <summary>
/// Model state of the recorded roots after one recording chunk. <see cref="Membrane"/> holds one
/// value (mV) per recorded root, or is empty when membrane was not recorded.
/// <see cref="SpikingIndices"/> are ascending indices into the recorded roots that spiked since the previous frame.
/// Frames are treated as immutable; do not modify the arrays after construction.
/// </summary>
public sealed class ActivityFrame
{
    public ActivityFrame(int step, float[] membrane, int[] spikingIndices)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(step);
        ArgumentNullException.ThrowIfNull(membrane);
        ArgumentNullException.ThrowIfNull(spikingIndices);
        for (var index = 1; index < spikingIndices.Length; index++)
        {
            if (spikingIndices[index] <= spikingIndices[index - 1])
            {
                throw new ArgumentException("Spiking indices must be strictly ascending.", nameof(spikingIndices));
            }
        }

        if (spikingIndices.Length > 0 && spikingIndices[0] < 0)
        {
            throw new ArgumentException("Spiking indices must not be negative.", nameof(spikingIndices));
        }

        Step = step;
        Membrane = membrane;
        SpikingIndices = spikingIndices;
    }

    public int Step { get; }

    public float[] Membrane { get; }

    public int[] SpikingIndices { get; }

    public bool HasMembrane => Membrane.Length > 0;

    public bool IsSpiking(int rootIndex) => Array.BinarySearch(SpikingIndices, rootIndex) >= 0;
}
