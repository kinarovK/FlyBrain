using System.Net.Http;
using System.Windows;
using FlyBrain.App.ViewModels;
using FlyBrain.BrainClient;
using FlyBrain.BrainHost;
using System.IO;
using FlyBrain.Common;
using FlyBrain.Exploration;
using FlyBrain.Visualization.Viewer;

namespace FlyBrain.App;

public partial class App : Application
{
    public const string AutoStartEnvironmentVariable = "FLYBRAIN_AUTOSTART";

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var clientOptions = BrainServiceClientOptions.FromEnvironment();
        var repositoryRoot = RepositoryLocator.TryFindRoot();
        var hostRoot = repositoryRoot ?? AppContext.BaseDirectory;

        // Release folder: link data/ to a user-chosen folder (FLYBRAIN_DATA or the setting) before anything reads it.
        var installation = repositoryRoot is null ? null : new InstallationServices(repositoryRoot);
        var dataLink = installation?.ApplyConfiguredDataDirectory();
        var hostOptions = new BrainHostOptions
        {
            RepositoryRoot = hostRoot,
            PythonExecutable = BrainHostOptions.DefaultPythonExecutable(hostRoot),
            BaseAddress = clientOptions.BaseAddress,
            EagerWholeDomain = IsEnabled(Environment.GetEnvironmentVariable("FLYBRAIN_EAGER_WHOLE")),
        };
        if (ViewerDemoRunner.IsRequested(e.Args))
        {
            var demo = new ViewerDemoRunner(hostOptions, clientOptions.BaseAddress, repositoryRoot);
            MainWindow = demo.Window;
            await demo.RunAsync();
            return;
        }

        var host = BrainProcessHost.Create(hostOptions);

        var httpClient = new HttpClient { BaseAddress = clientOptions.BaseAddress, Timeout = TimeSpan.FromMinutes(5) };
        var client = new BrainServiceClient(httpClient);
        var modules = ModuleCatalog.Create(client, repositoryRoot);

        var setup = new BrainSetup(hostOptions);
        var shell = new ShellViewModel(
            host,
            modules,
            action => Dispatcher.BeginInvoke(action),
            setup,
            question => MessageBox.Show(question, "FlyBrain setup", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes,
            CreateBrainView(client, repositoryRoot),
            installation);
        var window = new MainWindow(shell);
        MainWindow = window;
        window.Show();

        await shell.InitializeAsync();
        if (repositoryRoot is null)
        {
            shell.ReportProblem("FlyBrain folder not found (brain_service\\server.py). Run FlyBrain.exe from the unzipped release or the repository, or set FLYBRAIN_ROOT.");
        }

        if (dataLink is not null)
        {
            shell.ReportProblem(dataLink.IsOk ? dataLink.Message : $"Data folder problem: {dataLink.Message}");
            if (!dataLink.IsOk)
            {
                shell.IsLogVisible = true;
            }
        }

        if (e.Args.Contains("--start-brain", StringComparer.OrdinalIgnoreCase) ||
            IsEnabled(Environment.GetEnvironmentVariable(AutoStartEnvironmentVariable)))
        {
            await shell.ToggleBrainAsync();
        }
    }

    /// <summary>BRAIN VIEW with the layout disk cache and, when the presets file exists, the EXPLORE sandbox.</summary>
    private BrainViewViewModel CreateBrainView(IBrainServiceClient client, string? repositoryRoot)
    {
        var layoutCache = LayoutDiskCache.CreateDefault();
        ExploreViewModel? explore = null;
        if (repositoryRoot is not null && File.Exists(ExplorationPresetFile.DefaultPath(repositoryRoot)))
        {
            explore = new ExploreViewModel(client, ExplorationPresetFile.LoadFromFile(ExplorationPresetFile.DefaultPath(repositoryRoot)), layoutCache, repositoryRoot);
        }

        return new BrainViewViewModel(client, action => Dispatcher.BeginInvoke(action), layoutCache) { Explore = explore };
    }

    private static bool IsEnabled(string? value) =>
        value is not null && (value.Equals("1", StringComparison.Ordinal) || value.Equals("true", StringComparison.OrdinalIgnoreCase));
}
