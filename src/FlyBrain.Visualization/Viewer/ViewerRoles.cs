namespace FlyBrain.Visualization.Viewer;

/// <summary>Display role of a neuron in the 3D viewer. Codes are part of the viewer protocol.</summary>
public enum ViewerRole : byte
{
    Other = 0,
    Input = 1,
    Readout = 2,
    BuyPool = 3,
    SellPool = 4,
}

public static class ViewerRoles
{
    /// <summary>
    /// One role per root (same order as <paramref name="rootIds"/>). A root listed in several groups takes the
    /// first match in the order input, readout, BUY pool, SELL pool; unlisted roots are <see cref="ViewerRole.Other"/>.
    /// Roots in a group that are not in <paramref name="rootIds"/> are ignored.
    /// </summary>
    public static ViewerRole[] Assign(
        IReadOnlyList<long> rootIds,
        IEnumerable<long>? input = null,
        IEnumerable<long>? readout = null,
        IEnumerable<long>? buyPool = null,
        IEnumerable<long>? sellPool = null)
    {
        ArgumentNullException.ThrowIfNull(rootIds);
        var groups = new (ViewerRole Role, HashSet<long> Roots)[]
        {
            (ViewerRole.Input, [.. input ?? []]),
            (ViewerRole.Readout, [.. readout ?? []]),
            (ViewerRole.BuyPool, [.. buyPool ?? []]),
            (ViewerRole.SellPool, [.. sellPool ?? []]),
        };
        var roles = new ViewerRole[rootIds.Count];
        for (var index = 0; index < roles.Length; index++)
        {
            foreach (var (role, roots) in groups)
            {
                if (roots.Contains(rootIds[index]))
                {
                    roles[index] = role;
                    break;
                }
            }
        }

        return roles;
    }

    public static int Count(IEnumerable<ViewerRole> roles, ViewerRole role) => roles.Count(value => value == role);
}
