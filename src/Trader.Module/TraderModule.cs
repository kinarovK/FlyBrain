using System.IO;
using FlyBrain.BrainClient;
using FlyBrain.Learning;
using FlyBrain.Modules;
using FlyBrain.Visualization.Recording;
using Trader.Brain;
using Trader.Learning;
using Trader.Market;
using Trader.Module.ViewModels;

namespace Trader.Module;

/// <summary>Trader: the fly paper-trades an offline BTC/USDT replay.</summary>
public sealed class TraderModule : IBrainModule, IBrainActivitySource
{
    private readonly TraderBrainSession _brain;
    private readonly TraderViewModel _viewModel;
    private readonly string? _configurationProblem;
    private TraderView? _view;
    private bool _dataLoadAttempted;

    public TraderModule(IBrainServiceClient client, string? repositoryRoot)
    {
        var configuration = new TraderBrainConfiguration();
        if (repositoryRoot is not null)
        {
            var path = TraderBrainConfiguration.DefaultPath(repositoryRoot);
            try
            {
                if (File.Exists(path))
                {
                    configuration = TraderBrainConfiguration.LoadFromFile(path);
                }
            }
            catch (Exception exception) when (exception is IOException or InvalidOperationException or System.Text.Json.JsonException)
            {
                _configurationProblem = $"Invalid {path}: {exception.Message}. Using built-in defaults.";
            }
        }

        var dataDirectory = repositoryRoot is not null
            ? BinanceKlineLoader.DefaultDirectory(repositoryRoot)
            : Path.Combine(AppContext.BaseDirectory, "data", "market", "binance");
        _brain = new TraderBrainSession(client, configuration);
        _viewModel = new TraderViewModel(_brain, () => new BinanceKlineLoader().LoadDirectory(dataDirectory), dataDirectory, learning: CreateLearningContext(client, repositoryRoot));
        _viewModel.RecordedRunAvailable += (_, run) => RecordedRunAvailable?.Invoke(this, run);
    }

    public event EventHandler<RecordedRun>? RecordedRunAvailable;

    public string Id => "trader";

    public string DisplayName => "Trader";

    public string Description => "The fly paper-trades BTC/USDT (2024 replay)";

    public object View => _view ??= new TraderView(_viewModel);

    public TraderViewModel ViewModel => _viewModel;

    // While the "Learning fly" demo trains, BRAIN VIEW follows its plastic mushroom_body session (LEARNING overlay).
    public string? SessionId => _viewModel.LearningSession?.SessionId ?? _brain.SessionId;

    public string? Domain => _viewModel.LearningSession is not null ? LearningSession.DomainName : _brain.IsConnected ? _brain.Configuration.ExecutionMode : null;

    public BrainRoleSets Roles => _viewModel.LearningSession?.Roles ?? _brain.Roles;

    public bool IsRecordingEnabled
    {
        get => _viewModel.IsRecordingEnabled;
        set => _viewModel.IsRecordingEnabled = value;
    }

    public RecordedRun? LatestRun => _viewModel.LatestRun;

    public async Task ActivateAsync(CancellationToken cancellationToken = default)
    {
        if (_dataLoadAttempted)
        {
            return;
        }

        _dataLoadAttempted = true;
        if (_configurationProblem is not null)
        {
            _viewModel.Log.Insert(0, _configurationProblem);
        }

        await _viewModel.LoadDataAsync();
    }

    public async Task DeactivateAsync(CancellationToken cancellationToken = default)
    {
        await _viewModel.ReleaseBrainAsync("Module inactive; brain session released.");
        _viewModel.ClearRecordings();
    }

    public async Task OnBrainAvailabilityChangedAsync(bool isReady, CancellationToken cancellationToken = default)
    {
        if (isReady)
        {
            await _viewModel.ConnectBrainAsync();
            return;
        }

        await _viewModel.ReleaseBrainAsync("Brain is off.");
        _viewModel.ClearRecordings();
    }

    /// <summary>The learning fly's inputs (task 0011 L6); null when the calibration or readout config is missing.</summary>
    private static TraderLearningContext? CreateLearningContext(IBrainServiceClient client, string? repositoryRoot)
    {
        if (repositoryRoot is null)
        {
            return null;
        }

        try
        {
            var calibration = LearningCalibration.Load(LearningCalibration.DefaultPath(repositoryRoot));
            var options = LearningOptions.Load(LearningOptions.DefaultPath(repositoryRoot));
            IReadOnlyList<int>? counts = null;
            var protocolPath = TraderLearningProtocol.DefaultPath(repositoryRoot);
            var split = TraderLearningProtocolWriter.OfficialSplit;
            if (File.Exists(protocolPath))
            {
                var protocol = TraderLearningProtocol.Load(protocolPath);
                counts = protocol.TrainStateCounts;
                split = protocol.Split;
            }

            return new TraderLearningContext(client, calibration, options, LearningFlyProvider.ForRepository(repositoryRoot), split, TrainStateCounts: counts);
        }
        catch (Exception exception) when (exception is IOException or LearningCalibrationException or FormatException or System.Text.Json.JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _viewModel.DisposeAsync();
        await _brain.DisposeAsync();
    }
}
