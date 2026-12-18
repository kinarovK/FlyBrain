using FlyBrain.Visualization.Recording;

namespace FlyBrain.Modules;

/// <summary>
/// Optional module interface for the shell's BRAIN VIEW: which session the module uses, which neurons play
/// which role, and recorded evaluations. Recording is off unless the shell turns it on (only while the panel
/// is open); it never changes any module result.
/// </summary>
public interface IBrainActivitySource
{
    /// <summary>The module's current brain session, or null when it has none.</summary>
    string? SessionId { get; }

    /// <summary>Execution mode of that session ("reference" or "whole"), or null.</summary>
    string? Domain { get; }

    /// <summary>Input roots, readout roots, BUY pool and SELL pool of the current session (empty lists if unknown).</summary>
    BrainRoleSets Roles { get; }

    /// <summary>Set by the shell. When true, new evaluations are recorded and published.</summary>
    bool IsRecordingEnabled { get; set; }

    /// <summary>The last published run, or null.</summary>
    RecordedRun? LatestRun { get; }

    /// <summary>Raised after an evaluation was recorded (on the thread that ran the evaluation).</summary>
    event EventHandler<RecordedRun>? RecordedRunAvailable;
}
