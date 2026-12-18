using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using Conditioning.Module.Controls;
using FlyBrain.BrainClient;
using FlyBrain.Learning;
using FlyBrain.Learning.Conditioning;
using FlyBrain.Modules.Mvvm;
using FlyBrain.Visualization.Recording;

namespace Conditioning.Module.ViewModels;

/// <summary>A seed of the pre-registered protocol, or the custom pair.</summary>
public sealed record SeedChoice(string Label, ConditioningSeedPlan? Plan)
{
    public bool IsCustom => Plan is null;

    public override string ToString() => Label;
}

public sealed record ConditionChoice(ConditioningCondition Condition, string Label)
{
    public override string ToString() => Label;
}

/// <summary>A finished run of this app session.</summary>
public sealed record SessionResultRow(string Seed, string Pair, string Condition, string Di, string Detail);

/// <summary>
/// The Conditioning module (task 0011 L5): pick a pre-registered seed or a custom odour pair and a condition, run the
/// protocol step by step or all at once, and watch V of A and B per trial, the pre/post values and DI. Runs in the app
/// are kept in memory (never written to data/learning); the official result is the analysed full protocol
/// (summary.json), shown read-only. Trials can be replayed in BRAIN VIEW with the LEARNING overlay.
/// </summary>
public sealed class ConditioningViewModel : ObservableObject, IAsyncDisposable
{
    private const string ColourA = "#65D6FF";
    private const string ColourB = "#F2C14E";

    private readonly IBrainServiceClient _client;
    private readonly LearningCalibration? _calibration;
    private readonly LearningOptions _options;
    private readonly ConditioningProtocol? _protocol;
    private readonly LearningRunStore? _officialStore;
    private readonly Dictionary<string, (string RunId, PlasticWeights Weights)> _learnedWeights = new(StringComparer.Ordinal);
    private ConditioningRun? _run;
    private CancellationTokenSource? _cancellation;
    private SeedChoice? _selectedSeed;
    private ConditionChoice _selectedCondition;
    private string _customOdourA = string.Empty, _customOdourB = string.Empty;
    private long _customSeed = 2001;
    private int _customTrialsPerOdour = 10;
    private bool _isBrainReady, _isBusy, _isRecordingEnabled;
    private string _status, _stepText = "No run.", _outcomeText = "-", _planText = "-";
    private double _progress;
    private IReadOnlyList<CurveSeries> _curve = [];
    private IReadOnlyList<BarItem> _bars = [];

    public ConditioningViewModel(IBrainServiceClient client, string? repositoryRoot)
        : this(client, Load(repositoryRoot, out var calibration, out var options, out var protocol, out var problem), calibration, options, protocol,
            repositoryRoot is null ? null : OfficialConditioningResult.DefaultPath(repositoryRoot),
            repositoryRoot is null ? null : new LearningRunStore(LearningRunStore.DefaultRoot(repositoryRoot)), problem)
    {
    }

    internal ConditioningViewModel(IBrainServiceClient client, bool _, LearningCalibration? calibration, LearningOptions options, ConditioningProtocol? protocol,
        string? summaryPath, LearningRunStore? officialStore, string? problem = null)
    {
        _client = client;
        _calibration = calibration;
        _options = options;
        _protocol = protocol;
        _officialStore = officialStore;
        OdourIds = calibration?.Odours.Select(o => o.OdourId).ToArray() ?? [];
        var seeds = (protocol?.Seeds ?? []).Select(plan => new SeedChoice(
            string.Create(CultureInfo.InvariantCulture, $"Seed {plan.Seed}: {plan.OdourA} vs {plan.OdourB} (pre-registered)"), plan)).ToList();
        if (calibration is not null)
        {
            seeds.Add(new SeedChoice("Custom pair (not pre-registered)", null));
        }

        SeedChoices = seeds;
        ConditionChoices = ConditioningConditions.All.Select(c => new ConditionChoice(c, c.DisplayName())).ToArray();
        _selectedCondition = ConditionChoices[0];
        _selectedSeed = seeds.FirstOrDefault();
        if (OdourIds.Count >= 2)
        {
            _customOdourA = OdourIds[0];
            _customOdourB = OdourIds[1];
        }

        Official = OfficialConditioningResult.TryLoad(summaryPath);
        _status = problem ?? (IsBrainReady ? "Ready." : "Start the brain to run trials.");
        StepCommand = new AsyncCommand(() => StepAsync(), CanRun);
        RunAllCommand = new AsyncCommand(() => RunAllAsync(), CanRun);
        StopCommand = new AsyncCommand(StopAsync, () => IsBusy);
        ResetCommand = new AsyncCommand(ResetAsync, () => !IsBusy && _run is not null);
        UpdatePlanText();
    }

