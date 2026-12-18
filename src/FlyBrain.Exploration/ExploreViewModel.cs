using System.Globalization;
using System.Text.Json;
using FlyBrain.BrainClient;
using FlyBrain.Common;
using FlyBrain.Modules;
using FlyBrain.Modules.Mvvm;
using FlyBrain.Visualization.Recording;
using FlyBrain.Visualization.Viewer;

namespace FlyBrain.Exploration;

/// <summary>
/// The EXPLORE tab of BRAIN VIEW: choose a preset, edit it, run it in the sandbox's own session and replay the
/// result. As an <see cref="IBrainActivitySource"/> it feeds the same 3D view as the modules. No WPF types.
/// </summary>
public sealed class ExploreViewModel : ObservableObject, IBrainActivitySource, IAsyncDisposable
{
    public const string WholeDomainWarning =
        "Whole brain: 139,255 neurons. The first whole session prepares the whole domain in the brain service (about 1.4 GB, " +
        "seconds to minutes; instant when the shell's \"Whole brain\" setting prepared it at start). Recording keeps the 20,000 most " +
        "changed neurons every 5 steps; only one whole-brain session may exist at a time.";

    public const string MushroomBodyNote =
        "Mushroom body: 5,837 neurons (229 projection neurons in 54 glomerulus channels, 5,177 Kenyon cells, MBONs, DANs, APL, DPM), " +
        "transmitter mode only. The first session prepares the domain (about 10 s). DAN and DPM outputs are not fast currents in this domain " +
        "(learning spec decision 1), nor are APL outputs without a confident transmitter prediction (decision 13). No learning yet: weights are fixed.";

    private readonly ExplorationSession _session;
    private readonly ExplorationDefaults _defaults;
    private readonly RecordedRunHistory _history = new(4);
    private CancellationTokenSource? _cancellation;
    private ExplorationPreset? _selectedPreset;
    private string _domain = "reference";
    private string _rootIdText = string.Empty, _token = "North", _cellType = "ORN_DA1", _glomerulus = "DA1", _odour = "1";
    private double _amplitude = 100;
    private int _pulseSteps = 1, _repetitions = 1, _gapSteps, _settleSteps = 22;
    private string _status = "Choose a preset and press RUN. The sandbox uses its own brain session.";
    private string _validation = string.Empty;
    private bool _isRunning;
    private long? _clickedRootId;
    private ExplorationResult? _lastResult;

    public ExploreViewModel(IBrainServiceClient client, ExplorationPresetFile presets, LayoutDiskCache? layoutCache = null, string? repositoryRoot = null)
    {
        ArgumentNullException.ThrowIfNull(presets);
        _session = new ExplorationSession(client, layoutCache, repositoryRoot);
        _defaults = presets.Defaults;
        Presets = presets.Presets;
        ModellingNote = presets.ModellingNote;
        Tokens = LoadTokens(repositoryRoot);
        RunCommand = new AsyncCommand(RunAsync, () => !IsRunning);
        CancelCommand = new AsyncCommand(() => { _cancellation?.Cancel(); return Task.CompletedTask; }, () => IsRunning);
        UseClickedRootCommand = new AsyncCommand(() => { if (ClickedRootId is { } root) { RootIdText = root.ToString(CultureInfo.InvariantCulture); } return Task.CompletedTask; }, () => ClickedRootId is not null);
        SelectedPreset = Presets.FirstOrDefault(p => p.Id == "strong-propagation") ?? Presets[0];
    }

    public event EventHandler<RecordedRun>? RecordedRunAvailable;

    public IReadOnlyList<ExplorationPreset> Presets { get; }

    public IReadOnlyList<string> Domains { get; } = ExplorationDomains.All;

    public IReadOnlyList<string> Tokens { get; }

    public string ModellingNote { get; }

    public AsyncCommand RunCommand { get; }

    public AsyncCommand CancelCommand { get; }

    public AsyncCommand UseClickedRootCommand { get; }

    public ExplorationPreset? SelectedPreset
    {
        get => _selectedPreset;
        set
        {
            if (value is null || !Set(ref _selectedPreset, value))
            {
                return;
            }

            RootIdText = value.RootId?.ToString(CultureInfo.InvariantCulture) ?? RootIdText;
            Token = value.Token ?? Token;
            CellType = value.CellType ?? CellType;
            Glomerulus = value.Glomerulus ?? Glomerulus;
            Odour = value.Odour ?? Odour;
            if (value.Domain is not null)
            {
                Domain = value.Domain;
            }

            Amplitude = value.Amplitude;
            PulseSteps = value.PulseSteps;
            Repetitions = value.Repetitions;
            GapSteps = value.GapSteps;
            SettleSteps = value.SettleSteps;
            Raise(nameof(Kind));
            Raise(nameof(IsSingleRoot));
            Raise(nameof(IsTopoToken));
            Raise(nameof(IsCellType));
            Raise(nameof(IsGlomerulusChannel));
            Raise(nameof(IsCalibratedOdour));
            Raise(nameof(PresetDescription));
        }
    }

