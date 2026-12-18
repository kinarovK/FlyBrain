using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FlyBrain.BrainClient;
using Xunit;

namespace FlyBrain.BrainClient.Tests;

/// <summary>Task 0011 L4: client coverage of plastic sessions (reward, weights, resets) and typed error codes.</summary>
public sealed class PlasticityClientTests
{
    private const string SessionJson = """{"api_version":"v1","session_id":"s1","status":"ready","execution_mode":"mushroom_body","neuron_count":5837,"transmitter_mode":"transmitter","resolved_configuration":{"neural_format":"f","neural_version":1,"transmitter_mode":"transmitter","execution_mode":"mushroom_body"},"plasticity":true}""";

    [Fact]
    public async Task CreateSession_SendsPlasticityOnlyWhenSet()
    {
        var bodies = new List<string>();
        var client = Client(async (request, token) =>
        {
            bodies.Add(await request.Content!.ReadAsStringAsync(token));
            return Json(SessionJson);
        });

        var plastic = await client.CreateSessionAsync(new CreateBrainSessionRequest { ExecutionMode = BrainExecutionMode.MushroomBody, TransmitterMode = BrainTransmitterMode.Transmitter, Plasticity = true });
        await client.CreateSessionAsync(new CreateBrainSessionRequest { ExecutionMode = BrainExecutionMode.Reference });

        Assert.True(plastic.Plasticity);
        Assert.True(JsonDocument.Parse(bodies[0]).RootElement.GetProperty("plasticity").GetBoolean());
        Assert.False(JsonDocument.Parse(bodies[1]).RootElement.TryGetProperty("plasticity", out _)); // frozen requests are unchanged
    }

    [Fact]
    public async Task Reward_PostsValueAndCompartmentsAndReadsTheSummary()
    {
        string? body = null;
        var client = Client(async (request, token) =>
        {
            Assert.Equal((HttpMethod.Post, "/api/v1/brain/sessions/s1/reward"), (request.Method, request.RequestUri!.AbsolutePath));
            body = await request.Content!.ReadAsStringAsync(token);
            return Json("""
                {"session_id":"s1","value":1.0,"dopamine":{"MBON01":1.0,"MBON11":0.0},"pairs_changed":712,"sum_abs_dw":0.21,
                 "weights":{"min_ratio":0.93,"mean_ratio":0.9997,"max_ratio":1.0,"pairs_below_w0":712},"weights_sha256":"ab","reward_count":1,"trial_count":3,"reward_wall_seconds":0.001}
                """);
        });

        var result = await client.RewardAsync("s1", new BrainRewardRequest { Value = 1.0, Compartments = new Dictionary<string, double> { ["MBON01"] = 0.5 } });

        using var document = JsonDocument.Parse(body!);
        Assert.Equal(1.0, document.RootElement.GetProperty("value").GetDouble());
        Assert.Equal(0.5, document.RootElement.GetProperty("compartments").GetProperty("MBON01").GetDouble());
        Assert.Equal((712, 712, 1, 3), (result.PairsChanged, result.Weights.PairsBelowW0, result.RewardCount, result.TrialCount));
        Assert.Equal(1.0, result.Dopamine["MBON01"]);
    }

    [Fact]
    public async Task ResetWithAndWithoutWeights_SendTheDocumentedBodies()
    {
        var bodies = new List<string?>();
        var client = Client(async (request, token) =>
        {
            Assert.Equal("/api/v1/brain/sessions/s1/reset", request.RequestUri!.AbsolutePath);
            bodies.Add(request.Content is null ? null : await request.Content.ReadAsStringAsync(token));
            return Json("""{"session_id":"s1","status":"reset","simulation_step":0,"reset_wall_seconds":0.0}""");
        });

        await client.ResetSessionAsync("s1");
        await client.ResetSessionAsync("s1", resetWeights: false);
        await client.ResetSessionAsync("s1", resetWeights: true);

        Assert.Null(bodies[0]); // the frozen-session request is unchanged
        Assert.False(JsonDocument.Parse(bodies[1]!).RootElement.GetProperty("reset_weights").GetBoolean());
        Assert.True(JsonDocument.Parse(bodies[2]!).RootElement.GetProperty("reset_weights").GetBoolean());
    }