    public event EventHandler<RecordedRun>? RecordedRunAvailable;

    public IReadOnlyList<SeedChoice> SeedChoices { get; }

    public IReadOnlyList<ConditionChoice> ConditionChoices { get; }

    public IReadOnlyList<string> OdourIds { get; }

    public OfficialConditioningResult? Official { get; }

    public bool HasOfficialResult => Official is not null;

    public string OfficialHeadline => Official is null
        ? "No official result yet: run the full protocol with Learning.Experiments and analyse it (scripts/analyze_conditioning.py)."
        : $"Official result (12 seeds, pre-registered protocol {Official.ProtocolSha256[..12]}): {Official.Result}";

    public ObservableCollection<SessionResultRow> SessionResults { get; } = [];

    public ObservableCollection<string> Log { get; } = [];

    public AsyncCommand StepCommand { get; }

    public AsyncCommand RunAllCommand { get; }

    public AsyncCommand StopCommand { get; }

    public AsyncCommand ResetCommand { get; }

    public SeedChoice? SelectedSeed
    {
        get => _selectedSeed;
        set
        {
            if (Set(ref _selectedSeed, value))
            {
                Raise(nameof(IsCustom));
                SelectionChanged();
            }
        }
    }

    public bool IsCustom => SelectedSeed?.IsCustom == true;

    public ConditionChoice SelectedCondition
    {
        get => _selectedCondition;
        set
        {
            if (value is not null && Set(ref _selectedCondition, value))
            {
                SelectionChanged();
            }
        }
    }

    public string CustomOdourA
    {
        get => _customOdourA;
        set { if (Set(ref _customOdourA, value)) SelectionChanged(); }
    }

    public string CustomOdourB
    {
        get => _customOdourB;
        set { if (Set(ref _customOdourB, value)) SelectionChanged(); }
    }

    public long CustomSeed
    {
        get => _customSeed;
        set { if (Set(ref _customSeed, value)) SelectionChanged(); }
    }

    public int CustomTrialsPerOdour
    {
        get => _customTrialsPerOdour;
        set { if (Set(ref _customTrialsPerOdour, Math.Clamp(value, 1, 50))) SelectionChanged(); }
    }

