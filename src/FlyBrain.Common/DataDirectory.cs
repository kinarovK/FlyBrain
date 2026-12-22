using System.Diagnostics;

namespace FlyBrain.Common;

public enum DataDirectorySource
{
    /// <summary>&lt;root&gt;/data, the repository and release default.</summary>
    Default,

    /// <summary>The <c>dataDirectory</c> entry of <see cref="FlyBrainSettings"/>.</summary>
    Setting,

    /// <summary>The <c>FLYBRAIN_DATA</c> environment variable (wins over the setting).</summary>
    Environment,
}

public sealed record DataDirectoryChoice(string Path, DataDirectorySource Source);

public sealed record DataLinkResult(bool IsOk, string Message);

/// <summary>
/// Where the multi-GB FlyWire, market and learning data live. The Python engine always reads
/// <c>&lt;root&gt;/data</c>; a different folder is made visible there through a directory junction
/// (<c>&lt;root&gt;/data -&gt; folder</c>), which needs no admin rights. Only a release folder is ever relinked:
/// a repository checkout keeps its own data/ untouched.
/// </summary>
public static class DataDirectory
{
    public const string EnvironmentVariable = "FLYBRAIN_DATA";

    /// <summary>Files a fresh release ships in data/; they may be moved into a chosen folder.</summary>
    private static readonly HashSet<string> PlaceholderFileNames = new(StringComparer.OrdinalIgnoreCase) { "README.md", ".gitkeep" };

    /// <summary>Regenerated caches that may be discarded when data/ is relinked.</summary>
    private static readonly HashSet<string> DisposableDirectoryNames = new(StringComparer.OrdinalIgnoreCase) { "viewer-cache" };

    private static StringComparison PathComparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    public static string DefaultFor(string root) => Path.Combine(Path.GetFullPath(root), "data");

    /// <summary><c>FLYBRAIN_DATA</c>, then the setting, then &lt;root&gt;/data.</summary>
    public static DataDirectoryChoice Resolve(string root, FlyBrainSettings settings) =>
        Resolve(root, settings, System.Environment.GetEnvironmentVariable(EnvironmentVariable));

    public static DataDirectoryChoice Resolve(string root, FlyBrainSettings settings, string? environmentValue)
    {
        if (!string.IsNullOrWhiteSpace(environmentValue))
        {
            return new DataDirectoryChoice(Path.GetFullPath(environmentValue.Trim()), DataDirectorySource.Environment);
        }

        if (!string.IsNullOrWhiteSpace(settings.DataDirectory))
        {
            return new DataDirectoryChoice(Path.GetFullPath(settings.DataDirectory.Trim()), DataDirectorySource.Setting);
        }

        return new DataDirectoryChoice(DefaultFor(root), DataDirectorySource.Default);
    }

    /// <summary>The folder &lt;root&gt;/data points to when it is a junction or symbolic link, otherwise null.</summary>
    public static string? LinkTarget(string root)
    {
        var data = new DirectoryInfo(DefaultFor(root));
        return data.Exists && data.LinkTarget is not null ? data.ResolveLinkTarget(returnFinalTarget: true)?.FullName : null;
    }

    /// <summary>The folder Python actually reads: the junction target or &lt;root&gt;/data itself.</summary>
    public static string Effective(string root) => LinkTarget(root) ?? DefaultFor(root);

    public static bool SamePath(string left, string right) =>
        string.Equals(Normalize(left), Normalize(right), PathComparison);

