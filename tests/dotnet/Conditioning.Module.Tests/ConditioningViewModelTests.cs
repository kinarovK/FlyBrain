using System.IO;
using System.Text;
using System.Text.Json;
using Conditioning.Module;
using Conditioning.Module.ViewModels;
using FlyBrain.Common;
using FlyBrain.Learning;
using FlyBrain.Learning.Conditioning;
using FlyBrain.TestSupport;
using FlyBrain.Visualization.Recording;
using Xunit;

namespace Conditioning.Module.Tests;

/// <summary>Task 0011 L5: the Conditioning module's view model against the fake learning brain.</summary>
public sealed class ConditioningViewModelTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "flybrain-l5-module-" + Guid.NewGuid().ToString("N"));

    public ConditioningViewModelTests() => Directory.CreateDirectory(_directory);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public async Task FromTheRepository_ListsThePreRegisteredSeedsAndACustomPair()
    {
        var root = RepositoryLocator.FindRoot(AppContext.BaseDirectory);
        await using var viewModel = new ConditioningViewModel(new FakeLearningBrainClient(), root);
        Assert.Equal(13, viewModel.SeedChoices.Count);
        Assert.StartsWith("Seed 1: odour-13 vs odour-14 (pre-registered)", viewModel.SeedChoices[0].Label);
        Assert.True(viewModel.SeedChoices[^1].IsCustom);
        Assert.Equal(16, viewModel.OdourIds.Count);
        Assert.Equal(5, viewModel.ConditionChoices.Count);
        Assert.DoesNotContain("unavailable", viewModel.Status);
        Assert.Equal(File.Exists(OfficialConditioningResult.DefaultPath(root)), viewModel.HasOfficialResult);
        Assert.False(viewModel.StepCommand.CanExecute(null)); // the brain is off
    }

    [Fact]
    public async Task StepAndRunAll_RunTheLearningProtocolAndShowCurveBarsAndDi()
    {
        var (fake, viewModel) = Create();
        await using var _ = viewModel;
        viewModel.SetBrainAvailable(true);
        Assert.True(viewModel.StepCommand.CanExecute(null));

        await viewModel.StepAsync();
        Assert.Equal(1, viewModel.CurrentRun!.NextStepIndex);
        Assert.Single(viewModel.CurveSeries[0].Points);
        Assert.Empty(viewModel.CurveSeries[1].Points);
        Assert.Single(viewModel.PrePostBars);
        Assert.Contains("step 2 of 10", viewModel.StepText);

        await viewModel.RunAllAsync();
        var run = viewModel.CurrentRun!;
        Assert.True(run.IsComplete);
        Assert.Equal(5, viewModel.CurveSeries[0].Points.Count); // A: pre, 3 training, post
        Assert.Equal(3, viewModel.CurveSeries[0].Points.Count(p => p.Rewarded));
        Assert.Equal(["A pre", "A post", "B pre", "B post"], viewModel.PrePostBars.Select(b => b.Label));
        Assert.Contains("DI = ", viewModel.OutcomeText);
        var row = Assert.Single(viewModel.SessionResults);
        Assert.Equal(("1", "odour-01 vs odour-04", "Learning (A rewarded)"), (row.Seed, row.Pair, row.Condition));
        Assert.True(double.Parse(row.Di, System.Globalization.CultureInfo.InvariantCulture) > 0);
        Assert.Null(viewModel.SessionId); // the session is released when the run completes
        Assert.Equal(1.0, viewModel.Progress);
        Assert.Contains(fake.DeletedSessions, id => id == run.Info.SessionId);
    }

    [Fact]
    public async Task Controls_ZeroRewardIsExactlyZero_PerturbationNeedsTheLearningRunFirst()
    {
        var (fake, viewModel) = Create();
        await using var _ = viewModel;
        viewModel.SetBrainAvailable(true);

        viewModel.SelectedCondition = viewModel.ConditionChoices.Single(c => c.Condition == ConditioningCondition.RandomPerturbation);
        await viewModel.RunAllAsync();
        Assert.Contains("run the Learning condition first", viewModel.Status);
        Assert.Empty(viewModel.SessionResults);

        viewModel.SelectedCondition = viewModel.ConditionChoices.Single(c => c.Condition == ConditioningCondition.Learning);
        await viewModel.RunAllAsync();
        viewModel.SelectedCondition = viewModel.ConditionChoices.Single(c => c.Condition == ConditioningCondition.RandomPerturbation);
        await viewModel.RunAllAsync();
        Assert.Equal("Random weight perturbation", viewModel.SessionResults[0].Condition);
        Assert.Contains(viewModel.Log, line => line.StartsWith("Perturbation:", StringComparison.Ordinal));

        viewModel.SelectedCondition = viewModel.ConditionChoices.Single(c => c.Condition == ConditioningCondition.ZeroReward);
        await viewModel.RunAllAsync();
        Assert.Equal(("0", "Zero reward"), (viewModel.SessionResults[0].Di, viewModel.SessionResults[0].Condition));
        Assert.Contains("weights unchanged", viewModel.SessionResults[0].Detail);

        viewModel.SelectedCondition = viewModel.ConditionChoices.Single(c => c.Condition == ConditioningCondition.PlasticityOff);
        await viewModel.RunAllAsync();
        Assert.Contains("frozen", viewModel.SessionResults[0].Detail);
        Assert.False(fake.IsPlastic(viewModel.CurrentRun!.Info.SessionId!));
    }

    [Fact]
    public async Task CustomPairs_ChangingTheSelectionStartsANewRun_AndReleaseFreesTheSession()
    {
        var (fake, viewModel) = Create();
        await using var _ = viewModel;
        viewModel.SetBrainAvailable(true);
        await viewModel.StepAsync();
        var first = viewModel.CurrentRun!;

        viewModel.SelectedSeed = viewModel.SeedChoices.Single(s => s.IsCustom);
        viewModel.CustomOdourA = "odour-05";
        viewModel.CustomOdourB = "odour-05";
        Assert.Contains("two different odours", viewModel.PlanText);
        Assert.False(viewModel.StepCommand.CanExecute(null));
        viewModel.CustomOdourB = "odour-06";
        viewModel.CustomTrialsPerOdour = 2;
        Assert.Contains("A = odour-05, B = odour-06", viewModel.PlanText);
        await viewModel.StepAsync();
        Assert.NotSame(first, viewModel.CurrentRun);
        Assert.False(viewModel.CurrentRun!.Plan.PreRegistered);
        Assert.Equal(8, viewModel.CurrentRun.Steps.Count);
        Assert.Contains(fake.DeletedSessions, id => id == first.Info.SessionId);

        var live = viewModel.SessionId!;
        await viewModel.ReleaseAsync("Brain is off.");
        Assert.Contains(live, fake.DeletedSessions);
        Assert.False(viewModel.IsBrainReady);
        Assert.Equal("Brain is off.", viewModel.Status);
    }

    [Fact]
    public async Task Module_IsABrainViewSourceWithTheLearningOverlay()
    {
        var (_, viewModel) = Create();
        await using var module = new ConditioningModule(viewModel);
        Assert.Equal(("conditioning", "Conditioning"), (module.Id, module.DisplayName));
        var published = new List<RecordedRun>();
        module.RecordedRunAvailable += (_, run) => published.Add(run);
        await module.OnBrainAvailabilityChangedAsync(true);
        module.IsRecordingEnabled = true;

        await viewModel.StepAsync();
        var run = Assert.Single(published);
        Assert.Same(run, module.LatestRun);
        Assert.NotNull(run.Learning);
        Assert.Equal("mushroom_body", module.Domain);
        Assert.NotEmpty(module.Roles.ReadoutRoots);
        Assert.Equal(viewModel.SessionId, module.SessionId);

        await module.DeactivateAsync();
        Assert.Null(module.SessionId);
    }

    [Fact]
    public async Task OfficialResult_IsReadFromSummaryJson()
    {
        var path = Path.Combine(_directory, "summary.json");
        File.WriteAllText(path, JsonSerializer.Serialize(new
        {
            result = "PASS",
            protocol = new { sha256 = new string('a', 64) },
            criteria = new[] { new { rule = "median DI_learning > 0", passed = true }, new { rule = "Holm", passed = false } },
            statistics = new { controls = new { zero_reward = new { p = 0.000244140625, p_holm = 0.0009765625 } } },
            medians = new { learning = new { di = 0.5, seeds_positive = 11 }, zero_reward = new { di = 0.0, seeds_positive = 0 } },
            group_changes_median = new { learning = new { d_approach_a = -0.3, d_avoid_a = -0.9, d_approach_b = 0.0, d_avoid_b = 0.01 } },
        }));
        var (_, viewModel) = Create(path);
        await using var _ = viewModel;
        Assert.True(viewModel.HasOfficialResult);
        Assert.Contains("PASS", viewModel.OfficialHeadline);
        Assert.Equal(("Learning", "+0.500", "11", "-"), (viewModel.Official!.Rows[0].Condition, viewModel.Official.Rows[0].MedianDi, viewModel.Official.Rows[0].SeedsPositive, viewModel.Official.Rows[0].RawP));
        Assert.Equal(("2.4e-4", "9.8e-4"), (viewModel.Official.Rows[1].RawP, viewModel.Official.Rows[1].HolmP));
        Assert.Equal(["met: median DI_learning > 0", "NOT met: Holm"], viewModel.Official.Criteria);
        Assert.Contains("avoid(A) -0.90", viewModel.Official.GroupChanges);
    }

    private static (FakeLearningBrainClient Fake, ConditioningViewModel ViewModel) Create(string? summaryPath = null)
    {
        var fake = new FakeLearningBrainClient();
        var protocol = ConditioningProtocol.Parse(Encoding.UTF8.GetBytes(fake.ConditioningProtocolJson()), "test-protocol.json");
        return (fake, new ConditioningViewModel(fake, true, fake.Calibration, new LearningOptions(), protocol, summaryPath, null));
    }
}
