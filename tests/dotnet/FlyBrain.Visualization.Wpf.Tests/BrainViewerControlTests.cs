using System.Globalization;
using System.IO;
using System.Windows;
using FlyBrain.BrainClient;
using FlyBrain.TestSupport;
using FlyBrain.Visualization.Viewer;
using Xunit;
using Xunit.Abstractions;

namespace FlyBrain.Visualization.Wpf.Tests;

public sealed class BrainViewerControlTests(ITestOutputHelper output)
{
    [Fact]
    public void ViewerAssetsAreCopiedNextToTheBinaries()
    {
        var folder = BrainViewerControl.AssetsFolder;
        foreach (var file in new[] { "index.html", "viewer.js", "viewer-core.js", "vendor/three/three.module.js", "vendor/three/three.core.js", "vendor/three/controls/OrbitControls.js", "vendor/three/LICENSE" })
        {
            Assert.True(File.Exists(Path.Combine(folder, file)), $"{file} missing in {folder}");
        }

        Assert.False(File.Exists(Path.Combine(folder, "package.json")));
    }

    /// <summary>
    /// UI smoke test: an off-screen window hosts the viewer, 1,000 points and 3 frames are sent,
    /// the page reports ready, loads the layout and shows frame 2.
    /// </summary>
    [Fact]
    [Trait("Category", "Integration")]
    public void ViewerPageReportsReadyAndShowsTheRequestedFrame()
    {
        if (!RealBrainGate.IsEnabled() || !UiGate.IsEnabled())
        {
            return;
        }

        UseTemporaryWebViewProfile();
        StaRunner.Run(() =>
        {
            var (window, control, viewModel, messages) = Open(visible: false, width: 640, height: 480);
            try
            {
                var layout = SyntheticLayout(1000);
                viewModel.LoadLayout(layout);
                viewModel.SetRoles(ViewerRoles.Assign(layout.Select(e => e.RootId).ToArray(), input: [layout[0].RootId], readout: layout.Skip(1).Take(10).Select(e => e.RootId)));
                viewModel.ShowRecording(SyntheticRecording(layout, frames: 3));

                Assert.True(StaRunner.PumpUntil(() => viewModel.IsReady, TimeSpan.FromSeconds(60)), "the viewer page did not report ready");
                Assert.False(control.IsFallbackVisible);
                Assert.True(StaRunner.PumpUntil(() => messages.Any(m => m.Type == "layoutLoaded" && m.Count == 1000), TimeSpan.FromSeconds(30)), "layout not loaded");

                viewModel.Seek(2);

                Assert.True(StaRunner.PumpUntil(() => messages.Any(m => m.Type == "frameShown" && m.Index == 2), TimeSpan.FromSeconds(30)), "frame 2 was not shown");
                Assert.Equal(2, viewModel.CurrentIndex);
                Assert.DoesNotContain(messages, m => m.Type == "error");
                output.WriteLine(string.Join(", ", messages.Select(m => m.Type)));
            }
            finally
            {
                window.Close();
            }
        });
    }

