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
    execution_mode: Literal["reference", "whole"] = "reference"
    transmitter_mode: Literal["unsigned", "transmitter"] = "unsigned"


class ResolvedConfigIdentity(PublicModel):
    neural_format: str
    neural_version: int
    transmitter_mode: Literal["unsigned", "transmitter"]
    execution_mode: Literal["reference", "whole"]


RecordField = Literal["membrane", "spikes"]


class RecordingRequest(PublicModel):
    every_steps: int = Field(ge=1, description="Take one frame after every k steps; a final partial chunk also produces a frame.")
    roots: Literal["session"] | list[RootId] = Field(default="session", description='"session" records every session root in GET .../roots order; a list records those roots in the given order.')
    fields: list[RecordField] = Field(default_factory=lambda: ["membrane", "spikes"], min_length=1)

    @field_validator("roots")
    @classmethod
    def unique_roots(cls, value: str | list[int]) -> str | list[int]:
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
    execution_mode: Literal["reference", "whole"]
    neuron_count: int
    transmitter_mode: str
    resolved_configuration: ResolvedConfigIdentity


class SessionResponse(PublicModel):
    session_id: str
    status: str
    execution_mode: Literal["reference", "whole"]
    simulation_step: int
    neuron_count: int
    resolved_configuration: ResolvedConfigIdentity


class StepEvent(PublicModel):
    step: int
    root_id: int


class RecordingFrame(PublicModel):
    step: int = Field(description="Session simulation step after the chunk that produced this frame.")
    membrane_delta_f16_b64: str | None = Field(default=None, description="Membrane minus the recording baseline (mV) of the recorded roots as little-endian float16, base64; present when 'membrane' was recorded. Membrane = baseline_membrane_f32 + delta.")
    spike_indices: list[int] | None = Field(default=None, description="Ascending indices into the recorded roots that spiked since the previous frame; present when 'spikes' was recorded.")


class StepRecording(PublicModel):
    every_steps: int
    root_ids_order: Literal["session"] | list[RootId] = Field(description='"session" means GET .../roots order (ascending root ID); otherwise the requested root list.')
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
