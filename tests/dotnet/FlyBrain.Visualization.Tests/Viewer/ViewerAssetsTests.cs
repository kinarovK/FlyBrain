using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using FlyBrain.Common;
using Xunit;

namespace FlyBrain.Visualization.Tests.Viewer;

/// <summary>The vendored three.js matches VERSION.md, and the viewer page stays offline.</summary>
public sealed partial class ViewerAssetsTests
{
    private static string AssetsDirectory =>
        Path.Combine(RepositoryLocator.FindRoot(AppContext.BaseDirectory), "src", "FlyBrain.Visualization.Wpf", "Assets", "BrainViewer");

    [Fact]
    public void VendoredThreeJsFilesMatchTheChecksumsInVersionMd()
    {
        var vendor = Path.Combine(AssetsDirectory, "vendor", "three");
        var text = File.ReadAllText(Path.Combine(vendor, "VERSION.md"));
        var rows = ChecksumRow().Matches(text);

        Assert.Contains("0.187.0", text);
        Assert.Equal(4, rows.Count);
        foreach (Match row in rows)
        {
            var file = Path.Combine(vendor, row.Groups["file"].Value);
            Assert.True(File.Exists(file), $"{file} is listed in VERSION.md but missing");
            Assert.Equal(row.Groups["sha"].Value, Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(file))));
        }

        Assert.Contains("The MIT License", File.ReadAllText(Path.Combine(vendor, "LICENSE")));
        var listed = rows.Select(row => row.Groups["file"].Value.Replace('/', Path.DirectorySeparatorChar)).ToHashSet();
        var present = Directory.EnumerateFiles(vendor, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(vendor, path))
            .Where(path => path != "VERSION.md");
        Assert.All(present, path => Assert.Contains(path, listed));
    }

    [Fact]
    public void ImportMapHashIsAllowedByTheContentSecurityPolicy()
    {
        var html = File.ReadAllText(Path.Combine(AssetsDirectory, "index.html"));
        var importMap = ImportMap().Match(html).Groups["map"].Value;
        var hash = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(importMap)));

        Assert.Contains($"'sha256-{hash}'", html);
        Assert.Contains("connect-src 'none'", html);
        Assert.Contains("\"three\": \"./vendor/three/three.module.js\"", importMap);
    }

    [Theory]
    [InlineData("index.html")]
    [InlineData("viewer.js")]
    [InlineData("viewer-core.js")]
    public void ViewerPageHasNoNetworkReferences(string file)
    {
        var text = File.ReadAllText(Path.Combine(AssetsDirectory, file));
        Assert.DoesNotMatch(new Regex(@"https?://", RegexOptions.IgnoreCase), text);
        Assert.DoesNotContain("fetch(", text);
        Assert.DoesNotContain("XMLHttpRequest", text);
        Assert.DoesNotContain("WebSocket", text);
    }

    [GeneratedRegex(@"^\| `(?<file>[^`]+)` \| `[^`]+` \| `(?<sha>[0-9a-f]{64})` \|$", RegexOptions.Multiline)]
    private static partial Regex ChecksumRow();

    [GeneratedRegex("""<script type="importmap">(?<map>.*?)</script>""", RegexOptions.Singleline)]
    private static partial Regex ImportMap();
}