    /// <summary>
    /// Opt-in rendering benchmark (FLYBRAIN_UI_BENCH=1): a visible window orbits the camera over 912 and
    /// 139,255 points and reports frames per second. Results go to the test output and
    /// %TEMP%\flybrain-viewer-benchmark.txt.
    /// </summary>
    [Fact]
    [Trait("Category", "Integration")]
    public void RenderingBenchmark()
    {
        if (!UiGate.IsEnabled() || Environment.GetEnvironmentVariable("FLYBRAIN_UI_BENCH") != "1")
        {
            return;
        }

        UseTemporaryWebViewProfile();
        var lines = new List<string>();
        StaRunner.Run(() =>
        {
            var (window, _, viewModel, messages) = Open(visible: true, width: 1280, height: 800);
            try
            {
                foreach (var count in new[] { 912, 139_255 })
                {
                    var layout = SyntheticLayout(count);
                    messages.Clear();
                    viewModel.LoadLayout(layout);
                    viewModel.SetRoles(ViewerRoles.Assign(layout.Select(e => e.RootId).ToArray()));
                    viewModel.ShowRecording(SyntheticRecording(layout, frames: 3));
                    Assert.True(StaRunner.PumpUntil(() => messages.Any(m => m.Type == "layoutLoaded" && m.Count == count), TimeSpan.FromSeconds(120)));
                    viewModel.Seek(1);
                    window.Dispatcher.Invoke(() => ((IBrainViewerBridge)window.Content).Post(ViewerProtocol.Benchmark(4000)));
                    Assert.True(StaRunner.PumpUntil(() => messages.Any(m => m.Type == "benchmarkResult"), TimeSpan.FromSeconds(60)));
                    var fps = messages.Last(m => m.Type == "benchmarkResult").Fps!.Value;
                    lines.Add(string.Create(CultureInfo.InvariantCulture, $"{count} points: {fps:0.0} fps (1280x800, camera orbit 4 s)"));
                }
            }
            finally
            {
                window.Close();
            }
        });

        foreach (var line in lines)
        {
            output.WriteLine(line);
        }

        File.WriteAllLines(Path.Combine(Path.GetTempPath(), "flybrain-viewer-benchmark.txt"), lines);
    }

    /// <summary>
    /// Sprint V4 UI smoke (FLYBRAIN_REAL=1, FLYBRAIN_UI=1): the real whole-brain positions (139,255 roots, layout
    /// disk cache) dimmed, a 20,000-root level-of-detail subset bright, and the frame rate of a 4 s camera orbit.
    /// The fps goes to the gate report. Off-screen by default; FLYBRAIN_UI_VISIBLE=1 shows the window.
    /// </summary>
    [Fact]
    [Trait("Category", "Integration")]
    public void WholeBrainPositions_RenderWithTheLevelOfDetailSubset()
    {
        if (!RealBrainGate.IsEnabled() || !UiGate.IsEnabled())
        {
            return;
        }

        UseTemporaryWebViewProfile();
        var layout = LoadWholeLayout();
        Assert.Equal(139_255, layout.Count);
        var visible = Environment.GetEnvironmentVariable("FLYBRAIN_UI_VISIBLE") == "1";
        double fps = 0;
        StaRunner.Run(() =>
        {
            var (window, control, viewModel, messages) = Open(visible, width: 1280, height: 800);
            try
            {
                var roots = layout.Select(e => e.RootId).ToArray();
                viewModel.LoadLayout(layout);
                viewModel.SetRoles(ViewerRoles.Assign(roots));
                var subset = roots.Where((_, index) => index % 7 == 0).Take(20_000).ToArray();
                var baseline = subset.Select(_ => -52f).ToArray();
                var recording = new ActivityRecording(subset, baseline, 3);
                for (var step = 1; step <= 3; step++)
                {
                    recording.Append(new ActivityFrame(step, baseline.Select((v, i) => v + (i % 5 == 0 ? 0.2f * step : 0f)).ToArray(), [step]));
                }

                viewModel.ShowRecording(recording);
                Assert.True(StaRunner.PumpUntil(() => viewModel.IsReady, TimeSpan.FromSeconds(60)), "the viewer page did not report ready");
                Assert.True(StaRunner.PumpUntil(() => messages.Any(m => m.Type == "layoutLoaded" && m.Count == 139_255), TimeSpan.FromSeconds(120)), "whole-brain layout not loaded");
                Assert.True(viewModel.IsLevelOfDetail);
                viewModel.Seek(2);
                Assert.True(StaRunner.PumpUntil(() => messages.Any(m => m.Type == "frameShown" && m.Index == 2), TimeSpan.FromSeconds(30)), "LOD frame not shown");
                control.Post(ViewerProtocol.Benchmark(4000));
                Assert.True(StaRunner.PumpUntil(() => messages.Any(m => m.Type == "benchmarkResult"), TimeSpan.FromSeconds(60)), "no benchmark result");
                fps = messages.Last(m => m.Type == "benchmarkResult").Fps!.Value;
                Assert.DoesNotContain(messages, m => m.Type == "error");
            }
            finally
            {
                window.Close();
            }
        });

        var line = string.Create(CultureInfo.InvariantCulture, $"{fps:0.0} fps (1280x800 {(visible ? "visible" : "off-screen")} window, 139,255 real positions dimmed + 20,000 LOD subset, 4 s camera orbit)");
        output.WriteLine(line);
        GateMeasurements.Record("Viewer frame rate, whole brain", line);
        Assert.True(fps >= 30, $"whole-brain view rendered at {fps:0.0} fps (< 30)");
    }

