using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FlyBrain.BrainClient;

public enum BrainExecutionMode
{
    Reference,
    Whole,

    /// <summary>Mushroom-body domain (task 0011 L1): requires <see cref="BrainTransmitterMode.Transmitter"/>.</summary>
    MushroomBody,
}

public enum BrainTransmitterMode
{
    Unsigned,
    Transmitter,
}

public sealed class BrainReadyResult
{
    [JsonPropertyName("status")]
    public required string Status { get; init; }

    [JsonPropertyName("dataset")]
    public string? Dataset { get; init; }

    [JsonPropertyName("graph_format")]
    public string? GraphFormat { get; init; }

    [JsonPropertyName("canonical_neuron_count")]
    public int? CanonicalNeuronCount { get; init; }

    [JsonPropertyName("startup_timings")]
    public required Dictionary<string, double> StartupTimings { get; init; }

    [JsonPropertyName("service_version")]
    public required string ServiceVersion { get; init; }
}

public sealed record BrainReadiness(HttpStatusCode StatusCode, BrainReadyResult Result)
{
    public bool IsReady => StatusCode == HttpStatusCode.OK &&
        string.Equals(Result.Status, "ready", StringComparison.OrdinalIgnoreCase);
}

public sealed class BrainInfo
{
    [JsonPropertyName("api_version")]
    public required string ApiVersion { get; init; }

    [JsonPropertyName("service_version")]
    public required string ServiceVersion { get; init; }

    [JsonPropertyName("source_biology")]
    public required BrainSourceBiology SourceBiology { get; init; }

    [JsonPropertyName("model_configuration")]
    public required BrainModelConfiguration ModelConfiguration { get; init; }

    /// <summary>Configured resource limits (null for services older than sprint V4).</summary>
    [JsonPropertyName("service_limits")]
    public BrainServiceLimits? ServiceLimits { get; init; }
}

/// <summary>Resource limits of the brain service, for validating requests before sending them.</summary>
public sealed record BrainServiceLimits
{
    [JsonPropertyName("max_sessions")] public int MaxSessions { get; init; }
    [JsonPropertyName("max_whole_brain_sessions")] public int MaxWholeBrainSessions { get; init; }
    [JsonPropertyName("max_steps_per_request")] public int MaxStepsPerRequest { get; init; }
    [JsonPropertyName("max_stimulus_entries")] public int MaxStimulusEntries { get; init; }
    [JsonPropertyName("max_returned_events")] public int MaxReturnedEvents { get; init; }
    [JsonPropertyName("max_abs_external_current_mV_per_ms")] public double MaxAbsExternalCurrent { get; init; }
    [JsonPropertyName("max_layout_page")] public int MaxLayoutPage { get; init; }
    [JsonPropertyName("max_record_frames")] public int MaxRecordFrames { get; init; }
    [JsonPropertyName("max_record_roots")] public int MaxRecordRoots { get; init; }
    [JsonPropertyName("max_record_snapshot_mb")] public int MaxRecordSnapshotMegabytes { get; init; }

    /// <summary>The shipped defaults (brain/configs/brain-service-v1.default.json), for services that do not report limits.</summary>
    public static BrainServiceLimits Defaults { get; } = new()
    {
        MaxSessions = 4, MaxWholeBrainSessions = 1, MaxStepsPerRequest = 1000, MaxStimulusEntries = 256, MaxReturnedEvents = 10000,
        MaxAbsExternalCurrent = 100.0, MaxLayoutPage = 4096, MaxRecordFrames = 512, MaxRecordRoots = 20000, MaxRecordSnapshotMegabytes = 512,
    };
}

public sealed class BrainHopsRequest
{
    [JsonPropertyName("source_root_ids")]
    public required IReadOnlyList<long> SourceRootIds { get; init; }

    [JsonPropertyName("max_hops")]
    public int MaxHops { get; init; } = 6;
}

