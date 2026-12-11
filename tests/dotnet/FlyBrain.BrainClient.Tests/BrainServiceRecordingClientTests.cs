using System.Net;
using System.Text;
using System.Text.Json;
using FlyBrain.BrainClient;
using Xunit;

namespace FlyBrain.BrainClient.Tests;

public sealed class BrainServiceRecordingClientTests
{
    private const string StepResultPrefix = """
        "api_version":"v1","session_id":"s","starting_step":0,"ending_step":2,"simulated_ms":0.2,"steps_executed":2,
        "total_spikes":1,"unique_spiking_neurons":1,"active_fraction":0.5,"peak_simultaneous_spike_count":1,
        "peak_simultaneous_spike_fraction":0.5,"safety_status":"completed","events":[{"step":0,"root_id":11}],
        "events_truncated":false,"returned_event_count":1,"engine_wall_seconds":0.001
        """;

    [Fact]
    public async Task StepAsync_WithoutRecord_SendsTheUnchangedRequestBody()
    {
        string? body = null;
        using var httpClient = CreateHttpClient(request =>
        {
            body = request.Content!.ReadAsStringAsync().Result;
            return JsonResponse(HttpStatusCode.OK, "{" + StepResultPrefix + "}");
        });

        var result = await new BrainServiceClient(httpClient).StepAsync("s", new BrainStepRequest
        {
            Steps = 2,
            Stimulus = [new BrainStimulus(11, 100.0)],
        });

        Assert.Equal("""{"steps":2,"stimulus":[{"root_id":11,"amplitude":100}]}""", body);
        Assert.Null(result.Recording);
    }

    [Fact]
    public async Task StepWithRecordingAsync_SendsSessionRecordAndDecodesFrames()
    {
        string? body = null;
        var baseline = Float32Codec.EncodeBase64([-52f, -51.99f]);
        var frame0 = Float16Codec.EncodeBase64([0f, 0.25f]);
        var frame1 = Float16Codec.EncodeBase64([0f, 0.5f]);
        using var httpClient = CreateHttpClient(request =>
        {
            Assert.Equal("/api/v1/brain/sessions/s/step", request.RequestUri!.AbsolutePath);
            body = request.Content!.ReadAsStringAsync().Result;
            var recordingJson = """
                ,"recording":{"every_steps":1,"root_ids_order":"session","recorded_root_count":2,"fields":["membrane","spikes"],
                "membrane_unit":"mV","membrane_encoding":"float16-delta-le-base64","membrane_baseline_encoding":"float32-le-base64","baseline_step":0,"baseline_membrane_f32_b64":"BASELINE",
                "frames":[{"step":1,"membrane_delta_f16_b64":"FRAME0","spike_indices":[0]},{"step":2,"membrane_delta_f16_b64":"FRAME1","spike_indices":[]}]}}
                """.Replace("BASELINE", baseline).Replace("FRAME0", frame0).Replace("FRAME1", frame1);
            return JsonResponse(HttpStatusCode.OK, "{" + StepResultPrefix + recordingJson);
        });

        var (result, recording) = await new BrainServiceClient(httpClient).StepWithRecordingAsync(
            "s",
            new BrainStepRequest { Steps = 2, Stimulus = [new BrainStimulus(11, 100.0)], MaxReturnedEvents = 5 },
            new BrainRecordRequest { EverySteps = 1 });

        Assert.Equal(
            """{"steps":2,"stimulus":[{"root_id":11,"amplitude":100}],"max_returned_events":5,"record":{"every_steps":1,"roots":"session","fields":["membrane","spikes"]}}""",
            body);
        Assert.Equal(1, result.TotalSpikes);
        Assert.True(recording.RootIdsOrder.IsSession);
        Assert.Equal(2, recording.RecordedRootCount);
        Assert.Equal(new[] { 1, 2 }, recording.Frames.Select(f => f.Step));
        Assert.Equal(new[] { 0 }, recording.Frames[0].SpikeIndices);
        Assert.Equal(BrainRecordingEncodings.MembraneDelta, recording.MembraneEncoding);
        Assert.Equal(BrainRecordingEncodings.Baseline, recording.MembraneBaselineEncoding);
        var decodedBaseline = Float32Codec.DecodeBase64(recording.BaselineMembraneF32Base64!, 2);
        Assert.Equal(new[] { -52f, -51.99f }, decodedBaseline);
        Assert.Equal(new[] { -52f, -51.49f }, BrainRecordingEncodings.ReconstructMembrane(decodedBaseline, recording.Frames[1].MembraneDeltaF16Base64!));
    }

