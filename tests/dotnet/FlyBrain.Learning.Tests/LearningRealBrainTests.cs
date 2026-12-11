using System.Diagnostics;
using System.Globalization;
using FlyBrain.BrainClient;
using FlyBrain.Common;
using FlyBrain.TestSupport;
using Xunit;
using Xunit.Abstractions;

namespace FlyBrain.Learning.Tests;

/// <summary>
/// Task 0011 L4 real-brain smoke run (FLYBRAIN_REAL=1, gate step real-tests): two low-overlap calibrated odours,
/// 10 trials of A each followed by reward +1, interleaved with 10 trials of B each followed by reward 0.
/// Weights change only after the rewarded trials; B trials and their zero rewards leave the weights bit-identical;
/// A's avoid-group response decreases; the run store round-trips (checkpoint -> new session -> resume -> the same
/// trial result). The numbers go to the gate report. A smoke check of the client, not the L5 metric.
/// </summary>
public sealed class LearningRealBrainTests(ITestOutputHelper output) : IDisposable
{
    private const int TrialsPerOdour = 10;
    private readonly string _store = Path.Combine(Path.GetTempPath(), "flybrain-l4-smoke-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_store))
        {
            Directory.Delete(_store, recursive: true);
        }
    }

    [Fact]
    [Trait("Category", "RealBrain")]
    public async Task SmokeRun_TwentyTrials_RewardsChangeWeightsOnlyAfterA_AndTheStoreRoundTrips()
    {
        if (!RealBrainGate.IsEnabled())
        {
            return;
        }

        var root = RepositoryLocator.FindRoot(AppContext.BaseDirectory);
        var calibration = LearningCalibration.Load(LearningCalibration.DefaultPath(root));
        var options = LearningOptions.Load(LearningOptions.DefaultPath(root));
        var (a, b) = calibration.LowestOverlapPair();
        using var http = new HttpClient { BaseAddress = BrainServiceClientOptions.FromEnvironment().BaseAddress, Timeout = TimeSpan.FromMinutes(10) };
        var client = new BrainServiceClient(http);
        var store = new LearningRunStore(_store);
        var stopwatch = Stopwatch.StartNew();

        await using var session = await LearningSession.OpenAsync(client, calibration, options);
        Assert.Equal(96, session.Readout.MbonRootIds.Count);
        var run = await store.CreateAsync("smoke", "l4-smoke", "l4-smoke-ab-v1", seed: null, session);
        var sha = run.Metadata.WeightsSha256;
        var aTrials = new List<LearningTrialResult>();
        var bTrials = new List<LearningTrialResult>();
        var pairsChanged = new List<int>();
        for (var i = 0; i < TrialsPerOdour; i++)
        {
            // A, then reward +1: the weights change.
            var trialA = await session.TrialAsync(a.OdourId);
            Assert.Equal(sha, (await session.GetCompartmentWeightsAsync()).WeightsSha256); // a trial alone never changes weights
            var reward = await session.RewardAsync(1.0);
            Assert.True(reward.PairsChanged > 0, $"A reward {i + 1} changed no pairs");
            Assert.NotEqual(sha, reward.WeightsSha256);
            sha = reward.WeightsSha256;
            pairsChanged.Add(reward.PairsChanged);
            aTrials.Add(trialA);
            await run.RecordTrialAsync(trialA, "training", reward);

            // B, then reward 0: weights bit-identical.
            var trialB = await session.TrialAsync(b.OdourId);
            var zero = await session.RewardAsync(0.0);
            Assert.Equal(0, zero.PairsChanged);
            Assert.Equal(sha, zero.WeightsSha256);
            bTrials.Add(trialB);
            await run.RecordTrialAsync(trialB, "training", zero);
        }

        var postA = await session.TrialAsync(a.OdourId);
        var postB = await session.TrialAsync(b.OdourId);
        Assert.Equal(sha, (await session.GetCompartmentWeightsAsync()).WeightsSha256);
        var trainingSeconds = stopwatch.Elapsed.TotalSeconds;

        // A's avoid-group (PAM-compartment MBON) response decreased; B's changed much less.
        var avoidDropA = (aTrials[0].Response.Avoid - postA.Response.Avoid) / aTrials[0].Response.Avoid;
        var avoidChangeB = Math.Abs(postB.Response.Avoid - bTrials[0].Response.Avoid) / bTrials[0].Response.Avoid;
        Assert.True(aTrials[0].Response.Avoid > 0 && postA.Response.Avoid < aTrials[0].Response.Avoid, $"avoid(A) {aTrials[0].Response.Avoid} -> {postA.Response.Avoid}");
        Assert.True(postA.Response.AvoidSpikes < aTrials[0].Response.AvoidSpikes);
        Assert.True(avoidChangeB < avoidDropA, $"B changed {avoidChangeB:P1}, A dropped {avoidDropA:P1}");
        var weights = await session.GetCompartmentWeightsAsync();
        var pamPairsBelow = weights.Compartments.Where(c => c.SharePam == 1.0).Sum(c => c.PairsBelowW0);
        var ppl1PairsBelow = weights.Compartments.Where(c => c.SharePpl1 == 1.0).Sum(c => c.PairsBelowW0);
        Assert.True(pamPairsBelow > 0);
        Assert.Equal(0, ppl1PairsBelow); // reward reaches PAM compartments only
        Assert.Equal(2 * TrialsPerOdour, run.Trials.Count);
        var curve = run.Curve();
        Assert.Equal(TrialsPerOdour, curve[a.OdourId].RewardedCount);
        Assert.Equal(0, curve[b.OdourId].RewardedCount);

        // Store round trip: checkpoint -> new plastic session -> resume -> identical trial result.
        var checkpoint = await run.CheckpointAsync(session);
        Assert.Equal((2 * TrialsPerOdour, 2 * TrialsPerOdour, sha), (checkpoint.TrialCount, checkpoint.RewardCount, checkpoint.WeightsSha256));
        foreach (var file in new[] { "metadata.json", "weights.json", "trials.jsonl" })
        {
            Assert.True(File.Exists(Path.Combine(_store, "smoke", "l4-smoke", file)), file);
        }

        var original = await session.TrialAsync(a.OdourId);
        await using (var resumedSession = await LearningSession.OpenAsync(client, calibration, options))
        {
            var resumed = await store.ResumeAsync("smoke", "l4-smoke", resumedSession, "l4-smoke-ab-v1");
            Assert.Equal(2 * TrialsPerOdour, resumed.Trials.Count);
            Assert.Equal(sha, (await resumedSession.GetCompartmentWeightsAsync()).WeightsSha256);
            var replayed = await resumedSession.TrialAsync(a.OdourId);
            Assert.Equal(original.Response.MbonSpikes, replayed.Response.MbonSpikes);
            Assert.Equal(original.Response.MbonMembraneDeltas, replayed.Response.MbonMembraneDeltas);
            Assert.Equal((original.Valence, original.DriveSpikes, original.SettleSpikes), (replayed.Valence, replayed.DriveSpikes, replayed.SettleSpikes));
        }

        var perTrial = trainingSeconds / ((2 * TrialsPerOdour) + 2);
        var text = string.Create(CultureInfo.InvariantCulture,
            $"A = {a.OdourId}, B = {b.OdourId} (KC Jaccard {calibration.Jaccard(a.OdourId, b.OdourId):0.000}); 10 x (A, r = +1) interleaved with 10 x (B, r = 0), then A and B. " +
            $"avoid(A) {aTrials[0].Response.Avoid:0.00} -> {postA.Response.Avoid:0.00} ({-avoidDropA:+0.0%;-0.0%}), avoid spikes {aTrials[0].Response.AvoidSpikes} -> {postA.Response.AvoidSpikes}; " +
            $"approach(A) {aTrials[0].Response.Approach:0.00} -> {postA.Response.Approach:0.00}; V(A) {aTrials[0].Valence:+0.00;-0.00} -> {postA.Valence:+0.00;-0.00}; " +
            $"avoid(B) {bTrials[0].Response.Avoid:0.00} -> {postB.Response.Avoid:0.00} ({(postB.Response.Avoid - bTrials[0].Response.Avoid) / bTrials[0].Response.Avoid:+0.0%;-0.0%}), V(B) {bTrials[0].Valence:+0.00;-0.00} -> {postB.Valence:+0.00;-0.00}; " +
            $"pairs changed per A reward {pairsChanged.Min()}-{pairsChanged.Max()}, B zero rewards 0; pairs below w0: PAM {pamPairsBelow}, PPL1 {ppl1PairsBelow}; " +
            $"store round trip identical; {perTrial:0.00} s per trial incl. reward and readout");
        output.WriteLine(text);
        GateMeasurements.Record("L4 learning-client smoke run (20 trials, mushroom_body)", text);
    }
}