/// <summary>Directed synaptic distance of every session root (in /roots order) from the source roots.</summary>
public sealed class BrainHops
{
    [JsonPropertyName("session_id")] public required string SessionId { get; init; }
    [JsonPropertyName("root_ids_order")] public required string RootIdsOrder { get; init; }
    [JsonPropertyName("max_hops")] public required int MaxHops { get; init; }
    [JsonPropertyName("graph_hops_i8_b64")] public required string GraphHopsBase64 { get; init; }
    [JsonPropertyName("hop_counts")] public required List<int> HopCounts { get; init; }
    [JsonPropertyName("domain_hops_i8_b64")] public string? DomainHopsBase64 { get; init; }

    /// <summary>Graph distance per root (-1 = not reached within MaxHops).</summary>
    public sbyte[] GraphHops() => Decode(GraphHopsBase64);

    /// <summary>The domain's own hop labels (reference: distance from the ORN_DA1 inputs), or null.</summary>
    public sbyte[]? DomainHops() => DomainHopsBase64 is null ? null : Decode(DomainHopsBase64);

    private static sbyte[] Decode(string base64) => (sbyte[])(Array)Convert.FromBase64String(base64);
}

/// <summary>One glomerulus ("odour") channel of the mushroom_body domain: stimulate all of its PN roots together.</summary>
public sealed class GlomerulusChannel
{
    [JsonPropertyName("channel_id")] public required string ChannelId { get; init; }
    [JsonPropertyName("rank")] public required int Rank { get; init; }
    [JsonPropertyName("glomerulus")] public required string Glomerulus { get; init; }
    [JsonPropertyName("pn_cell_types")] public required List<string> PnCellTypes { get; init; }
    [JsonPropertyName("root_ids")] public required List<long> RootIds { get; init; }
    [JsonPropertyName("pn_kc_synapses")] public required int PnKcSynapses { get; init; }
    [JsonPropertyName("kcs_contacted")] public required int KcsContacted { get; init; }
}

/// <summary>GET /api/v1/brain/domains/mushroom_body/channels: channels in the spec order (PN->KC synapses descending).</summary>
public sealed class MushroomBodyChannels
{
    [JsonPropertyName("domain")] public required string Domain { get; init; }
    [JsonPropertyName("rule_version")] public required string RuleVersion { get; init; }
    [JsonPropertyName("order")] public required string Order { get; init; }
    [JsonPropertyName("channel_count")] public required int ChannelCount { get; init; }
    [JsonPropertyName("channels")] public required List<GlomerulusChannel> Channels { get; init; }
    [JsonPropertyName("note")] public string Note { get; init; } = string.Empty;

    /// <summary>The channel of a glomerulus (case-sensitive, e.g. "DA1"), or null.</summary>
    public GlomerulusChannel? Find(string glomerulus) => Channels.FirstOrDefault(channel => channel.Glomerulus == glomerulus);
}

/// <summary>One calibrated odour channel (task 0011 L2): 4-8 glomeruli driven together. Not a real odour.</summary>
public sealed class CalibratedOdour
{
    [JsonPropertyName("odour_id")] public required string OdourId { get; init; }
    [JsonPropertyName("rank")] public required int Rank { get; init; }
    [JsonPropertyName("glomeruli")] public required List<string> Glomeruli { get; init; }
    [JsonPropertyName("channel_ids")] public required List<string> ChannelIds { get; init; }
    [JsonPropertyName("pn_root_ids")] public required List<long> PnRootIds { get; init; }
    [JsonPropertyName("amplitude_factor")] public required double AmplitudeFactor { get; init; }
    [JsonPropertyName("amplitude_mV_per_ms")] public required double AmplitudeMillivoltsPerMs { get; init; }
    [JsonPropertyName("kc_fraction")] public required double KcFraction { get; init; }
    [JsonPropertyName("kc_active")] public required int KcActive { get; init; }
}

