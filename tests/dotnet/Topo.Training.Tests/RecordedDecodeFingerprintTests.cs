using FlyBrain.BrainClient;
using FlyBrain.Common;
using FlyBrain.TestSupport;
using FlyBrain.Visualization.Recording;
using Topo.Core;
using Topo.Training;
using Xunit;
using Xunit.Abstractions;

namespace Topo.Training.Tests;

/// <summary>
/// Sprint V3 real-brain check: the Topo decode of N35 W54 with recording on reproduces the golden fingerprint
/// (tests/golden/topo-n35w54-v1.json, compared only, never re-recorded here) and exactly the same predictions
/// as without recording, and records 7 segments x 23 frames.
/// </summary>
public sealed class RecordedDecodeFingerprintTests(ITestOutputHelper output)
{
    [Fact]
    [Trait("Category", "RealBrain")]
    public async Task Topo_N35_W54_decode_with_recording_matches_golden_and_unrecorded_decode()
    {
        if (!RealBrainGate.IsEnabled())
        {
            return;
        }

        var root = RepositoryLocator.FindRoot(AppContext.BaseDirectory);
        using var http = new HttpClient { BaseAddress = BrainServiceClientOptions.FromEnvironment().BaseAddress };
        await using var decoder = new OwnedBrainSessionDecodeService(new BrainServiceClient(http), root);
        Assert.Equal("READY", (await decoder.ConnectAsync()).State);
        var source = GeoCoordinate.Parse("N35 W54");

        var plain = await decoder.DecodeAsync(source);
        var recorder = new RecordedRunBuilder();
        var recorded = await decoder.DecodeAsync(source, recorder: recorder);

        // Same result as without recording, bit for bit, and the golden fingerprint.
        Assert.Equal(plain.Predictions, recorded.Predictions);
        Assert.Equal(plain.Decoding, recorded.Decoding);
        var fingerprint = new TopoDecodeFingerprint(
            source.ToString(),
            recorded.Decoding.Coordinate?.ToString(),
            recorded.Predictions.Select(p => new TopoTokenFingerprint(p.SequenceIndex, p.PredictedToken.ToString(), Math.Round(p.ConfidenceScore, 10), p.SimulationStep)).ToArray());
        GoldenFile.AssertMatchesStored("topo-n35w54-v1.json", fingerprint, FrozenBaselineFingerprintTests.Compare);

        // 7 segments x 23 frames over all 912 reference roots, steps 1..161.
        var run = recorder.Build("Topo decode N35 W54", decoder.SessionId!, decoder.ExecutionMode!, decoder.Roles);
        Assert.Equal("N 3 5 | W 5 4", run.Labels);
        Assert.All(run.Segments, segment => Assert.Equal(23, segment.FrameCount));
        Assert.Equal(912, run.RootIds.Count);
        Assert.Equal(Enumerable.Range(1, 161), run.Frames.Select(frame => frame.Step));

        // Each token's stimulated channel roots spike in the token's first frame.
        var channels = BrainChannelConfiguration.LoadFromFile(Path.Combine(RepositoryLocator.ModuleDirectory(root, "topo"), "config", "brain-channels.json"));
        var index = run.RootIds.Select((id, i) => (id, i)).ToDictionary(pair => pair.id, pair => pair.i);
        var tokens = source.ToTokens();
        for (var t = 0; t < tokens.Count; t++)
        {
            var firstFrame = run.Frames[run.Segments[t].FirstFrame];
            Assert.All(channels.GetChannel(tokens[t]), channelRoot => Assert.True(firstFrame.IsSpiking(index[channelRoot]), $"token {t} root {channelRoot}"));
        }

        output.WriteLine($"Topo decode recording: {run.Frames.Count} frames x {run.RootIds.Count} roots, {run.EstimatedBytes:N0} bytes ({run.EstimatedBytes / 1048576.0:0.00} MiB)");
    }
}