    [Fact]
    public async Task StepWithRecordingAsync_SerializesAnExplicitRootListAndFieldSelection()
    {
        string? body = null;
        using var httpClient = CreateHttpClient(request =>
        {
            body = request.Content!.ReadAsStringAsync().Result;
            return JsonResponse(HttpStatusCode.OK, "{" + StepResultPrefix + """
                ,"recording":{"every_steps":2,"root_ids_order":[720575940602977248,5],"recorded_root_count":2,"fields":["spikes"],
                "membrane_unit":"mV","membrane_encoding":"float16-delta-le-base64","membrane_baseline_encoding":"float32-le-base64","baseline_step":0,"frames":[{"step":2,"spike_indices":[1]}]}}
                """);
        });

        var (_, recording) = await new BrainServiceClient(httpClient).StepWithRecordingAsync(
            "s",
            new BrainStepRequest { Steps = 2 },
            new BrainRecordRequest { EverySteps = 2, Roots = BrainRecordRoots.FromRootIds([720575940602977248, 5]), Fields = [BrainRecordFields.Spikes] });

        Assert.Equal("""{"steps":2,"record":{"every_steps":2,"roots":[720575940602977248,5],"fields":["spikes"]}}""", body);
        Assert.Equal(new long[] { 720575940602977248, 5 }, recording.RootIdsOrder.RootIds);
        Assert.Null(recording.BaselineMembraneF32Base64);
        Assert.Null(recording.Frames[0].MembraneDeltaF16Base64);
        Assert.Equal(new[] { 1 }, recording.Frames[0].SpikeIndices);
    }

    [Fact]
    public async Task StepWithRecordingAsync_RejectsAResponseWithoutRecording()
    {
        using var httpClient = CreateHttpClient(_ => JsonResponse(HttpStatusCode.OK, "{" + StepResultPrefix + "}"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => new BrainServiceClient(httpClient).StepWithRecordingAsync(
            "s", new BrainStepRequest { Steps = 1 }, new BrainRecordRequest { EverySteps = 1 }));
    }

    [Fact]
    public async Task StepWithRecordingAsync_ExposesRecordingLimitErrors()
    {
        using var httpClient = CreateHttpClient(_ => JsonResponse(HttpStatusCode.UnprocessableEntity, """
            {"error":{"code":"RECORDING_LIMIT_EXCEEDED","message":"Recording would produce more frames than the configured limit.","details":{"frames":600,"max_record_frames":512}}}
            """));

        var exception = await Assert.ThrowsAnyAsync<BrainServiceException>(() => new BrainServiceClient(httpClient).StepWithRecordingAsync(
            "s", new BrainStepRequest { Steps = 600 }, new BrainRecordRequest { EverySteps = 1 }));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, exception.StatusCode);
        Assert.Equal("RECORDING_LIMIT_EXCEEDED", exception.Code);
    }

