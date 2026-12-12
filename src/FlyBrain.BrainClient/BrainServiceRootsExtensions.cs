namespace FlyBrain.BrainClient;

public static class BrainServiceRootsExtensions
{
    /// <summary>Largest page <c>GET .../roots</c> accepts.</summary>
    public const int MaxRootsPageSize = 256;

    /// <summary>Every root of a session in <c>GET .../roots</c> order (the order of "session" recordings).</summary>
    public static async Task<IReadOnlyList<long>> GetAllSessionRootsAsync(
        this IBrainServiceClient client,
        string sessionId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        var roots = new List<long>();
        while (true)
        {
            var page = await client.GetSessionRootsAsync(sessionId, roots.Count, MaxRootsPageSize, cancellationToken);
            roots.AddRange(page.RootIds);
            if (page.RootIds.Count == 0 || roots.Count >= page.TotalRootCount)
            {
                if (roots.Count != page.TotalRootCount)
                {
                    throw new InvalidOperationException($"Brain Service returned {roots.Count} roots for {page.TotalRootCount}.");
                }

                return roots;
            }
        }
    }
}
