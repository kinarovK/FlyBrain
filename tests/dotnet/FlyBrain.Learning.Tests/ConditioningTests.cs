using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FlyBrain.Common;
using FlyBrain.Learning.Conditioning;
using Xunit;

namespace FlyBrain.Learning.Tests;

/// <summary>Task 0011 L5: the pre-registered protocol, its schedule and controls, DI, and resumable runs (fake brain).</summary>
public sealed class ConditioningTests : IDisposable
{
    private static readonly string Root = RepositoryLocator.FindRoot(AppContext.BaseDirectory);
    private readonly string _store = Path.Combine(Path.GetTempPath(), "flybrain-l5-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_store))
        {
            Directory.Delete(_store, recursive: true);
        }
    }

    // ---- protocol -------------------------------------------------------------------------------------------------

    [Fact]
    public void Protocol_ParsesTheCommittedFileHashesItsBytesAndMatchesTheRepositoryInputs()
    {
        var path = ConditioningProtocol.DefaultPath(Root);
        var protocol = ConditioningProtocol.Load(path);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path))), protocol.Sha256);
        Assert.Equal("conditioning-v1", protocol.Id);
        Assert.Equal($"conditioning-v1@{protocol.Sha256}", protocol.Tag);
        Assert.Equal(Enumerable.Range(1, 12).Select(i => (long)i), protocol.Seeds.Select(s => s.Seed));
        Assert.Equal(ConditioningConditions.All, protocol.ConditionOrder);
        Assert.Equal((20, 0.01, "unused", 1.0), (protocol.TrainingTrials, protocol.Alpha, protocol.MixedCompartments, protocol.SpikeWeightMillivolts));
        Assert.Equal(["holm", "median", "seeds_positive", "sanity"], protocol.PassCriteria.Select(c => c.Id));
        Assert.Equal([1001L, 1002L], protocol.SmokeSeeds.Select(s => s.Seed));
        Assert.Equal([ConditioningCondition.Learning, ConditioningCondition.ZeroReward], protocol.SmokeConditions);
        Assert.Equal("conditioning-v1-s03-random_perturbation", protocol.RunId(3, ConditioningCondition.RandomPerturbation));

        var calibration = LearningCalibration.Load(LearningCalibration.DefaultPath(Root));
        var options = LearningOptions.Load(LearningOptions.DefaultPath(Root));
        protocol.CheckInputs(calibration, options);
        Assert.All(protocol.Seeds, seed =>
        {
            Assert.Empty(seed.Validate(calibration));
            Assert.Equal(calibration.Jaccard(seed.OdourA, seed.OdourB), seed.KcJaccard, 9);
            Assert.True(seed.PreRegistered);
        });
        Assert.Contains("mixed_compartments", Assert.Throws<LearningFingerprintMismatchException>(() =>
            protocol.CheckInputs(calibration, options with { MixedCompartments = MixedCompartmentPolicy.MeasuredShares })).Fields);
    }

    [Fact]
    public void Protocol_RefusesInvalidDrawsAndOtherFormats()
    {
        var fake = new FakeLearningBrainClient();
        var json = JsonNode.Parse(fake.ConditioningProtocolJson())!;
        json["seeds"]![0]!["training_order"] = "AAAB";
        Assert.Contains("equally many A and B", Assert.Throws<FormatException>(() => Parse(json)).Message);

        json = JsonNode.Parse(fake.ConditioningProtocolJson())!;
        json["seeds"]![0]!["shuffled_rewarded_trials"] = new JsonArray(0, 0);
        Assert.Contains("distinct", Assert.Throws<FormatException>(() => Parse(json)).Message);

        json = JsonNode.Parse(fake.ConditioningProtocolJson())!;
        json["format"] = "something-else";
        Assert.Throws<FormatException>(() => Parse(json));
        Assert.Contains("odour-99 is not a calibrated odour", string.Join(";", (Plan(fake) with { OdourB = "odour-99" }).Validate(fake.Calibration)));
    }

    // ---- schedule and controls ------------------------------------------------------------------------------------

    [Fact]
    public void Schedule_GivesEachConditionItsRewards()
    {
        var fake = new FakeLearningBrainClient();
        var plan = Plan(fake);
        string Rewards(ConditioningCondition condition) => string.Concat(ConditioningSchedule.Build(plan, condition)
            .Where(s => s.Phase == ConditioningStep.TrainingPhase).Select(s => s.Kind == ConditioningStepKind.Perturb ? "P" : s.Reward switch { 1.0 => "+", 0.0 => "0", null => "-", _ => "?" }));

        // Training order ABBA AB (plan below); shuffled-reward trials 1, 2, 5.
        Assert.Equal("+00++0", Rewards(ConditioningCondition.Learning));
        Assert.Equal("0++00+", Rewards(ConditioningCondition.ShuffledReward));
        Assert.Equal("000000", Rewards(ConditioningCondition.ZeroReward));
        Assert.Equal("------", Rewards(ConditioningCondition.PlasticityOff));
        Assert.Equal("P", Rewards(ConditioningCondition.RandomPerturbation));
        Assert.All(ConditioningConditions.All, condition =>
        {
            var steps = ConditioningSchedule.Build(plan, condition);
            Assert.Equal([("pre", 'A'), ("pre", 'B')], steps.Take(2).Select(s => (s.Phase, s.Role)));
            Assert.Equal([("post", 'A'), ("post", 'B')], steps.TakeLast(2).Select(s => (s.Phase, s.Role)));
            Assert.All(steps.Where(s => s.Phase != ConditioningStep.TrainingPhase), s => Assert.Null(s.Reward)); // tests are never rewarded
            Assert.Equal(Enumerable.Range(0, steps.Count), steps.Select(s => s.Index));
        });

        // The shuffled control rewards as many trials as learning does.
        Assert.Equal(ConditioningSchedule.Build(plan, ConditioningCondition.Learning).Count(s => s.Reward == 1.0),
            ConditioningSchedule.Build(plan, ConditioningCondition.ShuffledReward).Count(s => s.Reward == 1.0));
    }

    [Fact]
    public void CustomPlans_AreSeededBalancedAndMarkedAsNotPreRegistered()
    {
        var fake = new FakeLearningBrainClient();
        var first = ConditioningSeedPlan.Custom(77, "odour-02", "3", 10, fake.Calibration);
        var again = ConditioningSeedPlan.Custom(77, "odour-02", "odour-03", 10, fake.Calibration);
        Assert.Equal((first.TrainingOrder, first.PerturbationSeed), (again.TrainingOrder, again.PerturbationSeed));
        Assert.Equal(first.ShuffledRewardedTrials, again.ShuffledRewardedTrials);
        Assert.NotEqual(first.TrainingOrder, ConditioningSeedPlan.Custom(78, "odour-02", "odour-03", 10, fake.Calibration).TrainingOrder);
        Assert.Empty(first.Validate(fake.Calibration));
        Assert.False(first.PreRegistered);
        Assert.Equal(("odour-02", "odour-03", 20), (first.OdourA, first.OdourB, first.TrainingTrials));
    }

    [Fact]
    public void SplitMix64_MatchesTheReferenceSequence()
    {
        var rng = new SplitMix64(0);
        Assert.Equal(0xE220A8397B1DCDAFUL, rng.Next());
        Assert.Equal(0x6E789E6AA1B965F4UL, rng.Next());
        var items = Enumerable.Range(0, 50).ToArray();
        new SplitMix64(5).Shuffle(items);
        Assert.Equal(Enumerable.Range(0, 50), items.Order());
        Assert.NotEqual(Enumerable.Range(0, 50), items);
    }

    [Fact]
    public void Perturbation_MatchesTheLearningRunsTotalChangeWithinBoundsAndIsSeeded()
    {
        var random = new Random(3);
        var w0 = Enumerable.Range(0, 5000).Select(_ => (float)(0.2 + random.NextDouble())).ToArray();
        var learned = (float[])w0.Clone();
        for (var i = 0; i < 300; i++)
        {
            learned[i * 7] = w0[i * 7] * (float)(0.5 + (0.4 * random.NextDouble())); // 300 depressed pairs
        }

        var perturbation = WeightPerturbation.Build(w0, learned, 42);
        Assert.Equal(300, perturbation.LearningPairsDepressed);
        Assert.True(perturbation.TargetSumAbsDw > 10);
        Assert.Equal(perturbation.TargetSumAbsDw, perturbation.RealizedSumAbsDw, perturbation.TargetSumAbsDw * 1e-5);
        Assert.InRange(perturbation.PairsDepressed, 200, 400); // same fraction distribution, random pairs
        Assert.Equal(Enumerable.Range(0, w0.Length).Count(i => perturbation.Weights[i] < w0[i]), perturbation.PairsDepressed); // changed pairs, not walk steps
        Assert.All(Enumerable.Range(0, w0.Length), i => Assert.InRange(perturbation.Weights[i], 0f, w0[i]));
        var changed = Enumerable.Range(0, w0.Length).Where(i => perturbation.Weights[i] < w0[i]).ToArray();
        Assert.True(changed.Count(i => i % 7 == 0 && i < 2100) < changed.Length / 2); // not the learned pairs

        Assert.Equal(perturbation.Weights, WeightPerturbation.Build(w0, learned, 42).Weights);
        Assert.NotEqual(perturbation.Weights, WeightPerturbation.Build(w0, learned, 43).Weights);
        Assert.Equal(0, WeightPerturbation.Build(w0, w0, 42).PairsDepressed);
        Assert.Throws<ArgumentException>(() => WeightPerturbation.Build(w0, w0.Select(w => w * 2).ToArray(), 1));
    }

    [Fact]
    public void DiscriminationIndex_IsTheSpecDifferenceOfPostMinusPreChanges()
    {
        LearningTrialRecord Record(string phase, string odour, double approach, double avoid) => new()
        {
            TrialIndex = 0, OdourId = odour, Phase = phase, Approach = approach, Avoid = avoid, Valence = approach - avoid,
            ApproachSpikes = 0, AvoidSpikes = 0, Compartments = [], Utc = DateTimeOffset.UnixEpoch,
        };
        var records = new[]
        {
            Record("pre", "a", 2, 4), Record("pre", "b", 3, 5), Record("training", "a", 0, 0), Record("post", "a", 1.5, 1), Record("post", "b", 3, 5.5),
        };
        var outcome = ConditioningOutcome.FromRecords(records, "a", "b")!;
        Assert.Equal((-2.0, 0.5, -2.0, -2.5), (outcome.PreA, outcome.PostA, outcome.PreB, outcome.PostB));
        Assert.Equal((0.5 - -2.0) - (-2.5 - -2.0), outcome.DiscriminationIndex, 12); // 3.0
        Assert.Equal(3.0 / (4 + 1e-9), outcome.NormalisedIndex, 12);
        Assert.Equal((-0.5, -3.0), (outcome.PostApproachA - outcome.PreApproachA, outcome.PostAvoidA - outcome.PreAvoidA));
        Assert.Null(ConditioningOutcome.FromRecords(records.Take(4), "a", "b"));
    }

    // ---- runs -----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Learning_RewardsAOnlyAndRaisesVForA_ZeroRewardAndPlasticityOffLeaveEverythingIdentical()
    {
        var fake = new FakeLearningBrainClient();
        var plan = Plan(fake);

        await using (var learning = await ConditioningRun.OpenAsync(Request(fake, plan, ConditioningCondition.Learning)))
        {
            var outcome = await learning.RunAsync();
            Assert.Equal([1.0, 0.0, 0.0, 1.0, 1.0, 0.0], fake.Rewards);
            Assert.True(outcome.PostA > outcome.PreA);
            Assert.Equal(outcome.PreB, outcome.PostB);
            Assert.True(outcome.DiscriminationIndex > 0);
            Assert.True(outcome.PostAvoidA < outcome.PreAvoidA);
            Assert.Equal((10, 6, false, true), (learning.Records.Count, learning.Info.RewardCalls, learning.Info.WeightsBitIdentical, learning.Info.Completed));
        }

        fake.Rewards.Clear();
        await using (var zero = await ConditioningRun.OpenAsync(Request(fake, plan, ConditioningCondition.ZeroReward)))
        {
            var outcome = await zero.RunAsync();
            Assert.Equal(Enumerable.Repeat(0.0, 6), fake.Rewards);
            Assert.Equal(0.0, outcome.DiscriminationIndex);
            Assert.True(zero.Info.WeightsBitIdentical);
            Assert.Equal(zero.Info.InitialWeightsSha256, zero.Info.FinalWeightsSha256);
            Assert.All(zero.Records.Where(r => r.Reward is not null), r => Assert.Equal(zero.Info.InitialWeightsSha256, r.WeightsSha256));
        }

        fake.Rewards.Clear();
        var created = fake.SessionsCreated;
        await using (var off = await ConditioningRun.OpenAsync(Request(fake, plan, ConditioningCondition.PlasticityOff)))
        {
            Assert.False(fake.IsPlastic(off.Session!.SessionId));
            Assert.Null(fake.LastCreate!.Plasticity);
            var outcome = await off.RunAsync();
            Assert.Empty(fake.Rewards);
            Assert.Equal(0.0, outcome.DiscriminationIndex);
            Assert.Equal((false, (bool?)null, 0), (off.Info.Plastic, off.Info.WeightsBitIdentical, off.Info.RewardCalls));
            await Assert.ThrowsAsync<InvalidOperationException>(() => off.Session!.RewardAsync(1.0));
        }

        Assert.Equal(created + 1, fake.SessionsCreated);
        Assert.Equal(3, fake.DeletedSessions.Count); // every run deletes its session
    }

    [Fact]
    public async Task ShuffledReward_RewardsTheListedTrials()
    {
        var fake = new FakeLearningBrainClient();
        var plan = Plan(fake);
        await using var run = await ConditioningRun.OpenAsync(Request(fake, plan, ConditioningCondition.ShuffledReward));
        await run.RunAsync();
        Assert.Equal([0.0, 1.0, 1.0, 0.0, 0.0, 1.0], fake.Rewards);
        var rewarded = run.Records.Where(r => r.Reward == 1.0).Select(r => r.OdourId).ToArray();
        Assert.Equal([plan.OdourB, plan.OdourB, plan.OdourB], rewarded); // order ABBAAB: trials 1, 2, 5 are B
    }

    [Fact]
    public async Task Perturbation_ImportsRandomPairsWithTheLearningRunsTotalChange()
    {
        var fake = new FakeLearningBrainClient();
        var plan = Plan(fake);
        var store = new LearningRunStore(_store);
        var protocolId = "test-v1";
        await using (var learning = await ConditioningRun.OpenAsync(Request(fake, plan, ConditioningCondition.Learning) with { Store = store, ProtocolId = protocolId }))
        {
            await learning.RunAsync();
        }

        var learningId = ConditioningProtocol.RunId(protocolId, plan.Seed, ConditioningCondition.Learning);
        var learned = await store.ReadWeightsAsync(ConditioningProtocol.StoreModule, learningId);
        var request = Request(fake, plan, ConditioningCondition.RandomPerturbation) with
        {
            ProtocolId = protocolId, Store = store,
            LearnedWeights = async ct => (learningId, await store.ReadWeightsAsync(ConditioningProtocol.StoreModule, learningId, ct)),
        };
        await using var run = await ConditioningRun.OpenAsync(request);
        Assert.Equal(["pre", "pre", "training", "post", "post"], run.Steps.Select(s => s.Phase));
        await run.RunAsync();

        var info = run.Info.Perturbation!;
        var w0 = Enumerable.Repeat(1f, learned.PairCount).ToArray();
        var target = w0.Zip(learned.DecodeWeights(), (a, b) => (double)a - b).Sum();
        Assert.Equal(target, info.TargetSumAbsDw, 9);
        Assert.Equal(info.TargetSumAbsDw, info.RealizedSumAbsDw, 1e-5);
        Assert.Equal((learningId, learned.WeightsSha256, plan.PerturbationSeed), (info.LearningRunId, info.LearningWeightsSha256, info.PerturbationSeed));
        Assert.Equal(info.WeightsSha256, run.Info.FinalWeightsSha256);
        Assert.Contains("import", fake.Calls);
        Assert.DoesNotContain(run.Records, r => r.Reward is not null);
        Assert.NotNull(run.Outcome);

        // Without the learning run the control cannot start.
        Assert.Throws<ArgumentException>(() => ConditioningRun.OpenAsync(Request(fake, plan, ConditioningCondition.RandomPerturbation)).GetAwaiter().GetResult());
    }

    [Fact]
    public async Task StoredRuns_ResumeAtTheNextStep_ReadBackWithoutASession_AndRefuseAnotherProtocol()
    {
        var fake = new FakeLearningBrainClient();
        var plan = Plan(fake);
        var store = new LearningRunStore(_store);
        IReadOnlyList<LearningTrialRecord> reference;
        await using (var uninterrupted = await ConditioningRun.OpenAsync(Request(fake, plan, ConditioningCondition.Learning)))
        {
            await uninterrupted.RunAsync();
            reference = uninterrupted.Records;
        }

        var request = Request(fake, plan, ConditioningCondition.Learning) with { Store = store };
        await using (var first = await ConditioningRun.OpenAsync(request))
        {
            for (var i = 0; i < 5; i++)
            {
                await first.StepAsync();
            }
        }

        var directory = store.RunDirectory(ConditioningProtocol.StoreModule, "proto-s07-learning");
        Assert.True(File.Exists(Path.Combine(directory, ConditioningRunInfo.FileName)));
        await using (var resumed = await ConditioningRun.OpenAsync(request))
        {
            Assert.Equal(5, resumed.NextStepIndex);
            Assert.Contains("import", fake.Calls); // the checkpointed weights were restored
            await resumed.RunAsync();
            Assert.Equal(reference.Select(r => (r.OdourId, r.Phase, r.Valence, r.Reward)), resumed.Records.Select(r => (r.OdourId, r.Phase, r.Valence, r.Reward)));
            Assert.True(resumed.Info.ActiveSeconds > 0);
        }

        var sessions = fake.SessionsCreated;
        await using (var done = await ConditioningRun.OpenAsync(request))
        {
            Assert.True(done.IsComplete);
            Assert.Null(done.Session);
            Assert.Equal(sessions, fake.SessionsCreated);
            Assert.Equal(reference.Count, done.Records.Count);
            Assert.Equal(done.Outcome!.DiscriminationIndex, done.Info.DiscriminationIndex);
        }

        var other = request with { ProtocolSha256 = new string('e', 64) };
        Assert.Contains("protocol", (await Assert.ThrowsAsync<LearningFingerprintMismatchException>(() => ConditioningRun.OpenAsync(other))).Fields);
    }

    [Fact]
    public async Task Experiment_RunsEverySeedAndConditionInProtocolOrderAndSkipsCompletedRuns()
    {
        var fake = new FakeLearningBrainClient();
        var protocol = ConditioningProtocol.Parse(Encoding.UTF8.GetBytes(fake.ConditioningProtocolJson()), "test-protocol.json");
        var store = new LearningRunStore(_store);
        var experiment = new ConditioningExperiment(fake, fake.Calibration, new LearningOptions(), protocol, store);
        var messages = new List<string>();
        var infos = await experiment.RunAsync(protocol.Seeds, ConditioningConditions.All.Reverse(), new SyncProgress(messages));

        Assert.Equal(protocol.Seeds.Count * 5, infos.Count);
        Assert.Equal(ConditioningConditions.All.Select(c => c.Id()), infos.Take(5).Select(i => i.Condition)); // learning first
        Assert.All(infos, info => Assert.True(info.Completed));
        Assert.All(infos.Where(i => i.Condition is "zero_reward" or "plasticity_off"), info => Assert.Equal(0.0, info.DiscriminationIndex));
        Assert.All(infos.Where(i => i.Condition == "learning"), info => Assert.True(info.DiscriminationIndex > 0));
        foreach (var info in infos)
        {
            var directory = store.RunDirectory("conditioning", info.RunId);
            Assert.All(new[] { "metadata.json", "trials.jsonl", "conditioning.json" }, file => Assert.True(File.Exists(Path.Combine(directory, file)), file));
            Assert.Equal(info.Plastic, File.Exists(Path.Combine(directory, "weights.json")));
        }

        var sessions = fake.SessionsCreated;
        await experiment.RunAsync(protocol.Seeds, ConditioningConditions.All);
        Assert.Equal(sessions, fake.SessionsCreated); // everything was complete

        Assert.Throws<LearningFingerprintMismatchException>(() =>
            new ConditioningExperiment(fake, fake.Calibration, new LearningOptions { MixedCompartments = MixedCompartmentPolicy.MeasuredShares }, protocol, store)
                .RunAsync(protocol.Seeds, ConditioningConditions.All).GetAwaiter().GetResult());
    }

    // ---- helpers --------------------------------------------------------------------------------------------------

    internal static ConditioningSeedPlan Plan(FakeLearningBrainClient fake) =>
        new(7, "odour-02", "odour-05", fake.Calibration.Jaccard("odour-02", "odour-05"), "ABBAAB", [1, 2, 5], 1234);

    internal static ConditioningRunRequest Request(FakeLearningBrainClient fake, ConditioningSeedPlan plan, ConditioningCondition condition) => new()
    {
        Client = fake, Calibration = fake.Calibration, Options = new LearningOptions(), Plan = plan, Condition = condition,
        ProtocolId = "proto", ProtocolSha256 = new string('f', 64),
    };

    private static ConditioningProtocol Parse(JsonNode json) => ConditioningProtocol.Parse(Encoding.UTF8.GetBytes(json.ToJsonString()), "test.json");

    private sealed class SyncProgress(List<string> messages) : IProgress<string>
    {
        public void Report(string value) => messages.Add(value);
    }
}
