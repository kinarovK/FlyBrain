namespace FlyBrain.Visualization.Viewer;

/// <summary>
/// Maps FlyWire/FAFB positions (um) to viewer coordinates. The same transform is implemented in
/// <c>viewer-core.js</c> (<c>normaliseLayout</c>); both are tested against
/// <c>tests/js/fixtures/layout-normalisation.json</c>.
/// <list type="bullet">
/// <item>Centre: the middle of the bounding box of roots with a real position.</item>
/// <item>Scale: the largest half-extent of that box becomes <see cref="TargetHalfExtent"/> units.</item>
/// <item>Axes: viewer x = FlyWire x (fly's left at smaller x, right at larger x);
/// viewer y = -FlyWire y (FlyWire y grows ventrally, so dorsal is up);
/// viewer z = -FlyWire z. Flipping y and z together is a 180 degree rotation about x, not a mirror,
/// so the default camera on +z sees the brain like a FlyWire section image, upright.</item>
/// </list>
/// </summary>
public static class LayoutNormaliser
{
    public const double TargetHalfExtent = 1.0;

    public sealed record Transform(double CentreX, double CentreY, double CentreZ, double Scale)
    {
        public (float X, float Y, float Z) Apply(double x, double y, double z) =>
            ((float)((x - CentreX) * Scale), (float)(-(y - CentreY) * Scale), (float)(-(z - CentreZ) * Scale));
    }

    public static Transform Fit(IReadOnlyList<(double X, double Y, double Z)> positionsUm, IReadOnlyList<bool>? hasPosition = null)
    {
        ArgumentNullException.ThrowIfNull(positionsUm);
        double minX = double.PositiveInfinity, minY = double.PositiveInfinity, minZ = double.PositiveInfinity;
        double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity, maxZ = double.NegativeInfinity;
        for (var index = 0; index < positionsUm.Count; index++)
        {
            if (hasPosition is not null && !hasPosition[index])
            {
                continue;
            }

            var (x, y, z) = positionsUm[index];
            minX = Math.Min(minX, x); maxX = Math.Max(maxX, x);
            minY = Math.Min(minY, y); maxY = Math.Max(maxY, y);
            minZ = Math.Min(minZ, z); maxZ = Math.Max(maxZ, z);
        }

        if (double.IsPositiveInfinity(minX))
        {
            return new Transform(0, 0, 0, 1);
        }

        var halfExtent = Math.Max(Math.Max(maxX - minX, maxY - minY), maxZ - minZ) / 2;
        var scale = halfExtent > 0 ? TargetHalfExtent / halfExtent : 1;
        return new Transform((minX + maxX) / 2, (minY + maxY) / 2, (minZ + maxZ) / 2, scale);
    }

    /// <summary>Interleaved x, y, z viewer coordinates for every root (placeholders included).</summary>
    public static float[] Normalise(IReadOnlyList<(double X, double Y, double Z)> positionsUm, IReadOnlyList<bool>? hasPosition = null)
    {
        var transform = Fit(positionsUm, hasPosition);
        var result = new float[positionsUm.Count * 3];
        for (var index = 0; index < positionsUm.Count; index++)
        {
            var (x, y, z) = transform.Apply(positionsUm[index].X, positionsUm[index].Y, positionsUm[index].Z);
            result[index * 3] = x;
            result[(index * 3) + 1] = y;
            result[(index * 3) + 2] = z;
        }

        return result;
    }
}
