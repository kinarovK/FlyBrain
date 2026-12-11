using FlyBrain.BrainClient;
using FlyBrain.Common;
using FlyBrain.TestSupport;
using Xunit;

namespace FlyBrain.Exploration.Tests;

/// <summary>
/// Task 0011 L2: the calibrated-odour EXPLORE kind, driven by the odours the service serves from the L2 artifact
/// (fake brain). The shipped preset entry (exploration-presets-v1.json) uses the calibrated values of the written artifact.
/// </summary>
public sealed class CalibratedOdourExplorationTests
{
    private static readonly string Root = RepositoryLocator.FindRoot(AppContext.BaseDirectory);

    private static ExplorationPresetFile Presets() => ExplorationPresetFile.LoadFromFile(ExplorationPresetFile.DefaultPath(Root));

    private static ExplorationPreset Odour() => Presets().Presets.Single(p => p.Id == "calibrated-odour");

    [Fact]
    public void ShippedPresetMatchesTheCalibrationArtifact()
    {
        var preset = Odour();
        Assert.Equal((ExplorationKinds.CalibratedOdour, "mushroom_body", "1"), (preset.Kind, preset.Domain, preset.Odour));
        using var artifact = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(Root, "modules", "learning", "config", "mb-calibration-v1.json")));
        var selected = artifact.RootElement.GetProperty("selected");
        Assert.Equal("targets_met", artifact.RootElement.GetProperty("result").GetString());
        Assert.Equal((selected.GetProperty("amplitude_mV_per_ms").GetDouble(), selected.GetProperty("drive_steps").GetInt32(), selected.GetProperty("settle_steps").GetInt32()),
            (preset.Amplitude, preset.PulseSteps, preset.SettleSteps));
    }

    [Fact]
    public void CalibratedOdoursAreRefusedOutsideTheMushroomBodyDomain()
    {
        var file = Presets();
        Assert.Contains("calibrated odours exist only in the mushroom_body domain", ExplorationValidator.Validate(ExplorationPlan.Create(Odour(), "reference", [1], file.Defaults), BrainServiceLimits.Defaults));
        Assert.Empty(ExplorationValidator.Validate(ExplorationPlan.Create(Odour(), "mushroom_body", [1], file.Defaults), BrainServiceLimits.Defaults));
        Assert.Contains("needs odour", ExplorationValidator.ValidateShape(Odour() with { Odour = "" }).Single());
    }

    [Fact]
    public async Task SessionRunsTheOdourWithItsCalibratedAmplitudeAndSteps()
    {
        var client = new FakeRecordingBrainClient(40);
        client.MushroomBodyChannels = FakeRecordingBrainClient.ChannelsOver(client.RootIds, ("DA1", 2));
        var odours = FakeRecordingBrainClient.OdoursOver(client.RootIds, odourCount: 3, rootsPerOdour: 4, amplitude: 25.0, driveSteps: 20, settleSteps: 10);
        client.MushroomBodyOdours = odours;
        await using var session = new ExplorationSession(client, repositoryRoot: Root);
        await session.EnsureSessionAsync("mushroom_body");
        Assert.Equal(1, client.OdourRequests);

        // Edited values are replaced by the calibration; the odour can be named by rank or id.
        var effective = session.Effective(Odour() with { Odour = "2", Amplitude = 99, PulseSteps = 1, Repetitions = 3, GapSteps = 5, SettleSteps = 0 });
        Assert.Equal(("odour-02", 25.0, 20, 1, 0, 10), (effective.Odour, effective.Amplitude, effective.PulseSteps, effective.Repetitions, effective.GapSteps, effective.SettleSteps));
        Assert.Equal(session.ResolveStimulusRoots(effective), session.ResolveStimulusRoots(Odour() with { Odour = "odour-02" }));
        var roots = session.ResolveStimulusRoots(effective);
        Assert.Equal(client.RootIds.Skip(4).Take(4), roots);
        Assert.Contains("odour-01, odour-02, odour-03", Assert.Throws<ExplorationException>(() => session.Effective(Odour() with { Odour = "9" })).Message);

        var result = await session.RunAsync(ExplorationPlan.Create(effective, "mushroom_body", roots, Presets().Defaults));
        Assert.Equal(6, result.Run.Frames.Count); // 30 steps recorded every 5
        var stimulated = client.StepRequests.Select(r => r.Stimulus ?? []).Where(stimulus => stimulus.Count > 0).ToList();
        Assert.Equal(20, client.StepRequests.Where(r => (r.Stimulus ?? []).Count > 0).Sum(r => r.Steps));
        Assert.All(stimulated.SelectMany(stimulus => stimulus), s => Assert.Equal(25.0, s.Amplitude));
        Assert.All(stimulated, stimulus => Assert.Equal(roots, stimulus.Select(s => s.RootId)));
    }

    [Fact]
    public async Task MushroomBodyRunsCarryTheFrozenLearningOverlay()
    {
        var client = new FakeRecordingBrainClient(40);
        client.MushroomBodyChannels = FakeRecordingBrainClient.ChannelsOver(client.RootIds, ("DA1", 2));
        client.MushroomBodyOdours = FakeRecordingBrainClient.OdoursOver(client.RootIds, odourCount: 2, rootsPerOdour: 4, amplitude: 25.0, driveSteps: 20, settleSteps: 10);
        var mbons = client.RootIds.Skip(30).ToArray();
        client.MushroomBodyDomain = FakeRecordingBrainClient.DomainOver(("MBON01", "PAM", 1.0, 0.0, mbons[..2]), ("MBON11", "PPL1", 0.0, 1.0, mbons[2..4]), ("MBON33", "mixed", 0.43, 0.57, mbons[4..5]));
        await using var session = new ExplorationSession(client, repositoryRoot: Root);
        await session.EnsureSessionAsync("mushroom_body");
        Assert.NotNull(session.Readout);

        var effective = session.Effective(Odour() with { Odour = "1" });
        var result = await session.RunAsync(ExplorationPlan.Create(effective, "mushroom_body", session.ResolveStimulusRoots(effective), Presets().Defaults));

        var overlay = Assert.IsType<FlyBrain.Visualization.Viewer.LearningOverlay>(result.Run.Learning);
        Assert.False(overlay.Plastic);
        Assert.Equal(["MBON01", "MBON11", "MBON33"], overlay.Compartments.Select(c => c.Compartment));
        Assert.All(overlay.Compartments, c => Assert.Equal(1.0, c.MeanRatio));
        Assert.Equal(overlay.Approach - overlay.Avoid, overlay.Valence, 12);

        // Without compartment MBON lists (an older service) the sandbox still runs, without the overlay.
        client.MushroomBodyDomain = null;
        await session.EnsureSessionAsync("reference");
        await session.EnsureSessionAsync("mushroom_body");
        Assert.Null(session.Readout);
        Assert.Null((await session.RunAsync(ExplorationPlan.Create(effective, "mushroom_body", session.ResolveStimulusRoots(effective), Presets().Defaults))).Run.Learning);
    }

    [Fact]
    public async Task WithoutACalibrationTheChannelsStillWorkAndTheOdourPresetExplainsWhy()
    {
        var client = new FakeRecordingBrainClient(20);
        client.MushroomBodyChannels = FakeRecordingBrainClient.ChannelsOver(client.RootIds, ("DA1", 2));
        await using var session = new ExplorationSession(client, repositoryRoot: Root);
        await session.EnsureSessionAsync("mushroom_body");
        Assert.Null(session.Odours);
        Assert.NotEmpty(session.ResolveStimulusRoots(Presets().Presets.Single(p => p.Id == "glomerulus-channel")));
        Assert.Contains("No calibrated odours are available", Assert.Throws<ExplorationException>(() => session.ResolveStimulusRoots(Odour())).Message);

        await session.EnsureSessionAsync("reference");
        Assert.Contains("only in the mushroom_body domain", Assert.Throws<ExplorationException>(() => session.Effective(Odour())).Message);
    }

    [Fact]
    public async Task ViewModelRunsTheCalibratedOdourAndShowsTheCalibratedValues()
    {
        var client = new FakeRecordingBrainClient(40);
        client.MushroomBodyChannels = FakeRecordingBrainClient.ChannelsOver(client.RootIds, ("DA1", 2));
        client.MushroomBodyOdours = FakeRecordingBrainClient.OdoursOver(client.RootIds, odourCount: 2, rootsPerOdour: 3, amplitude: 30.0, driveSteps: 15, settleSteps: 10);
        var file = Presets();
        await using var viewModel = new ExploreViewModel(client, file, repositoryRoot: Root);

        viewModel.SelectedPreset = viewModel.Presets.Single(p => p.Id == "calibrated-odour");
        Assert.True(viewModel.IsCalibratedOdour && viewModel.IsMushroomBodyDomain && !viewModel.IsGlomerulusChannel);
        Assert.Equal("1", viewModel.Odour);
        viewModel.Odour = "odour-02";
        viewModel.Amplitude = 5;

        await viewModel.RunAsync();
        Assert.StartsWith("Done:", viewModel.Status);
        Assert.Equal((30.0, 15, 10), (viewModel.Amplitude, viewModel.PulseSteps, viewModel.SettleSteps));
        Assert.Equal("mushroom_body", viewModel.LatestRun!.Domain);
    }
}