    public string Kind => _selectedPreset?.Kind ?? string.Empty;

    public bool IsSingleRoot => Kind == ExplorationKinds.SingleRoot;

    public bool IsTopoToken => Kind == ExplorationKinds.TopoToken;

    public bool IsCellType => Kind == ExplorationKinds.CellType;

    public bool IsGlomerulusChannel => Kind == ExplorationKinds.GlomerulusChannel;

    public bool IsCalibratedOdour => Kind == ExplorationKinds.CalibratedOdour;

    public string PresetDescription => _selectedPreset?.Description ?? string.Empty;

    public string Domain
    {
        get => _domain;
        set
        {
            if (Set(ref _domain, ExplorationDomains.Normalize(value)))
            {
                Raise(nameof(IsWholeDomain));
                Raise(nameof(IsMushroomBodyDomain));
                Revalidate();
            }
        }
    }

    public bool IsWholeDomain => _domain == "whole";

    public bool IsMushroomBodyDomain => _domain == ExplorationDomains.MushroomBody;

    public string RootIdText { get => _rootIdText; set { if (Set(ref _rootIdText, value ?? string.Empty)) { Revalidate(); } } }

    public string Token { get => _token; set { if (Set(ref _token, value ?? string.Empty)) { Revalidate(); } } }

    public string CellType { get => _cellType; set { if (Set(ref _cellType, value ?? string.Empty)) { Revalidate(); } } }

    /// <summary>Glomerulus of a glomerulus-channel preset (for example "DA1"; channel list from the service).</summary>
    public string Glomerulus { get => _glomerulus; set { if (Set(ref _glomerulus, value ?? string.Empty)) { Revalidate(); } } }

    /// <summary>Calibrated odour id ("odour-07") or rank ("1") of a calibrated-odour preset (list from the service).</summary>
    public string Odour { get => _odour; set { if (Set(ref _odour, value ?? string.Empty)) { Revalidate(); } } }

    public double Amplitude { get => _amplitude; set { if (Set(ref _amplitude, value)) { Revalidate(); } } }

    public int PulseSteps { get => _pulseSteps; set { if (Set(ref _pulseSteps, value)) { Revalidate(); } } }

    public int Repetitions { get => _repetitions; set { if (Set(ref _repetitions, value)) { Revalidate(); } } }

    public int GapSteps { get => _gapSteps; set { if (Set(ref _gapSteps, value)) { Revalidate(); } } }

    public int SettleSteps { get => _settleSteps; set { if (Set(ref _settleSteps, value)) { Revalidate(); } } }

    /// <summary>Problems found before sending (limits are shown), or empty.</summary>
    public string Validation { get => _validation; private set => Set(ref _validation, value); }

    public string Status { get => _status; private set => Set(ref _status, value); }

