namespace FlyBrain.Modules;

/// <summary>Which evaluations of a search are recorded for BRAIN VIEW.</summary>
public enum SearchRecordingMode
{
    /// <summary>Record and show only evaluations that improved the best result so far (default).</summary>
    OnlyImprovements,

    /// <summary>Record and show every evaluation (slowest).</summary>
    EveryEvaluation,

    /// <summary>Do not record search evaluations.</summary>
    Off,
}

/// <summary>Optional: a module whose searches can be recorded in BRAIN VIEW (Topo). The shell shows the option.</summary>
public interface ISearchRecordingOptions
{
    SearchRecordingMode SearchRecording { get; set; }
}