    [Fact]
    public async Task ExportImport_RoundTripsTheBodyIncludingANullCalibrationFingerprint()
    {
        var payload = new byte[8];
        BitConverter.TryWriteBytes(payload.AsSpan(0, 4), 0.25f);
        BitConverter.TryWriteBytes(payload.AsSpan(4, 4), 0.5f);
        var exported = $$"""
            {"format":"flybrain-plastic-weights","version":1,"rule":"kc-mbon-three-factor-v1","parameters":{"tau_e_ms":50.0,"e_max":5.0,"eta":0.05},
             "plasticity_config_version":1,"plasticity_config_sha256":"c","domain_fingerprint":"d","calibration_fingerprint":null,"pair_count":2,
             "pairs_order":"o","w0_sha256":"w","weights_f32_b64":"{{Convert.ToBase64String(payload)}}","weights_sha256":"{{Convert.ToHexStringLower(SHA256.HashData(payload))}}",
             "reward_count":2,"trial_count":5,"note":"n"}
            """;
        string? put = null;
        var client = Client(async (request, token) =>
        {
            if (request.Method == HttpMethod.Get)
            {
                Assert.Equal("/api/v1/brain/sessions/s1/plastic-weights", request.RequestUri!.AbsolutePath);
                return Json(exported);
            }

            Assert.Equal((HttpMethod.Put, "/api/v1/brain/sessions/s2/plastic-weights"), (request.Method, request.RequestUri!.AbsolutePath));
            put = await request.Content!.ReadAsStringAsync(token);
            return Json("""{"session_id":"s2","status":"imported","weights":{"min_ratio":0.5,"mean_ratio":0.7,"max_ratio":1.0,"pairs_below_w0":1},"weights_sha256":"x","reward_count":2,"trial_count":5}""");
        });

        var weights = await client.ExportPlasticWeightsAsync("s1");
        var imported = await client.ImportPlasticWeightsAsync("s2", weights);

        Assert.Equal([0.25f, 0.5f], weights.DecodeWeights());
        Assert.True(weights.ChecksumMatches());
        Assert.Equal("imported", imported.Status);
        using var sent = JsonDocument.Parse(put!);
        using var original = JsonDocument.Parse(exported);
        Assert.Equal(JsonValueKind.Null, sent.RootElement.GetProperty("calibration_fingerprint").ValueKind); // sent although null: the field is required
        foreach (var property in original.RootElement.EnumerateObject().Where(property => property.Name != "parameters"))
        {
            Assert.Equal(property.Value.GetRawText(), sent.RootElement.GetProperty(property.Name).GetRawText());
        }

        Assert.Equal(0.05, sent.RootElement.GetProperty("parameters").GetProperty("eta").GetDouble());
        Assert.Equal(50.0, sent.RootElement.GetProperty("parameters").GetProperty("tau_e_ms").GetDouble());
    }

    [Fact]
    public async Task ResetWeightsAndCompartmentWeights_UseTheirRoutes()
    {
        var client = Client((request, _) => Task.FromResult(request.RequestUri!.AbsolutePath switch
        {
            "/api/v1/brain/sessions/s1/reset-weights" when request.Method == HttpMethod.Post =>
                Json("""{"session_id":"s1","status":"weights_reset","weights":{"min_ratio":1.0,"mean_ratio":1.0,"max_ratio":1.0,"pairs_below_w0":0},"weights_sha256":"w0","reward_count":0,"trial_count":0}"""),
            "/api/v1/brain/sessions/s1/plastic-weights/compartments" when request.Method == HttpMethod.Get =>
                Json("""{"session_id":"s1","weights_sha256":"w","reward_count":1,"trial_count":1,"compartments":[{"compartment":"MBON01","share_pam":1.0,"share_ppl1":0.0,"pairs":2,"mean_ratio":0.9,"min_ratio":0.8,"pairs_below_w0":1}]}"""),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound),
        }));

