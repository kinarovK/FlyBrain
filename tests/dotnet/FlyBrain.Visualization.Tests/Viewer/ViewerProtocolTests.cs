using System.Buffers.Binary;
using System.Text.Json;
using FlyBrain.BrainClient;
using FlyBrain.Visualization.Viewer;
using Xunit;

namespace FlyBrain.Visualization.Tests.Viewer;

public sealed class ViewerProtocolTests
{
    private const long BigRoot = 720575940602977248; // larger than 2^53: must travel as a string

    private static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static NeuronLayoutEntry Entry(long rootId, float x, float y, float z, bool hasPosition = true, string? cellType = "T4", string? side = "left") => new()
    {
        RootId = rootId, X = x, Y = y, Z = z, HasPosition = hasPosition, SuperClass = "optic", CellClass = null, CellType = cellType, Side = side,
    };

    [Fact]
    public void EveryMessageCarriesTheProtocolVersionAndType()
    {
        string[] messages =
        [
            ViewerProtocol.SetLayout([Entry(1, 0, 0, 0)]),
            ViewerProtocol.SetRoles([ViewerRole.Input]),
            ViewerProtocol.PushFrames(0, [new ActivityFrame(1, [-52f], [])], [-52f], 1),
            ViewerProtocol.Seek(3),
            ViewerProtocol.Play(8, loop: true),
            ViewerProtocol.Pause(),
            ViewerProtocol.Clear(),
            ViewerProtocol.SetColourRange(-0.5, 0.5),
            ViewerProtocol.Benchmark(),
        ];
        string[] types = ["setLayout", "setRoles", "pushFrames", "seek", "play", "pause", "clear", "setColourRange", "benchmark"];

        for (var index = 0; index < messages.Length; index++)
        {
            var root = Parse(messages[index]);
            Assert.Equal(ViewerProtocol.Version, root.GetProperty("v").GetInt32());
            Assert.Equal(types[index], root.GetProperty("type").GetString());
        }

        Assert.Equal(1, ViewerProtocol.Version);
    }

