using FlyBrain.BrainClient;
using FlyBrain.Modules;
using FlyBrain.Visualization.Recording;
using Topo.Module.Services;
using Topo.Core;
using Topo.Module.ViewModels;
using Topo.Training;

namespace Topo.Module;

/// <summary>Topo: decode integer coordinates through the connectome and search for hidden targets.</summary>
public sealed class TopoModule : IBrainModule, IBrainActivitySource, ISearchRecordingOptions
{
    private readonly InteractiveDecodeService _decoder;
    private readonly MainViewModel _viewModel;
    private readonly RecordedRunHistory _history = new();
    private TopoView? _view;
    private SearchRecordingMode _searchRecording = SearchRecordingMode.OnlyImprovements;
    private (GeoCoordinate Proposal, RecordedRun Run)? _pendingSearchRun;
    private (double? Reward, double? Error)? _lastBest;

    public TopoModule(IBrainServiceClient client)
    {
        _decoder = new InteractiveDecodeService(client);
        _decoder.RunRecorded += (_, recorded) => OnRunRecorded(recorded);
        _viewModel = new MainViewModel(_decoder);
        _viewModel.SearchIterationReported += (_, item) => OnSearchIteration(item);
    }

    /// <summary>Which search evaluations are recorded (default: only improvements of the best result).</summary>
    public SearchRecordingMode SearchRecording
    {
        get => _searchRecording;
        set
        {
            _searchRecording = value;
            _decoder.RecordSearchEvaluations = value != SearchRecordingMode.Off;
            _pendingSearchRun = null;
        }
    }

    internal void OnRunRecorded(RecordedDecodeEventArgs recorded)
    {
        if (recorded.SearchProposal is null || SearchRecording == SearchRecordingMode.EveryEvaluation)
        {
            Publish(recorded.Run);
        }
        else if (SearchRecording == SearchRecordingMode.OnlyImprovements)
        {
            // Published once the search reports whether this evaluation improved the best result.
            _pendingSearchRun = (recorded.SearchProposal.Value, recorded.Run);
        }
    }

    internal void OnSearchIteration(SearchIteration item)
    {
        if (item.Iteration <= 1)
        {
            _lastBest = null;
        }

        var best = (item.BestReward, item.BestAngularErrorDegrees);
        var improved = item.BestReward is not null && item.Reward == item.BestReward && item.DecodedCoordinate == item.BestDecodedCoordinate && best != _lastBest;
        _lastBest = best;
        if (improved && _pendingSearchRun is { } pending && pending.Proposal == item.ProposedCoordinate)
        {
            Publish(pending.Run);
        }

        _pendingSearchRun = null;
    }

    private void Publish(RecordedRun run)
    {
        // Decode: one run; search: one run per published evaluation; only the latest few are kept.
        _history.Add(run);
        RecordedRunAvailable?.Invoke(this, run);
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