    /// <summary>
    /// Makes &lt;root&gt;/data show <paramref name="target"/>. Never deletes user data: a data/ folder that holds
    /// more than the shipped READMEs (and the viewer cache) is reported instead of being replaced.
    /// </summary>
    public static DataLinkResult Apply(string root, string target)
    {
        var dataPath = DefaultFor(root);
        var fullTarget = Path.GetFullPath(target);
        var current = new DirectoryInfo(dataPath);
        var currentLink = current.Exists && current.LinkTarget is not null ? LinkTarget(root) : null;

        if (SamePath(fullTarget, dataPath))
        {
            if (currentLink is null)
            {
                Directory.CreateDirectory(dataPath);
                return new DataLinkResult(true, $"Data folder: {dataPath}");
            }

            // Back to the release folder's own data/: drop the junction, keep the data where it is.
            Directory.Delete(dataPath);
            Directory.CreateDirectory(dataPath);
            CopyPlaceholders(currentLink, dataPath);
            return new DataLinkResult(true, $"Data folder: {dataPath}. The data in {currentLink} was left in place.");
        }

        if (!RepositoryLocator.IsReleaseLayout(root))
        {
            return new DataLinkResult(false,
                $"A separate data folder ({fullTarget}) is used only by a release folder. This is a repository checkout: its data/ is used as it is.");
        }

        if (IsInside(fullTarget, dataPath))
        {
            return new DataLinkResult(false, $"The data folder cannot be inside {dataPath}.");
        }

        if (currentLink is not null && SamePath(currentLink, fullTarget))
        {
            Directory.CreateDirectory(fullTarget);
            return new DataLinkResult(true, $"Data folder: {fullTarget}");
        }

        Directory.CreateDirectory(fullTarget);
        if (currentLink is not null)
        {
            CopyPlaceholders(currentLink, fullTarget);
            Directory.Delete(dataPath); // removes the junction only, never the target's files
        }
        else if (current.Exists)
        {
            var userFiles = UserFiles(dataPath).Take(3).ToList();
            if (userFiles.Count > 0)
            {
                return new DataLinkResult(false,
                    $"{dataPath} already holds data ({string.Join(", ", userFiles)}...). Move its contents to {fullTarget} yourself and choose the folder again.");
            }

            CopyPlaceholders(dataPath, fullTarget);
            Directory.Delete(dataPath, recursive: true);
        }

        CreateJunction(dataPath, fullTarget);
        var linked = LinkTarget(root);
        return linked is not null && SamePath(linked, fullTarget)
            ? new DataLinkResult(true, $"Data folder: {fullTarget} (linked from {dataPath})")
            : new DataLinkResult(false, $"Could not link {dataPath} to {fullTarget}.");
    }

    private static IEnumerable<string> UserFiles(string dataPath)
    {
        foreach (var directory in Directory.EnumerateDirectories(dataPath))
        {
            if (DisposableDirectoryNames.Contains(Path.GetFileName(directory)))
            {
                continue;
            }

            foreach (var file in UserFiles(directory))
            {
                yield return file;
            }
        }

        foreach (var file in Directory.EnumerateFiles(dataPath))
        {
            if (!PlaceholderFileNames.Contains(Path.GetFileName(file)))
            {
                yield return file;
            }
        }
    }

    private static void CopyPlaceholders(string source, string destination)
    {
        if (!Directory.Exists(source))
        {
            return;
        }

        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            if (!PlaceholderFileNames.Contains(Path.GetFileName(file)))
            {
                continue;
            }

            var relative = Path.GetRelativePath(source, file);
            if (relative.Split(Path.DirectorySeparatorChar).Any(DisposableDirectoryNames.Contains))
            {
                continue;
            }

            var copy = Path.Combine(destination, relative);
            if (!File.Exists(copy))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                File.Copy(file, copy);
            }
        }
    }

    private static void CreateJunction(string link, string target)
    {
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(link, target);
            return;
        }

        var startInfo = new ProcessStartInfo("cmd.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in new[] { "/d", "/c", "mklink", "/J", link, target })
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo) ?? throw new IOException("cmd.exe could not be started.");
        var error = process.StandardError.ReadToEnd();
        process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
        {
            throw new IOException($"mklink /J failed ({process.ExitCode}): {error.Trim()}");
        }
    }

    private static bool IsInside(string path, string folder)
    {
        var normalizedFolder = Normalize(folder) + Path.DirectorySeparatorChar;
        return Normalize(path).StartsWith(normalizedFolder, PathComparison);
    }

    private static string Normalize(string path) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
}