/// <summary>
/// GET /api/v1/brain/domains/mushroom_body/odours: the calibrated odour set of the L2 artifact
/// (served only when the artifact's domain fingerprint matches the prepared domain).
/// </summary>
public sealed class MushroomBodyOdours
{
    [JsonPropertyName("domain")] public required string Domain { get; init; }
    [JsonPropertyName("rule_version")] public required string RuleVersion { get; init; }
    [JsonPropertyName("domain_fingerprint")] public required string DomainFingerprint { get; init; }
    [JsonPropertyName("calibration_artifact")] public required string CalibrationArtifact { get; init; }
    [JsonPropertyName("drive_ms")] public required double DriveMs { get; init; }
    [JsonPropertyName("drive_steps")] public required int DriveSteps { get; init; }
    [JsonPropertyName("settle_steps")] public required int SettleSteps { get; init; }
    [JsonPropertyName("mean_jaccard")] public required double MeanJaccard { get; init; }
    [JsonPropertyName("max_jaccard")] public required double MaxJaccard { get; init; }
    [JsonPropertyName("odour_count")] public required int OdourCount { get; init; }
    [JsonPropertyName("odours")] public required List<CalibratedOdour> Odours { get; init; }
    [JsonPropertyName("note")] public string Note { get; init; } = string.Empty;

    /// <summary>The odour with this id (e.g. "odour-07") or 1-based rank as text (e.g. "1"), or null.</summary>
    public CalibratedOdour? Find(string idOrRank) =>
        Odours.FirstOrDefault(odour => odour.OdourId == idOrRank)
        ?? (int.TryParse(idOrRank, out var rank) ? Odours.FirstOrDefault(odour => odour.Rank == rank) : null);
}

/// <summary>One compartment (MBON cell type) with its DAN coverage (learning spec section 5).</summary>
public sealed class MushroomBodyCompartment
{
    [JsonPropertyName("compartment")] public required string Compartment { get; init; }
    [JsonPropertyName("mbon_count")] public required int MbonCount { get; init; }
    [JsonPropertyName("kc_mbon_synapses")] public required int KcMbonSynapses { get; init; }
    [JsonPropertyName("dan_mbon_synapses")] public required int DanMbonSynapses { get; init; }
    [JsonPropertyName("share_pam")] public required double SharePam { get; init; }
    [JsonPropertyName("share_ppl1")] public required double SharePpl1 { get; init; }
    [JsonPropertyName("share_ppl2")] public required double SharePpl2 { get; init; }
    [JsonPropertyName("label")] public required string Label { get; init; }
    [JsonPropertyName("main_dan_types")] public required List<string> MainDanTypes { get; init; }

    /// <summary>The MBONs of this compartment, ascending (task 0011 L4; empty for older services).</summary>
    [JsonPropertyName("mbon_root_ids")] public List<long> MbonRootIds { get; init; } = [];
}

/// <summary>GET /api/v1/brain/domains/mushroom_body: counts, compartments and preparation cost.</summary>
public sealed class MushroomBodyDomainInfo
{
    [JsonPropertyName("domain")] public required string Domain { get; init; }
    [JsonPropertyName("rule_version")] public required string RuleVersion { get; init; }
    [JsonPropertyName("required_transmitter_mode")] public required string RequiredTransmitterMode { get; init; }
    [JsonPropertyName("summary")] public required System.Text.Json.JsonElement Summary { get; init; }
    [JsonPropertyName("compartments")] public required List<MushroomBodyCompartment> Compartments { get; init; }
    [JsonPropertyName("preparation_seconds")] public required double PreparationSeconds { get; init; }
    [JsonPropertyName("preflight_required_bytes")] public required long PreflightRequiredBytes { get; init; }
    [JsonPropertyName("rss_before_bytes")] public long? RssBeforeBytes { get; init; }
    [JsonPropertyName("rss_after_bytes")] public long? RssAfterBytes { get; init; }
    [JsonPropertyName("peak_rss_after_bytes")] public long? PeakRssAfterBytes { get; init; }
    [JsonPropertyName("note")] public string Note { get; init; } = string.Empty;

    /// <summary>Neurons per group (PN, KCg, KCab, KCapbp, MBON, PAM, PPL1, PPL2, APL, DPM).</summary>
    public IReadOnlyDictionary<string, int> NeuronsByGroup =>
        Summary.GetProperty("neurons_by_group").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetInt32());
}

public sealed class BrainSourceBiology
{
    [JsonPropertyName("dataset")]
    public required string Dataset { get; init; }

