using System.Text.Json;
using FlyBrain.BrainClient;
using FlyBrain.Common;
using FlyBrain.TestSupport;
using Xunit;

namespace FlyBrain.Visualization.Tests;

/// <summary>
/// Real-brain check of sprint V1 (task 0011): recording a Topo "North" token (1 stimulus step +
/// 22 settle steps, amplitude 100) in a reference session gives 23 frames, shows the stimulated
/// root spiking and downstream membrane changes, and leaves the final state equal to an
/// unrecorded run of the same sequence.
/// </summary>
public sealed class RecordingRealBrainTests
{
    private const int ReferenceRootCount = 912;
    private const int ReadoutPage = 256;

    [Fact]
    [Trait("Category", "Integration")]
    public async Task TopoNorthToken_RecordingShowsTheSignalAndLeavesTheStateUnchanged()
    {
        if (!RealBrainGate.IsEnabled())
        {
            return;
        }

        var channels = TopoChannels.Load();
        var northRoot = channels.North;
        using var httpClient = new HttpClient { BaseAddress = BrainServiceClientOptions.FromEnvironment().BaseAddress };
        var client = new BrainServiceClient(httpClient);
        string? sessionId = null;
        try
        {
            sessionId = (await client.CreateSessionAsync(new CreateBrainSessionRequest
            {
                ExecutionMode = BrainExecutionMode.Reference,
                TransmitterMode = BrainTransmitterMode.Unsigned,
            })).SessionId;
            var roots = await AllRootsAsync(client, sessionId);
            Assert.Equal(ReferenceRootCount, roots.Count);
            var northIndex = roots.IndexOf(northRoot);
            Assert.True(northIndex >= 0, "North input root is not in the reference session.");

            // Recorded run.
            await client.ResetSessionAsync(sessionId);
            var record = new BrainRecordRequest { EverySteps = 1, Roots = BrainRecordRoots.Session };
            var recording = new ActivityRecording(roots);
            var recordedResults = new List<BrainStepResult>();
            foreach (var request in TokenRequests(channels, northRoot))
            {
                var (result, stepRecording) = await client.StepWithRecordingAsync(sessionId, request, record);
                Assert.Equal(ReferenceRootCount, stepRecording.RecordedRootCount);
                RecordingDecoder.AppendTo(recording, stepRecording, roots);
                recordedResults.Add(result);
            }

            var recordedState = await FullReadoutAsync(client, sessionId, roots);

            // Unrecorded run of the same sequence.
            await client.ResetSessionAsync(sessionId);
            var plainResults = new List<BrainStepResult>();
            foreach (var request in TokenRequests(channels, northRoot))
            {
                plainResults.Add(await client.StepAsync(sessionId, request));
            }

            var plainState = await FullReadoutAsync(client, sessionId, roots);

            // 23 frames, one per step, steps 1..23.
            var frames = recording.Frames().ToArray();
            Assert.Equal(channels.StimulusSteps + channels.SettleSteps, frames.Length);
            Assert.Equal(23, frames.Length);
            Assert.Equal(Enumerable.Range(1, 23), frames.Select(frame => frame.Step));

            // The stimulated root spikes in frame 0 or 1.
            Assert.True(
                frames[0].IsSpiking(northIndex) || frames[1].IsSpiking(northIndex),
                "The stimulated North root did not spike in frame 0 or 1.");

            // Downstream (sub-threshold) membrane changes are visible by frame 22.
            var baseline = recording.BaselineMembrane!;
            var changed = Enumerable.Range(0, roots.Count)
                .Where(index => index != northIndex && frames[22].Membrane[index] != baseline[index])
                .ToArray();
            Assert.NotEmpty(changed);
            var topK = LevelOfDetail.SelectTopK(recording, 10);
            Assert.Equal(10, topK.Length);

            // Recording does not change the dynamics: same step results and the same final state.
            Assert.Equal(plainResults.Select(Describe), recordedResults.Select(Describe));
            Assert.Equal(plainState, recordedState);

            // The last frame matches the exact final membrane within the precision of the float16 delta
            // (plus float32 rounding), and small sub-threshold changes are not lost.
            for (var index = 0; index < roots.Count; index++)
            {
                var exact = recordedState[index].Membrane;
                var change = Math.Abs(exact - baseline[index]);
                var halfStep = (double)Half.BitIncrement((Half)change) - (double)(Half)change;
                Assert.InRange(Math.Abs(frames[22].Membrane[index] - exact), 0.0, halfStep + 1e-4);
            }

            Assert.All(changed, index => Assert.InRange(
                Math.Abs((frames[22].Membrane[index] - baseline[index]) - (recordedState[index].Membrane - baseline[index])), 0.0, 0.001));
        }
        finally
        {
            if (sessionId is not null)
            {
                await client.DeleteSessionAsync(sessionId);
            }
        }
    }

