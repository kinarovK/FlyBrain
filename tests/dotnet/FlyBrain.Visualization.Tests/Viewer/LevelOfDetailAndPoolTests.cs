using System.Text.Json;
using FlyBrain.BrainClient;
using FlyBrain.Visualization.Recording;
using FlyBrain.Visualization.Viewer;
using Xunit;

namespace FlyBrain.Visualization.Tests.Viewer;

/// <summary>Sprint V4: level-of-detail subsets and the Trader pool overlay.</summary>
public sealed class LevelOfDetailAndPoolTests
{
    [Fact]
    public void PoolOverlay_IsTheMeanMembraneChangePlusWeightedSpikesSinceTheBaseline()
    {
        var recording = new ActivityRecording([1, 2, 3, 4], [-52f, -52f, -52f, -52f]);
        recording.Append(new ActivityFrame(1, [-51f, -52f, -50f, -52.5f], [0]));
        recording.Append(new ActivityFrame(2, [-51.5f, -51f, -52f, -52f], [2], [3]));
        ViewerRole[] roles = [ViewerRole.BuyPool, ViewerRole.BuyPool, ViewerRole.SellPool, ViewerRole.Input];

        var means = PoolOverlay.Compute(recording, roles, spikeWeightMillivolts: 2.0);

        // Frame 1: BUY = mean(1 + 2*1, 0) = 1.5; SELL = 2.
        Assert.Equal(1.5, means[0].Buy, 9);
        Assert.Equal(2.0, means[0].Sell, 9);
        // Frame 2: BUY = mean(0.5 + 2*1, 1) = 1.75; SELL = 0 + 2*3 = 6 (spike counts accumulate).
        Assert.Equal(1.75, means[1].Buy, 9);
        Assert.Equal(6.0, means[1].Sell, 9);
        Assert.Throws<ArgumentException>(() => PoolOverlay.Compute(recording, roles.Take(2).ToArray(), 1));
    }

    [Fact]
    public void ShowRun_SendsPoolMeansForTraderRunsOnly()
    {
        var bridge = new Bridge();
        var viewModel = Ready(bridge, 3);
        viewModel.ShowRun(Run([1, 2, 3], new BrainRoleSets([], [], [1], [2]), poolWeight: 1.0));
        var frames = bridge.Last("pushFrames").GetProperty("frames");
        Assert.Equal(2, frames[0].GetProperty("pool").GetArrayLength());
        Assert.NotNull(viewModel.PoolMeans);

        viewModel.ShowRun(Run([1, 2, 3], new BrainRoleSets([1], [2], [], []), poolWeight: null));
        Assert.False(bridge.Last("pushFrames").GetProperty("frames")[0].TryGetProperty("pool", out _));
        Assert.Null(viewModel.PoolMeans);
    }

    [Fact]
    public void ASubsetRecording_SendsLayoutIndicesAndFramesForTheSubsetOnly()
    {
        var bridge = new Bridge();
        var viewModel = Ready(bridge, 5);
        viewModel.ShowRun(Run([4, 2], BrainRoleSets.None, null));

        Assert.True(viewModel.IsLevelOfDetail);
        var subset = bridge.Last("setSubset");
        Assert.Equal(2, subset.GetProperty("count").GetInt32());
        var indices = Convert.FromBase64String(subset.GetProperty("indicesI32").GetString()!);
        Assert.Equal(new[] { 3, 1 }, Enumerable.Range(0, 2).Select(i => BitConverter.ToInt32(indices, i * 4)));
        Assert.Equal(2, bridge.Last("pushFrames").GetProperty("rootCount").GetInt32());
        Assert.Contains("not in the recorded subset", viewModel.DescribeNeuron(1));
        Assert.Contains("Δ", viewModel.DescribeNeuron(4));

        viewModel.Clear();
        Assert.False(viewModel.IsLevelOfDetail);
        Assert.Equal(JsonValueKind.Null, bridge.Last("setSubset").GetProperty("indicesI32").ValueKind);
    }

    private static BrainViewerViewModel Ready(Bridge bridge, int layoutCount)
    {
        var viewModel = new BrainViewerViewModel(bridge);
        viewModel.HandlePageMessage("""{"v":1,"type":"ready","webgl":true}""");
        viewModel.LoadLayout(Enumerable.Range(1, layoutCount).Select(i => new NeuronLayoutEntry { RootId = i, X = i, Y = 0, Z = 0, HasPosition = true }).ToArray());
        return viewModel;
    }

    private static RecordedRun Run(long[] roots, BrainRoleSets roles, double? poolWeight)
    {
        var builder = new RecordedRunBuilder();
        var frames = Enumerable.Range(1, 2).Select(step => new ActivityFrame(step, roots.Select(_ => -52f + (0.1f * step)).ToArray(), [])).ToArray();
        builder.AddSegment(new ActivitySegment("R+", roots, roots.Select(_ => -52f).ToArray(), frames));
        return builder.Build("run", "s", "reference", roles, null, poolWeight);
    }

    private sealed class Bridge : IBrainViewerBridge
    {
        private readonly List<string> _sent = [];

        public JsonElement Last(string type) => _sent.Select(json => JsonDocument.Parse(json).RootElement).Last(e => e.GetProperty("type").GetString() == type);

        public void Post(string json) => _sent.Add(json);
    }
}
