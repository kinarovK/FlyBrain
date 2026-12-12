namespace FlyBrain.Visualization;

/// <summary>
/// Model state of the recorded roots after one recording chunk. <see cref="Membrane"/> holds one
/// value (mV) per recorded root, or is empty when membrane was not recorded.
/// <see cref="SpikingIndices"/> are ascending indices into the recorded roots that spiked since the previous frame.
/// Frames are treated as immutable; do not modify the arrays after construction.
/// </summary>
public sealed class ActivityFrame
{
    public ActivityFrame(int step, float[] membrane, int[] spikingIndices, int[]? spikeCounts = null)
    {
        if (spikeCounts is not null && spikeCounts.Length != spikingIndices?.Length)
        {
            throw new ArgumentException("Spike counts must align with the spiking indices.", nameof(spikeCounts));
        }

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
        SpikeCounts = spikeCounts ?? [];
    }

    public int Step { get; }

    public float[] Membrane { get; }

    public int[] SpikingIndices { get; }

    /// <summary>Spikes per entry of <see cref="SpikingIndices"/> in this frame's chunk, or empty when not recorded (one step per frame).</summary>
    public int[] SpikeCounts { get; }

    public bool HasMembrane => Membrane.Length > 0;

    /// <summary>Spikes of a recorded root in this frame: the recorded count, else 1 when it spiked, else 0.</summary>
    public int SpikeCountOf(int rootIndex)
    {
        var position = Array.BinarySearch(SpikingIndices, rootIndex);
        return position < 0 ? 0 : SpikeCounts.Length > 0 ? SpikeCounts[position] : 1;
    }

    public bool IsSpiking(int rootIndex) => Array.BinarySearch(SpikingIndices, rootIndex) >= 0;
}
