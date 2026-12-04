using System.Text.Json;
using FlyBrain.Common;
using FlyBrain.Visualization.Viewer;
using Xunit;

namespace FlyBrain.Visualization.Tests.Viewer;

public sealed class ViewerRolesAndLayoutTests
{
    [Fact]
    public void RolesFollowTheRootOrderWithInputReadoutBuySellPriority()
    {
        long[] roots = [10, 20, 30, 40, 50, 60];

        var roles = ViewerRoles.Assign(roots, input: [20, 999], readout: [20, 30], buyPool: [40, 30], sellPool: [50, 40]);

        Assert.Equal(
            new[] { ViewerRole.Other, ViewerRole.Input, ViewerRole.Readout, ViewerRole.BuyPool, ViewerRole.SellPool, ViewerRole.Other },
            roles);
        Assert.Equal(1, ViewerRoles.Count(roles, ViewerRole.Input));
        Assert.All(ViewerRoles.Assign(roots), role => Assert.Equal(ViewerRole.Other, role));
        Assert.Equal(new byte[] { 0, 1, 2, 3, 4 }, Enum.GetValues<ViewerRole>().Select(role => (byte)role));
    }

    [Fact]
    public void NormaliserCentresScalesAndFlipsYAndZ()
    {
        (double, double, double)[] positions = [(200, 100, 50), (800, 300, 250)];

        var transform = LayoutNormaliser.Fit(positions);
        var result = LayoutNormaliser.Normalise(positions);

        Assert.Equal((500d, 200d, 150d), (transform.CentreX, transform.CentreY, transform.CentreZ));
        Assert.Equal(1d / 300, transform.Scale, 12);
        float[] expected = [-1f, 1f / 3, 1f / 3, 1f, -1f / 3, -1f / 3];
        Assert.Equal(expected.Length, result.Length);
        Assert.All(expected.Zip(result), pair => Assert.InRange(Math.Abs(pair.First - pair.Second), 0f, 1e-6f));
    }

    [Fact]
    public void NormaliserIgnoresPlaceholdersForTheBoxButTransformsThem()
    {
        (double, double, double)[] positions = [(0, 0, 0), (10, 0, 0), (1000, 1000, 1000)];
        bool[] hasPosition = [true, true, false];

        var result = LayoutNormaliser.Normalise(positions, hasPosition);

        Assert.Equal(-1f, result[0]);
        Assert.Equal(1f, result[3]);
        Assert.Equal(199f, result[6]);
        Assert.Equal(new[] { 0f, 0f, 0f }, LayoutNormaliser.Normalise([(5, 5, 5)]).Select(Math.Abs));
        Assert.Empty(LayoutNormaliser.Normalise([]));
    }

    [Fact]
    public void NormaliserMatchesTheSharedJavaScriptFixture()
    {
        var path = Path.Combine(RepositoryLocator.FindRoot(AppContext.BaseDirectory), "tests", "js", "fixtures", "layout-normalisation.json");
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var root = document.RootElement;
        var positions = root.GetProperty("positionsUm").EnumerateArray()
            .Select(p => (p[0].GetDouble(), p[1].GetDouble(), p[2].GetDouble())).ToArray();
        var hasPosition = root.GetProperty("hasPosition").EnumerateArray().Select(v => v.GetInt32() == 1).ToArray();
        var expected = root.GetProperty("expected");

        var transform = LayoutNormaliser.Fit(positions, hasPosition);
        var result = LayoutNormaliser.Normalise(positions, hasPosition);

        Assert.Equal(expected.GetProperty("scale").GetDouble(), transform.Scale, 12);
        Assert.Equal(expected.GetProperty("centre")[0].GetDouble(), transform.CentreX, 9);
        var flat = expected.GetProperty("positions").EnumerateArray().SelectMany(p => p.EnumerateArray()).Select(v => v.GetDouble()).ToArray();
        Assert.Equal(flat.Length, result.Length);
        for (var index = 0; index < flat.Length; index++)
        {
            Assert.InRange(Math.Abs(result[index] - flat[index]), 0, 1e-5);
        }
    }
}
