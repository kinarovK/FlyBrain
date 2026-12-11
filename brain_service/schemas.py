from __future__ import annotations

from typing import Annotated, Any, Literal

from pydantic import BaseModel, ConfigDict, Field, field_validator


class PublicModel(BaseModel):
    model_config = ConfigDict(extra="forbid")


RootId = Annotated[int, Field(ge=0, le=9_223_372_036_854_775_807)]


class StimulusEntry(PublicModel):
    root_id: int = Field(ge=0, le=9_223_372_036_854_775_807)
    amplitude: float

    @field_validator("amplitude")
    @classmethod
    def finite(cls, value: float) -> float:
        if value != value or value in (float("inf"), float("-inf")):
            raise ValueError("amplitude must be finite")
        return value


class CreateSessionRequest(PublicModel):
    execution_mode: Literal["reference", "whole", "mushroom_body"] = "reference"
    transmitter_mode: Literal["unsigned", "transmitter"] = "unsigned"
    plasticity: bool = Field(default=False, description="Plastic KC->MBON weights and eligibility traces (task 0011 L3, rule kc-mbon-three-factor-v1). Only execution_mode 'mushroom_body'; otherwise 422 PLASTICITY_UNSUPPORTED_MODE. Without a reward call a plastic session behaves bit-identically to a frozen one.")


class ResolvedConfigIdentity(PublicModel):
    neural_format: str
    neural_version: int
    transmitter_mode: Literal["unsigned", "transmitter"]
    execution_mode: Literal["reference", "whole", "mushroom_body"]


RecordField = Literal["membrane", "spikes"]


class TopChangedRoots(PublicModel):
    top_changed: int = Field(ge=1, description="Record only the k roots that changed most over the request: every root that spiked first, then the largest absolute membrane change from the baseline at any frame; ties by ascending root ID. k <= max_record_roots; capped at the domain size.")


class RecordingRequest(PublicModel):
    every_steps: int = Field(ge=1, description="Take one frame after every k steps; a final partial chunk also produces a frame.")
    roots: Literal["session"] | list[RootId] | TopChangedRoots = Field(default="session", description='"session" records every session root in GET .../roots order; a list records those roots in the given order; {"top_changed": k} records the k most changed roots (level of detail), returned in ascending root-ID order.')
    fields: list[RecordField] = Field(default_factory=lambda: ["membrane", "spikes"], min_length=1)

    @field_validator("roots")
    @classmethod
    def unique_roots(cls, value: str | list[int] | TopChangedRoots) -> str | list[int] | TopChangedRoots:
        if isinstance(value, list):
            if not value:
                raise ValueError("roots must not be empty")
            if len(set(value)) != len(value):
                raise ValueError("roots must be unique")
        return value

    @field_validator("fields")
    @classmethod
    def unique_fields(cls, value: list[str]) -> list[str]:
        if len(set(value)) != len(value):
            raise ValueError("fields must be unique")
        return value


class StepRequest(PublicModel):
    steps: int = Field(ge=1)
    stimulus: list[StimulusEntry] = Field(default_factory=list)
    max_returned_events: int | None = Field(default=None, ge=1)
    record: RecordingRequest | None = Field(default=None, description="Optional activity recording. Without it the response is unchanged.")


class ErrorDetail(PublicModel):
    code: str
    message: str
    details: dict[str, Any] = Field(default_factory=dict)


class ErrorEnvelope(PublicModel):
    error: ErrorDetail


class LiveResponse(PublicModel):
    status: Literal["live"]
    service_version: str


class ReadyResponse(PublicModel):
    status: str
    dataset: str | None
    graph_format: str | None
    canonical_neuron_count: int | None
    startup_timings: dict[str, float]
    service_version: str


class CreateSessionResponse(PublicModel):
    api_version: str
    session_id: str
    status: str
    execution_mode: Literal["reference", "whole", "mushroom_body"]
    neuron_count: int
    transmitter_mode: str
    resolved_configuration: ResolvedConfigIdentity
    plasticity: bool = False


class SessionResponse(PublicModel):
    session_id: str
    status: str
    execution_mode: Literal["reference", "whole", "mushroom_body"]
    simulation_step: int
    neuron_count: int
    resolved_configuration: ResolvedConfigIdentity
    plasticity: bool = False


class StepEvent(PublicModel):
    step: int
    root_id: int


