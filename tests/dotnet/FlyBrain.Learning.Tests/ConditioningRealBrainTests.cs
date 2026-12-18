using System.Globalization;
using FlyBrain.BrainClient;
using FlyBrain.Common;
using FlyBrain.Learning.Conditioning;
using Xunit;
using Xunit.Abstractions;

namespace FlyBrain.Learning.Tests;

/// <summary>
/// Task 0011 L5 real-brain smoke test (FLYBRAIN_REAL=1, gate step real-tests): the reduced protocol of
/// protocol.json "smoke_test" (pilot seeds 1001 and 1002, 6 training trials, learning and zero reward only) runs to the
/// end through the experiment runner and its store; DI(learning) &gt; DI(zero reward) for both seeds, and the zero-reward
/// run leaves the weights bit-identical. Not the official result (that is the full protocol on seeds 1-12).
/// </summary>
public sealed class ConditioningRealBrainTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _store = Path.Combine(Path.GetTempPath(), "flybrain-l5-smoke-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_store))
        {
            Directory.Delete(_store, recursive: true);
        }
    }

    [Fact]
    [Trait("Category", "RealBrain")]
    public async Task SmokeProtocol_CompletesAndLearningBeatsZeroRewardOnBothSeeds()
    {
        if (!RealBrainGate.IsEnabled())
        {
            return;
        }

        var root = RepositoryLocator.FindRoot(AppContext.BaseDirectory);
        var protocol = ConditioningProtocol.Load(ConditioningProtocol.DefaultPath(root));
        var calibration = LearningCalibration.Load(LearningCalibration.DefaultPath(root));
        var options = LearningOptions.Load(LearningOptions.DefaultPath(root));
        using var http = new HttpClient { BaseAddress = BrainServiceClientOptions.FromEnvironment().BaseAddress, Timeout = TimeSpan.FromMinutes(10) };
        var store = new LearningRunStore(_store);
        var experiment = new ConditioningExperiment(new BrainServiceClient(http), calibration, options, protocol, store);

        var infos = await experiment.RunAsync(protocol.SmokeSeeds, protocol.SmokeConditions);

        Assert.Equal(protocol.SmokeSeeds.Count * 2, infos.Count);
        Assert.All(infos, info => Assert.True(info.Completed));
        var parts = new List<string>();
        foreach (var plan in protocol.SmokeSeeds)
        {
            var learning = infos.Single(i => i.Seed == plan.Seed && i.Condition == "learning");
            var zero = infos.Single(i => i.Seed == plan.Seed && i.Condition == "zero_reward");
            Assert.True(zero.WeightsBitIdentical);
            Assert.Equal(0.0, zero.DiscriminationIndex);
            Assert.False(learning.WeightsBitIdentical);
            Assert.True(learning.DiscriminationIndex > zero.DiscriminationIndex, $"seed {plan.Seed}: DI(learning) {learning.DiscriminationIndex} <= DI(zero) {zero.DiscriminationIndex}");

            var (_, trials) = await store.ReadAsync(ConditioningProtocol.StoreModule, learning.RunId);
            var outcome = ConditioningOutcome.FromRecords(trials, plan.OdourA, plan.OdourB)!;
            parts.Add(string.Create(CultureInfo.InvariantCulture,
                $"seed {plan.Seed} ({plan.OdourA} vs {plan.OdourB}, {plan.TrainingOrder}): DI learning {learning.DiscriminationIndex:+0.000;-0.000} vs zero {zero.DiscriminationIndex:0.###}; " +
                $"V(A) {outcome.PreA:+0.00;-0.00} -> {outcome.PostA:+0.00;-0.00}, V(B) {outcome.PreB:+0.00;-0.00} -> {outcome.PostB:+0.00;-0.00}; " +
                $"avoid(A) {outcome.PreAvoidA:0.00} -> {outcome.PostAvoidA:0.00}, approach(A) {outcome.PreApproachA:0.00} -> {outcome.PostApproachA:0.00}; " +
                $"{learning.ActiveSeconds + zero.ActiveSeconds:0} s"));
        }

        var text = string.Join(" | ", parts) + " (smoke test on pilot seeds, not the official result)";
        output.WriteLine(text);
        GateMeasurements.Record("L5 conditioning smoke protocol (2 pilot seeds, 6 training trials, learning vs zero reward)", text);
    }
}
