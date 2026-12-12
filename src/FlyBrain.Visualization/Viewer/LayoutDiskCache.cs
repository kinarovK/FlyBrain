using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using FlyBrain.BrainClient;
using FlyBrain.Common;

namespace FlyBrain.Visualization.Viewer;

/// <summary>
/// Caches session layouts on disk (default <c>data/viewer-cache/</c>, never committed), keyed by the service's
/// positions checksum and the domain's root count. The 139,255-root whole-brain layout takes many paged requests;
/// with the cache it is read once per positions version. A file whose checksum, count or roots do not match is
/// reloaded from the service and rewritten. Services without a checksum are not cached.
/// </summary>
public sealed class LayoutDiskCache
{
    private const int Format = 1;

    public LayoutDiskCache(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        Directory = directory;
    }

    public string Directory { get; }

    /// <summary>Statistics of the last <see cref="GetOrLoadAsync"/> call.</summary>
    public LayoutCacheResult? LastResult { get; private set; }

    /// <summary><c>&lt;repo&gt;/data/viewer-cache</c>, or <c>%LOCALAPPDATA%\FlyBrain\viewer-cache</c> outside the repository.</summary>
    public static LayoutDiskCache CreateDefault()
    {
        var root = RepositoryLocator.TryFindRoot();
        return new LayoutDiskCache(root is not null
            ? Path.Combine(root, "data", "viewer-cache")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FlyBrain", "viewer-cache"));
    }

    public async Task<IReadOnlyList<NeuronLayoutEntry>> GetOrLoadAsync(IBrainServiceClient client, string sessionId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        var stopwatch = Stopwatch.StartNew();
        var probe = await client.GetSessionLayoutAsync(sessionId, 0, 1, cancellationToken);
        var checksum = probe.PositionsChecksum;
        if (string.IsNullOrEmpty(checksum))
        {
            var uncached = await client.GetFullSessionLayoutAsync(sessionId, cancellationToken: cancellationToken);
            LastResult = new LayoutCacheResult(LayoutCacheOutcome.NotCacheable, uncached.Count, stopwatch.Elapsed, null);
            return uncached;
        }

        var path = PathFor(checksum, probe.TotalRootCount);
        var cached = TryRead(path, checksum, probe.TotalRootCount, probe.Entries.FirstOrDefault()?.RootId);
        if (cached is not null)
        {
            LastResult = new LayoutCacheResult(LayoutCacheOutcome.Hit, cached.Count, stopwatch.Elapsed, path);
            return cached;
        }

        var existed = File.Exists(path);
        var layout = await client.GetFullSessionLayoutAsync(sessionId, cancellationToken: cancellationToken);
        Write(path, checksum, layout);
        LastResult = new LayoutCacheResult(existed ? LayoutCacheOutcome.Reloaded : LayoutCacheOutcome.Miss, layout.Count, stopwatch.Elapsed, path);
        return layout;
    }

    internal string PathFor(string checksum, int rootCount) =>
        Path.Combine(Directory, $"layout-{rootCount}-{checksum[..Math.Min(16, checksum.Length)]}.json.gz");

    private static IReadOnlyList<NeuronLayoutEntry>? TryRead(string path, string checksum, int rootCount, long? firstRoot)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            using var stream = new GZipStream(File.OpenRead(path), CompressionMode.Decompress);
            var file = JsonSerializer.Deserialize<CacheFile>(stream);
            if (file is null || file.Format != Format || file.PositionsChecksum != checksum || file.Entries.Count != rootCount || (firstRoot is not null && file.Entries[0].RootId != firstRoot))
            {
                return null;
            }

            for (var index = 1; index < file.Entries.Count; index++)
            {
                if (file.Entries[index].RootId <= file.Entries[index - 1].RootId)
                {
                    return null; // corrupt: /roots order is ascending
                }
            }

            return file.Entries;
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or JsonException)
        {
            return null;
        }
    }

    private void Write(string path, string checksum, IReadOnlyList<NeuronLayoutEntry> layout)
    {
        try
        {
            System.IO.Directory.CreateDirectory(Directory);
            var temporary = path + ".tmp";
            using (var stream = new GZipStream(File.Create(temporary), CompressionLevel.Fastest))
            {
                JsonSerializer.Serialize(stream, new CacheFile { Format = Format, PositionsChecksum = checksum, Entries = layout.ToList() });
            }

            File.Move(temporary, path, overwrite: true);
            foreach (var stale in System.IO.Directory.EnumerateFiles(Directory, $"layout-{layout.Count}-*.json.gz"))
            {
                if (!string.Equals(stale, path, StringComparison.OrdinalIgnoreCase))
                {
                    File.Delete(stale); // older positions version of the same domain
                }
            }
        }
        catch (IOException)
        {
            // The cache is an optimisation; a failed write only means the next load pages again.
        }
    }

    private sealed class CacheFile
    {
        public int Format { get; init; }

        public string PositionsChecksum { get; init; } = string.Empty;

        public List<NeuronLayoutEntry> Entries { get; init; } = [];
    }
}

public enum LayoutCacheOutcome
{
    Hit,
    Miss,
    Reloaded,
    NotCacheable,
}

public sealed record LayoutCacheResult(LayoutCacheOutcome Outcome, int RootCount, TimeSpan Elapsed, string? Path);
