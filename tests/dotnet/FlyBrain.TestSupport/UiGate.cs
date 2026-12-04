namespace FlyBrain.TestSupport;

/// <summary>
/// UI smoke tests (WebView2 windows) run only with <c>FLYBRAIN_UI=1</c> in an interactive desktop session.
/// The gate sets it in the real-tests step when the session is interactive.
/// </summary>
public static class UiGate
{
    public const string Variable = "FLYBRAIN_UI";

    public static bool IsEnabled() =>
        string.Equals(Environment.GetEnvironmentVariable(Variable), "1", StringComparison.Ordinal) && Environment.UserInteractive;
}