    private static IEnumerable<BrainStepRequest> TokenRequests(TopoChannels channels, long root)
    {
        yield return new BrainStepRequest
        {
            Steps = channels.StimulusSteps,
            Stimulus = [new BrainStimulus(root, channels.Amplitude)],
        };
        yield return new BrainStepRequest { Steps = channels.SettleSteps };
    }

    private static string Describe(BrainStepResult result) => FormattableString.Invariant(
        $"{result.StartingStep}-{result.EndingStep}:{result.TotalSpikes}/{result.UniqueSpikingNeurons}/{result.PeakSimultaneousSpikeCount}/{result.SafetyStatus}/{string.Join(',', result.Events.Select(e => $"{e.Step}@{e.RootId}"))}/{result.EventsTruncated}");

    private static async Task<List<long>> AllRootsAsync(IBrainServiceClient client, string sessionId)
    {
        var roots = new List<long>();
        while (true)
        {
            var page = await client.GetSessionRootsAsync(sessionId, roots.Count, ReadoutPage);
            roots.AddRange(page.RootIds);
            if (page.RootIds.Count == 0 || roots.Count >= page.TotalRootCount)
            {
                return roots;
            }
        }
    }

    private static async Task<List<NeuronState>> FullReadoutAsync(IBrainServiceClient client, string sessionId, IReadOnlyList<long> roots)
    {
        var states = new List<NeuronState>(roots.Count);
        for (var offset = 0; offset < roots.Count; offset += ReadoutPage)
        {
            var batch = roots.Skip(offset).Take(ReadoutPage).ToArray();
            var snapshot = await client.ReadoutAsync(sessionId, batch);
            states.AddRange(snapshot.Neurons.Select(n => new NeuronState(n.RootId, n.MembraneMillivolts, n.RefractorySteps, n.CumulativeSpikeCount, n.FirstSpikeStep, snapshot.SimulationStep)));
        }

        return states;
    }

    private sealed record NeuronState(long RootId, double Membrane, int RefractorySteps, int SpikeCount, int? FirstSpikeStep, int Step);

    private sealed record TopoChannels(long North, double Amplitude, int StimulusSteps, int SettleSteps)
    {
        public static TopoChannels Load()
        {
            var path = Path.Combine(RepositoryLocator.ModuleDirectory(RepositoryLocator.FindRoot(AppContext.BaseDirectory), "topo"), "config", "brain-channels.json");
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            var root = document.RootElement;
            Assert.Equal("reference", root.GetProperty("execution_mode").GetString());
            Assert.Equal("unsigned", root.GetProperty("transmitter_mode").GetString());
            return new TopoChannels(
                root.GetProperty("channels").GetProperty("North")[0].GetInt64(),
                root.GetProperty("stimulus_amplitude").GetDouble(),
                root.GetProperty("stimulus_steps").GetInt32(),
                root.GetProperty("settle_steps").GetInt32());
        }
    }
}
