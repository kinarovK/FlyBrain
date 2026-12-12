namespace FlyBrain.Learning;

/// <summary>One point of a learning curve: the n-th presentation of an odour (1-based), its run trial index, V and the reward that followed.</summary>
public sealed record LearningCurvePoint(int Presentation, int TrialIndex, double Valence, double Approach, double Avoid, double? Reward);

/// <summary>The valence of one odour over its presentations.</summary>
public sealed record LearningCurveSeries(string OdourId, IReadOnlyList<LearningCurvePoint> Points)
{
    /// <summary>V of the last presentation minus V of the first (0 with fewer than two points).</summary>
    public double Change => Points.Count < 2 ? 0 : Points[^1].Valence - Points[0].Valence;

    public int RewardedCount => Points.Count(p => p.Reward is > 0);
}

/// <summary>
/// Per-odour valence over trials, ready for a chart: one series per odour (in order of first presentation), x =
/// presentation number (or run trial index), y = V (approach - avoid); the reward after each trial is kept for markers.
/// </summary>
public sealed class LearningCurve
{
    private LearningCurve(IReadOnlyList<LearningCurveSeries> series)
    {
        Series = series;
    }

    public IReadOnlyList<LearningCurveSeries> Series { get; }

    public LearningCurveSeries this[string odourId] =>
        Series.FirstOrDefault(s => s.OdourId == odourId) ?? throw new KeyNotFoundException($"No trials of {odourId}.");

    public static LearningCurve FromRecords(IEnumerable<LearningTrialRecord> records)
    {
        ArgumentNullException.ThrowIfNull(records);
        var series = new List<(string Odour, List<LearningCurvePoint> Points)>();
        foreach (var record in records.OrderBy(r => r.TrialIndex))
        {
            var entry = series.FirstOrDefault(s => s.Odour == record.OdourId);
            if (entry.Points is null)
            {
                entry = (record.OdourId, []);
                series.Add(entry);
            }

            entry.Points.Add(new LearningCurvePoint(entry.Points.Count + 1, record.TrialIndex, record.Valence, record.Approach, record.Avoid, record.Reward));
        }

        return new LearningCurve(series.Select(s => new LearningCurveSeries(s.Odour, s.Points)).ToArray());
    }

    /// <summary>The curve of trial results and the rewards that followed them (null = no reward call).</summary>
    public static LearningCurve FromTrials(IEnumerable<(LearningTrialResult Trial, double? Reward)> trials)
    {
        ArgumentNullException.ThrowIfNull(trials);
        return FromRecords(trials.Select((item, index) => new LearningTrialRecord
        {
            TrialIndex = index,
            OdourId = item.Trial.OdourId,
            Approach = item.Trial.Response.Approach,
            Avoid = item.Trial.Response.Avoid,
            Valence = item.Trial.Response.Valence,
            ApproachSpikes = item.Trial.Response.ApproachSpikes,
            AvoidSpikes = item.Trial.Response.AvoidSpikes,
            Compartments = new SortedDictionary<string, double>(StringComparer.Ordinal),
            Reward = item.Reward,
            Utc = DateTimeOffset.UnixEpoch,
        }));
    }
}
