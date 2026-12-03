using FlyBrain.Visualization;
using Xunit;

namespace FlyBrain.Visualization.Tests;

public sealed class ColourMapTests
{
    private readonly ColourMap _map = new(-2f, 4f);

    [Fact]
    public void RampEndsAndCentreUseTheConfiguredColours()
    {
        Assert.Equal(ColourMap.DefaultNeutral, _map.MapDelta(0f));
        Assert.Equal(ColourMap.DefaultHigh, _map.MapDelta(4f));
        Assert.Equal(ColourMap.DefaultLow, _map.MapDelta(-2f));
        Assert.Equal(ColourMap.DefaultHigh, _map.Map(-48f, -52f));
    }

    [Fact]
    public void ValuesOutsideTheRangeAreClamped()
    {
        Assert.Equal(ColourMap.DefaultHigh, _map.MapDelta(400f));
        Assert.Equal(ColourMap.DefaultLow, _map.MapDelta(-400f));
        Assert.Equal(ColourMap.DefaultHigh, _map.MapDelta(float.PositiveInfinity));
        Assert.Equal(ColourMap.DefaultLow, _map.MapDelta(float.NegativeInfinity));
        Assert.Equal(ColourMap.DefaultNeutral, _map.MapDelta(float.NaN));
        Assert.Equal(1f, _map.Normalise(10f));
        Assert.Equal(-1f, _map.Normalise(-10f));
    }

    [Fact]
    public void RampIsLinearBetweenStopsAndAsymmetricRangesScaleSeparately()
    {
        var map = new ColourMap(-1f, 2f, low: new Rgb(0, 0, 0), neutral: new Rgb(100, 100, 100), high: new Rgb(200, 0, 0));
        Assert.Equal(0.5f, map.Normalise(1f));
        Assert.Equal(-0.5f, map.Normalise(-0.5f));
        Assert.Equal(new Rgb(150, 50, 50), map.MapDelta(1f));
        Assert.Equal(new Rgb(50, 50, 50), map.MapDelta(-0.5f));
    }

    [Fact]
    public void FrameMappingFlagsSpikesAsFlashes()
    {
        var frame = new ActivityFrame(3, [-52f, -48f, -54f], [1]);

        var colours = _map.MapFrame(frame, [-52f, -52f, -52f]);

        Assert.Equal(new[] { false, true, false }, colours.Select(c => c.Flash));
        Assert.Equal(ColourMap.DefaultNeutral, colours[0].Colour);
        Assert.Equal(ColourMap.DefaultHigh, colours[1].Colour);
        Assert.Equal(ColourMap.DefaultLow, colours[2].Colour);
    }

    [Fact]
    public void SpikesOnlyFramesAreNeutralWithFlashes()
    {
        var colours = _map.MapFrame(new ActivityFrame(1, [], [2]), [-52f, -52f, -52f]);
        Assert.All(colours, colour => Assert.Equal(ColourMap.DefaultNeutral, colour.Colour));
        Assert.True(colours[2].Flash);
    }

    [Theory]
    [InlineData(0f, 1f)]
    [InlineData(-1f, 0f)]
    [InlineData(1f, -1f)]
    [InlineData(float.NaN, 1f)]
    [InlineData(-1f, float.PositiveInfinity)]
    public void InvalidRangesAreRejected(float min, float max) =>
        Assert.Throws<ArgumentException>(() => new ColourMap(min, max));
}