    private static IReadOnlyList<NeuronLayoutEntry> LoadWholeLayout()
    {
        using var http = new System.Net.Http.HttpClient { BaseAddress = BrainServiceClientOptions.FromEnvironment().BaseAddress, Timeout = TimeSpan.FromMinutes(10) };
        var client = new BrainServiceClient(http);
        var session = client.CreateSessionAsync(new CreateBrainSessionRequest { ExecutionMode = BrainExecutionMode.Whole, TransmitterMode = BrainTransmitterMode.Unsigned }).GetAwaiter().GetResult();
        try
        {
            return LayoutDiskCache.CreateDefault().GetOrLoadAsync(client, session.SessionId).GetAwaiter().GetResult();
        }
        finally
        {
            client.DeleteSessionAsync(session.SessionId).GetAwaiter().GetResult();
        }
    }

    private static void UseTemporaryWebViewProfile() =>
        Environment.SetEnvironmentVariable("WEBVIEW2_USER_DATA_FOLDER", Path.Combine(Path.GetTempPath(), "flybrain-viewer-tests-webview2"));

    private static (Window Window, BrainViewerControl Control, BrainViewerViewModel ViewModel, List<ViewerPageMessage> Messages) Open(bool visible, int width, int height)
    {
        var control = new BrainViewerControl();
        var viewModel = new BrainViewerViewModel(control);
        control.Attach(viewModel);
        var messages = new List<ViewerPageMessage>();
        viewModel.PageMessageReceived += (_, message) => messages.Add(message);
        var window = new Window
        {
            Content = control,
            Width = width,
            Height = height,
            ShowInTaskbar = false,
            ShowActivated = false,
            WindowStyle = WindowStyle.None,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = visible ? 40 : -10_000,
            Top = visible ? 40 : -10_000,
        };
        window.Show();
        return (window, control, viewModel, messages);
    }

    /// <summary>Deterministic points in two brain-sized "hemispheres" (um, FlyWire-like ranges).</summary>
    private static IReadOnlyList<NeuronLayoutEntry> SyntheticLayout(int count)
    {
        var random = new Random(11);
        var entries = new NeuronLayoutEntry[count];
        for (var index = 0; index < count; index++)
        {
            var left = index % 2 == 0;
            entries[index] = new NeuronLayoutEntry
            {
                RootId = 720575940600000000 + index,
                X = (float)((left ? 320 : 720) + (random.NextDouble() - 0.5) * 360),
                Y = (float)(250 + (random.NextDouble() - 0.5) * 300),
                Z = (float)(150 + (random.NextDouble() - 0.5) * 240),
                HasPosition = true,
                SuperClass = "central",
                CellClass = null,
                CellType = "synthetic",
                Side = left ? "left" : "right",
            };
        }

        return entries;
    }

    private static ActivityRecording SyntheticRecording(IReadOnlyList<NeuronLayoutEntry> layout, int frames)
    {
        var baseline = Enumerable.Repeat(-52f, layout.Count).ToArray();
        var recording = new ActivityRecording(layout.Select(e => e.RootId).ToArray(), baseline);
        for (var step = 1; step <= frames; step++)
        {
            var membrane = baseline.Select((value, index) => value + (index % 7 == 0 ? 0.1f * step : 0f)).ToArray();
            recording.Append(new ActivityFrame(step, membrane, [step]));
        }

        return recording;
    }
}