    [Fact]
    public void SetLayoutSendsIdsAsStringsAndPositionsAsFloat32()
    {
        var root = Parse(ViewerProtocol.SetLayout([Entry(BigRoot, 512.25f, 201.5f, 140.125f), Entry(5, 1, 2, 3, hasPosition: false, cellType: null, side: null)]));

        Assert.Equal(2, root.GetProperty("count").GetInt32());
        Assert.Equal("um", root.GetProperty("unit").GetString());
        Assert.Equal(new[] { "720575940602977248", "5" }, root.GetProperty("ids").EnumerateArray().Select(e => e.GetString()));
        var bytes = Convert.FromBase64String(root.GetProperty("positionsF32").GetString()!);
        Assert.Equal(24, bytes.Length);
        Assert.Equal(512.25f, BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(0, 4)));
        Assert.Equal(140.125f, BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(8, 4)));
        Assert.Equal(3f, BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(20, 4)));
        Assert.Equal(new byte[] { 1, 0 }, Convert.FromBase64String(root.GetProperty("hasPositionU8").GetString()!));
        Assert.Equal(new[] { "T4", "" }, root.GetProperty("cellTypes").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(new[] { "left", "" }, root.GetProperty("sides").EnumerateArray().Select(e => e.GetString()));
    }

    [Fact]
    public void PushFramesSendsMembraneChangeAgainstTheBaseline()
    {
        float[] baseline = [-52f, -50f];
        ActivityFrame[] frames = [new(11, [-51.99f, -50f], [1]), new(12, [], [0])];

        var root = Parse(ViewerProtocol.PushFrames(4, frames, baseline, 2));

        Assert.Equal(4, root.GetProperty("startIndex").GetInt32());
        var sent = root.GetProperty("frames").EnumerateArray().ToArray();
        Assert.Equal(new[] { 4, 5 }, sent.Select(f => f.GetProperty("index").GetInt32()));
        Assert.Equal(new[] { 11, 12 }, sent.Select(f => f.GetProperty("step").GetInt32()));
        var delta = Convert.FromBase64String(sent[0].GetProperty("deltaF32").GetString()!);
        Assert.InRange(Math.Abs(BinaryPrimitives.ReadSingleLittleEndian(delta.AsSpan(0, 4)) - 0.01f), 0f, 1e-5f);
        Assert.Equal(0f, BinaryPrimitives.ReadSingleLittleEndian(delta.AsSpan(4, 4)));
        Assert.Equal(new[] { 1 }, sent[0].GetProperty("spikes").EnumerateArray().Select(e => e.GetInt32()));
        Assert.All(Convert.FromBase64String(sent[1].GetProperty("deltaF32").GetString()!), b => Assert.Equal(0, b)); // spikes-only frame
        Assert.Throws<ArgumentException>(() => ViewerProtocol.PushFrames(0, frames, [1f], 2));
        Assert.Throws<ArgumentException>(() => ViewerProtocol.PushFrames(0, [new ActivityFrame(1, [1f, 2f, 3f], [])], null, 2));
    }

    [Fact]
    public void BuildersRejectInvalidArguments()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => ViewerProtocol.Seek(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => ViewerProtocol.Play(0, true));
        Assert.Throws<ArgumentOutOfRangeException>(() => ViewerProtocol.Play(double.NaN, true));
        Assert.Throws<ArgumentException>(() => ViewerProtocol.SetColourRange(0, 1));
        Assert.Throws<ArgumentException>(() => ViewerProtocol.SetColourRange(-1, -0.5));
        Assert.Throws<ArgumentOutOfRangeException>(() => ViewerProtocol.Benchmark(10));
        var play = Parse(ViewerProtocol.Play(12.5, loop: false));
        Assert.Equal(12.5, play.GetProperty("fps").GetDouble());
        Assert.False(play.GetProperty("loop").GetBoolean());
    }

    [Fact]
    public void ParsesPageMessages()
    {
        Assert.Equal(true, ViewerProtocol.ParsePageMessage("""{"v":1,"type":"ready","webgl":true}""")!.WebGl);
        var shown = ViewerProtocol.ParsePageMessage("""{"v":1,"type":"frameShown","index":2,"step":3}""")!;
        Assert.Equal(("frameShown", 2, 3), (shown.Type, shown.Index, shown.Step));
        Assert.Equal(BigRoot, ViewerProtocol.ParsePageMessage("""{"v":1,"type":"neuronClicked","rootId":"720575940602977248"}""")!.RootId);
        Assert.Equal(58.5, ViewerProtocol.ParsePageMessage("""{"v":1,"type":"benchmarkResult","fps":58.5,"count":912}""")!.Fps);
        Assert.Equal("boom", ViewerProtocol.ParsePageMessage("""{"v":1,"type":"error","message":"boom"}""")!.Message);
    }

    [Theory]
    [InlineData("""{"v":2,"type":"ready"}""")]
    [InlineData("""{"type":"ready"}""")]
    [InlineData("""{"v":1}""")]
    [InlineData("""[1,2]""")]
    [InlineData("""not json""")]
    [InlineData("""{"v":"1","type":"ready"}""")]
    public void RejectsMalformedOrForeignVersionMessages(string json) => Assert.Null(ViewerProtocol.ParsePageMessage(json));

    [Fact]
    public void IgnoresARootIdThatIsNotAnIntegerString()
    {
        Assert.Null(ViewerProtocol.ParsePageMessage("""{"v":1,"type":"neuronClicked","rootId":720575940602977248}""")!.RootId);
        Assert.Null(ViewerProtocol.ParsePageMessage("""{"v":1,"type":"neuronClicked","rootId":"-5"}""")!.RootId);
    }
}
