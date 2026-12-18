using Conditioning.Module.ViewModels;
using FlyBrain.BrainClient;
using FlyBrain.Learning;
using FlyBrain.Modules;
using FlyBrain.Visualization.Recording;

namespace Conditioning.Module;

/// <summary>Conditioning (task 0011 L5): reward one odour channel and measure the change of the MBON readout.</summary>
public sealed class ConditioningModule : IBrainModule, IBrainActivitySource
{
    private readonly ConditioningViewModel _viewModel;
    private ConditioningView? _view;

    public ConditioningModule(IBrainServiceClient client, string? repositoryRoot)
        : this(new ConditioningViewModel(client, repositoryRoot))
    {
    }

    internal ConditioningModule(ConditioningViewModel viewModel)
    {
        _viewModel = viewModel;
        _viewModel.RecordedRunAvailable += (_, run) => RecordedRunAvailable?.Invoke(this, run);
    }

    public event EventHandler<RecordedRun>? RecordedRunAvailable;

    public string Id => "conditioning";

    public string DisplayName => "Conditioning";

    public string Description => "Reward odour A, not B: does the fly's MBON response change?";

    public object View => _view ??= new ConditioningView(_viewModel);

    public ConditioningViewModel ViewModel => _viewModel;

    public string? SessionId => _viewModel.SessionId;

    public string? Domain => _viewModel.SessionId is null ? null : LearningSession.DomainName;

    public BrainRoleSets Roles => _viewModel.CurrentRun?.Session?.Roles ?? BrainRoleSets.None;

    public bool IsRecordingEnabled
    {
        get => _viewModel.IsRecordingEnabled;
        set => _viewModel.IsRecordingEnabled = value;
    }

    public RecordedRun? LatestRun => _viewModel.LatestRun;

    public Task ActivateAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken cancellationToken = default) =>
        _viewModel.ReleaseAsync("Module inactive; brain session released.");

    public async Task OnBrainAvailabilityChangedAsync(bool isReady, CancellationToken cancellationToken = default)
    {
        if (isReady)
        {
            _viewModel.SetBrainAvailable(true);
            return;
        }

        await _viewModel.ReleaseAsync("Brain is off.");
    }

    public ValueTask DisposeAsync() => _viewModel.DisposeAsync();
}
