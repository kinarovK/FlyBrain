using System.IO;
using System.Net.Http;
using FlyBrain.App.ViewModels;
using FlyBrain.BrainClient;
using FlyBrain.Common;
using FlyBrain.TestSupport;
using FlyBrain.Visualization.Viewer;
using FlyBrain.Visualization.Wpf.Tests;
using Topo.Module;
using Xunit.Abstractions;

namespace FlyBrain.App.Tests;

/// <summary>
/// Sprint V3 UI smoke test (FLYBRAIN_REAL=1, FLYBRAIN_UI=1, interactive desktop): the shell window with BRAIN VIEW
/// open, a Topo decode of N35 W54 against the running brain; the docked viewer reports ready, gets the recorded
/// run (7 token segments) and shows its last frame.
/// </summary>
public sealed class ShellBrainViewUiTests(ITestOutputHelper output)
{
    [Fact]
    [Trait("Category", "Integration")]
    public void BrainView_FollowsATopoDecodeInTheShell()
    {
        if (!RealBrainGate.IsEnabled() || !UiGate.IsEnabled())
        {
            return;
        }

        Environment.SetEnvironmentVariable("WEBVIEW2_USER_DATA_FOLDER", Path.Combine(Path.GetTempPath(), "flybrain-shell-tests-webview2"));
        var messages = new List<string>();
        StaRunner.Run(() =>
        {
            using var http = new HttpClient { BaseAddress = BrainServiceClientOptions.FromEnvironment().BaseAddress, Timeout = TimeSpan.FromMinutes(5) };
            var client = new BrainServiceClient(http);
            var modules = ModuleCatalog.Create(client, RepositoryLocator.FindRoot(AppContext.BaseDirectory));
            var topo = (TopoModule)modules[0];
            var dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext(dispatcher)); // awaits resume on this UI thread, as in the app
            var brainView = new BrainViewViewModel(client, action => dispatcher.BeginInvoke(action));
            // Immediate shell dispatch: the fake host raises Starting and Ready synchronously (all on this STA thread).
            var shell = new ShellViewModel(new ShellViewModelTests.FakeHost(), modules, brainView: brainView);
            var window = new MainWindow(shell)
            {
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStartupLocation = System.Windows.WindowStartupLocation.Manual,
                Left = -10_000,
                Top = -10_000,
                Width = 1400,
                Height = 900,
            };
            window.Show();
            try
            {
                Assert.True(Wait(shell.InitializeAsync(), 30), "shell did not initialise");
                Assert.True(Wait(shell.ToggleBrainAsync(), 60), "modules did not get the brain"); // the fake host reports the running service as ready
                Assert.True(StaRunner.PumpUntil(() => topo.ViewModel.BrainState == "READY", TimeSpan.FromSeconds(60)), $"Topo not connected: {topo.ViewModel.BrainState} {topo.ViewModel.BrainDetail} {topo.ViewModel.Error} {string.Join(" | ", shell.LogLines)}");

                brainView.IsOpen = true;
                Assert.True(StaRunner.PumpUntil(() => window.BrainViewPanel is not null, TimeSpan.FromSeconds(10)), "the BRAIN VIEW panel was not created");
                var viewer = window.BrainViewPanel!.ViewModel;
                viewer.PageMessageReceived += (_, message) => messages.Add(message.Type + (message.Index is { } i ? $":{i}" : string.Empty));
                Assert.True(StaRunner.PumpUntil(() => viewer.IsReady, TimeSpan.FromSeconds(60)), "the viewer page did not report ready");
                Assert.False(window.BrainViewPanel.ViewerControl.IsFallbackVisible);
                Assert.True(topo.IsRecordingEnabled);

                topo.ViewModel.CoordinateText = "N35 W54";
                var decode = topo.ViewModel.DecodeForTestAsync();
                Assert.True(Wait(decode, 120), $"decode did not finish: {decode.Status} {decode.Exception?.GetBaseException()} {topo.ViewModel.Error}");
                Assert.Equal("N35 W54", topo.ViewModel.Decoded);

                Assert.True(StaRunner.PumpUntil(() => viewer.Run is not null, TimeSpan.FromSeconds(60)), $"no run shown: {brainView.Status}");
                Assert.Equal("N 3 5 | W 5 4", viewer.Run!.Labels);
                Assert.Equal(161, viewer.FrameCount);
                Assert.Equal(7, window.BrainViewPanel.SegmentButtons.Count());
                Assert.True(StaRunner.PumpUntil(() => messages.Contains("layoutLoaded"), TimeSpan.FromSeconds(30)), "layout not loaded");

                viewer.Pause();
                viewer.Seek(viewer.MaxFrameIndex);
                Assert.True(StaRunner.PumpUntil(() => messages.Contains($"frameShown:{viewer.MaxFrameIndex}"), TimeSpan.FromSeconds(30)), "the last frame was not shown");
                Assert.Equal("4", viewer.CurrentSegmentLabel);
                Assert.DoesNotContain(messages, m => m.StartsWith("error", StringComparison.Ordinal));
            }
            finally
            {
                Wait(shell.DisposeAsync().AsTask(), 30); // deletes the Topo session
                window.Close();
                StaRunner.PumpUntil(() => !window.IsVisible, TimeSpan.FromSeconds(10));
            }
        });

        output.WriteLine(string.Join(", ", messages.Distinct()));
    }

    private static bool Wait(Task task, int seconds) => StaRunner.PumpUntil(() => task.IsCompleted, TimeSpan.FromSeconds(seconds)) && !task.IsFaulted;
}
