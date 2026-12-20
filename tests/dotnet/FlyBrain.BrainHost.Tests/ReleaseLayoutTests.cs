using FlyBrain.Common;

namespace FlyBrain.BrainHost.Tests;

/// <summary>Temporary repository-like or release-like folders; junctions are removed before the folder.</summary>
internal sealed class TempLayout : IDisposable
{
    public TempLayout(bool release, bool withData = true)
    {
        Root = Path.Combine(Path.GetTempPath(), "flybrain-layout-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(Root, "brain_service"));
        File.WriteAllText(Path.Combine(Root, "brain_service", "server.py"), "# marker\n");
        if (release)
        {
            File.WriteAllText(Path.Combine(Root, RepositoryLocator.ReleaseVersionFile), "0.1.0-test\ncommit abc\n");
            File.WriteAllText(Path.Combine(Root, "FlyBrain.exe"), string.Empty);
        }
        else
        {
            File.WriteAllText(Path.Combine(Root, "FlyBrain.sln"), string.Empty);
        }

        if (withData)
        {
            Write("data/flywire/README.md", "flywire readme");
            Write("data/flywire/.gitkeep", string.Empty);
            Write("data/market/README.md", "market readme");
        }

        Outside = Root + "-data";
    }

    public string Root { get; }

    /// <summary>A sibling folder for user-chosen data.</summary>
    public string Outside { get; }

    public string Data => Path.Combine(Root, "data");

    public string Write(string relative, string content)
    {
        var path = Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    public void Dispose()
    {
        var data = new DirectoryInfo(Data);
        if (data.Exists && data.LinkTarget is not null)
        {
            Directory.Delete(Data); // the junction only
        }

        foreach (var folder in new[] { Root, Outside, Outside + "2" })
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
    }
}

public sealed class ReleaseLayoutTests
{
    [Fact]
    public void Repository_checkout_is_found_and_is_not_a_release()
    {
        var root = RepositoryLocator.FindRoot(AppContext.BaseDirectory);

        Assert.True(RepositoryLocator.IsRepositoryRoot(root));
        Assert.True(File.Exists(Path.Combine(root, "FlyBrain.sln")));
        Assert.False(RepositoryLocator.IsReleaseLayout(root));
        Assert.Null(RepositoryLocator.ReleaseVersion(root));
    }

    [Fact]
    public void Release_folder_is_found_from_a_subfolder_and_reports_its_version()
    {
        using var layout = new TempLayout(release: true);
        var start = Path.Combine(layout.Root, "Assets", "BrainViewer");
        Directory.CreateDirectory(start);

        Assert.True(RepositoryLocator.IsReleaseLayout(layout.Root));
        Assert.Equal("0.1.0-test", RepositoryLocator.ReleaseVersion(layout.Root));
        if (Environment.GetEnvironmentVariable(RepositoryLocator.RootEnvironmentVariable) is null &&
            Environment.GetEnvironmentVariable(RepositoryLocator.LegacyTopoRootEnvironmentVariable) is null)
        {
            Assert.Equal(layout.Root, RepositoryLocator.TryFindRoot(start));
        }
    }

    [Fact]
    public void A_folder_without_version_file_or_with_a_solution_is_not_a_release()
    {
        using var repository = new TempLayout(release: false);
        Assert.False(RepositoryLocator.IsReleaseLayout(repository.Root));

        using var incomplete = new TempLayout(release: true);
        File.Delete(Path.Combine(incomplete.Root, RepositoryLocator.ReleaseVersionFile));
        Assert.False(RepositoryLocator.IsReleaseLayout(incomplete.Root));
    }
}

public sealed class DataDirectoryTests
{
    [Fact]
    public void Environment_wins_over_setting_which_wins_over_default()
    {
        using var layout = new TempLayout(release: true);
        var setting = new FlyBrainSettings { DataDirectory = layout.Outside };

        Assert.Equal(new DataDirectoryChoice(layout.Data, DataDirectorySource.Default), DataDirectory.Resolve(layout.Root, new FlyBrainSettings(), environmentValue: null));
        Assert.Equal(new DataDirectoryChoice(layout.Outside, DataDirectorySource.Setting), DataDirectory.Resolve(layout.Root, setting, environmentValue: "  "));
        Assert.Equal(new DataDirectoryChoice(layout.Outside + "2", DataDirectorySource.Environment), DataDirectory.Resolve(layout.Root, setting, layout.Outside + "2"));
    }

    [Fact]
    public void Default_folder_needs_no_link_in_either_layout()
    {
        using var repository = new TempLayout(release: false);
        var result = DataDirectory.Apply(repository.Root, repository.Data);

        Assert.True(result.IsOk);
        Assert.Null(DataDirectory.LinkTarget(repository.Root));
        Assert.Equal(repository.Data, DataDirectory.Effective(repository.Root));
    }

    [Fact]
    public void Repository_checkout_is_never_relinked()
    {
        using var repository = new TempLayout(release: false);

        var result = DataDirectory.Apply(repository.Root, repository.Outside);

        Assert.False(result.IsOk);
        Assert.Contains("repository checkout", result.Message);
        Assert.Null(DataDirectory.LinkTarget(repository.Root));
        Assert.True(File.Exists(Path.Combine(repository.Data, "market", "README.md")));
        Assert.False(Directory.Exists(repository.Outside));
    }

    [Fact]
    public void Release_links_data_to_the_chosen_folder_and_moves_only_the_readmes()
    {
        using var layout = new TempLayout(release: true);
        layout.Write("data/viewer-cache/layout.bin", "cache");

        var result = DataDirectory.Apply(layout.Root, layout.Outside);

        Assert.True(result.IsOk, result.Message);
        Assert.True(DataDirectory.SamePath(layout.Outside, DataDirectory.LinkTarget(layout.Root)!));
        Assert.True(DataDirectory.SamePath(layout.Outside, DataDirectory.Effective(layout.Root)));
        Assert.Equal("market readme", File.ReadAllText(Path.Combine(layout.Outside, "market", "README.md")));
        Assert.True(File.Exists(Path.Combine(layout.Outside, "flywire", ".gitkeep")));
        Assert.False(Directory.Exists(Path.Combine(layout.Outside, "viewer-cache")));

        // What Python writes to <root>/data lands in the chosen folder.
        File.WriteAllText(Path.Combine(layout.Data, "flywire", "manifest.json"), "{}");
        Assert.True(File.Exists(Path.Combine(layout.Outside, "flywire", "manifest.json")));

        // Applying the same folder again is a no-op.
        Assert.True(DataDirectory.Apply(layout.Root, layout.Outside).IsOk);
    }

    [Fact]
    public void Relinking_and_returning_to_the_default_keep_the_data_in_place()
    {
        using var layout = new TempLayout(release: true);
        Assert.True(DataDirectory.Apply(layout.Root, layout.Outside).IsOk);
        File.WriteAllText(Path.Combine(layout.Data, "flywire", "graph.bin"), "data");

        var second = layout.Outside + "2";
        Assert.True(DataDirectory.Apply(layout.Root, second).IsOk);
        Assert.True(DataDirectory.SamePath(second, DataDirectory.LinkTarget(layout.Root)!));
        Assert.True(File.Exists(Path.Combine(layout.Outside, "flywire", "graph.bin")));

        var back = DataDirectory.Apply(layout.Root, layout.Data);
        Assert.True(back.IsOk, back.Message);
        Assert.Null(DataDirectory.LinkTarget(layout.Root));
        Assert.True(File.Exists(Path.Combine(layout.Data, "market", "README.md")));
        Assert.True(File.Exists(Path.Combine(layout.Outside, "flywire", "graph.bin")));
    }

    [Fact]
    public void Existing_data_in_the_release_folder_is_reported_not_replaced()
    {
        using var layout = new TempLayout(release: true);
        var graph = layout.Write("data/flywire/derived/flytrader-sparse-v1/metadata.json", "{}");

        var result = DataDirectory.Apply(layout.Root, layout.Outside);

        Assert.False(result.IsOk);
        Assert.Contains("already holds data", result.Message);
        Assert.True(File.Exists(graph));
        Assert.Null(DataDirectory.LinkTarget(layout.Root));
    }

    [Fact]
    public void A_folder_inside_data_is_refused()
    {
        using var layout = new TempLayout(release: true);

        var result = DataDirectory.Apply(layout.Root, Path.Combine(layout.Data, "nested"));

        Assert.False(result.IsOk);
        Assert.Null(DataDirectory.LinkTarget(layout.Root));
    }

    [Fact]
    public void Settings_round_trip_and_a_broken_file_gives_defaults()
    {
        var file = Path.Combine(Path.GetTempPath(), "flybrain-settings-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            Assert.Null(FlyBrainSettings.Load(file).DataDirectory);
            new FlyBrainSettings { DataDirectory = @"E:\FlyBrainData" }.Save(file);
            Assert.Equal(@"E:\FlyBrainData", FlyBrainSettings.Load(file).DataDirectory);

            File.WriteAllText(file, "{ not json");
            Assert.Null(FlyBrainSettings.Load(file).DataDirectory);
        }
        finally
        {
            File.Delete(file);
        }
    }
}

public sealed class BrainSetupReleaseTests
{
    private static BrainHostOptions Options(string root) => new()
    {
        RepositoryRoot = root,
        PythonExecutable = Path.Combine(root, ".venv", "Scripts", "python.exe"),
    };

    private static SetupCheck Find(IReadOnlyList<SetupCheck> checks, string name) => Assert.Single(checks, check => check.Name == name);

    [Fact]
    public void Missing_python_points_to_python_org()
    {
        using var layout = new TempLayout(release: true);
        var checks = new BrainSetup(Options(layout.Root), () => null).Check();

        var python = Find(checks, "Python environment");
        Assert.False(python.IsOk);
        Assert.Equal(BrainSetup.PythonDownloadUrl, python.HelpUrl);
        Assert.Contains("not installed", python.Detail);
    }

    [Fact]
    public void Old_python_is_rejected_and_a_current_one_leads_to_create_environment()
    {
        using var layout = new TempLayout(release: true);

        var old = Find(new BrainSetup(Options(layout.Root), () => new SystemPython("py", ["-3"], new Version(3, 10, 4))).Check(), "Python environment");
        Assert.False(old.IsOk);
        Assert.Contains("needs 3.12+", old.Detail);
        Assert.Equal(BrainSetup.PythonDownloadUrl, old.HelpUrl);

        var current = Find(new BrainSetup(Options(layout.Root), () => new SystemPython("py", ["-3"], new Version(3, 12, 7))).Check(), "Python environment");
        Assert.False(current.IsOk);
        Assert.Contains("Create Python environment", current.Detail);
        Assert.Null(current.HelpUrl);
    }

    [Fact]
    public void Existing_environment_does_not_probe_python()
    {
        using var layout = new TempLayout(release: true);
        layout.Write(".venv/Scripts/python.exe", string.Empty);
        var probed = false;

        var python = Find(new BrainSetup(Options(layout.Root), () => { probed = true; return null; }).Check(), "Python environment");

        Assert.True(python.IsOk);
        Assert.False(probed);
    }

    [Fact]
    public void Release_checks_show_version_writable_folder_data_folder_and_market_hint()
    {
        using var layout = new TempLayout(release: true);
        var checks = new BrainSetup(Options(layout.Root), () => null).Check();

        var release = Find(checks, "FlyBrain release");
        Assert.True(release.IsOk);
        Assert.Contains("0.1.0-test", release.Detail);
        Assert.True(Find(checks, "Release folder writable").IsOk);
        Assert.DoesNotContain(checks, check => check.Name == "FlyBrain repository");
        Assert.Equal(layout.Data, Find(checks, "Data folder").Detail);

        var market = Find(checks, "Trader market data");
        Assert.False(market.IsRequired);
        Assert.Equal(Path.Combine(layout.Root, "data", "market", "README.md"), market.HelpUrl);
        Assert.Contains("BTCUSDT", market.Detail);
    }

    [Fact]
    public void Repository_checks_keep_the_repository_row()
    {
        using var layout = new TempLayout(release: false);
        var checks = new BrainSetup(Options(layout.Root), () => null).Check();

        Assert.True(Find(checks, "FlyBrain repository").IsOk);
        Assert.DoesNotContain(checks, check => check.Name is "FlyBrain release" or "Release folder writable");
    }

    [Fact]
    public void Linked_data_folder_is_shown_and_used_for_the_brain_data_check()
    {
        using var layout = new TempLayout(release: true);
        Assert.True(DataDirectory.Apply(layout.Root, layout.Outside).IsOk);
        Directory.CreateDirectory(Path.Combine(layout.Outside, "flywire", "derived", "flytrader-sparse-v1"));
        File.WriteAllText(Path.Combine(layout.Outside, "flywire", "derived", "flytrader-sparse-v1", "metadata.json"), "{}");

        var checks = new BrainSetup(Options(layout.Root), () => null).Check();

        Assert.Contains("linked from", Find(checks, "Data folder").Detail);
        Assert.True(Find(checks, "FlyWire brain data").IsOk);
    }

    [Fact]
    public async Task Create_environment_without_python_reports_the_download_page()
    {
        using var layout = new TempLayout(release: true);
        var lines = new List<string>();

        var ok = await new BrainSetup(Options(layout.Root), () => null).CreatePythonEnvironmentAsync(new SyncProgress(lines.Add));

        Assert.False(ok);
        Assert.Contains(lines, line => line.Contains(BrainSetup.PythonDownloadUrl));
        Assert.False(Directory.Exists(Path.Combine(layout.Root, ".venv")));
    }

    [Theory]
    [InlineData("Python 3.12.4", "3.12.4")]
    [InlineData("Python 3.14.0rc1\r\n", "3.14.0")]
    [InlineData("Python 3.9", "3.9.0")]
    [InlineData("", null)]
    [InlineData("Python was not found; run without arguments to install from the Microsoft Store", null)]
    public void Python_version_output_is_parsed(string output, string? expected)
    {
        Assert.Equal(expected is null ? null : Version.Parse(expected), BrainSetup.ParsePythonVersion(output));
    }

    private sealed class SyncProgress(Action<string> report) : IProgress<string>
    {
        public void Report(string value) => report(value);
    }
}
