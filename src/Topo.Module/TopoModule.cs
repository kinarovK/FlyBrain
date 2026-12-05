using FlyBrain.BrainClient;
using FlyBrain.Modules;
using FlyBrain.Visualization.Recording;
using Topo.Module.Services;
using Topo.Module.ViewModels;

namespace Topo.Module;

/// <summary>Topo: decode integer coordinates through the connectome and search for hidden targets.</summary>
public sealed class TopoModule : IBrainModule, IBrainActivitySource
{
    private readonly InteractiveDecodeService _decoder;
    private readonly MainViewModel _viewModel;
    private readonly RecordedRunHistory _history = new();
    private TopoView? _view;

    public TopoModule(IBrainServiceClient client)
    {
        _decoder = new InteractiveDecodeService(client);
        _decoder.RunRecorded += (_, run) =>
        {
            // Decode: one run; search: one run per evaluation, only the latest few are kept.
            _history.Add(run);
            RecordedRunAvailable?.Invoke(this, run);
        };
        _viewModel = new MainViewModel(_decoder);
    }

    public event EventHandler<RecordedRun>? RecordedRunAvailable;

    public string Id => "topo";

    public string DisplayName => "Topo";

    public string Description => "Coordinates through the connectome, map search";

    public object View => _view ??= new TopoView(_viewModel);

    public MainViewModel ViewModel => _viewModel;

    /// <summary>The frozen decoder; also the search's candidate evaluator.</summary>
    internal InteractiveDecodeService Decoder => _decoder;

    public string? SessionId => _decoder.SessionId;

    public string? Domain => _decoder.Domain;

    public BrainRoleSets Roles => _decoder.Roles;

    public bool IsRecordingEnabled
    {
        get => _decoder.IsRecordingEnabled;
        set => _decoder.IsRecordingEnabled = value;
    }

    public RecordedRun? LatestRun => _history.Latest;

    /// <summary>The latest recorded runs (a search keeps only its most recent evaluations).</summary>
    public IReadOnlyList<RecordedRun> RecentRuns => _history.Runs;

    public Task ActivateAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    public async Task DeactivateAsync(CancellationToken cancellationToken = default)
    {
        _viewModel.SetBrainOffline("Module inactive; brain session released.");
        await _decoder.ReleaseSessionAsync();
        _history.Clear();
    }

    public async Task OnBrainAvailabilityChangedAsync(bool isReady, CancellationToken cancellationToken = default)
    {
        if (isReady)
        {
            await _viewModel.InitializeAsync();
            return;
        }

        _viewModel.SetBrainOffline("Brain is off.");
        await _decoder.ReleaseSessionAsync();
        _history.Clear();
    }

    public async ValueTask DisposeAsync()
    {
        _viewModel.CancelRunningOperation();
        await _decoder.DisposeAsync();
    }
}
