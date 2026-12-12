using System.Text.Json;
using FlyBrain.BrainClient;
using FlyBrain.Visualization.Recording;
using FlyBrain.Visualization.Viewer;
using Xunit;

namespace FlyBrain.Visualization.Tests.Viewer;

/// <summary>Task 0011 L4: the LEARNING overlay message and its view-model handling.</summary>
public sealed class LearningOverlayViewerTests
{
    private static LearningOverlay Overlay() => new(
        "Trial 3 · odour-08", Plastic: true, Approach: 4.0, Avoid: 2.5, Valence: 1.5,
        [
            new LearningOverlayCompartment("MBON01", "PAM", 0.98, 0.70, 12, 3.0, [2, 3]),
            new LearningOverlayCompartment("MBON11", "PPL1", 1.0, 1.0, 0, 5.0, [4]),
            new LearningOverlayCompartment("MBON22", "mixed", 0.99, 0.9, 1, 1.0, [5, 99]), // 99 is not in the layout
        ]);

    [Fact]
    public void SetLearning_SendsBarsGroupsAndTheMbonTintInLayoutIndices()
    {
        var layoutIndex = Enumerable.Range(1, 5).ToDictionary(i => (long)i, i => i - 1);
        using var document = JsonDocument.Parse(ViewerProtocol.SetLearning(Overlay(), layoutIndex));
        var overlay = document.RootElement.GetProperty("overlay");

        Assert.Equal(("setLearning", 1), (document.RootElement.GetProperty("type").GetString(), document.RootElement.GetProperty("v").GetInt32()));
        Assert.Equal((4.0, 2.5, 1.5, true), (overlay.GetProperty("approach").GetDouble(), overlay.GetProperty("avoid").GetDouble(), overlay.GetProperty("valence").GetDouble(), overlay.GetProperty("plastic").GetBoolean()));
        var compartments = overlay.GetProperty("compartments").EnumerateArray().ToArray();
        Assert.Equal(["MBON01", "MBON11", "MBON22"], compartments.Select(c => c.GetProperty("name").GetString()));
        Assert.Equal([0, 1, 2], compartments.Select(c => c.GetProperty("label").GetInt32()));
        Assert.Equal((0.98, 0.70, 12), (compartments[0].GetProperty("mean").GetDouble(), compartments[0].GetProperty("min").GetDouble(), compartments[0].GetProperty("below").GetInt32()));

        var tint = overlay.GetProperty("tint");
        Assert.Equal(4, tint.GetProperty("count").GetInt32());
        var indices = Convert.FromBase64String(tint.GetProperty("indicesI32").GetString()!);
        Assert.Equal([1, 2, 3, 4], Enumerable.Range(0, 4).Select(k => BitConverter.ToInt32(indices, k * 4)));
        Assert.Equal(new byte[] { 0, 0, 1, 2 }, Convert.FromBase64String(tint.GetProperty("labelsU8").GetString()!));
        var strength = Convert.FromBase64String(tint.GetProperty("strengthF32").GetString()!);
        Assert.Equal([1f, 1f, 0f, 0.5f], Enumerable.Range(0, 4).Select(k => (float)Math.Round(BitConverter.ToSingle(strength, k * 4), 5)));

        using var cleared = JsonDocument.Parse(ViewerProtocol.SetLearning(null, layoutIndex));
        Assert.Equal(JsonValueKind.Null, cleared.RootElement.GetProperty("overlay").ValueKind);
    }

    [Fact]
    public void TintStrength_IsRelativeToTheMostChangedCompartmentAndZeroWithoutChange()
    {
        var overlay = Overlay();
        Assert.Equal([1.0, 0.0, 0.5], overlay.Compartments.Select(c => Math.Round(overlay.TintStrength(c), 9)));
        var frozen = overlay with { Compartments = overlay.Compartments.Select(c => c with { MeanRatio = 1.0 }).ToArray() };
        Assert.All(frozen.Compartments, c => Assert.Equal(0.0, frozen.TintStrength(c)));
    }

    [Fact]
    public void ShowRun_SendsTheOverlayOfMushroomBodyRunsAndClearsItForOtherRuns()
    {
        var bridge = new Bridge();
        var viewModel = Ready(bridge, 5);
        viewModel.ShowRun(Run());
        Assert.Empty(bridge.All("setLearning")); // runs without an overlay send nothing new

        var learningRun = Run();
        learningRun = new RecordedRun(learningRun.Title, learningRun.SessionId, "mushroom_body", learningRun.RootIds, learningRun.BaselineMembrane, learningRun.Frames, learningRun.Segments, learningRun.Roles)
        {
            Learning = Overlay(),
        };
        viewModel.ShowRun(learningRun);
        Assert.Same(learningRun.Learning, viewModel.Learning);
        Assert.Equal(JsonValueKind.Object, bridge.Last("setLearning").GetProperty("overlay").ValueKind);

        viewModel.ShowRun(Run());
        Assert.Null(viewModel.Learning);
        Assert.Equal(JsonValueKind.Null, bridge.Last("setLearning").GetProperty("overlay").ValueKind);

        viewModel.ShowRun(learningRun);
        viewModel.Clear();
        Assert.Null(viewModel.Learning);
        Assert.Equal(JsonValueKind.Null, bridge.Last("setLearning").GetProperty("overlay").ValueKind);
    }

    private static BrainViewerViewModel Ready(Bridge bridge, int layoutCount)
    {
        var viewModel = new BrainViewerViewModel(bridge);
        viewModel.HandlePageMessage("""{"v":1,"type":"ready","webgl":true}""");
        viewModel.LoadLayout(Enumerable.Range(1, layoutCount).Select(i => new NeuronLayoutEntry { RootId = i, X = i, Y = 0, Z = 0, HasPosition = true }).ToArray());
        return viewModel;
    }

    private static RecordedRun Run()
    {
        long[] roots = [1, 2, 3, 4, 5];
        var builder = new RecordedRunBuilder();
        var frames = Enumerable.Range(1, 2).Select(step => new ActivityFrame(step, roots.Select(_ => -52f + (0.1f * step)).ToArray(), [])).ToArray();
        builder.AddSegment(new ActivitySegment("drive", roots, roots.Select(_ => -52f).ToArray(), frames));
        return builder.Build("run", "s", "mushroom_body", BrainRoleSets.None);
    }

    private sealed class Bridge : IBrainViewerBridge
    {
        private readonly List<string> _sent = [];

        public IEnumerable<JsonElement> All(string type) => _sent.Select(json => JsonDocument.Parse(json).RootElement).Where(e => e.GetProperty("type").GetString() == type);

        public JsonElement Last(string type) => All(type).Last();

        public void Post(string json) => _sent.Add(json);
    }
}