    [JsonPropertyName("canonical_neuron_count")]
    public required int CanonicalNeuronCount { get; init; }

    [JsonPropertyName("source_edge_rows")]
    public required int SourceEdgeRows { get; init; }

    [JsonPropertyName("represented_synapses")]
    public required int RepresentedSynapses { get; init; }

    [JsonPropertyName("csr_pair_count")]
    public required int CsrPairCount { get; init; }

    [JsonPropertyName("graph_format")]
    public required string GraphFormat { get; init; }
}

public sealed class BrainModelConfiguration
{
    [JsonPropertyName("model")]
    public required string Model { get; init; }

    [JsonPropertyName("dt_ms")]
    public required double DtMilliseconds { get; init; }

    [JsonPropertyName("weight_transform")]
    public required string WeightTransform { get; init; }

    [JsonPropertyName("available_transmitter_modes")]
    public required List<string> AvailableTransmitterModes { get; init; }

    [JsonPropertyName("supported_execution_modes")]
    public required List<string> SupportedExecutionModes { get; init; }

    [JsonPropertyName("external_stimulus_note")]
    public required string ExternalStimulusNote { get; init; }
}

public sealed class CreateBrainSessionRequest
{
    [JsonPropertyName("execution_mode")]
    public BrainExecutionMode ExecutionMode { get; init; } = BrainExecutionMode.Reference;

    [JsonPropertyName("transmitter_mode")]
    public BrainTransmitterMode TransmitterMode { get; init; } = BrainTransmitterMode.Unsigned;

    /// <summary>
    /// True: a plastic session (mushroom_body only; task 0011 L3) with its own KC->MBON weights and eligibility traces.
    /// Null (default) is not sent, so the request is unchanged for frozen sessions.
    /// </summary>
    [JsonPropertyName("plasticity")]
    public bool? Plasticity { get; init; }
}

public sealed class BrainSession
{
    [JsonPropertyName("api_version")]
    public required string ApiVersion { get; init; }

    [JsonPropertyName("session_id")]
    public required string SessionId { get; init; }

    [JsonPropertyName("status")]
    public required string Status { get; init; }

    [JsonPropertyName("execution_mode")]
    public required BrainExecutionMode ExecutionMode { get; init; }

    [JsonPropertyName("neuron_count")]
    public required int NeuronCount { get; init; }

    [JsonPropertyName("transmitter_mode")]
    public required string TransmitterMode { get; init; }

    [JsonPropertyName("resolved_configuration")]
    public required BrainResolvedConfiguration ResolvedConfiguration { get; init; }

    /// <summary>True for a plastic session (false for services older than task 0011 L3).</summary>
    [JsonPropertyName("plasticity")]
    public bool Plasticity { get; init; }
}

public sealed class BrainResolvedConfiguration
{
    [JsonPropertyName("neural_format")]
    public required string NeuralFormat { get; init; }

    [JsonPropertyName("neural_version")]
    public required int NeuralVersion { get; init; }

    [JsonPropertyName("transmitter_mode")]
    public required BrainTransmitterMode TransmitterMode { get; init; }

    [JsonPropertyName("execution_mode")]
    public required BrainExecutionMode ExecutionMode { get; init; }
}

public sealed class BrainStepRequest
{
    [JsonPropertyName("steps")]
    public required int Steps { get; init; }

    [JsonPropertyName("stimulus")]
    public IReadOnlyList<BrainStimulus>? Stimulus { get; init; }

    [JsonPropertyName("max_returned_events")]
    public int? MaxReturnedEvents { get; init; }

    /// <summary>Optional activity recording; when null the request is unchanged.</summary>
    [JsonPropertyName("record")]
    public BrainRecordRequest? Record { get; init; }
}

public sealed record BrainStimulus(
    [property: JsonPropertyName("root_id")] long RootId,
    [property: JsonPropertyName("amplitude")] double Amplitude);

public sealed class BrainStepResult
{
    [JsonPropertyName("api_version")]
    public required string ApiVersion { get; init; }

    [JsonPropertyName("session_id")]
    public required string SessionId { get; init; }

