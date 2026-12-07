namespace FlyBrain.TestSupport;

/// <summary>
/// Dev-machine measurements (timings, memory, fps) that the gate copies into its report. The gate sets
/// <c>FLYBRAIN_GATE_MEASUREMENTS</c> to a file; outside the gate the values only go to the test output.
/// </summary>
public static class GateMeasurements
{
    public const string Variable = "FLYBRAIN_GATE_MEASUREMENTS";

    private static readonly object Sync = new();

    public static void Record(string name, string value)
    {
        var path = Environment.GetEnvironmentVariable(Variable);
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        lock (Sync)
        {
            File.AppendAllText(path, $"| {name} | {value.Replace("|", "/", StringComparison.Ordinal)} |{Environment.NewLine}");
        }
    }
}
