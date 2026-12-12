using FlyBrain.Visualization.Recording;
using Xunit;

namespace FlyBrain.Visualization.Tests.Recording;

public sealed class RecordedRunExportTests
{
    [Fact]
    public void ExportAndImportRoundTripFramesLabelsRolesAndProvenance()
    {
        long[] roots = [720575940602977248, 720575940603231916, 5];
        var builder = new RecordedRunBuilder();
        builder.AddSegment(new ActivitySegment("pulse", roots, [-52f, -51.5f, -50.25f], [
            new ActivityFrame(1, [-51.123456f, -51.5f, -49f], [0, 2], [2, 1]),
            new ActivityFrame(2, [-52f, -51.4f, -50f], []),
        ]));
        builder.AddSegment(new ActivitySegment("settle", roots, null, [new ActivityFrame(7, [-52f, -52f, -52f], [1])]));
        var run = builder.Build("Explore: Strong propagation (reference)", "sess-1", "reference", new BrainRoleSets([roots[0]], [roots[1]], [5], []), "spikes at hops 0, 1", 1.0);

        using var stream = new MemoryStream();
        RecordedRunExport.Write(run, stream, new Dictionary<string, object?> { ["preset"] = "strong-propagation", ["service_version"] = "1.2.3" }, new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero));
        stream.Position = 0;
        var restored = RecordedRunExport.Read(stream);

        Assert.Equal(run.Title, restored.Title);
        Assert.Equal(run.Summary, restored.Summary);
        Assert.Equal(run.SessionId, restored.SessionId);
        Assert.Equal(run.Domain, restored.Domain);
        Assert.Equal(run.RootIds, restored.RootIds); // 64-bit ids survive (written as strings)
        Assert.Equal(run.BaselineMembrane, restored.BaselineMembrane);
        Assert.Equal(run.Segments, restored.Segments);
        Assert.Equal(run.PoolSpikeWeightMillivolts, restored.PoolSpikeWeightMillivolts);
        Assert.Equal(run.Roles.InputRoots, restored.Roles.InputRoots);
        Assert.Equal(run.Roles.ReadoutRoots, restored.Roles.ReadoutRoots);
        Assert.Equal(run.Roles.BuyPool, restored.Roles.BuyPool);
        for (var i = 0; i < run.Frames.Count; i++)
        {
            Assert.Equal(run.Frames[i].Step, restored.Frames[i].Step);
            Assert.Equal(run.Frames[i].Membrane, restored.Frames[i].Membrane); // float32 exact
            Assert.Equal(run.Frames[i].SpikingIndices, restored.Frames[i].SpikingIndices);
            Assert.Equal(run.Frames[i].SpikeCounts, restored.Frames[i].SpikeCounts);
        }

        stream.Position = 0;
        var provenance = RecordedRunExport.ReadProvenance(stream);
        Assert.Equal("FlyWire FAFB v783", provenance.GetProperty("dataset").GetString());
        Assert.Equal("strong-propagation", provenance.GetProperty("preset").GetString());
        Assert.Equal("pulse settle", provenance.GetProperty("labels").GetString());
        Assert.Equal(3, provenance.GetProperty("frames").GetInt32());

        Assert.StartsWith("flybrain-", RecordedRunExport.FileStem(run, DateTimeOffset.Now));
        Assert.EndsWith("explore-strong-propagation-reference", RecordedRunExport.FileStem(run, DateTimeOffset.Now));
        Assert.Throws<FormatException>(() => RecordedRunExport.Read(new MemoryStream("""{"format":"other","version":1}"""u8.ToArray())));
    }
}