    public bool IsBrainReady
    {
        get => _isBrainReady;
        private set
        {
            if (Set(ref _isBrainReady, value))
            {
                RefreshCommands();
            }
        }
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (Set(ref _isBusy, value))
            {
                RefreshCommands();
            }
        }
    }

    public string Status { get => _status; private set => Set(ref _status, value); }

    public string StepText { get => _stepText; private set => Set(ref _stepText, value); }

    public string PlanText { get => _planText; private set => Set(ref _planText, value); }

    public string OutcomeText { get => _outcomeText; private set => Set(ref _outcomeText, value); }

    public double Progress { get => _progress; private set => Set(ref _progress, value); }

    /// <summary>V per trial of A and of B (x = trial number of the run).</summary>
    public IReadOnlyList<CurveSeries> CurveSeries { get => _curve; private set => Set(ref _curve, value); }

    /// <summary>V before and after training for A and B.</summary>
    public IReadOnlyList<BarItem> PrePostBars { get => _bars; private set => Set(ref _bars, value); }

    /// <summary>The run in progress (or the last one), if any.</summary>
    public ConditioningRun? CurrentRun => _run;

    public string? SessionId => _run?.Session is FlyBrain.Modules.IBrainActivitySource session ? session.SessionId : null;

    public bool IsRecordingEnabled
    {
        get => _isRecordingEnabled;
        set
        {
            _isRecordingEnabled = value;
            if (_run?.Session is { } session)
            {
                session.IsRecordingEnabled = value;
            }
        }
    }

    public RecordedRun? LatestRun { get; private set; }

    /// <summary>The plan of the current selection (a protocol seed or the custom pair).</summary>
    public ConditioningSeedPlan? CurrentPlan()
    {
        if (SelectedSeed?.Plan is { } plan)
        {
            return plan;
        }

        if (_calibration is null || !IsCustom)
        {
            return null;
        }

        try
        {
            var custom = ConditioningSeedPlan.Custom(CustomSeed, CustomOdourA, CustomOdourB, CustomTrialsPerOdour, _calibration);
            return custom.Validate(_calibration).Count == 0 ? custom : null;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    public void SetBrainAvailable(bool isReady)
    {
        IsBrainReady = isReady;
        if (_calibration is not null)
        {
            Status = isReady ? "Brain ready." : "Brain is off.";
        }
    }

    /// <summary>Runs the next step (opens the run first).</summary>
    public async Task StepAsync(CancellationToken cancellationToken = default)
    {
        if (!CanRun())
        {
            return;
        }

        IsBusy = true;
        try
        {
            if (await EnsureRunAsync(cancellationToken) is { } run)
            {
                await StepOnceAsync(run, cancellationToken);
            }
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            Report(exception);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Runs every remaining step of the current selection.</summary>
    public async Task RunAllAsync(CancellationToken cancellationToken = default)
    {
        if (!CanRun())
        {
            return;
        }

        IsBusy = true;
        _cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        try
        {
            if (await EnsureRunAsync(_cancellation.Token) is { } run)
            {
                while (!run.IsComplete)
                {
                    await StepOnceAsync(run, _cancellation.Token);
                }
            }
        }
        catch (OperationCanceledException)
        {
            Status = "Stopped; Step or Run all continues the run.";
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            Report(exception);
        }
        finally
        {
            _cancellation.Dispose();
            _cancellation = null;
            IsBusy = false;
        }
    }

    public Task StopAsync()
    {
        _cancellation?.Cancel();
        return Task.CompletedTask;
    }

    /// <summary>Ends the current run and releases its session.</summary>
    public async Task ResetAsync()
    {
        await ReleaseRunAsync();
        CurveSeries = [];
        PrePostBars = [];
        OutcomeText = "-";
        StepText = "No run.";
        Progress = 0;
        RefreshCommands();
    }

    /// <summary>Releases the brain session (module deactivated or brain stopped); results stay.</summary>
    public async Task ReleaseAsync(string reason)
    {
        _cancellation?.Cancel();
        await ReleaseRunAsync();
        IsBrainReady = false;
        Status = reason;
    }

    public async ValueTask DisposeAsync()
    {
        _cancellation?.Cancel();
        await ReleaseRunAsync();
    }

    private bool CanRun() => !IsBusy && IsBrainReady && _calibration is not null && CurrentPlan() is not null;

    private async Task<ConditioningRun?> EnsureRunAsync(CancellationToken cancellationToken)
    {
        var plan = CurrentPlan() ?? throw new InvalidOperationException("Choose a seed or two different odours.");
        if (_run is { } existing && (existing.Plan != plan || existing.Condition != SelectedCondition.Condition))
        {
            await ReleaseRunAsync();
        }

        if (_run is { IsComplete: true })
        {
            await ReleaseRunAsync(); // a finished run: start this selection again
        }

        if (_run is not null)
        {
            return _run;
        }

        var condition = SelectedCondition.Condition;
        Func<CancellationToken, Task<(string, PlasticWeights)>>? learned = null;
        if (condition == ConditioningCondition.RandomPerturbation)
        {
            var weights = await LearnedWeightsAsync(plan, cancellationToken);
            if (weights is null)
            {
                Status = "The random perturbation needs this pair's learning run: run the Learning condition first.";
                return null;
            }

            learned = _ => Task.FromResult(weights.Value);
        }

        var request = new ConditioningRunRequest
        {
            Client = _client, Calibration = _calibration!, Options = _options, Plan = plan, Condition = condition,
            ProtocolId = plan.PreRegistered && _protocol is not null ? _protocol.Id : "app-custom",
            ProtocolSha256 = _protocol?.Sha256 ?? new string('0', 64),
            RunId = $"app-{plan.Seed}-{condition.Id()}", LearnedWeights = learned,
        };
        _run = await ConditioningRun.OpenAsync(request, cancellationToken);
        if (_run.Session is { } session)
        {
            session.IsRecordingEnabled = _isRecordingEnabled;
            session.RecordedRunAvailable += OnSessionRecorded;
        }

        Log.Insert(0, $"Started {condition.DisplayName()} for {Describe(plan)} ({_run.Steps.Count} steps, in memory).");
        RefreshView();
        return _run;
    }

    private async Task StepOnceAsync(ConditioningRun run, CancellationToken cancellationToken)
    {
        var result = await run.StepAsync(cancellationToken);
        if (result is null)
        {
            return;
        }

        var text = result.Trial is { } trial
            ? string.Create(CultureInfo.InvariantCulture, $"{result.Step}: V {trial.Valence:+0.000;-0.000;0} (approach {trial.Response.Approach:0.000}, avoid {trial.Response.Avoid:0.000})")
                + (result.Reward is { } reward ? string.Create(CultureInfo.InvariantCulture, $", {reward.PairsChanged} pairs changed") : string.Empty)
            : string.Create(CultureInfo.InvariantCulture, $"Perturbation: {result.Perturbation!.PairsDepressed} random pairs depressed, sum |dw| {result.Perturbation.RealizedSumAbsDw:0.###} (learning run {result.Perturbation.TargetSumAbsDw:0.###})");
        Log.Insert(0, text);
        while (Log.Count > 300)
        {
            Log.RemoveAt(Log.Count - 1);
        }

        RefreshView();
        if (run.IsComplete)
        {
            await CompleteAsync(run, cancellationToken);
        }
    }

    private async Task CompleteAsync(ConditioningRun run, CancellationToken cancellationToken)
    {
        var outcome = run.Outcome!;
        if (run.Condition == ConditioningCondition.Learning && run.Session is not null)
        {
            _learnedWeights[PlanKey(run.Plan)] = (run.RunId, await run.SnapshotAsync(cancellationToken));
        }

        SessionResults.Insert(0, new SessionResultRow(
            run.Plan.PreRegistered ? run.Plan.Seed.ToString(CultureInfo.InvariantCulture) : $"custom {run.Plan.Seed}",
            $"{run.Plan.OdourA} vs {run.Plan.OdourB}",
            run.Condition.DisplayName(),
            outcome.DiscriminationIndex.ToString("+0.000;-0.000;0", CultureInfo.InvariantCulture),
            string.Create(CultureInfo.InvariantCulture, $"{run.Info.RewardCalls} reward calls · {(run.Info.WeightsBitIdentical switch { true => "weights unchanged", false => "weights changed", null => "frozen" })} · {run.Info.ActiveSeconds:0} s")));
        Status = string.Create(CultureInfo.InvariantCulture, $"Done: DI {outcome.DiscriminationIndex:+0.000;-0.000;0}. Step or Run all starts the selection again.");
        if (run.Session is { } session)
        {
            session.RecordedRunAvailable -= OnSessionRecorded;
            await session.DisposeAsync(); // release the brain session; the results stay on screen
        }

        RefreshCommands();
    }

    private async Task<(string, PlasticWeights)?> LearnedWeightsAsync(ConditioningSeedPlan plan, CancellationToken cancellationToken)
    {
        if (_learnedWeights.TryGetValue(PlanKey(plan), out var weights))
        {
            return weights;
        }

        // A pre-registered seed whose official learning run is on disk (data/learning/conditioning) can be used too.
        if (plan.PreRegistered && _protocol is not null && _officialStore is not null)
        {
            var runId = _protocol.RunId(plan.Seed, ConditioningCondition.Learning);
            try
            {
                if (_officialStore.Exists(ConditioningProtocol.StoreModule, runId) && (await ConditioningRun.ReadInfoAsync(_officialStore, runId, cancellationToken)).Completed)
                {
                    return (runId, await _officialStore.ReadWeightsAsync(ConditioningProtocol.StoreModule, runId, cancellationToken));
                }
            }
            catch (Exception exception) when (exception is IOException or InvalidDataException or System.Text.Json.JsonException)
            {
                Log.Insert(0, $"Official learning run {runId} unreadable: {exception.Message}");
            }
        }

        return null;
    }

    private void RefreshView()
    {
        var run = _run;
        if (run is null)
        {
            return;
        }

        Progress = run.Steps.Count == 0 ? 0 : (double)run.NextStepIndex / run.Steps.Count;
        StepText = run.NextStep is { } next
            ? string.Create(CultureInfo.InvariantCulture, $"Next: step {next.Index + 1} of {run.Steps.Count} — {next}")
            : string.Create(CultureInfo.InvariantCulture, $"Complete: {run.Steps.Count} steps.");
        var records = run.Records;
        CurveSeries =
        [
            new CurveSeries($"A ({run.Plan.OdourA})", ColourA, records.Select((r, i) => (r, i)).Where(p => p.r.OdourId == run.Plan.OdourA).Select(p => new CurvePoint(p.i + 1, p.r.Valence, p.r.Reward is > 0)).ToArray()),
            new CurveSeries($"B ({run.Plan.OdourB})", ColourB, records.Select((r, i) => (r, i)).Where(p => p.r.OdourId == run.Plan.OdourB).Select(p => new CurvePoint(p.i + 1, p.r.Valence, p.r.Reward is > 0)).ToArray()),
        ];
        var pre = records.Where(r => r.Phase == ConditioningStep.PrePhase).ToArray();
        var post = records.Where(r => r.Phase == ConditioningStep.PostPhase).ToArray();
        double? V(IEnumerable<LearningTrialRecord> set, string odour) => set.LastOrDefault(r => r.OdourId == odour)?.Valence;
        var bars = new List<BarItem>();
        void Bar(string label, double? value, string colour)
        {
            if (value is { } v)
            {
                bars.Add(new BarItem(label, v, colour));
            }
        }

        Bar("A pre", V(pre, run.Plan.OdourA), ColourA);
        Bar("A post", V(post, run.Plan.OdourA), ColourA);
        Bar("B pre", V(pre, run.Plan.OdourB), ColourB);
        Bar("B post", V(post, run.Plan.OdourB), ColourB);
        PrePostBars = bars;
        OutcomeText = run.Outcome is { } o
            ? string.Create(CultureInfo.InvariantCulture,
                $"DI = [V_post(A) - V_pre(A)] - [V_post(B) - V_pre(B)] = {o.DiscriminationIndex:+0.000;-0.000;0} (normalised {o.NormalisedIndex:+0.000;-0.000;0}). " +
                $"A: approach {o.PostApproachA - o.PreApproachA:+0.00;-0.00;0}, avoid {o.PostAvoidA - o.PreAvoidA:+0.00;-0.00;0}; " +
                $"B: approach {o.PostApproachB - o.PreApproachB:+0.00;-0.00;0}, avoid {o.PostAvoidB - o.PreAvoidB:+0.00;-0.00;0} (post - pre)")
            : "DI appears after the post-test.";
        RefreshCommands();
    }

    private void SelectionChanged()
    {
        UpdatePlanText();
        RefreshCommands();
    }

    private void UpdatePlanText()
    {
        var plan = CurrentPlan();
        PlanText = plan is null
            ? (IsCustom ? "Choose two different odours." : "No protocol loaded.")
            : string.Create(CultureInfo.InvariantCulture,
                $"{Describe(plan)} · training order {plan.TrainingOrder} · {ConditioningSchedule.Build(plan, SelectedCondition.Condition).Count} steps · {SelectedCondition.Condition.Id()}");
    }

    private static string Describe(ConditioningSeedPlan plan) => string.Create(CultureInfo.InvariantCulture,
        $"A = {plan.OdourA}, B = {plan.OdourB} (KC Jaccard {plan.KcJaccard:0.000}){(plan.PreRegistered ? $", seed {plan.Seed}" : $", custom seed {plan.Seed}")}");

    private static string PlanKey(ConditioningSeedPlan plan) =>
        $"{plan.Seed}|{plan.OdourA}|{plan.OdourB}|{plan.TrainingOrder}|{plan.PreRegistered}";

    private void OnSessionRecorded(object? sender, RecordedRun run)
    {
        LatestRun = run;
        RecordedRunAvailable?.Invoke(this, run);
    }

    private async Task ReleaseRunAsync()
    {
        if (_run is { } run)
        {
            _run = null;
            if (run.Session is { } session)
            {
                session.RecordedRunAvailable -= OnSessionRecorded;
            }

            await run.DisposeAsync();
        }
    }

    private void Report(Exception exception)
    {
        Status = $"Error: {exception.Message}";
        Log.Insert(0, Status);
    }

    private static bool IsExpected(Exception exception) =>
        exception is BrainServiceException or InvalidOperationException or ArgumentException or LearningFingerprintMismatchException or System.Net.Http.HttpRequestException or IOException;

    private void RefreshCommands()
    {
        StepCommand.RaiseCanExecuteChanged();
        RunAllCommand.RaiseCanExecuteChanged();
        StopCommand.RaiseCanExecuteChanged();
        ResetCommand.RaiseCanExecuteChanged();
    }

    private static bool Load(string? repositoryRoot, out LearningCalibration? calibration, out LearningOptions options, out ConditioningProtocol? protocol, out string? problem)
    {
        calibration = null;
        protocol = null;
        options = new LearningOptions();
        problem = null;
        if (repositoryRoot is null)
        {
            problem = "No repository found: the calibration and protocol are not available.";
            return false;
        }

        try
        {
            calibration = LearningCalibration.Load(LearningCalibration.DefaultPath(repositoryRoot));
            options = LearningOptions.Load(LearningOptions.DefaultPath(repositoryRoot));
            protocol = ConditioningProtocol.Load(ConditioningProtocol.DefaultPath(repositoryRoot));
            protocol.CheckInputs(calibration, options);
        }
        catch (Exception exception) when (exception is IOException or FormatException or InvalidOperationException or LearningCalibrationException or LearningFingerprintMismatchException or System.Text.Json.JsonException or KeyNotFoundException)
        {
            problem = $"Conditioning unavailable: {exception.Message}";
            protocol = null;
        }

        return true;
    }
}