    [JsonPropertyName("starting_step")]
    public required int StartingStep { get; init; }

    [JsonPropertyName("ending_step")]
    public required int EndingStep { get; init; }

    [JsonPropertyName("simulated_ms")]
    public required double SimulatedMilliseconds { get; init; }

    [JsonPropertyName("steps_executed")]
    public required int StepsExecuted { get; init; }

    [JsonPropertyName("total_spikes")]
    public required int TotalSpikes { get; init; }

    [JsonPropertyName("unique_spiking_neurons")]
    public required int UniqueSpikingNeurons { get; init; }

    [JsonPropertyName("active_fraction")]
    public required double ActiveFraction { get; init; }

    [JsonPropertyName("peak_simultaneous_spike_count")]
    public required int PeakSimultaneousSpikeCount { get; init; }

    [JsonPropertyName("peak_simultaneous_spike_fraction")]
    public required double PeakSimultaneousSpikeFraction { get; init; }

    [JsonPropertyName("safety_status")]
    public required string SafetyStatus { get; init; }

    [JsonPropertyName("events")]
    public required List<BrainStepEvent> Events { get; init; }

    [JsonPropertyName("events_truncated")]
    public required bool EventsTruncated { get; init; }

    [JsonPropertyName("returned_event_count")]
    public required int ReturnedEventCount { get; init; }

    [JsonPropertyName("engine_wall_seconds")]
    public required double EngineWallSeconds { get; init; }

    /// <summary>Present only when the request asked for a recording.</summary>
    [JsonPropertyName("recording")]
    public BrainStepRecording? Recording { get; init; }
}

public sealed record BrainStepEvent(
    [property: JsonPropertyName("step")] int Step,
    [property: JsonPropertyName("root_id")] long RootId);

public sealed class BrainSessionState
{
    [JsonPropertyName("session_id")]
    public required string SessionId { get; init; }

    [JsonPropertyName("simulation_step")]
    public required int SimulationStep { get; init; }

    [JsonPropertyName("simulated_ms")]
    public required double SimulatedMilliseconds { get; init; }

    [JsonPropertyName("total_accumulated_spikes")]
    public required int TotalAccumulatedSpikes { get; init; }

    [JsonPropertyName("active_neuron_count")]
    public required int ActiveNeuronCount { get; init; }

    [JsonPropertyName("safety_status")]
    public required string SafetyStatus { get; init; }

    [JsonPropertyName("membrane_mV")]
    public required BrainMembraneSummary MembraneMillivolts { get; init; }
}

public sealed class SessionRootsPage
{
    [JsonPropertyName("session_id")]
    public required string SessionId { get; init; }

    [JsonPropertyName("offset")]
    public required int Offset { get; init; }

    [JsonPropertyName("limit")]
    public required int Limit { get; init; }

    [JsonPropertyName("returned_count")]
    public required int ReturnedCount { get; init; }

    [JsonPropertyName("total_root_count")]
    public required int TotalRootCount { get; init; }

    [JsonPropertyName("root_ids")]
    public required List<long> RootIds { get; init; }
}

public sealed class SessionLayoutPage
{
    [JsonPropertyName("session_id")]
    public required string SessionId { get; init; }

    [JsonPropertyName("offset")]
    public required int Offset { get; init; }

    [JsonPropertyName("limit")]
    public required int Limit { get; init; }

    [JsonPropertyName("returned_count")]
    public required int ReturnedCount { get; init; }

    [JsonPropertyName("total_root_count")]
    public required int TotalRootCount { get; init; }

    /// <summary>Always "um" (micrometres, FAFB space).</summary>
    [JsonPropertyName("coordinate_unit")]
    public required string CoordinateUnit { get; init; }

    /// <summary>Same order as <see cref="SessionRootsPage.RootIds"/>: ascending numeric root ID.</summary>
    [JsonPropertyName("entries")]
    public required List<NeuronLayoutEntry> Entries { get; init; }

    /// <summary>SHA-256 identifying the positions artifacts (null for services older than sprint V4).</summary>
    [JsonPropertyName("positions_checksum")]
    public string? PositionsChecksum { get; init; }
}

