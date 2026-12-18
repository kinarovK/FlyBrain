using FlyBrain.BrainClient;
using FlyBrain.Common;
using FlyBrain.TestSupport;
using FlyBrain.Visualization.Viewer;
using Xunit;

namespace FlyBrain.Visualization.Tests.Viewer;

/// <summary>Real-brain check of sprint V2: the viewer demo pipeline without its window.</summary>
public sealed class ViewerDemoRealBrainTests
{
    [Fact]
    [Trait("Category", "Integration")]
    public async Task DemoPipelineRecordsTheTopoNorthTokenForAllReferenceRoots()
    {
        if (!RealBrainGate.IsEnabled())
        {
            return;
        }

        var root = RepositoryLocator.FindRoot(AppContext.BaseDirectory);
        using var httpClient = new HttpClient { BaseAddress = BrainServiceClientOptions.FromEnvironment().BaseAddress };
        var client = new BrainServiceClient(httpClient);
        var result = await ViewerDemo.RunAsync(client, root);
        try
        {
            Assert.Equal(912, result.Layout.Count);
            Assert.Equal(912, result.Recording.RootIds.Count);
            Assert.Equal(result.Layout.Select(entry => entry.RootId), result.Recording.RootIds);
            Assert.Equal(23, result.Recording.Count);
            Assert.NotNull(result.Recording.BaselineMembrane);

            var north = result.Layout.Select(entry => entry.RootId).ToList().IndexOf(result.InputRoot);
            Assert.True(north >= 0);
            Assert.True(result.Recording[0].IsSpiking(north) || result.Recording[1].IsSpiking(north), "North root did not spike in frame 0 or 1");

            Assert.Equal(ViewerRole.Input, result.Roles[north]);
            Assert.Equal(1, ViewerRoles.Count(result.Roles, ViewerRole.Input));
            var readoutInDomain = result.ReadoutRoots.Count(rootId => result.Layout.Any(entry => entry.RootId == rootId));
            Assert.Equal(128, result.ReadoutRoots.Count);
            Assert.Equal(readoutInDomain, ViewerRoles.Count(result.Roles, ViewerRole.Readout));

            // Orientation: after normalisation the fly's left lies at negative x, the right at positive x.
            var positions = LayoutNormaliser.Normalise(
                result.Layout.Select(entry => ((double)entry.X, (double)entry.Y, (double)entry.Z)).ToArray(),
                result.Layout.Select(entry => entry.HasPosition).ToArray());
            double MeanX(string side) => result.Layout.Select((entry, index) => (entry, index))
                .Where(pair => pair.entry.HasPosition && pair.entry.Side == side)
                .Average(pair => positions[pair.index * 3]);
            Assert.True(MeanX("left") < 0 && MeanX("right") > 0, $"left {MeanX("left")}, right {MeanX("right")}");

            // The protocol messages for the whole demo can be built.
            Assert.Contains("\"pushFrames\"", ViewerProtocol.PushFrames(0, result.Recording.Frames().ToArray(), result.Recording.BaselineMembrane, 912));
        }
        finally
        {
            await client.DeleteSessionAsync(result.SessionId);
        }
    }
}
