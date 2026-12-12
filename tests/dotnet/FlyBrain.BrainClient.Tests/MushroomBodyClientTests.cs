using System.Net;
using System.Text;
using System.Text.Json;
using FlyBrain.BrainClient;
using Xunit;

namespace FlyBrain.BrainClient.Tests;

/// <summary>Task 0011 L1: client support for the mushroom_body domain.</summary>
public sealed class MushroomBodyClientTests
{
    [Fact]
    public async Task CreateSession_SerializesTheMushroomBodyModeInSnakeCase()
    {
        string? body = null;
        var client = Client(async (request, token) =>
        {
            body = await request.Content!.ReadAsStringAsync(token);
            return Json("""{"api_version":"v1","session_id":"s","status":"ready","execution_mode":"mushroom_body","neuron_count":5837,"transmitter_mode":"transmitter","resolved_configuration":{"neural_format":"f","neural_version":1,"transmitter_mode":"transmitter","execution_mode":"mushroom_body"}}""");
        });

        var session = await client.CreateSessionAsync(new CreateBrainSessionRequest { ExecutionMode = BrainExecutionMode.MushroomBody, TransmitterMode = BrainTransmitterMode.Transmitter });

        using var document = JsonDocument.Parse(body!);
        Assert.Equal("mushroom_body", document.RootElement.GetProperty("execution_mode").GetString());
        Assert.Equal("transmitter", document.RootElement.GetProperty("transmitter_mode").GetString());
        Assert.Equal((BrainExecutionMode.MushroomBody, 5837), (session.ExecutionMode, session.NeuronCount));
    }

    [Fact]
    public async Task GetMushroomBodyChannels_ReadsTheChannelListWithInt64Roots()
    {
        var client = Client((request, _) =>
        {
            Assert.Equal((HttpMethod.Get, "/api/v1/brain/domains/mushroom_body/channels"), (request.Method, request.RequestUri!.AbsolutePath));
            return Task.FromResult(Json("""
                {"domain":"mushroom_body","rule_version":"mushroom-body-domain-v1","order":"pn_kc_synapses descending, then glomerulus name","channel_count":2,
                 "channels":[{"channel_id":"glom-DP1m","rank":1,"glomerulus":"DP1m","pn_cell_types":["DP1m_adPN"],"root_ids":[720575940604407468,720575940623001298],"pn_kc_synapses":16636,"kcs_contacted":1154},
                             {"channel_id":"glom-DA1","rank":2,"glomerulus":"DA1","pn_cell_types":["DA1_lPN"],"root_ids":[720575940601000001],"pn_kc_synapses":9415,"kcs_contacted":692}],
                 "note":"A channel is one glomerulus."}
                """));
        });

        var channels = await client.GetMushroomBodyChannelsAsync();

        Assert.Equal(2, channels.ChannelCount);
        Assert.Equal(720575940623001298, channels.Channels[0].RootIds[1]);
        Assert.Equal("glom-DA1", channels.Find("DA1")!.ChannelId);
        Assert.Null(channels.Find("da1"));
    }

    [Fact]
    public async Task GetMushroomBodyDomain_ReadsCountsCompartmentsAndMemory()
    {
        var client = Client((request, _) =>
        {
            Assert.Equal("/api/v1/brain/domains/mushroom_body", request.RequestUri!.AbsolutePath);
            return Task.FromResult(Json("""
                {"domain":"mushroom_body","rule_version":"mushroom-body-domain-v1","required_transmitter_mode":"transmitter",
                 "summary":{"neurons":5837,"neurons_by_group":{"PN":229,"KCg":2489}},
                 "compartments":[{"compartment":"MBON01","mbon_count":2,"kc_mbon_synapses":9022,"kc_input_synapses":{"KCg":7654},"kc_input_neuropils":{"MB_ML":7160},"dan_mbon_synapses":397,"dan_synapses":{"PAM":397,"PPL1":0,"PPL2":0},"share_pam":1.0,"share_ppl1":0.0,"share_ppl2":0.0,"label":"PAM","main_dan_types":["PAM01","PAM02"]}],
                 "preparation_seconds":9.6,"preflight_required_bytes":46394869,"rss_before_bytes":100,"rss_after_bytes":200,"note":"n"}
                """));
        });

        var domain = await client.GetMushroomBodyDomainAsync();

        Assert.Equal(229, domain.NeuronsByGroup["PN"]);
        Assert.Equal(("PAM", 1.0), (domain.Compartments[0].Label, domain.Compartments[0].SharePam));
        Assert.Equal((46394869L, 200L), (domain.PreflightRequiredBytes, domain.RssAfterBytes));
    }