    [Fact]
    public void RecordRoots_RejectsAnEmptyListAndUnknownSelections()
    {
        Assert.Throws<ArgumentException>(() => BrainRecordRoots.FromRootIds([]));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<BrainRecordRoots>("\"all\""));
        Assert.True(JsonSerializer.Deserialize<BrainRecordRoots>("\"session\"")!.IsSession);
    }

    [Fact]
    public void Float16Codec_DecodesLittleEndianHalfValues()
    {
        // -52.0 as IEEE half is 0xD280, stored little-endian as 80 D2.
        Assert.Equal(new[] { -52f }, Float16Codec.DecodeBase64(Convert.ToBase64String([0x80, 0xD2])));
        Assert.Equal("gNI=", Float16Codec.EncodeBase64([-52f]));
        Assert.Empty(Float16Codec.DecodeBase64(""));
    }

    [Fact]
    public void Float16Codec_RoundTripsWithinHalfPrecision()
    {
        float[] values = [-52f, -51.9f, -45.01f, 0f, 30.123f, -70.5f];
        var decoded = Float16Codec.DecodeBase64(Float16Codec.EncodeBase64(values), values.Length);
        for (var index = 0; index < values.Length; index++)
        {
            Assert.Equal((float)(Half)values[index], decoded[index]);
            Assert.InRange(Math.Abs(decoded[index] - values[index]), 0f, 0.0313f);
        }
    }

    [Fact]
    public void DeltaEncoding_ReproducesASmallChangeWithin1Microvolt()
    {
        // A 0.01 mV change on top of a -52 mV baseline (V2 precision fix; absolute float16 would quantise to 0.03 mV).
        float[] baseline = [-52f, -48.123f];
        float[] membrane = [-51.99f, -48.133f];
        var delta = Float16Codec.EncodeBase64([membrane[0] - baseline[0], membrane[1] - baseline[1]]);

        var decodedBaseline = Float32Codec.DecodeBase64(Float32Codec.EncodeBase64(baseline), 2);
        var reconstructed = BrainRecordingEncodings.ReconstructMembrane(decodedBaseline, delta);

        Assert.Equal(baseline, decodedBaseline);
        for (var index = 0; index < membrane.Length; index++)
        {
            Assert.InRange(Math.Abs(reconstructed[index] - membrane[index]), 0f, 0.001f);
            Assert.InRange(Math.Abs((reconstructed[index] - baseline[index]) - (membrane[index] - baseline[index])), 0f, 0.001f);
        }

        Assert.NotEqual((float)(Half)membrane[0], (float)(Half)baseline[0] + 0.01f); // absolute float16 would lose it
    }

    [Fact]
    public void Float32Codec_RejectsMalformedData()
    {
        Assert.Throws<FormatException>(() => Float32Codec.DecodeBase64("not base64!", 1));
        Assert.Throws<FormatException>(() => Float32Codec.DecodeBase64(Float32Codec.EncodeBase64([1f, 2f]), 3));
    }

    [Fact]
    public void Float16Codec_RejectsMalformedData()
    {
        Assert.Throws<FormatException>(() => Float16Codec.DecodeBase64("not base64!"));
        Assert.Throws<FormatException>(() => Float16Codec.DecodeBase64(Convert.ToBase64String([0x80, 0xD2, 0x00])));
        Assert.Throws<FormatException>(() => Float16Codec.DecodeBase64("gNI=", expectedCount: 2));
    }

    [Fact]
    public async Task StepWithRecordingAsync_SerializesTopChangedAndReadsSpikeCountsAndTheSelectedRoots()
    {
        string? body = null;
        var baseline = Float32Codec.EncodeBase64([-52f, -52f]);
        var delta = Float16Codec.EncodeBase64([1.5f, 0.25f]);
        using var httpClient = CreateHttpClient(request =>
        {
            body = request.Content!.ReadAsStringAsync().Result;
            return JsonResponse(HttpStatusCode.OK, "{" + StepResultPrefix + """
                ,"recording":{"every_steps":5,"root_ids_order":[7,11],"roots_selection":"top_changed","recorded_root_count":2,"fields":["membrane","spikes"],
                "membrane_unit":"mV","membrane_encoding":"float16-delta-le-base64","membrane_baseline_encoding":"float32-le-base64","baseline_step":0,"baseline_membrane_f32_b64":"BASE",
                "frames":[{"step":5,"membrane_delta_f16_b64":"DELTA","spike_indices":[1],"spike_counts":[3]}]}}
                """.Replace("BASE", baseline).Replace("DELTA", delta));
        });

        var (_, recording) = await new BrainServiceClient(httpClient).StepWithRecordingAsync(
            "s", new BrainStepRequest { Steps = 5 }, new BrainRecordRequest { EverySteps = 5, Roots = BrainRecordRoots.TopChangedRoots(2) });

        Assert.Equal("""{"steps":5,"record":{"every_steps":5,"roots":{"top_changed":2},"fields":["membrane","spikes"]}}""", body);
        Assert.Equal("top_changed", recording.RootsSelection);
        Assert.Equal(new long[] { 7, 11 }, recording.RootIdsOrder.RootIds);
        Assert.Equal(new[] { 3 }, recording.Frames[0].SpikeCounts);
        var roundTrip = JsonSerializer.Deserialize<BrainRecordRoots>("""{"top_changed":9}""")!;
        Assert.Equal(9, roundTrip.TopChanged);
        Assert.False(roundTrip.IsSession);
        Assert.Throws<ArgumentOutOfRangeException>(() => BrainRecordRoots.TopChangedRoots(0));
    }

    [Fact]
    public async Task GetHopsAsync_PostsSourcesAndDecodesInt8Hops()
    {
        string? body = null;
        using var httpClient = CreateHttpClient(request =>
        {
            Assert.Equal("/api/v1/brain/sessions/s/hops", request.RequestUri!.AbsolutePath);
            body = request.Content!.ReadAsStringAsync().Result;
            var hops = Convert.ToBase64String([1, 0xFF, 0, 2]);
            return JsonResponse(HttpStatusCode.OK, $$"""{"session_id":"s","root_ids_order":"session","max_hops":3,"graph_hops_i8_b64":"{{hops}}","hop_counts":[1,1,1,0],"domain_hops_i8_b64":null}""");
        });

        var result = await new BrainServiceClient(httpClient).GetHopsAsync("s", new BrainHopsRequest { SourceRootIds = [5], MaxHops = 3 });

        Assert.Equal("""{"source_root_ids":[5],"max_hops":3}""", body);
        Assert.Equal(new sbyte[] { 1, -1, 0, 2 }, result.GraphHops());
        Assert.Null(result.DomainHops());
        Assert.Equal(new[] { 1, 1, 1, 0 }, result.HopCounts);
    }

    [Fact]
    public void BrainInfo_ReadsServiceLimits()
    {
        var info = JsonSerializer.Deserialize<BrainInfo>("""
            {"api_version":"v1","service_version":"x","source_biology":{"dataset":"d","canonical_neuron_count":1,"source_edge_rows":1,"represented_synapses":1,"csr_pair_count":1,"graph_format":"f"},
             "model_configuration":{"model":"m","dt_ms":0.1,"weight_transform":"w","available_transmitter_modes":[],"supported_execution_modes":[],"external_stimulus_note":"n"},
             "service_limits":{"max_sessions":4,"max_whole_brain_sessions":1,"max_steps_per_request":1000,"max_stimulus_entries":256,"max_returned_events":10000,"max_abs_external_current_mV_per_ms":100.0,"max_layout_page":4096,"max_record_frames":512,"max_record_roots":20000,"max_record_snapshot_mb":512}}
            """)!;
        Assert.Equal(BrainServiceLimits.Defaults, info.ServiceLimits);
    }

    private static HttpClient CreateHttpClient(Func<HttpRequestMessage, HttpResponseMessage> handler) =>
        new(new StubHandler(handler)) { BaseAddress = new Uri("http://127.0.0.1:8765/") };

    private static HttpResponseMessage JsonResponse(HttpStatusCode statusCode, string json) =>
        new(statusCode) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(handler(request));
    }
}
