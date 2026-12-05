using FlyBrain.BrainClient;
using FlyBrain.TestSupport;
using FlyBrain.Visualization.Recording;
using Topo.Core;
using Topo.Training;
using Xunit;

namespace Topo.Training.Tests;

/// <summary>Sprint V3: the optional recorder of the Topo decode, with a fake brain.</summary>
public sealed class DecodeRecordingTests
{
    private static readonly long[] Roots = [1L, 2L, .. Enumerable.Range(0, 15).Select(i => 100L + i), 300L, 301L];

    [Fact]
    public async Task Decode_WithRecorder_GivesOneSegmentPerTokenWith23Frames()
    {
        var client = new FakeRecordingBrainClient(Roots);
        var recorder = new RecordedRunBuilder();

        var decode = await Pipeline(client).DecodeAsync("s", GeoCoordinate.Parse("N35 W54"), Channels(), Population(), Classifier(), Preprocessor(), recorder: recorder);

        Assert.Equal(["N", "3", "5", "|", "W", "5", "4"], recorder.Segments.Select(segment => segment.Label));
        Assert.All(recorder.Segments, segment => Assert.Equal(23, segment.Frames.Count));
        Assert.All(recorder.Segments, segment => Assert.Equal(Roots, segment.RootIds));
        Assert.Equal(Enumerable.Range(1, 7 * 23), recorder.Segments.SelectMany(segment => segment.Frames).Select(frame => frame.Step));
        Assert.All(client.StepRequests, request => Assert.Same(ActivitySegmentCapture.EveryStepAllRoots, request.Record));
        Assert.Equal(7, decode.Predictions.Count);

        // The stimulated channel root spikes in the first frame of its segment.
        var northRoot = Channels().GetChannel(GeoCoordinateToken.North)[0];
        Assert.True(recorder.Segments[0].Frames[0].IsSpiking(Array.IndexOf(Roots, northRoot)));

        var run = recorder.Build("Topo decode N35 W54", "s", "reference", BrainRoleSets.None);
        Assert.Equal("N 3 5 | W 5 4", run.Labels);
        Assert.Equal(161, run.Frames.Count);
    }

    [Fact]
    public async Task Decode_WithoutRecorder_SendsNoRecordOption()
    {
        var client = new FakeRecordingBrainClient(Roots);

        await Pipeline(client).DecodeAsync("s", GeoCoordinate.Parse("N35 W54"), Channels(), Population(), Classifier(), Preprocessor());

        Assert.Equal(14, client.StepRequests.Count);
        Assert.All(client.StepRequests, request => Assert.Null(request.Record));
    }

    [Fact]
    public async Task Decode_WithRecorder_GivesTheSameRequestsAndPredictionsAsWithout()
    {
        var plainClient = new FakeRecordingBrainClient(Roots);
        var recordedClient = new FakeRecordingBrainClient(Roots);
        var source = GeoCoordinate.Parse("S7 E120");

        var plain = await Pipeline(plainClient).DecodeAsync("s", source, Channels(), Population(), Classifier(), Preprocessor());
        var recorded = await Pipeline(recordedClient).DecodeAsync("s", source, Channels(), Population(), Classifier(), Preprocessor(), recorder: new RecordedRunBuilder());

        Assert.Equal(plain.Predictions, recorded.Predictions);
        Assert.Equal(plain.Decoding, recorded.Decoding);
        Assert.Equal(plainClient.StepRequests.Count, recordedClient.StepRequests.Count);
        for (var i = 0; i < plainClient.StepRequests.Count; i++)
        {
            var a = plainClient.StepRequests[i];
            var b = recordedClient.StepRequests[i];
            Assert.Equal(a.Steps, b.Steps);
            Assert.Equal(a.MaxReturnedEvents, b.MaxReturnedEvents);
            Assert.Equal(a.Stimulus, b.Stimulus);
        }
    }

    [Fact]
    public async Task OwnedService_RecordsWithTheSessionRootsAndExposesTopoRoles()
    {
        var client = new FakeRecordingBrainClient(Roots);
        var root = FlyBrain.Common.RepositoryLocator.FindRoot(AppContext.BaseDirectory);
        await using var service = new OwnedBrainSessionDecodeService(client, root);
        Assert.Same(BrainRoleSets.None, service.Roles);
        var status = await service.ConnectAsync();
        Assert.Equal("READY", status.State);
        Assert.Equal("reference", service.ExecutionMode);
        Assert.Equal(client.LastSessionId, service.SessionId);
        Assert.Equal(128, service.Roles.ReadoutRoots.Count);
        Assert.NotEmpty(service.Roles.InputRoots);
        Assert.Empty(service.Roles.BuyPool);
    }

    private static CoordinateNeuralDecodePipeline Pipeline(IBrainServiceClient client) => new(client, new LogicalReadoutSnapshotReader(client));

    private static BrainChannelConfiguration Channels() => new(1, "reference", "unsigned", 100, 1, 22,
        Enum.GetValues<GeoCoordinateToken>().ToDictionary(token => token, token => (IReadOnlyList<long>)new[] { 100L + (int)token }));

    private static ReadoutPopulationConfiguration Population() => new(1, "reference", 22, [1L, 2L], NeuralFeatureExtractor.FeatureFields);

    private static TokenReadoutPreprocessor Preprocessor() => new(2 * NeuralFeatureExtractor.FeatureFields.Count, [0, 1], [0d, 0d], [1d, 1d]);

    private static TokenSoftmaxClassifier Classifier() => new(
        Enum.GetValues<GeoCoordinateToken>(),
        Enum.GetValues<GeoCoordinateToken>().Select((_, index) => (IReadOnlyList<double>)new[] { index * 0.1, -index * 0.05 }).ToArray(),
        new double[15]);
}