class RecordingFrame(PublicModel):
    step: int = Field(description="Session simulation step after the chunk that produced this frame.")
    membrane_delta_f16_b64: str | None = Field(default=None, description="Membrane minus the recording baseline (mV) of the recorded roots as little-endian float16, base64; present when 'membrane' was recorded. Membrane = baseline_membrane_f32 + delta.")
    spike_indices: list[int] | None = Field(default=None, description="Ascending indices into the recorded roots that spiked since the previous frame; present when 'spikes' was recorded.")
    spike_counts: list[int] | None = Field(default=None, description="Spikes of each root in spike_indices during this frame's chunk (same order); present when 'spikes' was recorded and every_steps > 1.")


class StepRecording(PublicModel):
    every_steps: int
    root_ids_order: Literal["session"] | list[RootId] = Field(description='"session" means GET .../roots order (ascending root ID); otherwise the recorded roots in order (the requested list, or for top_changed the selected roots by ascending root ID).')
    roots_selection: Literal["session", "list", "top_changed"] = Field(default="session", description="How the recorded roots were chosen.")
    recorded_root_count: int
    fields: list[RecordField]
    membrane_unit: Literal["mV"]
    membrane_encoding: Literal["float16-delta-le-base64"] = Field(description="Frame membrane values are float16 differences from the baseline.")
    membrane_baseline_encoding: Literal["float32-le-base64"]
    baseline_step: int = Field(description="Simulation step of the baseline (state before the first chunk).")
    baseline_membrane_f32_b64: str | None = Field(default=None, description="Membrane (mV) before the first chunk as little-endian float32, base64; present when 'membrane' was recorded.")
    frames: list[RecordingFrame]


class StepResponse(PublicModel):
    api_version: str
    session_id: str
    starting_step: int
    ending_step: int
    simulated_ms: float
    steps_executed: int
    total_spikes: int
    unique_spiking_neurons: int
    active_fraction: float
    peak_simultaneous_spike_count: int
    peak_simultaneous_spike_fraction: float
    safety_status: str
    events: list[StepEvent]
    events_truncated: bool
    returned_event_count: int
    engine_wall_seconds: float
    recording: StepRecording | None = Field(default=None, description="Present only when the request asked for a recording.")


class ResetRequest(PublicModel):
    reset_weights: bool = Field(default=False, description="Plastic sessions only: also set every plastic weight back to w0. A reset always clears the eligibility traces and keeps the weights otherwise.")


class ResetResponse(PublicModel):
    session_id: str
    status: Literal["reset"]
    simulation_step: Literal[0]
    reset_wall_seconds: float


class MembraneSummary(PublicModel):
    min: float
    mean: float
    max: float


class StateResponse(PublicModel):
    session_id: str
    simulation_step: int
    simulated_ms: float
    total_accumulated_spikes: int
    active_neuron_count: int
    safety_status: str
    membrane_mV: MembraneSummary


class NeuronDiagnosticResponse(PublicModel):
    session_id: str
    root_id: int
    membrane_mV: float
    refractory_steps: int
    cumulative_spike_count: int
    first_spike_step: int | None
    note: str


class BatchReadoutRequest(PublicModel):
    root_ids: list[RootId] = Field(
        min_length=1,
        max_length=256,
        description="One to 256 unique session-domain root IDs. Request ordering is preserved in the response.",
    )

    @field_validator("root_ids")
    @classmethod
    def unique_root_ids(cls, value: list[int]) -> list[int]:
        if len(set(value)) != len(value):
            raise ValueError("root_ids must be unique")
        return value


class BatchReadoutNeuron(PublicModel):
    root_id: RootId
    membrane_mV: float
    refractory_steps: int
    cumulative_spike_count: int
    first_spike_step: int | None
    note: str


class BatchReadoutResponse(PublicModel):
    session_id: str
    simulation_step: int
    simulated_ms: float
    returned_count: int = Field(ge=1, le=256)
    neurons: list[BatchReadoutNeuron] = Field(
        description="Neuron diagnostics in exactly the same order as request.root_ids.",
    )


class SessionRootsResponse(PublicModel):
    session_id: str
    offset: int = Field(ge=0)
    limit: int = Field(ge=1, le=256)
    returned_count: int = Field(ge=0)
    total_root_count: int = Field(ge=0)
    root_ids: list[RootId]


class LayoutEntry(PublicModel):
    root_id: RootId
    x: float
    y: float
    z: float
    has_position: bool = Field(description="False when the root has no FlyWire annotation; x/y/z are then a placeholder (mean of annotated graph neighbours), not a real position.")
    super_class: str | None
    cell_class: str | None
    cell_type: str | None
    side: str | None


