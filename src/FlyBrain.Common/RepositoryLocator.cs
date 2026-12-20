namespace FlyBrain.Common;

/// <summary>
/// Locates the FlyBrain repository root, which holds both the Python brain service
/// and the module artifacts (modules/&lt;name&gt;/...).
/// </summary>
public static class RepositoryLocator
{
    public const string RootEnvironmentVariable = "FLYBRAIN_ROOT";
    public const string LegacyTopoRootEnvironmentVariable = "TOPO_REPOSITORY_ROOT";

    /// <summary>Written by scripts/build-release.ps1 at the root of an unzipped release.</summary>
    public const string ReleaseVersionFile = "VERSION.txt";

    public static bool IsRepositoryRoot(string directory) =>
        File.Exists(Path.Combine(directory, "brain_service", "server.py"));

    /// <summary>
    /// True for an unzipped release folder (FlyBrain.exe next to brain_service/, VERSION.txt, no solution file);
    /// false for a git checkout. Both layouts share the brain_service/server.py root marker.
    /// </summary>
    public static bool IsReleaseLayout(string root) =>
        IsRepositoryRoot(root) &&
        File.Exists(Path.Combine(root, ReleaseVersionFile)) &&
        !File.Exists(Path.Combine(root, "FlyBrain.sln"));

    /// <summary>First line of VERSION.txt in a release folder, otherwise null.</summary>
    public static string? ReleaseVersion(string root)
    {
        if (!IsReleaseLayout(root))
        {
            return null;
        }

        var line = File.ReadLines(Path.Combine(root, ReleaseVersionFile)).FirstOrDefault()?.Trim();
        return string.IsNullOrEmpty(line) ? null : line;
    }

    public static string? TryFindRoot(params string?[] extraStartDirectories)
    {
        foreach (var variable in new[] { RootEnvironmentVariable, LegacyTopoRootEnvironmentVariable })
        {
            var configured = Environment.GetEnvironmentVariable(variable);
            if (!string.IsNullOrWhiteSpace(configured))
            {
                return Path.GetFullPath(configured);
            }
        }

        var starts = extraStartDirectories
            .Append(AppContext.BaseDirectory)
            .Append(Directory.GetCurrentDirectory())
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(path => path!);

        foreach (var start in starts)
        {
            for (var directory = new DirectoryInfo(Path.GetFullPath(start)); directory is not null; directory = directory.Parent)
            {
                if (IsRepositoryRoot(directory.FullName))
                {
                    return Path.TrimEndingDirectorySeparator(directory.FullName);
                }
            }
        }

        return null;
    }

    public static string FindRoot(params string?[] extraStartDirectories) =>
        TryFindRoot(extraStartDirectories)
        ?? throw new InvalidOperationException(
            $"FlyBrain repository root was not found. Run the app from inside the repository or set {RootEnvironmentVariable}.");

    public static string ModuleDirectory(string repositoryRoot, string moduleName) =>
        Path.Combine(repositoryRoot, "modules", moduleName);
}
