using System.IO.Compression;
using FlyBrain.TestSupport;
using FlyBrain.Visualization.Viewer;
using Xunit;

namespace FlyBrain.Visualization.Tests.Viewer;

public sealed class LayoutDiskCacheTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "flybrain-layout-cache-tests", Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task FirstLoadPagesAndWrites_SecondLoadReadsTheFileWithOneProbeRequest()
    {
        var client = new FakeRecordingBrainClient(5000) { PositionsChecksum = new string('a', 64) };
        var cache = new LayoutDiskCache(_directory);

        var first = await cache.GetOrLoadAsync(client, "s");
        Assert.Equal(LayoutCacheOutcome.Miss, cache.LastResult!.Outcome);
        var requestsAfterFirst = client.LayoutPageRequests;
        Assert.True(requestsAfterFirst > 2);

        var second = await cache.GetOrLoadAsync(client, "s");
        Assert.Equal(LayoutCacheOutcome.Hit, cache.LastResult!.Outcome);
        Assert.Equal(requestsAfterFirst + 1, client.LayoutPageRequests); // only the checksum probe
        Assert.Equal(first.Select(e => (e.RootId, e.X, e.Y, e.Z, e.HasPosition, e.CellType, e.Side)), second.Select(e => (e.RootId, e.X, e.Y, e.Z, e.HasPosition, e.CellType, e.Side)));
    }

    [Fact]
    public async Task ANewPositionsChecksumReloadsAndRemovesTheStaleFile()
    {
        var client = new FakeRecordingBrainClient(300) { PositionsChecksum = new string('a', 64) };
        var cache = new LayoutDiskCache(_directory);
        await cache.GetOrLoadAsync(client, "s");
        var oldPath = cache.LastResult!.Path!;

        client.PositionsChecksum = new string('b', 64);
        await cache.GetOrLoadAsync(client, "s");

        Assert.Equal(LayoutCacheOutcome.Miss, cache.LastResult!.Outcome);
        Assert.NotEqual(oldPath, cache.LastResult.Path);
        Assert.False(File.Exists(oldPath));
        Assert.True(File.Exists(cache.LastResult.Path));
    }

    [Fact]
    public async Task AFileWithAMismatchedChecksumOrCorruptContentIsReloaded()
    {
        var client = new FakeRecordingBrainClient(300) { PositionsChecksum = new string('c', 64) };
        var cache = new LayoutDiskCache(_directory);
        await cache.GetOrLoadAsync(client, "s");
        var path = cache.LastResult!.Path!;

        // Same file name, different checksum inside (e.g. a truncated key collision).
        await using (var stream = new GZipStream(File.Create(path), CompressionLevel.Fastest))
        await using (var writer = new StreamWriter(stream))
        {
            await writer.WriteAsync($$"""{"Format":1,"PositionsChecksum":"{{new string('d', 64)}}","Entries":[]}""");
        }

        await cache.GetOrLoadAsync(client, "s");
        Assert.Equal(LayoutCacheOutcome.Reloaded, cache.LastResult!.Outcome);

        await File.WriteAllTextAsync(path, "not gzip");
        var layout = await cache.GetOrLoadAsync(client, "s");
        Assert.Equal(LayoutCacheOutcome.Reloaded, cache.LastResult!.Outcome);
        Assert.Equal(300, layout.Count);
        await cache.GetOrLoadAsync(client, "s");
        Assert.Equal(LayoutCacheOutcome.Hit, cache.LastResult!.Outcome);
    }

    [Fact]
    public async Task AServiceWithoutChecksumIsNotCached()
    {
        var client = new FakeRecordingBrainClient(10);
        var cache = new LayoutDiskCache(_directory);
        var layout = await cache.GetOrLoadAsync(client, "s");
        Assert.Equal(10, layout.Count);
        Assert.Equal(LayoutCacheOutcome.NotCacheable, cache.LastResult!.Outcome);
        Assert.False(Directory.Exists(_directory));
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }
}
