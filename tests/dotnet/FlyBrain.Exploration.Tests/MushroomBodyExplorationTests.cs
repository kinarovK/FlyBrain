using FlyBrain.BrainClient;
using FlyBrain.Common;
using FlyBrain.TestSupport;
using Xunit;

namespace FlyBrain.Exploration.Tests;

/// <summary>Task 0011 L1: the mushroom_body domain and the glomerulus-channel preset in the EXPLORE sandbox (fake brain).</summary>
public sealed class MushroomBodyExplorationTests
{
    private static readonly string Root = RepositoryLocator.FindRoot(AppContext.BaseDirectory);

    private static ExplorationPresetFile Presets() => ExplorationPresetFile.LoadFromFile(ExplorationPresetFile.DefaultPath(Root));

    private static ExplorationPreset Glomerulus() => Presets().Presets.Single(p => p.Id == "glomerulus-channel");

    [Fact]
    public void GlomerulusPresetUsesTheSpecPilotValuesAndNamesItsDomain()
    {
        var preset = Glomerulus();
        Assert.Equal((ExplorationKinds.GlomerulusChannel, "mushroom_body", "DA1", 20.0, 400, 500), (preset.Kind, preset.Domain, preset.Glomerulus, preset.Amplitude, preset.PulseSteps, preset.SettleSteps));
        Assert.Equal(5, Presets().Defaults.MushroomBodyRecordEverySteps);
    }

    [Fact]
    public void GlomerulusChannelsAreRefusedOutsideTheMushroomBodyDomain()
    {
        var file = Presets();
        var reference = ExplorationPlan.Create(Glomerulus(), "reference", [1, 2], file.Defaults);
        Assert.Contains("glomerulus channels exist only in the mushroom_body domain", ExplorationValidator.Validate(reference, BrainServiceLimits.Defaults));
        var mushroom = ExplorationPlan.Create(Glomerulus(), "mushroom_body", [1, 2], file.Defaults);
        Assert.Empty(ExplorationValidator.Validate(mushroom, BrainServiceLimits.Defaults));
        Assert.Equal(("mushroom_body", 5, (int?)null, 5837), (mushroom.Domain, mushroom.RecordEverySteps, mushroom.TopChanged, mushroom.RecordedRootsPerFrame));
        Assert.Contains("needs glomerulus", ExplorationValidator.ValidateShape(Glomerulus() with { Glomerulus = " " }).Single());
        Assert.Equal("reference", ExplorationDomains.Normalize("cortex"));
    }

    [Fact]
    public async Task SandboxCreatesATransmitterSessionAndStimulatesTheChannelRoots()
    {
        var client = new FakeRecordingBrainClient(30);
        client.MushroomBodyChannels = FakeRecordingBrainClient.ChannelsOver(client.RootIds, ("DP1m", 2), ("DA1", 3));
        await using var session = new ExplorationSession(client, repositoryRoot: Root);

        await session.EnsureSessionAsync("mushroom_body");
        Assert.Equal((BrainExecutionMode.MushroomBody, BrainTransmitterMode.Transmitter), (client.LastExecutionMode, client.LastTransmitterMode));
        var roots = session.ResolveStimulusRoots(Glomerulus());
        Assert.Equal(client.RootIds.Skip(2).Take(3), roots);
        var missing = Assert.Throws<ExplorationException>(() => session.ResolveStimulusRoots(Glomerulus() with { Glomerulus = "XX" }));
        Assert.Contains("DP1m, DA1", missing.Message);

        var plan = ExplorationPlan.Create(Glomerulus() with { PulseSteps = 20, SettleSteps = 10 }, "mushroom_body", roots, Presets().Defaults);
        var result = await session.RunAsync(plan);
        Assert.Equal("mushroom_body", result.Run.Domain);
        Assert.Equal(6, result.Run.Frames.Count); // 30 steps recorded every 5
        var stimulated = client.StepRequests.Select(r => r.Stimulus ?? []).Where(stimulus => stimulus.Count > 0).ToList();
        Assert.NotEmpty(stimulated);
        Assert.All(stimulated, stimulus => Assert.Equal(roots, stimulus.Select(s => s.RootId)));
        Assert.All(stimulated.SelectMany(stimulus => stimulus), s => Assert.Equal(20.0, s.Amplitude));

        await session.EnsureSessionAsync("reference");
        Assert.Equal((BrainExecutionMode.Reference, BrainTransmitterMode.Unsigned), (client.LastExecutionMode, client.LastTransmitterMode));
        Assert.Null(session.Channels);
        Assert.Throws<ExplorationException>(() => session.ResolveStimulusRoots(Glomerulus()));
    }

    [Fact]
    public async Task ViewModelSelectsTheDomainWithThePresetAndRunsIt()
    {
        var client = new FakeRecordingBrainClient(30);
        client.MushroomBodyChannels = FakeRecordingBrainClient.ChannelsOver(client.RootIds, ("DA1", 4));
        await using var viewModel = new ExploreViewModel(client, Presets(), repositoryRoot: Root);
        Assert.Contains("mushroom_body", viewModel.Domains);

        viewModel.SelectedPreset = viewModel.Presets.Single(p => p.Id == "glomerulus-channel");
        Assert.True(viewModel.IsGlomerulusChannel && viewModel.IsMushroomBodyDomain);
        Assert.Equal("DA1", viewModel.Glomerulus);
        Assert.Equal(string.Empty, viewModel.Validation);
        viewModel.PulseSteps = 10;
        viewModel.SettleSteps = 10;

        await viewModel.RunAsync();
        Assert.StartsWith("Done:", viewModel.Status);
        Assert.Equal("mushroom_body", viewModel.LatestRun!.Domain);

        viewModel.Domain = "reference";
        Assert.Contains("only in the mushroom_body domain", viewModel.Validation);
    }

    [Fact]
    public async Task AClientWithoutChannelSupportGivesAClearMessage()
    {
        var client = new FakeRecordingBrainClient(10);
        await using var session = new ExplorationSession(client, repositoryRoot: Root);
        var error = await Assert.ThrowsAsync<ExplorationException>(() => session.EnsureSessionAsync("mushroom_body"));
        Assert.Contains("mushroom-body channels could not be loaded", error.Message);
        Assert.Equal(1, client.ChannelRequests);
    }
}
