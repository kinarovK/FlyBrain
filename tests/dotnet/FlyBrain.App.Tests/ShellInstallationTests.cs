using System.IO;
using FlyBrain.App.ViewModels;
using FlyBrain.BrainHost;
using FlyBrain.Common;

namespace FlyBrain.App.Tests;

public sealed class ShellInstallationTests
{
    [Fact]
    public void Release_buttons_follow_the_layout()
    {
        Assert.True(new ShellViewModel(new ShellViewModelTests.FakeHost(), [], installation: new FakeInstallation { IsReleaseLayout = true }).IsReleaseLayout);
        Assert.False(new ShellViewModel(new ShellViewModelTests.FakeHost(), [], installation: new FakeInstallation()).IsReleaseLayout);
        Assert.False(new ShellViewModel(new ShellViewModelTests.FakeHost(), []).IsReleaseLayout);
    }

    [Fact]
    public void Choosing_a_data_folder_applies_it_and_rechecks()
    {
        var installation = new FakeInstallation { Picked = @"E:\FlyBrainData" };
        var setup = new FakeSetup();
        var shell = new ShellViewModel(new ShellViewModelTests.FakeHost(), [], setup: setup, installation: installation);

        shell.ChooseDataFolder();

        Assert.Equal([@"E:\FlyBrainData"], installation.Changed);
        Assert.Contains(shell.LogLines, line => line.Contains("Data folder: E:"));
        Assert.True(setup.CheckCalls > 0);
    }

    [Fact]
    public void Cancelled_folder_dialog_changes_nothing_and_refusal_is_logged()
    {
        var cancelled = new FakeInstallation { Picked = null };
        new ShellViewModel(new ShellViewModelTests.FakeHost(), [], setup: new FakeSetup(), installation: cancelled).ChooseDataFolder();
        Assert.Empty(cancelled.Changed);

        var refused = new FakeInstallation { Picked = @"E:\X", Result = new DataLinkResult(false, "already holds data") };
        var shell = new ShellViewModel(new ShellViewModelTests.FakeHost(), [], setup: new FakeSetup(), installation: refused);
        shell.ChooseDataFolder();
        Assert.Contains(shell.LogLines, line => line.EndsWith("Data folder not changed: already holds data"));
    }

    [Fact]
    public async Task Missing_python_offers_the_download_page()
    {
        var installation = new FakeInstallation();
        var setup = new FakeSetup { PythonHelpUrl = BrainSetup.PythonDownloadUrl };
        var questions = new List<string>();
        var shell = new ShellViewModel(new ShellViewModelTests.FakeHost(), [], setup: setup,
            confirm: question => { questions.Add(question); return true; }, installation: installation);

        await shell.CreatePythonEnvironmentAsync();

        Assert.Contains(questions, question => question.Contains("python.org"));
        Assert.Equal([BrainSetup.PythonDownloadUrl], installation.Opened);
    }

    [Fact]
    public async Task Declining_the_download_page_opens_nothing()
    {
        var installation = new FakeInstallation();
        var shell = new ShellViewModel(new ShellViewModelTests.FakeHost(), [], setup: new FakeSetup { PythonHelpUrl = BrainSetup.PythonDownloadUrl },
            confirm: _ => false, installation: installation);

        await shell.CreatePythonEnvironmentAsync();

        Assert.Empty(installation.Opened);
    }

    [Fact]
    public void Help_links_and_shortcut_go_through_the_installation_services()
    {
        var installation = new FakeInstallation();
        var shell = new ShellViewModel(new ShellViewModelTests.FakeHost(), [], installation: installation);

        shell.OpenHelp(@"C:\FlyBrain\data\market\README.md");
        shell.OpenHelp(null);
        shell.CreateDesktopShortcut();

        Assert.Equal([@"C:\FlyBrain\data\market\README.md"], installation.Opened);
        Assert.Contains(shell.LogLines, line => line.EndsWith(@"Desktop shortcut created: C:\Desktop\FlyBrain.lnk"));
    }

    [Fact]
    public void Desktop_shortcut_points_to_the_executable()
    {
        var folder = Path.Combine(Path.GetTempPath(), "flybrain-shortcut-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var target = Path.Combine(folder, "FlyBrain.exe");
            File.WriteAllText(target, string.Empty);

            var shortcut = DesktopShortcut.Create(Path.Combine(folder, "FlyBrain.lnk"), target, folder);

            Assert.True(File.Exists(shortcut));
            Assert.Equal(target, DesktopShortcut.ReadTarget(shortcut), ignoreCase: true);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Configured_data_folder_is_applied_only_in_a_release_folder(bool release)
    {
        var root = Path.Combine(Path.GetTempPath(), "flybrain-install-" + Guid.NewGuid().ToString("N"));
        var chosen = root + "-data";
        var settings = root + "-settings.json";
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "brain_service"));
            File.WriteAllText(Path.Combine(root, "brain_service", "server.py"), string.Empty);
            Directory.CreateDirectory(Path.Combine(root, "data", "market"));
            File.WriteAllText(Path.Combine(root, "data", "market", "README.md"), "readme");
            File.WriteAllText(Path.Combine(root, release ? RepositoryLocator.ReleaseVersionFile : "FlyBrain.sln"), "0.1.0");
            new FlyBrainSettings { DataDirectory = chosen }.Save(settings);
            var installation = new InstallationServices(root, settings);

            var result = installation.ApplyConfiguredDataDirectory();

            if (release)
            {
                Assert.NotNull(result);
                Assert.True(result.IsOk, result.Message);
                Assert.True(DataDirectory.SamePath(chosen, installation.DataDirectory));
            }
            else
            {
                Assert.Null(result);
                Assert.Null(DataDirectory.LinkTarget(root));
                Assert.False(Directory.Exists(chosen));
            }
        }
        finally
        {
            var data = new DirectoryInfo(Path.Combine(root, "data"));
            if (data.Exists && data.LinkTarget is not null)
            {
                Directory.Delete(data.FullName); // the junction only
            }

            foreach (var folder in new[] { root, chosen })
            {
                if (Directory.Exists(folder))
                {
                    Directory.Delete(folder, recursive: true);
                }
            }

            File.Delete(settings);
        }
    }

    private sealed class FakeInstallation : IInstallationServices
    {
        public bool IsReleaseLayout { get; init; }

        public string DataDirectory => @"C:\FlyBrain\data";

        public string? Picked { get; init; }

        public DataLinkResult? Result { get; init; }

        public List<string> Changed { get; } = [];

        public List<string> Opened { get; } = [];

        public string? PickDataDirectory() => Picked;

        public DataLinkResult ChangeDataDirectory(string path)
        {
            Changed.Add(path);
            return Result ?? new DataLinkResult(true, $"Data folder: {path}");
        }

        public string CreateDesktopShortcut() => @"C:\Desktop\FlyBrain.lnk";

        public void Open(string target) => Opened.Add(target);
    }

    private sealed class FakeSetup : IBrainSetup
    {
        public string? PythonHelpUrl { get; init; }

        public int CheckCalls { get; private set; }

        public IReadOnlyList<SetupCheck> Check()
        {
            CheckCalls++;
            return [new SetupCheck("Python environment", false, "Python 3.12+ is not installed.", HelpUrl: PythonHelpUrl)];
        }

        public Task<bool> CreatePythonEnvironmentAsync(IProgress<string> log, CancellationToken cancellationToken = default) => Task.FromResult(false);

        public Task<bool> PrepareBrainDataAsync(IProgress<string> log, CancellationToken cancellationToken = default) => Task.FromResult(false);
    }
}
