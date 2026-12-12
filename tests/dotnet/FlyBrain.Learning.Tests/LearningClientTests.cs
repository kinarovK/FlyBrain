using System.Text;
using System.Text.Json;
using FlyBrain.BrainClient;
using FlyBrain.Common;
using FlyBrain.Visualization.Recording;
using Xunit;

namespace FlyBrain.Learning.Tests;

/// <summary>Task 0011 L4: the learning client against a fake plastic brain (no service needed).</summary>
public sealed class LearningClientTests : IDisposable
{
    private readonly string _store = Path.Combine(Path.GetTempPath(), "flybrain-learning-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_store))
        {
            Directory.Delete(_store, recursive: true);
        }
    }

    // ---- calibration ----------------------------------------------------------------------------------------------

    [Fact]
    public void Calibration_LoadsTheRepositoryArtifactWithFingerprintAndTraderStates()
    {
        var path = LearningCalibration.DefaultPath(RepositoryLocator.FindRoot(AppContext.BaseDirectory));
        var calibration = LearningCalibration.Load(path);

        Assert.Equal(16, calibration.Odours.Count);
        Assert.Equal((800, 500), (calibration.DriveSteps, calibration.SettleSteps));
        Assert.Equal(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path))), calibration.Sha256);
        Assert.Equal(64, calibration.DomainFingerprint.Length);
        Assert.Equal(15, calibration.TraderStates.Count);
        Assert.Equal(Enumerable.Range(0, 15), calibration.TraderStates.Select(s => s.StateIndex));
        Assert.Equal("odour-01", calibration.OdourForTraderState(0, 0).OdourId); // state 0 = (strong down, down) -> rank 1
        Assert.Equal(calibration.TraderStates[14].OdourId, calibration.OdourForTraderState(4, 2).OdourId);
        var (a, b) = calibration.LowestOverlapPair();
        Assert.Equal(("odour-08", "odour-11"), (a.OdourId, b.OdourId)); // KC Jaccard 0.009 (learning spec 9.5)
        Assert.True(calibration.Jaccard(a.OdourId, b.OdourId) < 0.01);
        Assert.All(calibration.Odours, o => Assert.Equal(40.0, o.AmplitudeMillivoltsPerMs));
    }

    [Fact]
    public void Calibration_RefusesFailedOrIncompleteArtifacts()
    {
        var fake = new FakeLearningBrainClient();
        Assert.Throws<LearningCalibrationException>(() => LearningCalibration.Parse(Encoding.UTF8.GetBytes(fake.CalibrationJson(result: "targets_not_met")), "x"));
        Assert.Throws<LearningCalibrationException>(() => LearningCalibration.Parse(Encoding.UTF8.GetBytes(fake.CalibrationJson(odours: 14, states: 14)), "x"));
        Assert.Throws<LearningCalibrationException>(() => LearningCalibration.Parse(Encoding.UTF8.GetBytes(fake.CalibrationJson(states: 14)), "x"));
        Assert.Throws<KeyNotFoundException>(() => fake.Calibration.Odour("odour-99"));
        Assert.Equal("odour-05", fake.Calibration.Odour("5").OdourId);
    }

    // ---- valence maths --------------------------------------------------------------------------------------------

    [Fact]
    public async Task Readout_GroupsPamAsAvoidPpl1AsApproach_MixedUnusedByDefaultOrByMeasuredShares()
    {
        var fake = new FakeLearningBrainClient();
        var domain = await fake.GetMushroomBodyDomainAsync();
        var readout = new ValenceReadout(domain.Compartments, new LearningOptions { SpikeWeightMillivolts = 2.0, MixedCompartments = MixedCompartmentPolicy.MeasuredShares });

        // Readout order: MBON01 (PAM, 2), MBON11 (PPL1, 2), MBON22 (mixed 0.38/0), MBON33 (mixed 0.43/0.57).
        int[] spikes = [10, 6, 3, 5, 4, 7];
        double[] deltas = [0.5, 0.5, 1.0, 1.0, 0.0, -1.0];
        var response = readout.Evaluate(spikes, deltas);

        double[] score = [20.5, 12.5, 7.0, 11.0, 8.0, 13.0];
        var avoid = (score[0] + score[1] + (0.38 * score[4]) + (0.43 * score[5])) / (2 + 0.38 + 0.43);
        var approach = (score[2] + score[3] + (0.57 * score[5])) / (2 + 0.57);
        Assert.Equal(avoid, response.Avoid, 12);
        Assert.Equal(approach, response.Approach, 12);
        Assert.Equal(approach - avoid, response.Valence, 12);
        Assert.Equal((10 + 6 + 4 + 7, 3 + 5 + 7), (response.AvoidSpikes, response.ApproachSpikes));
        Assert.Equal([("MBON01", 16.5), ("MBON11", 9.0), ("MBON22", 8.0), ("MBON33", 13.0)], response.Compartments.Select(c => (c.Compartment, c.Score)));
        Assert.Equal(0.5, response.Compartments[0].MeanMembraneDeltaMillivolts, 12);

        Assert.Equal(MixedCompartmentPolicy.Unused, new LearningOptions().MixedCompartments); // decision 15
        var unused = new ValenceReadout(domain.Compartments, new LearningOptions { SpikeWeightMillivolts = 2.0 }).Evaluate(spikes, deltas);
        Assert.Equal((score[0] + score[1]) / 2, unused.Avoid, 12);
        Assert.Equal((score[2] + score[3]) / 2, unused.Approach, 12);
        Assert.Throws<ArgumentException>(() => readout.Evaluate([1], [1.0]));
    }

    [Fact]
    public void Options_LoadTheRepositoryConfig()
    {
        var options = LearningOptions.Load(LearningOptions.DefaultPath(RepositoryLocator.FindRoot(AppContext.BaseDirectory)));
        Assert.Equal((1.0, MixedCompartmentPolicy.Unused, 10), (options.SpikeWeightMillivolts, options.MixedCompartments, options.RecordEverySteps));
    }

    // ---- session --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Open_CreatesAPlasticMushroomBodySessionAndReadsTheBaselineOnce()
    {
        var fake = new FakeLearningBrainClient();
        await using var session = await LearningSession.OpenAsync(fake, fake.Calibration);

        Assert.Equal((BrainExecutionMode.MushroomBody, BrainTransmitterMode.Transmitter, true), (fake.LastCreate!.ExecutionMode, fake.LastCreate.TransmitterMode, fake.LastCreate.Plasticity));
        Assert.Equal(fake.SessionId, session.SessionId);
        Assert.Equal(fake.AllMbons, session.Readout.MbonRootIds);
        Assert.Equal(fake.Calibration.Sha256, session.Identity.CalibrationFingerprint);
        Assert.Single(fake.Readouts);
        Assert.Equal("mushroom_body", session.Domain);
    }

    [Fact]
    public async Task Open_RefusesAServiceWithAnotherDomainOrCalibrationAndDeletesTheSession()
    {
        var fake = new FakeLearningBrainClient { CalibrationFingerprint = new string('e', 64) };
        var refused = await Assert.ThrowsAsync<LearningFingerprintMismatchException>(() => LearningSession.OpenAsync(fake, fake.Calibration));
        Assert.Equal(["calibration_fingerprint"], refused.Fields);
        Assert.Equal([fake.SessionId!], fake.DeletedSessions);

        fake = new FakeLearningBrainClient { DomainFingerprint = new string('f', 64) };
        Assert.Equal(["domain_fingerprint"], (await Assert.ThrowsAsync<LearningFingerprintMismatchException>(() => LearningSession.OpenAsync(fake, fake.Calibration))).Fields);

        fake = new FakeLearningBrainClient { CreatesFrozenSessions = true };
        await Assert.ThrowsAsync<InvalidOperationException>(() => LearningSession.OpenAsync(fake, fake.Calibration));
        Assert.Single(fake.DeletedSessions);
    }

    [Fact]
    public async Task Trial_ResetsKeepingWeightsDrivesTheCalibratedOdourAndReadsAllMbonsInOneBatch()
    {
        var fake = new FakeLearningBrainClient { MaxStepsPerRequest = 300 };
        await using var session = await LearningSession.OpenAsync(fake, fake.Calibration);
        fake.Calls.Clear();
        fake.StepRequests.Clear();

        var trial = await session.TrialAsync("odour-03");

        Assert.Equal(["reset", "step", "step", "step", "step", "step", "readout"], fake.Calls); // 800 = 300+300+200 drive, 500 = 300+200 settle
        Assert.Equal([(fake.SessionId!, false)], fake.Resets);
        var odour = fake.Calibration.Odour("odour-03");
        var drive = fake.StepRequests.Take(3).ToArray();
        Assert.Equal(800, drive.Sum(r => r.Steps));
        Assert.All(drive, r => Assert.Equal(odour.PnRootIds.Select(root => (root, 40.0)), r.Stimulus!.Select(s => (s.RootId, s.Amplitude))));
        Assert.Equal(500, fake.StepRequests.Skip(3).Sum(r => r.Steps));
        Assert.All(fake.StepRequests.Skip(3), r => Assert.Empty(r.Stimulus!));
        Assert.All(fake.StepRequests, r => Assert.Null(r.Record)); // no recording unless asked
        Assert.Equal(fake.AllMbons, fake.Readouts[^1]);
        Assert.Equal(("odour-03", 0), (trial.OdourId, trial.TrialIndex));
        Assert.Equal((20, 20), (trial.Response.AvoidSpikes, trial.Response.ApproachSpikes)); // fake: 10 spikes per MBON at w0; mixed MBONs unused (decision 15)
        Assert.Equal(0.5 + 10.0, trial.Response.Avoid, 12); // membrane +0.5 mV, 10 spikes x 1 mV
        Assert.Equal(0.0, trial.Valence, 12);
        Assert.Equal(1, session.TrialCount);
    }

    [Fact]
    public async Task Reward_IsPassedThroughAndOnlyRewardedTrialsChangeTheWeights()
    {
        var fake = new FakeLearningBrainClient();
        await using var session = await LearningSession.OpenAsync(fake, fake.Calibration);
        var first = await session.TrialAsync("odour-01");
        var zero = await session.RewardAsync(0.0);
        await session.TrialAsync("odour-02");
        var before = (await session.SnapshotAsync()).WeightsSha256;
        var rewarded = await session.RewardAsync(1.0);
        await session.TrialAsync("odour-01");
        var punished = await session.RewardAsync(-1.0);

        Assert.Equal([0.0, 1.0, -1.0], fake.Rewards);
        Assert.Equal(before, zero.WeightsSha256); // reward 0 leaves the weights bit-identical
        Assert.NotEqual(before, rewarded.WeightsSha256);
        Assert.Equal(0.9, fake.Weight("odour-02", "MBON01"), 12);
        Assert.Equal(1.0, fake.Weight("odour-01", "MBON01"), 12);
        Assert.Equal(0.9, fake.Weight("odour-01", "MBON11"), 12);
        Assert.Equal((3, 3), (session.RewardCount, punished.RewardCount));
        Assert.Equal(0.0, first.Valence, 12);
        await Assert.ThrowsAsync<InvalidRewardException>(() => session.RewardAsync(2.0));

        // After rewards of odour-02, its avoid response falls and V rises; odour-01's PPL1 punishment lowers V.
        var trained = await session.TrialAsync("odour-02");
        var punishedTrial = await session.TrialAsync("odour-01");
        Assert.True(trained.Response.Avoid < first.Response.Avoid && trained.Valence > 0);
        Assert.True(punishedTrial.Valence < 0);
    }

    [Fact]
    public async Task SnapshotRestoreAndResetWeights_RoundTripAndRefuseForeignWeights()
    {
        var fake = new FakeLearningBrainClient();
        await using var session = await LearningSession.OpenAsync(fake, fake.Calibration);
        await session.TrialAsync("odour-04");
        await session.RewardAsync(1.0);
        var snapshot = await session.SnapshotAsync();
        Assert.Equal(1, snapshot.RewardCount);

        await session.ResetWeightsAsync();
        Assert.Equal(1.0, fake.Weight("odour-04", "MBON01"));
        Assert.Equal(0, session.RewardCount);
        await session.RestoreAsync(snapshot);
        Assert.Equal(0.9, fake.Weight("odour-04", "MBON01"), 6);
        Assert.Equal(snapshot.WeightsSha256, (await session.SnapshotAsync()).WeightsSha256);

        var foreign = JsonSerializer.Deserialize<PlasticWeights>(JsonSerializer.Serialize(snapshot).Replace(snapshot.DomainFingerprint, new string('9', 64)))!;
        var calls = fake.Calls.Count;
        Assert.Equal(["domain_fingerprint"], (await Assert.ThrowsAsync<LearningFingerprintMismatchException>(() => session.RestoreAsync(foreign))).Fields);
        Assert.Equal(calls, fake.Calls.Count); // refused before the service is asked
    }

    [Fact]
    public async Task Dispose_DeletesTheSessionOnce()
    {
        var fake = new FakeLearningBrainClient();
        var session = await LearningSession.OpenAsync(fake, fake.Calibration);
        await session.DisposeAsync();
        await session.DisposeAsync();
        Assert.Equal([fake.SessionId!], fake.DeletedSessions);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => session.TrialAsync("odour-01"));
    }

    // ---- recording hook -------------------------------------------------------------------------------------------

    [Fact]
    public async Task RecordingHook_DeliversDriveAndSettleSegmentsWithoutChangingTheResult()
    {
        var plain = new FakeLearningBrainClient();
        await using var reference = await LearningSession.OpenAsync(plain, plain.Calibration);
        var expected = await reference.TrialAsync("odour-02");

        var fake = new FakeLearningBrainClient();
        var recorder = new RecordedRunBuilder();
        await using var session = await LearningSession.OpenAsync(fake, fake.Calibration, recorder: recorder);
        var recorded = await session.TrialAsync("odour-02");

        Assert.Equal(expected.Response.MbonSpikes, recorded.Response.MbonSpikes);
        Assert.Equal(expected.Valence, recorded.Valence);
        Assert.Equal(["drive odour-02", "settle"], recorder.Segments.Select(s => s.Label));
        Assert.Equal((80, 50), (recorder.Segments[0].Frames.Count, recorder.Segments[1].Frames.Count)); // every 10 steps
        Assert.All(fake.StepRequests, r => Assert.Equal(10, r.Record!.EverySteps));
        Assert.Null(session.LatestRun); // BRAIN VIEW publishing is separate (IsRecordingEnabled)
    }

    [Fact]
    public async Task BrainViewSource_PublishesTheTrialRunWithTheLearningOverlay()
    {
        var fake = new FakeLearningBrainClient();
        await using var session = await LearningSession.OpenAsync(fake, fake.Calibration);
        RecordedRun? published = null;
        session.RecordedRunAvailable += (_, run) => published = run;
        await session.TrialAsync("odour-05");
        await session.RewardAsync(1.0);
        Assert.Null(published);

        session.IsRecordingEnabled = true;
        var trial = await session.TrialAsync("odour-05");

        Assert.NotNull(published);
        Assert.Same(published, session.LatestRun);
        Assert.Equal(("mushroom_body", "drive odour-05 settle"), (published!.Domain, published.Labels));
        Assert.Equal(fake.Calibration.Odour("odour-05").PnRootIds, published.Roles.InputRoots);
        Assert.Equal(fake.AllMbons, published.Roles.ReadoutRoots);
        var overlay = published.Learning!;
        Assert.True(overlay.Plastic);
        Assert.Equal((trial.Response.Approach, trial.Response.Avoid, trial.Valence), (overlay.Approach, overlay.Avoid, overlay.Valence));
        var pam = overlay.Compartments.Single(c => c.Compartment == "MBON01");
        Assert.Equal(("PAM", 0.9), (pam.Label, Math.Round(pam.MinRatio, 6)));
        Assert.Equal(1.0, overlay.TintStrength(pam)); // the most depressed compartment
        Assert.Equal(0.0, overlay.TintStrength(overlay.Compartments.Single(c => c.Compartment == "MBON11")));
        Assert.Equal(fake.AllMbons.Take(2), pam.MbonRootIds);
    }

    // ---- run store ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Store_WritesMetadataWeightsAndTrialsAndResumesIntoANewSession()
    {
        var fake = new FakeLearningBrainClient();
        var store = new LearningRunStore(_store);
        LearningRun run;
        string weightsSha;
        await using (var session = await LearningSession.OpenAsync(fake, fake.Calibration))
        {
            run = await store.CreateAsync("conditioning", "seed-0001", "smoke-ab-v1", 1, session);
            for (var i = 0; i < 2; i++)
            {
                var a = await session.TrialAsync("odour-01");
                await run.RecordTrialAsync(a, "training", await session.RewardAsync(1.0));
                var b = await session.TrialAsync("odour-04");
                await run.RecordTrialAsync(b, "training", await session.RewardAsync(0.0));
            }

            var checkpoint = await run.CheckpointAsync(session);
            weightsSha = checkpoint.WeightsSha256;
            await run.RecordTrialAsync(await session.TrialAsync("odour-01"), "after-checkpoint"); // not saved: dropped on resume
        }

        var directory = Path.Combine(_store, "conditioning", "seed-0001");
        Assert.Equal(directory, run.Directory);
        Assert.True(File.Exists(Path.Combine(directory, "weights.json")));
        using (var metadata = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(directory, "metadata.json"))))
        {
            var root = metadata.RootElement;
            Assert.Equal(("flybrain-learning-run", "smoke-ab-v1", 1L, 4, 4), (root.GetProperty("format").GetString(), root.GetProperty("protocol").GetString(), root.GetProperty("seed").GetInt64(), root.GetProperty("trial_count").GetInt32(), root.GetProperty("reward_count").GetInt32()));
            Assert.Equal(fake.Calibration.Sha256, root.GetProperty("calibration_fingerprint").GetString());
            Assert.Equal(fake.DomainFingerprint, root.GetProperty("domain_fingerprint").GetString());
            Assert.Equal(new string('c', 64), root.GetProperty("plasticity_config_sha256").GetString());
            Assert.Equal(0.05, root.GetProperty("parameters").GetProperty("eta").GetDouble());
            Assert.Equal("unused", root.GetProperty("mixed_compartments").GetString());
            Assert.True(root.GetProperty("updated_utc").GetDateTimeOffset() >= root.GetProperty("created_utc").GetDateTimeOffset());
        }

        var lines = File.ReadAllLines(Path.Combine(directory, "trials.jsonl"));
        Assert.Equal(5, lines.Length);
        using (var line = JsonDocument.Parse(lines[0]))
        {
            Assert.Equal(("odour-01", 1.0, "training"), (line.RootElement.GetProperty("odour_id").GetString(), line.RootElement.GetProperty("reward").GetDouble(), line.RootElement.GetProperty("phase").GetString()));
            Assert.True(line.RootElement.GetProperty("compartments").TryGetProperty("MBON01", out _));
        }

        // Resume in a fresh session: the weights come back exactly; later trial lines are dropped.
        await using var resumed = await LearningSession.OpenAsync(fake, fake.Calibration);
        Assert.Equal(1.0, fake.Weight("odour-01", "MBON01"));
        var reopened = await store.ResumeAsync("conditioning", "seed-0001", resumed, "smoke-ab-v1", 1);
        Assert.Equal(weightsSha, (await resumed.SnapshotAsync()).WeightsSha256);
        Assert.Equal(4, reopened.Trials.Count);
        Assert.Equal(4, File.ReadAllLines(Path.Combine(directory, "trials.jsonl")).Length);
        Assert.Equal(4, resumed.RewardCount);
        Assert.Equal(["odour-01", "odour-04"], reopened.Curve().Series.Select(s => s.OdourId));

        await Assert.ThrowsAsync<IOException>(() => store.CreateAsync("conditioning", "seed-0001", "smoke-ab-v1", 1, resumed));
        Assert.Throws<ArgumentException>(() => store.RunDirectory("..", "x"));
    }

    [Fact]
    public async Task Store_RefusesAResumeOnAnyFingerprintMismatch()
    {
        var fake = new FakeLearningBrainClient();
        var store = new LearningRunStore(_store);
        await using (var session = await LearningSession.OpenAsync(fake, fake.Calibration))
        {
            await store.CreateAsync("trader", "run-1", "walk-forward-v1", 7, session);
        }

        // Another plasticity config on the service: the new session's identity differs from the stored run.
        fake.PlasticityConfigSha256 = new string('7', 64);
        await using (var session = await LearningSession.OpenAsync(fake, fake.Calibration))
        {
            var refused = await Assert.ThrowsAsync<LearningFingerprintMismatchException>(() => store.ResumeAsync("trader", "run-1", session));
            Assert.Contains("plasticity_config_sha256", refused.Fields);
            Assert.DoesNotContain("import", fake.Calls);
        }

        fake.PlasticityConfigSha256 = new string('c', 64);
        await using (var session = await LearningSession.OpenAsync(fake, fake.Calibration))
        {
            Assert.Contains("protocol", (await Assert.ThrowsAsync<LearningFingerprintMismatchException>(() => store.ResumeAsync("trader", "run-1", session, protocol: "other"))).Fields);
            Assert.Contains("seed", (await Assert.ThrowsAsync<LearningFingerprintMismatchException>(() => store.ResumeAsync("trader", "run-1", session, seed: 8))).Fields);
            await using var unused = await LearningSession.OpenAsync(fake, fake.Calibration, new LearningOptions { MixedCompartments = MixedCompartmentPolicy.MeasuredShares });
            Assert.Contains("mixed_compartments", (await Assert.ThrowsAsync<LearningFingerprintMismatchException>(() => store.ResumeAsync("trader", "run-1", unused))).Fields);

            // A tampered weights file is refused too.
            var weightsPath = Path.Combine(_store, "trader", "run-1", "weights.json");
            var text = File.ReadAllText(weightsPath);
            using var document = JsonDocument.Parse(text);
            var sha = document.RootElement.GetProperty("weights_sha256").GetString()!;
            File.WriteAllText(weightsPath, text.Replace(sha, new string('0', 64)));
            Assert.Contains("weights_sha256", (await Assert.ThrowsAsync<LearningFingerprintMismatchException>(() => store.ResumeAsync("trader", "run-1", session))).Fields);
        }
    }

    // ---- learning curve -------------------------------------------------------------------------------------------

    [Fact]
    public void Curve_GroupsValenceByOdourInPresentationOrder()
    {
        var records = new[] { ("odour-08", 0.0, 1.0), ("odour-11", 1.0, 0.0), ("odour-08", 2.0, 1.0), ("odour-11", 0.5, 0.0), ("odour-08", 5.0, (double?)null) }
            .Select((item, index) => new LearningTrialRecord
            {
                TrialIndex = index, OdourId = item.Item1, Approach = item.Item2, Avoid = 0, Valence = item.Item2, ApproachSpikes = 0, AvoidSpikes = 0,
                Compartments = [], Reward = item.Item3, Utc = DateTimeOffset.UnixEpoch,
            });

        var curve = LearningCurve.FromRecords(records);

        Assert.Equal(["odour-08", "odour-11"], curve.Series.Select(s => s.OdourId));
        Assert.Equal([1, 2, 3], curve["odour-08"].Points.Select(p => p.Presentation));
        Assert.Equal([0, 2, 4], curve["odour-08"].Points.Select(p => p.TrialIndex));
        Assert.Equal((5.0, -0.5), (curve["odour-08"].Change, curve["odour-11"].Change));
        Assert.Equal((2, 0), (curve["odour-08"].RewardedCount, curve["odour-11"].RewardedCount));
        Assert.Throws<KeyNotFoundException>(() => curve["odour-01"]);
    }
}
