namespace FlyBrain.Visualization.Recording;

/// <summary>The most recent recorded runs of a module, oldest dropped first (thread-safe).</summary>
public sealed class RecordedRunHistory
{
    public const int DefaultCapacity = 8;

    private readonly Queue<RecordedRun> _runs = new();
    private readonly object _sync = new();

    public RecordedRunHistory(int capacity = DefaultCapacity)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        Capacity = capacity;
    }

    public int Capacity { get; }

    public RecordedRun? Latest { get; private set; }

    public IReadOnlyList<RecordedRun> Runs
    {
        get
        {
            lock (_sync)
            {
                return _runs.ToArray();
            }
        }
    }

    public void Add(RecordedRun run)
    {
        ArgumentNullException.ThrowIfNull(run);
        lock (_sync)
        {
            _runs.Enqueue(run);
            while (_runs.Count > Capacity)
            {
                _runs.Dequeue();
            }

            Latest = run;
        }
    }

    public void Clear()
    {
        lock (_sync)
        {
            _runs.Clear();
            Latest = null;
        }
    }
}