class SessionLayoutResponse(PublicModel):
    session_id: str
    offset: int = Field(ge=0)
    limit: int = Field(ge=1)
    returned_count: int = Field(ge=0)
    total_root_count: int = Field(ge=0)
    coordinate_unit: Literal["um"]
    positions_checksum: str | None = Field(default=None, description="SHA-256 identifying the positions-v1 artifacts (over their file checksums); clients may key a layout cache on it.")
    entries: list[LayoutEntry] = Field(description="Same order as GET .../roots: ascending numeric root ID.")


class SourceBiologyInfo(PublicModel):
    dataset: str
    canonical_neuron_count: int
    source_edge_rows: int
    represented_synapses: int
    csr_pair_count: int
    graph_format: str


class ModelConfigurationInfo(PublicModel):
    model: str
    dt_ms: float
    weight_transform: str
    available_transmitter_modes: list[str]
    supported_execution_modes: list[str]
    external_stimulus_note: str


class BrainInfoResponse(PublicModel):
    api_version: str
    service_version: str
    source_biology: SourceBiologyInfo
    model_configuration: ModelConfigurationInfo
    service_limits: ServiceLimitsInfo | None = Field(default=None, description="Configured resource limits, so clients can validate requests before sending them.")


class ServiceLimitsInfo(PublicModel):
    max_sessions: int
    max_whole_brain_sessions: int
    max_steps_per_request: int
    max_stimulus_entries: int
    max_returned_events: int
    max_abs_external_current_mV_per_ms: float
    max_layout_page: int
    max_record_frames: int
    max_record_roots: int
    max_record_snapshot_mb: int
    max_plastic_sessions: int


class HopsRequest(PublicModel):
    source_root_ids: list[RootId] = Field(min_length=1, description="Roots at hop 0 (for example the stimulated roots). At most max_stimulus_entries unique roots.")
    max_hops: int = Field(default=6, ge=1, le=16)

    @field_validator("source_root_ids")
    @classmethod
    def unique_sources(cls, value: list[int]) -> list[int]:
        if len(set(value)) != len(value):
            raise ValueError("source_root_ids must be unique")
        return value


class HopsResponse(PublicModel):
    session_id: str
    root_ids_order: Literal["session"] = Field(description="Values follow GET .../roots order (ascending root ID).")
    max_hops: int
    graph_hops_i8_b64: str = Field(description="Directed synaptic distance from the source roots per session root (int8, base64); -1 when not reached within max_hops.")
    hop_counts: list[int] = Field(description="Number of roots at graph distance 0..max_hops.")
    domain_hops_i8_b64: str | None = Field(default=None, description="Hop label of each root in the domain metadata (reference: distance from the ORN_DA1 input roots used to select the domain); -1 when unknown. Null when the domain has no hop labels.")


class GlomerulusChannel(PublicModel):
    channel_id: str = Field(description="Stable id 'glom-<glomerulus>'.")
    rank: int = Field(description="1-based position in the channel order (PN->KC synapses descending, then glomerulus name).")
    glomerulus: str
    pn_cell_types: list[str]
    root_ids: list[RootId] = Field(description="The channel's projection-neuron roots, ascending. Stimulate a channel by sending the same amplitude to all of them.")
    pn_kc_synapses: int
    kcs_contacted: int


class MushroomBodyChannelsResponse(PublicModel):
    domain: Literal["mushroom_body"]
    rule_version: str
    order: str
    channel_count: int
    channels: list[GlomerulusChannel]
    note: str


class CalibratedOdour(PublicModel):
    odour_id: str = Field(description="Stable id 'odour-NN' (NN = candidate index in the calibration run).")
    rank: int = Field(description="1-based position in the calibrated odour set (the learning Trader maps its 15 return x trend states to ranks 1-15, learning spec section 3, owner decision 14).")
    glomeruli: list[str] = Field(description="The 4-8 glomerulus channels of the odour (owner decision 12).")
    channel_ids: list[str]
    pn_root_ids: list[RootId] = Field(description="All projection-neuron roots of the odour, ascending. Drive them together with amplitude_mV_per_ms.")
    amplitude_factor: float
    amplitude_mV_per_ms: float = Field(description="Drive amplitude of this odour (global amplitude x amplitude_factor).")
    kc_fraction: float = Field(description="Measured fraction of Kenyon cells with at least one spike in the drive + settle window.")
    kc_active: int


class MushroomBodyOdoursResponse(PublicModel):
    domain: Literal["mushroom_body"]
    rule_version: str
    domain_fingerprint: str = Field(description="Fingerprint of the prepared domain; equal to the one recorded in the calibration artifact.")
    calibration_artifact: str
    drive_ms: float
    drive_steps: int = Field(description="Steps to drive the odour's PN roots.")
    settle_steps: int = Field(description="Steps without drive after the drive (measurement window = drive + settle).")
    mean_jaccard: float
    max_jaccard: float
    odour_count: int
    odours: list[CalibratedOdour]
    note: str