    [Fact]
    public async Task GetMushroomBodyOdours_ReadsTheCalibratedOdourSet()
    {
        var client = Client((request, _) =>
        {
            Assert.Equal((HttpMethod.Get, "/api/v1/brain/domains/mushroom_body/odours"), (request.Method, request.RequestUri!.AbsolutePath));
            return Task.FromResult(Json("""
                {"domain":"mushroom_body","rule_version":"mushroom-body-domain-v1","domain_fingerprint":"abc","calibration_artifact":"modules/learning/config/mb-calibration-v1.json",
                 "drive_ms":50.0,"drive_steps":500,"settle_steps":500,"mean_jaccard":0.085,"max_jaccard":0.234,"odour_count":2,
                 "odours":[{"odour_id":"odour-02","rank":1,"glomeruli":["VA6","VM3","V","DC4"],"channel_ids":["glom-VA6","glom-VM3","glom-V","glom-DC4"],"pn_root_ids":[720575940604407468,720575940623001298],"amplitude_factor":1.0,"amplitude_mV_per_ms":20.0,"kc_fraction":0.0222,"kc_active":115},
                           {"odour_id":"odour-07","rank":2,"glomeruli":["DA1","VA2","DL1","DM2","DM4"],"channel_ids":["glom-DA1","glom-VA2","glom-DL1","glom-DM2","glom-DM4"],"pn_root_ids":[720575940601000001],"amplitude_factor":1.26,"amplitude_mV_per_ms":25.2,"kc_fraction":0.05,"kc_active":259}],
                 "note":"not real odours"}
                """));
        });

        var odours = await client.GetMushroomBodyOdoursAsync();

        Assert.Equal((2, 500, 500), (odours.OdourCount, odours.DriveSteps, odours.SettleSteps));
        Assert.Equal(720575940623001298, odours.Odours[0].PnRootIds[1]);
        Assert.Equal(25.2, odours.Find("odour-07")!.AmplitudeMillivoltsPerMs);
        Assert.Equal("odour-07", odours.Find("2")!.OdourId);
        Assert.Null(odours.Find("odour-99"));
    }

    [Fact]
    public async Task GetMushroomBodyOdours_SurfacesTheCalibrationErrorCodes()
    {
        var client = Client((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Conflict)
        {
            Content = new StringContent("""{"error":{"code":"CALIBRATION_MISMATCH","message":"other domain","details":{"domain_fingerprint":"a","artifact_fingerprint":"b"}}}""", Encoding.UTF8, "application/json"),
        }));

        var error = await Assert.ThrowsAnyAsync<BrainServiceException>(() => client.GetMushroomBodyOdoursAsync());

        Assert.Equal((HttpStatusCode.Conflict, "CALIBRATION_MISMATCH"), (error.StatusCode, error.Code));
    }

    [Fact]
    public async Task ClientsWithoutSupportThrowNotSupported()
    {
        IBrainServiceClient minimal = new MinimalClient();
        await Assert.ThrowsAsync<NotSupportedException>(() => minimal.GetMushroomBodyChannelsAsync());
        await Assert.ThrowsAsync<NotSupportedException>(() => minimal.GetMushroomBodyDomainAsync());
        await Assert.ThrowsAsync<NotSupportedException>(() => minimal.GetMushroomBodyOdoursAsync());
    }

    private static BrainServiceClient Client(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder) =>
        new(new HttpClient(new Stub(responder)) { BaseAddress = new Uri("http://127.0.0.1:8765") });

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed class Stub(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => responder(request, cancellationToken);
    }

    private sealed class MinimalClient : IBrainServiceClient
    {
        public Task<BrainReadiness> GetReadinessAsync(CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<BrainInfo> GetBrainInfoAsync(CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<BrainSession> CreateSessionAsync(CreateBrainSessionRequest request, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<BrainStepResult> StepAsync(string sessionId, BrainStepRequest request, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<BrainSessionState> GetSessionStateAsync(string sessionId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<SessionRootsPage> GetSessionRootsAsync(string sessionId, int offset = 0, int limit = 64, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<SessionLayoutPage> GetSessionLayoutAsync(string sessionId, int offset = 0, int limit = 1024, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<NeuronDiagnostic> GetNeuronDiagnosticAsync(string sessionId, long rootId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<BrainReadoutSnapshot> ReadoutAsync(string sessionId, IReadOnlyList<long> rootIds, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<BrainResetResult> ResetSessionAsync(string sessionId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task DeleteSessionAsync(string sessionId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
    }
}