        Assert.Equal("weights_reset", (await client.ResetPlasticWeightsAsync("s1")).Status);
        var compartment = Assert.Single((await client.GetCompartmentWeightsAsync("s1")).Compartments);
        Assert.Equal(("MBON01", 0.9, 0.8, 1), (compartment.Compartment, compartment.MeanRatio, compartment.MinRatio, compartment.PairsBelowW0));
    }

    [Fact]
    public async Task DomainCompartments_CarryTheirMbonRoots()
    {
        var client = Client((_, _) => Task.FromResult(Json("""
            {"domain":"mushroom_body","rule_version":"r","required_transmitter_mode":"transmitter","summary":{"neurons_by_group":{"MBON":2}},
             "compartments":[{"compartment":"MBON01","mbon_count":2,"kc_mbon_synapses":9022,"dan_mbon_synapses":397,"share_pam":1.0,"share_ppl1":0.0,"share_ppl2":0.0,
                              "label":"PAM","main_dan_types":["PAM01"],"mbon_root_ids":[720575940600000001,720575940600000002]}],
             "preparation_seconds":1.0,"preflight_required_bytes":1}
            """)));

        var domain = await client.GetMushroomBodyDomainAsync();

        Assert.Equal([720575940600000001L, 720575940600000002L], domain.Compartments[0].MbonRootIds);
    }

    public static TheoryData<string, HttpStatusCode, Type> Codes() => new()
    {
        { "GRAPH_NOT_READY", HttpStatusCode.ServiceUnavailable, typeof(GraphNotReadyException) },
        { "LAYOUT_NOT_READY", HttpStatusCode.ServiceUnavailable, typeof(LayoutNotReadyException) },
        { "SESSION_NOT_FOUND", HttpStatusCode.NotFound, typeof(SessionNotFoundException) },
        { "UNKNOWN_ROOT_ID", HttpStatusCode.NotFound, typeof(UnknownRootIdException) },
        { "SESSION_BUSY", HttpStatusCode.Conflict, typeof(SessionBusyException) },
        { "INVALID_CONFIGURATION", HttpStatusCode.UnprocessableEntity, typeof(InvalidConfigurationException) },
        { "UNSUPPORTED_MODE", HttpStatusCode.UnprocessableEntity, typeof(UnsupportedModeException) },
        { "INVALID_STEP_COUNT", HttpStatusCode.UnprocessableEntity, typeof(InvalidStepCountException) },
        { "RECORDING_LIMIT_EXCEEDED", HttpStatusCode.UnprocessableEntity, typeof(RecordingLimitExceededException) },
        { "RESOURCE_LIMIT_EXCEEDED", HttpStatusCode.TooManyRequests, typeof(ResourceLimitExceededException) },
        { "NUMERICAL_FAILURE", HttpStatusCode.Conflict, typeof(NumericalFailureException) },
        { "RUNAWAY_ACTIVITY", HttpStatusCode.Conflict, typeof(RunawayActivityException) },
        { "CALIBRATION_NOT_READY", HttpStatusCode.ServiceUnavailable, typeof(CalibrationNotReadyException) },
        { "CALIBRATION_MISMATCH", HttpStatusCode.Conflict, typeof(CalibrationMismatchException) },
        { "PLASTICITY_UNSUPPORTED_MODE", HttpStatusCode.UnprocessableEntity, typeof(PlasticityUnsupportedModeException) },
        { "PLASTICITY_NOT_ENABLED", HttpStatusCode.Conflict, typeof(PlasticityNotEnabledException) },
        { "INVALID_REWARD", HttpStatusCode.UnprocessableEntity, typeof(InvalidRewardException) },
        { "UNKNOWN_COMPARTMENT", HttpStatusCode.UnprocessableEntity, typeof(UnknownCompartmentException) },
        { "WEIGHTS_FINGERPRINT_MISMATCH", HttpStatusCode.Conflict, typeof(WeightsFingerprintMismatchException) },
        { "WEIGHTS_CHECKSUM_MISMATCH", HttpStatusCode.UnprocessableEntity, typeof(WeightsChecksumMismatchException) },
        { "WEIGHTS_OUT_OF_BOUNDS", HttpStatusCode.UnprocessableEntity, typeof(WeightsOutOfBoundsException) },
        { "WEIGHTS_INVALID", HttpStatusCode.UnprocessableEntity, typeof(WeightsInvalidException) },
        { "INTERNAL_ERROR", HttpStatusCode.InternalServerError, typeof(BrainInternalErrorException) },
        { "SOMETHING_NEW", HttpStatusCode.BadRequest, typeof(BrainServiceException) },
    };

    [Theory]
    [MemberData(nameof(Codes))]
    public async Task EveryStableErrorCode_ArrivesAsItsTypedException(string code, HttpStatusCode status, Type expected)
    {
        var client = Client((_, _) => Task.FromResult(new HttpResponseMessage(status)
        {
            Content = new StringContent("{\"error\":{\"code\":\"" + code + "\",\"message\":\"m\",\"details\":{\"fields\":[\"domain_fingerprint\",\"rule\"]}}}", Encoding.UTF8, "application/json"),
        }));

        var exception = await Assert.ThrowsAnyAsync<BrainServiceException>(() => client.RewardAsync("s1", new BrainRewardRequest { Value = 0 }));

        Assert.Equal(expected, exception.GetType());
        Assert.Equal((code, status), (exception.Code, exception.StatusCode));
        if (exception is WeightsFingerprintMismatchException mismatch)
        {
            Assert.Equal(["domain_fingerprint", "rule"], mismatch.Fields);
        }
    }

    [Fact]
    public void ErrorCodeList_CoversEveryCodeTheServiceRaises()
    {
        var root = FlyBrain.Common.RepositoryLocator.FindRoot(AppContext.BaseDirectory);
        var raised = Directory.EnumerateFiles(Path.Combine(root, "brain_service"), "*.py")
            .SelectMany(path => System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(path), "\"([A-Z][A-Z_]{4,})\"").Select(match => match.Groups[1].Value))
            .Where(value => value.Contains('_') && (value.EndsWith("_READY") || value.EndsWith("_FOUND") || value.EndsWith("_ID") || value.EndsWith("_BUSY") ||
                value.StartsWith("INVALID_") || value.StartsWith("UNSUPPORTED") || value.EndsWith("_EXCEEDED") || value.EndsWith("_FAILURE") ||
                value.EndsWith("_ACTIVITY") || value.StartsWith("CALIBRATION_") || value.StartsWith("PLASTICITY_") || value.StartsWith("WEIGHTS_") ||
                value.StartsWith("UNKNOWN_") || value == "INTERNAL_ERROR"))
            .ToHashSet();

        Assert.NotEmpty(raised);
        Assert.Empty(raised.Except(BrainServiceErrorCodes.All));
    }

    private static BrainServiceClient Client(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder) =>
        new(new HttpClient(new Stub(responder)) { BaseAddress = new Uri("http://127.0.0.1:8765") });

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed class Stub(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => responder(request, cancellationToken);
    }
}