class MushroomBodyCompartment(PublicModel):
    compartment: str = Field(description="Compartment = MBON cell type (both hemispheres pooled).")
    mbon_count: int
    kc_mbon_synapses: int
    kc_input_synapses: dict[str, int] = Field(description="KC->MBON synapses by KC subtype (KCg, KCab, KCapbp).")
    kc_input_neuropils: dict[str, int] = Field(description="KC->MBON synapses by neuropil (hemisphere suffix removed).")
    dan_mbon_synapses: int
    dan_synapses: dict[str, int] = Field(description="DAN->MBON synapses by cluster (PAM, PPL1, PPL2).")
    share_pam: float
    share_ppl1: float
    share_ppl2: float
    label: Literal["PAM", "PPL1", "mixed"]
    main_dan_types: list[str]
    mbon_root_ids: list[int] = Field(default_factory=list, description="The MBONs of this compartment (ascending root id), for readouts (task 0011 L4).")


class MushroomBodyDomainResponse(PublicModel):
    domain: Literal["mushroom_body"]
    rule_version: str
    required_transmitter_mode: Literal["transmitter"]
    summary: dict[str, Any] = Field(description="Data-derived counts (neurons per group, induced/propagated rows, synapses and pairs, excluded modulatory rows, KC->MBON pairs, checksums).")
    compartments: list[MushroomBodyCompartment]
    preparation_seconds: float
    preflight_required_bytes: int
    rss_before_bytes: int | None = Field(default=None, description="Service process working set before the domain was prepared (Windows; null elsewhere).")
    rss_after_bytes: int | None = Field(default=None, description="Service process working set right after preparation.")
    peak_rss_after_bytes: int | None = Field(default=None, description="Peak working set of the service process so far, read right after preparation.")
    note: str



# ---- task 0011 L3: plasticity -------------------------------------------------------------------------------------
class CompartmentWeightSummary(PublicModel):
    compartment: str
    share_pam: float = Field(description="Effective PAM share used for the dopamine of this compartment (1/0 for labelled compartments).")
    share_ppl1: float
    pairs: int
    mean_ratio: float = Field(description="Mean of w/w0 over the compartment's KC->MBON pairs.")
    min_ratio: float
    pairs_below_w0: int


class CompartmentWeightsResponse(PublicModel):
    session_id: str
    weights_sha256: str
    reward_count: int
    trial_count: int
    compartments: list[CompartmentWeightSummary] = Field(description="One entry per compartment, in the order of the plastic layout (compartment name ascending).")


class RewardRequest(PublicModel):
    value: float = Field(description="Reward r in [-1, 1]: positive = reward (PAM compartments), negative = punishment (PPL1). Outside the range or non-finite: 422 INVALID_REWARD.")
    compartments: dict[str, float] | None = Field(default=None, description="Optional explicit dopamine D_c in [0, 1] per compartment (experiments); overrides the level computed from value.")


class PlasticWeightSummary(PublicModel):
    min_ratio: float = Field(description="Smallest w / w0 over all plastic pairs.")
    mean_ratio: float
    max_ratio: float
    pairs_below_w0: int


class RewardResponse(PublicModel):
    session_id: str
    value: float
    dopamine: dict[str, float] = Field(description="Dopamine level D_c applied per compartment (MBON cell type).")
    pairs_changed: int
    sum_abs_dw: float
    weights: PlasticWeightSummary
    weights_sha256: str
    reward_count: int
    trial_count: int
    reward_wall_seconds: float


class PlasticWeights(PublicModel):
    format: Literal["flybrain-plastic-weights"]
    version: Literal[1]
    rule: str
    parameters: dict[str, float]
    plasticity_config_version: int
    plasticity_config_sha256: str
    domain_fingerprint: str
    calibration_fingerprint: str | None = Field(description="sha256 of modules/learning/config/mb-calibration-v1.json, or null without one.")
    pair_count: int
    pairs_order: str
    w0_sha256: str
    weights_f32_b64: str = Field(description="Little-endian float32 weight per plastic pair, base64.")
    weights_sha256: str = Field(description="sha256 of the decoded float32 bytes.")
    reward_count: int
    trial_count: int = Field(description="Resets after simulated steps since the weights were last set to w0.")
    note: str = ""


class PlasticWeightsImportResponse(PublicModel):
    session_id: str
    status: Literal["imported", "weights_reset"]
    weights: PlasticWeightSummary
    weights_sha256: str
    reward_count: int
    trial_count: int


BrainInfoResponse.model_rebuild()
