using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Windows;
using FlyBrain.BrainClient;
using FlyBrain.BrainHost;
using FlyBrain.Visualization.Viewer;
using FlyBrain.Visualization.Wpf;

namespace FlyBrain.App;

/// <summary>
/// <c>FlyBrain.exe --viewer-demo</c>: opens the 3D brain view, starts (or attaches to) the brain, records the
/// Topo North token in a reference session and loops the replay. The session is deleted when the window
/// closes, and a brain started by the demo is stopped again.
/// </summary>
internal sealed class ViewerDemoRunner
{
    public const string Argument = "--viewer-demo";

    private readonly BrainProcessHost _host;
    private readonly BrainServiceClient _client;
    private readonly string? _repositoryRoot;
    private readonly BrainViewerWindow _window;
    private string? _sessionId;
    private bool _cleanedUp;

    public ViewerDemoRunner(BrainHostOptions hostOptions, Uri baseAddress, string? repositoryRoot)
    {
        _host = BrainProcessHost.Create(hostOptions);
        _client = new BrainServiceClient(new HttpClient { BaseAddress = baseAddress, Timeout = TimeSpan.FromMinutes(5) });
        _repositoryRoot = repositoryRoot;
        _window = new BrainViewerWindow { Title = "FlyBrain - brain view demo (Topo North token)" };
        _window.Closing += OnClosing;
    }

    public static bool IsRequested(IEnumerable<string> args) => args.Contains(Argument, StringComparer.OrdinalIgnoreCase);

    public Window Window => _window;

    public async Task RunAsync()
    {
        var viewModel = _window.ViewModel;
        _window.Show();
        try
        {
            if (_repositoryRoot is null)
            {
                viewModel.Status = "FlyBrain repository root was not found. Run from the repository or set FLYBRAIN_ROOT.";
                return;
            }

            viewModel.Status = "Starting the brain (or attaching to a running one)...";
            var status = await _host.StartAsync();
            if (!status.IsReady)
            {
                viewModel.Status = $"Brain not ready: {status.Message}";
                return;
            }

            var progress = new Progress<string>(message => viewModel.Status = message);
            var result = await ViewerDemo.RunAsync(_client, _repositoryRoot, progress);
            _sessionId = result.SessionId;

            viewModel.LoadLayout(result.Layout);
            viewModel.SetRoles(result.Roles);
            viewModel.ShowRecording(result.Recording);
            viewModel.Play();
            viewModel.Status = string.Create(
                CultureInfo.InvariantCulture,
                $"Topo North token: {result.Recording.Count} frames, {result.Layout.Count} neurons, input root {result.InputRoot}, {result.ReadoutRoots.Count} readout roots. {DescribeOrientation(result.Layout)}");
        }
        catch (Exception exception) when (exception is BrainServiceException or HttpRequestException or InvalidOperationException or IOException)
        {
            viewModel.Status = $"Demo failed: {exception.Message}";
        }
    }

    /// <summary>Mean viewer x of left- and right-side neurons (left should be negative, right positive).</summary>
    internal static string DescribeOrientation(IReadOnlyList<NeuronLayoutEntry> layout)
    {
        var positions = LayoutNormaliser.Normalise(layout.Select(entry => ((double)entry.X, (double)entry.Y, (double)entry.Z)).ToArray(), layout.Select(entry => entry.HasPosition).ToArray());
        double MeanX(string side)
        {
            var xs = layout.Select((entry, index) => (entry, index)).Where(pair => pair.entry.HasPosition && pair.entry.Side == side).Select(pair => (double)positions[pair.index * 3]).ToArray();
            return xs.Length == 0 ? double.NaN : xs.Average();
        }

        return string.Create(CultureInfo.InvariantCulture, $"Orientation: mean x left {MeanX("left"):0.00}, right {MeanX("right"):0.00}.");
    }

    private async void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_cleanedUp)
        {
            return;
        }

        e.Cancel = true;
        _cleanedUp = true;
        _window.ViewModel.Pause();
        _window.ViewModel.Status = "Closing: deleting the demo session...";
        try
        {
            if (_sessionId is not null)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                await _client.DeleteSessionAsync(_sessionId, timeout.Token);
            }
        }
        catch (Exception exception) when (exception is BrainServiceException or HttpRequestException or OperationCanceledException)
        {
            // The service may already be gone; nothing else to clean up.
        }

        await _host.DisposeAsync(); // stops the brain only if this demo started it
        _window.Close();
    }
}
