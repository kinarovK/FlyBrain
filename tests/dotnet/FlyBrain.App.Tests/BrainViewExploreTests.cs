using System.IO;
using FlyBrain.App.ViewModels;
using FlyBrain.BrainClient;
using FlyBrain.Common;
using FlyBrain.Exploration;
using FlyBrain.TestSupport;
using FlyBrain.Visualization.Recording;
using FlyBrain.Visualization.Viewer;

namespace FlyBrain.App.Tests;

/// <summary>Sprint V4: the EXPLORE tab in BRAIN VIEW (fake brain) and the JSON export.</summary>
public sealed class BrainViewExploreTests
{
    private static readonly string Root = RepositoryLocator.FindRoot(AppContext.BaseDirectory);

    [Fact]
    public void ExploreTab_FollowsTheSandboxTurnsModuleRecordingOffAndReleasesTheSessionOnLeave() => SingleThreadContext.Run(async () =>
    {
        var client = new FakeRecordingBrainClient(50);
        var explore = new ExploreViewModel(client, ExplorationPresetFile.LoadFromFile(ExplorationPresetFile.DefaultPath(Root)), repositoryRoot: Root);
        var brainView = new BrainViewViewModel(client) { Explore = explore };
        var viewer = new BrainViewerViewModel(new NullBridge());
        viewer.HandlePageMessage("""{"v":1,"type":"ready","webgl":true}""");
        brainView.AttachViewer(viewer);
        var module = new RecordingFlag();
        brainView.SetModuleSource(module, "Topo");
        brainView.IsOpen = true;
        Assert.True(module.IsRecordingEnabled);

        brainView.IsExploreActive = true;
        Assert.Same(explore, brainView.ActiveSource);
        Assert.False(module.IsRecordingEnabled);

        // Clicking a neuron offers it to single-root explorations.
        viewer.HandlePageMessage($$"""{"v":1,"type":"neuronClicked","rootId":"{{client.RootIds[4]}}"}""");
        Assert.Equal(client.RootIds[4], explore.ClickedRootId);
        explore.SelectedPreset = explore.Presets.Single(p => p.Id == "single-root");
        explore.UseClickedRootCommand.Execute(null);
        explore.SettleSteps = 5;
        await explore.RunAsync();
        await brainView.WhenIdleAsync();
        Assert.StartsWith("Done:", explore.Status);
        Assert.Equal("pulse settle", viewer.Run!.Labels);
        var sandboxSession = explore.SessionId!;

        var folder = Path.Combine(Path.GetTempPath(), "flybrain-export-tests", Guid.NewGuid().ToString("N"));
        brainView.ExportFolder = folder;
        var path = brainView.ExportRunJson(new DateTimeOffset(2026, 12, 7, 10, 0, 0, TimeSpan.Zero))!;
        using (var stream = File.OpenRead(path))
        {
            var exported = RecordedRunExport.Read(stream);
            Assert.Equal(viewer.Run.Frames.Count, exported.Frames.Count);
        }

        using (var stream = File.OpenRead(path))
        {
            var provenance = RecordedRunExport.ReadProvenance(stream);
            Assert.Equal("EXPLORE sandbox", provenance.GetProperty("source").GetString());
            Assert.Equal("single-root", provenance.GetProperty("preset").GetProperty("id").GetString());
        }

        Directory.Delete(folder, recursive: true);

        // Back to the module: recording on again, the sandbox session deleted.
        brainView.IsExploreActive = false;
        await Task.Yield();
        Assert.Same(module, brainView.ActiveSource);
        Assert.True(module.IsRecordingEnabled);
        Assert.Contains(sandboxSession, client.DeletedSessions);
        Assert.Null(explore.SessionId);
    });

    [Fact]
    public void ExportWithoutARunReportsInsteadOfWriting()
    {
        var brainView = new BrainViewViewModel((_, _) => Task.FromResult<IReadOnlyList<NeuronLayoutEntry>>([]));
        Assert.Null(brainView.ExportRunJson());
        Assert.Contains("Nothing to export", brainView.ExportStatus);
        Assert.EndsWith(Path.Combine("FlyBrain", "exports"), brainView.ExportFolder);
    }

    private sealed class NullBridge : IBrainViewerBridge
    {
        public void Post(string json)
        {
        }
    }

    private sealed class RecordingFlag : FlyBrain.Modules.IBrainActivitySource
    {
        public event EventHandler<RecordedRun>? RecordedRunAvailable { add { } remove { } }

        public string? SessionId => null;

        public string? Domain => null;

        public BrainRoleSets Roles => BrainRoleSets.None;

        public bool IsRecordingEnabled { get; set; }

        public RecordedRun? LatestRun => null;
    }
}
