namespace FlyBrain.Visualization;

/// <summary>
/// Bounded, step-ordered history of activity frames for a fixed set of roots. When full, appending
/// drops the oldest frame (ring buffer). Index 0 is always the oldest retained frame.
/// </summary>
public sealed class ActivityRecording
{
    public const int DefaultCapacity = 2000;

    private readonly ActivityFrame[] _frames;
    private int _start;

    public ActivityRecording(IReadOnlyList<long> rootIds, float[]? baselineMembrane = null, int capacity = DefaultCapacity)
    {
        ArgumentNullException.ThrowIfNull(rootIds);
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        if (baselineMembrane is not null && baselineMembrane.Length != rootIds.Count)
        {
            throw new ArgumentException($"Baseline has {baselineMembrane.Length} values for {rootIds.Count} roots.", nameof(baselineMembrane));
        }

        RootIds = rootIds.ToArray();
        BaselineMembrane = baselineMembrane;
        _frames = new ActivityFrame[capacity];
    }

    /// <summary>Recorded roots; frame values and spike indices refer to this order.</summary>
    public IReadOnlyList<long> RootIds { get; }

    /// <summary>Membrane (mV) before the first recorded frame, if known.</summary>
    public float[]? BaselineMembrane { get; private set; }

    public int Capacity => _frames.Length;

    public int Count { get; private set; }

    /// <summary>Frames dropped because the buffer was full.</summary>
    public long DroppedFrameCount { get; private set; }

    public ActivityFrame this[int index]
    {
        get
        {
            if ((uint)index >= (uint)Count)
            {
                throw new ArgumentOutOfRangeException(nameof(index), index, $"Recording holds {Count} frames.");
            }

            return _frames[(_start + index) % _frames.Length];
        }
    }

    public ActivityFrame? Latest => Count == 0 ? null : this[Count - 1];

    public void SetBaseline(float[] baselineMembrane)
    {
        ArgumentNullException.ThrowIfNull(baselineMembrane);
        if (baselineMembrane.Length != RootIds.Count)
        {
            throw new ArgumentException($"Baseline has {baselineMembrane.Length} values for {RootIds.Count} roots.", nameof(baselineMembrane));
        }

        BaselineMembrane = baselineMembrane;
    }

    public void Append(ActivityFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        if (frame.HasMembrane && frame.Membrane.Length != RootIds.Count)
        {
            throw new ArgumentException($"Frame has {frame.Membrane.Length} membrane values for {RootIds.Count} roots.", nameof(frame));
        }

        if (frame.SpikingIndices.Length > 0 && frame.SpikingIndices[^1] >= RootIds.Count)
        {
            throw new ArgumentException("Frame spike index is outside the recorded roots.", nameof(frame));
        }

        if (Latest is { } latest && frame.Step <= latest.Step)
        {
            throw new ArgumentException($"Frame step {frame.Step} is not after the latest step {latest.Step}.", nameof(frame));
        }

        if (Count < _frames.Length)
        {
            _frames[(_start + Count) % _frames.Length] = frame;
            Count++;
            return;
        }

        _frames[_start] = frame;
        _start = (_start + 1) % _frames.Length;
        DroppedFrameCount++;
    }

    public void AppendRange(IEnumerable<ActivityFrame> frames)
    {
        ArgumentNullException.ThrowIfNull(frames);
        foreach (var frame in frames)
        {
            Append(frame);
        }
    }

    /// <summary>
    /// Index of the latest retained frame whose step is at or before <paramref name="step"/>,
    /// or -1 when every retained frame is later (or the recording is empty).
    /// </summary>
    public int SeekStep(int step)
    {
        int low = 0, high = Count - 1, found = -1;
        while (low <= high)
        {
            var middle = low + ((high - low) / 2);
            if (this[middle].Step <= step)
            {
                found = middle;
                low = middle + 1;
            }
            else
            {
                high = middle - 1;
            }
        }

        return found;
    }

    /// <summary>Index of the frame with exactly this step, or -1.</summary>
    public int IndexOfStep(int step)
    {
        var index = SeekStep(step);
        return index >= 0 && this[index].Step == step ? index : -1;
    }

    public IEnumerable<ActivityFrame> Frames()
    {
        for (var index = 0; index < Count; index++)
        {
            yield return this[index];
        }
    }

    /// <summary>Removes all frames; roots and baseline are kept.</summary>
    public void Clear()
    {
        Array.Clear(_frames);
        _start = 0;
        Count = 0;
        DroppedFrameCount = 0;
    }
}