    public bool IsRunning
    {
        get => _isRunning;
        private set
        {
            if (Set(ref _isRunning, value))
            {
                RunCommand.RaiseCanExecuteChanged();
                CancelCommand.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>The last neuron clicked in the 3D view (set by the shell); "use clicked" copies it into the root id.</summary>
    public long? ClickedRootId
    {
        get => _clickedRootId;
        set
        {
            if (Set(ref _clickedRootId, value))
            {
                UseClickedRootCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public ExplorationResult? LastResult { get => _lastResult; private set { if (Set(ref _lastResult, value)) { Raise(nameof(HopTable)); } } }

    /// <summary>Per-hop activity of the last run (hop -1 = not reached within the hop depth).</summary>
    public IReadOnlyList<HopActivity> HopTable => _lastResult?.Hops ?? [];

    public BrainServiceLimits Limits => _session.Limits;

    // ---- IBrainActivitySource -------------------------------------------------------------------------
    public string? SessionId => _session.SessionId;

    string? IBrainActivitySource.Domain => _session.Domain;

    public BrainRoleSets Roles => _lastResult?.Run.Roles ?? BrainRoleSets.None;

    /// <summary>The sandbox always records its runs; the shell's flag is accepted and ignored.</summary>
    public bool IsRecordingEnabled { get; set; }

    public RecordedRun? LatestRun => _history.Latest;

    /// <summary>The preset as currently edited.</summary>
    public ExplorationPreset CurrentPreset()
    {
        var preset = _selectedPreset ?? Presets[0];
        return preset with
        {
            RootId = long.TryParse(RootIdText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var root) ? root : null,
            Token = Token,
            CellType = CellType,
            Glomerulus = Glomerulus,
            Odour = Odour,
            Amplitude = Amplitude,
            PulseSteps = PulseSteps,
            Repetitions = Repetitions,
            GapSteps = GapSteps,
            SettleSteps = SettleSteps,
        };
    }

    public async Task RunAsync()
    {
        if (IsRunning)
        {
            return;
        }

        _cancellation = new CancellationTokenSource();
        IsRunning = true;
        // Progress callbacks are posted; late ones must not overwrite the final status.
        var progress = new Progress<string>(message => { if (IsRunning) { Status = message; } });
        try
        {
            var preset = CurrentPreset();
            var shape = ExplorationValidator.ValidateShape(preset);
            if (shape.Count > 0)
            {
                Status = "Not sent: " + string.Join("; ", shape) + ".";
                return;
            }

            await _session.EnsureSessionAsync(Domain, progress, _cancellation.Token);
            if (preset.Kind == ExplorationKinds.CalibratedOdour)
            {
                // The calibrated drive replaces the edited values; show what is run.
                preset = _session.Effective(preset);
                Amplitude = preset.Amplitude;
                PulseSteps = preset.PulseSteps;
                Repetitions = preset.Repetitions;
                GapSteps = preset.GapSteps;
                SettleSteps = preset.SettleSteps;
            }

            var plan = ExplorationPlan.Create(preset, Domain, _session.ResolveStimulusRoots(preset), _defaults);
            var problems = ExplorationValidator.Validate(plan, _session.Limits);
            Validation = string.Join("\n", problems);
            if (problems.Count > 0)
            {
                Status = "Not sent: " + string.Join("; ", problems) + ".";
                return;
            }

            var result = await _session.RunAsync(plan, progress, _cancellation.Token);
            LastResult = result;
            _history.Add(result.Run);
            Status = result.UnsafeStatus is null
                ? $"Done: {result.Run.Summary}"
                : $"Unsafe dynamics stopped the run ({result.UnsafeStatus}); showing the frames recorded until then.";
            RecordedRunAvailable?.Invoke(this, result.Run);
        }
        catch (OperationCanceledException)
        {
            Status = "Cancelled.";
        }
        catch (Exception exception) when (exception is ExplorationException or BrainServiceException or HttpRequestException or InvalidOperationException)
        {
            Status = exception.Message;
        }
        finally
        {
            IsRunning = false;
            _cancellation.Dispose();
            _cancellation = null;
        }
    }

    /// <summary>Deletes the sandbox session (EXPLORE tab or panel closed, brain stopped).</summary>
    public async Task ReleaseAsync()
    {
        _cancellation?.Cancel();
        await _session.ReleaseAsync();
        _history.Clear();
        LastResult = null;
        Status = "Sandbox session released.";
    }

    public async ValueTask DisposeAsync()
    {
        _cancellation?.Cancel();
        await _session.DisposeAsync();
    }

    /// <summary>Checks what can be checked without a session (amplitude, steps, recording limits) as fields change.</summary>
    private void Revalidate()
    {
        var preset = CurrentPreset();
        var problems = ExplorationValidator.ValidateShape(preset).ToList();
        if (problems.Count == 0)
        {
            // Root count is not known yet: validate with one placeholder root, the real roots are checked before sending.
            var plan = ExplorationPlan.Create(preset, Domain, [preset.RootId ?? 1], _defaults);
            problems.AddRange(ExplorationValidator.Validate(plan, _session.Limits));
        }

        Validation = string.Join("\n", problems);
    }

    private static IReadOnlyList<string> LoadTokens(string? repositoryRoot)
    {
        try
        {
            var root = repositoryRoot ?? RepositoryLocator.FindRoot();
            var path = Path.Combine(RepositoryLocator.ModuleDirectory(root, "topo"), "config", "brain-channels.json");
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            return document.RootElement.GetProperty("channels").EnumerateObject().Select(property => property.Name).ToArray();
        }
        catch (Exception exception) when (exception is IOException or JsonException or InvalidOperationException or KeyNotFoundException)
        {
            return ["North"];
        }
    }
}