public sealed class NeuronLayoutEntry
{
    [JsonPropertyName("root_id")]
    public required long RootId { get; init; }

    [JsonPropertyName("x")]
    public required float X { get; init; }

    [JsonPropertyName("y")]
    public required float Y { get; init; }

    [JsonPropertyName("z")]
    public required float Z { get; init; }

    /// <summary>
    /// False for a root without FlyWire annotation: X/Y/Z are then a placeholder
    /// (mean of annotated graph neighbours) and must not be shown as a real position.
    /// </summary>
    [JsonPropertyName("has_position")]
    public required bool HasPosition { get; init; }

    [JsonPropertyName("super_class")]
    public string? SuperClass { get; init; }

    [JsonPropertyName("cell_class")]
    public string? CellClass { get; init; }

    [JsonPropertyName("cell_type")]
    public string? CellType { get; init; }

    [JsonPropertyName("side")]
    public string? Side { get; init; }
}

public sealed class NeuronDiagnostic
{
    [JsonPropertyName("session_id")]
    public required string SessionId { get; init; }

    [JsonPropertyName("root_id")]
    public required long RootId { get; init; }

    [JsonPropertyName("membrane_mV")]
    public required double MembraneMillivolts { get; init; }

    [JsonPropertyName("refractory_steps")]
    public required int RefractorySteps { get; init; }

    [JsonPropertyName("cumulative_spike_count")]
    public required int CumulativeSpikeCount { get; init; }

    [JsonPropertyName("first_spike_step")]
    public int? FirstSpikeStep { get; init; }

    [JsonPropertyName("note")]
    public required string Note { get; init; }
}

public sealed class BrainReadoutRequest
{
    [JsonPropertyName("root_ids")]
    public required IReadOnlyList<long> RootIds { get; init; }
}

public sealed class BrainReadoutSnapshot
{
    [JsonPropertyName("session_id")]
    public required string SessionId { get; init; }

    [JsonPropertyName("simulation_step")]
    public required int SimulationStep { get; init; }

    [JsonPropertyName("simulated_ms")]
    public required double SimulatedMilliseconds { get; init; }

    [JsonPropertyName("returned_count")]
    public required int ReturnedCount { get; init; }

    [JsonPropertyName("neurons")]
    public required List<BrainReadoutNeuron> Neurons { get; init; }
}

public sealed class BrainReadoutNeuron
{
    [JsonPropertyName("root_id")]
    public required long RootId { get; init; }

    [JsonPropertyName("membrane_mV")]
    public required double MembraneMillivolts { get; init; }

    [JsonPropertyName("refractory_steps")]
    public required int RefractorySteps { get; init; }

    [JsonPropertyName("cumulative_spike_count")]
    public required int CumulativeSpikeCount { get; init; }

    [JsonPropertyName("first_spike_step")]
    public int? FirstSpikeStep { get; init; }

    [JsonPropertyName("note")]
    public required string Note { get; init; }
}

public sealed class BrainMembraneSummary
{
    [JsonPropertyName("min")]
    public required double Minimum { get; init; }

    [JsonPropertyName("mean")]
    public required double Mean { get; init; }

    [JsonPropertyName("max")]
    public required double Maximum { get; init; }
}

public sealed class BrainResetResult
{
    [JsonPropertyName("session_id")]
    public required string SessionId { get; init; }

    [JsonPropertyName("status")]
    public required string Status { get; init; }

    [JsonPropertyName("simulation_step")]
    public required int SimulationStep { get; init; }

    [JsonPropertyName("reset_wall_seconds")]
    public required double ResetWallSeconds { get; init; }
}

public sealed class BrainServiceErrorEnvelope
{
    [JsonPropertyName("error")]
    public required BrainServiceError Error { get; init; }
}

public sealed class BrainServiceError
{
    [JsonPropertyName("code")]
    public required string Code { get; init; }

    [JsonPropertyName("message")]
    public required string Message { get; init; }

    [JsonPropertyName("details")]
    public JsonElement? Details { get; init; }
}
