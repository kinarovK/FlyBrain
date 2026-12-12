from __future__ import annotations

import base64
import hashlib
import math
import threading
import time
import uuid
from dataclasses import dataclass, field

import numpy as np

from brain_service.config import ServiceConfig
from brain_service.errors import ServiceError
from brain_service.runtime import BrainRuntime, PreparedDomain
from brain_service.schemas import RecordingRequest, TopChangedRoots
from scripts.neural_dynamics import (PLASTICITY_RULE, DynamicState, NeuralDynamicsError, PlasticityState, advance_dynamic_state, apply_reward, clear_eligibility,
                                     dopamine_levels, evaluate_safety, export_plastic_weights, import_plastic_weights, initialize_dynamic_state, initialize_plasticity,
                                     plasticity_parameters, reset_plastic_weights, weight_summary)

PLASTIC_WEIGHTS_FORMAT = "flybrain-plastic-weights"
PLASTIC_PAIRS_ORDER = "pre_root,post_root ascending (the mushroom_body domain's KC->MBON pair list)"


MEMBRANE_ENCODING = "float16-delta-le-base64"
MEMBRANE_BASELINE_ENCODING = "float32-le-base64"


def _b64(values: np.ndarray, dtype: str) -> str:
    return base64.b64encode(np.ascontiguousarray(values, dtype=dtype).tobytes()).decode("ascii")


def encode_baseline(values: np.ndarray) -> str:
    """Baseline membrane (mV) as little-endian float32, base64 encoded."""
    return _b64(values, "<f4")


def encode_delta(values: np.ndarray, baseline: np.ndarray) -> str:
    """Membrane minus baseline (mV) as little-endian float16, base64 encoded.

    Sending the difference keeps sub-millivolt changes: float16 resolves a
    0.01 mV delta to about 1e-5 mV, while an absolute -52 mV value would be
    quantised to 0.03 mV.
    """
    return _b64(values - baseline, "<f2")


@dataclass(frozen=True)
class RecordingPlan:
    every_steps: int
    root_ids_order: str | list[int]
    locals: np.ndarray
    membrane: bool
    spikes: bool
    selection: str = "session"
    top_changed: int | None = None


def select_top_changed(root_ids: np.ndarray, spiked: np.ndarray, max_abs_change: np.ndarray, k: int) -> np.ndarray:
    """Local indices of the k most changed roots, returned in ascending root-ID order.

    Ranking: roots that spiked come first, then the largest absolute membrane change
    from the baseline at any frame; ties break by ascending root ID. Deterministic.
    """
    order = np.lexsort((root_ids, -max_abs_change.astype(np.float64), ~spiked.astype(bool)))
    chosen = order[: min(k, root_ids.size)]
    return chosen[np.argsort(root_ids[chosen], kind="stable")]


def positions_checksum(metadata: dict) -> str:
    """SHA-256 over the positions-v1 file checksums (stable key for client layout caches)."""
    import hashlib
    import json
    files = {name: record.get("sha256") for name, record in sorted(metadata.get("files", {}).items())}
    return hashlib.sha256(json.dumps(files, sort_keys=True).encode("utf-8")).hexdigest()


def _i8_b64(values: np.ndarray) -> str:
    return _b64(np.clip(values, -1, 127), "<i1")


@dataclass
class BrainSession:
    session_id: str
    domain: PreparedDomain
    state: DynamicState
    total_spike_counts: np.ndarray
    first_spike_step: np.ndarray
    total_spikes: int = 0
    safety_status: str = "completed"
    safety_reason: str | None = None
    consecutive_synchronous_steps: int = 0
    lock: threading.Lock = field(default_factory=threading.Lock)
    sorted_root_ids: np.ndarray = field(init=False)
    # Task 0011 L3: per-session plastic state (mushroom_body only); None = the frozen engine, unchanged.
    plasticity: PlasticityState | None = None

    def __post_init__(self) -> None:
        self.sorted_root_ids = np.sort(self.domain.root_ids.copy())

    @property
    def matrix(self):
        """Propagation matrix: the shared domain matrix, or the plastic session's own copy of its weights."""
        return self.domain.matrix if self.plasticity is None else self.plasticity.matrix

    def reset(self, reset_weights: bool = False) -> None:
        if self.plasticity is not None:
            if self.state.step > 0:
                self.plasticity.trial_count += 1  # a reset after simulated steps ends a trial
            clear_eligibility(self.plasticity)
            if reset_weights:
                reset_plastic_weights(self.plasticity)
        self.state = initialize_dynamic_state(self.domain.root_ids.size, self.domain.phase4_config)
        self.total_spike_counts.fill(0); self.first_spike_step.fill(-1)
        self.total_spikes, self.safety_status, self.safety_reason, self.consecutive_synchronous_steps = 0, "completed", None, 0


class SessionManager:
    def __init__(self, runtime: BrainRuntime, config: ServiceConfig) -> None:
        self.runtime, self.config = runtime, config
        self._sessions: dict[str, BrainSession] = {}
        self._registry_lock = threading.Lock()
        self._whole_operation_lock = threading.Lock()

    def create(self, mode: str, transmitter_mode: str, plasticity: bool = False) -> BrainSession:
        if plasticity and mode != "mushroom_body":
            raise ServiceError("PLASTICITY_UNSUPPORTED_MODE", "Plasticity exists only in execution_mode 'mushroom_body' (transmitter mode).", 422, {"execution_mode": mode})
        with self._registry_lock:
            if len(self._sessions) >= self.config.max_sessions:
                raise ServiceError("RESOURCE_LIMIT_EXCEEDED", "Maximum active session limit reached.", 429)
            if mode == "whole" and sum(session.domain.mode == "whole" for session in self._sessions.values()) >= self.config.max_whole_brain_sessions:
                raise ServiceError("RESOURCE_LIMIT_EXCEEDED", "Maximum whole-brain session limit reached.", 429)
            if plasticity and sum(session.plasticity is not None for session in self._sessions.values()) >= self.config.max_plastic_sessions:
                raise ServiceError("RESOURCE_LIMIT_EXCEEDED", "Maximum plastic session limit reached.", 429, {"max_plastic_sessions": self.config.max_plastic_sessions})
            domain = self.runtime.domain(mode, transmitter_mode)
            plastic = initialize_plasticity(domain.matrix, self.runtime.plastic_layout(), self.runtime.plasticity()[0], domain.phase4_config) if plasticity else None
            session = BrainSession(str(uuid.uuid4()), domain, initialize_dynamic_state(domain.root_ids.size, domain.phase4_config), np.zeros(domain.root_ids.size, dtype=np.uint64), np.full(domain.root_ids.size, -1, dtype=np.int64), plasticity=plastic)
            self._sessions[session.session_id] = session
            return session

    def get(self, session_id: str) -> BrainSession:
        with self._registry_lock:
            session = self._sessions.get(session_id)
        if session is None:
            raise ServiceError("SESSION_NOT_FOUND", "The requested session does not exist.", 404)
        return session

    def delete(self, session_id: str) -> None:
        with self._registry_lock:
            if self._sessions.pop(session_id, None) is None:
                raise ServiceError("SESSION_NOT_FOUND", "The requested session does not exist.", 404)

    def reset(self, session_id: str, reset_weights: bool = False) -> BrainSession:
        session = self.get(session_id)
        if reset_weights and session.plasticity is None:
            raise ServiceError("PLASTICITY_NOT_ENABLED", "reset_weights needs a plastic session (create it with \"plasticity\": true).", 409)
        if not session.lock.acquire(blocking=False):
            raise ServiceError("SESSION_BUSY", "The session is executing another mutation.", 409)
        whole_acquired = False
        try:
            if session.domain.mode == "whole":
                whole_acquired = self._whole_operation_lock.acquire(blocking=False)
                if not whole_acquired:
                    raise ServiceError("RESOURCE_LIMIT_EXCEEDED", "A whole-brain operation is already active.", 429)
            session.reset(reset_weights); return session
        finally:
            if whole_acquired:
                self._whole_operation_lock.release()
            session.lock.release()

    def read_snapshot(self, session_id: str, root_id: int | None = None) -> dict:
        session = self.get(session_id)
        if not session.lock.acquire(blocking=False):
            raise ServiceError("SESSION_BUSY", "The session is executing another mutation.", 409)
        try:
            if root_id is not None:
                local = session.domain.root_to_local.get(root_id)
                if local is None:
                    raise ServiceError("UNKNOWN_ROOT_ID", "Diagnostic root is not in this session domain.", 404, {"root_id": root_id})
                return {"session_id": session_id, "root_id": root_id, "membrane_mV": float(session.state.membrane[local]), "refractory_steps": int(session.state.refractory[local]), "cumulative_spike_count": int(session.total_spike_counts[local]), "first_spike_step": None if session.first_spike_step[local] < 0 else int(session.first_spike_step[local]), "note": "Diagnostic model state; not biological ground truth."}
            membrane = session.state.membrane.copy()
            return {"session_id": session_id, "simulation_step": session.state.step, "simulated_ms": session.state.step * float(session.domain.phase4_config["lif"]["dt_ms"]), "total_accumulated_spikes": session.total_spikes, "active_neuron_count": int((session.total_spike_counts > 0).sum()), "safety_status": session.safety_status, "membrane_mV": {"min": float(membrane.min()), "mean": float(membrane.mean()), "max": float(membrane.max())}}
        finally:
            session.lock.release()

    def read_root_page(self, session_id: str, offset: int, limit: int) -> dict:
        session = self.get(session_id)
        root_ids = session.sorted_root_ids[offset : offset + limit]
        return {
            "session_id": session.session_id,
            "offset": offset,
            "limit": limit,
            "returned_count": int(root_ids.size),
            "total_root_count": int(session.sorted_root_ids.size),
            "root_ids": [int(root_id) for root_id in root_ids],
        }

    def read_layout_page(self, session_id: str, offset: int, limit: int) -> dict:
        if limit > self.config.max_layout_page:
            raise ServiceError("RESOURCE_LIMIT_EXCEEDED", "Layout page exceeds the configured limit.", 429, {"max_layout_page": self.config.max_layout_page})
        session = self.get(session_id)
        positions = self.runtime.layout()
        root_ids = session.sorted_root_ids[offset : offset + limit]
        indices = positions.indices_of(root_ids)
        xyz = positions.xyz_um[indices]
        has_position = positions.has_position[indices]
        entries = [
            {
                "root_id": int(root_id), "x": float(point[0]), "y": float(point[1]), "z": float(point[2]), "has_position": bool(flag),
                **{field: positions.class_value(field, int(index)) for field in ("super_class", "cell_class", "cell_type", "side")},
            }
            for root_id, index, point, flag in zip(root_ids, indices, xyz, has_position)
        ]
        return {"session_id": session.session_id, "offset": offset, "limit": limit, "returned_count": len(entries), "total_root_count": int(session.sorted_root_ids.size), "coordinate_unit": "um", "positions_checksum": positions_checksum(positions.metadata), "entries": entries}

    def read_hops(self, session_id: str, source_root_ids: list[int], max_hops: int) -> dict:
        """Directed synaptic distance from the source roots (read-only graph query, no state change)."""
        if len(source_root_ids) > self.config.max_stimulus_entries:
            raise ServiceError("RESOURCE_LIMIT_EXCEEDED", "Hop source list exceeds the configured limit.", 429, {"max_stimulus_entries": self.config.max_stimulus_entries})
        session = self.get(session_id)
        domain = session.domain
        sources = []
        for root_id in source_root_ids:
            local = domain.root_to_local.get(root_id)
            if local is None:
                raise ServiceError("UNKNOWN_ROOT_ID", "Hop source root is not in this session domain.", 404, {"root_id": root_id})
            sources.append(local)
        size = int(domain.root_ids.size)
        hops = np.full(size, -1, dtype=np.int16)
        hops[sources] = 0
        frontier = np.zeros(size, dtype=np.float64); frontier[sources] = 1.0
        # matrix[source, target]: the engine applies matrix.T @ spikes, so targets of a frontier are matrix.T @ frontier.
        transposed = domain.matrix.T.tocsr()
        for distance in range(1, max_hops + 1):
            reached = np.asarray(transposed @ frontier).reshape(-1) != 0
            new = reached & (hops < 0)
            if not new.any():
                break
            hops[new] = distance
            frontier = new.astype(np.float64)
        order = np.argsort(domain.root_ids, kind="stable")  # local indices in GET .../roots order
        counts = [int((hops == d).sum()) for d in range(max_hops + 1)]
        domain_hops = None if domain.hop is None else _i8_b64(domain.hop[order])
        return {"session_id": session_id, "root_ids_order": "session", "max_hops": max_hops, "graph_hops_i8_b64": _i8_b64(hops[order]), "hop_counts": counts, "domain_hops_i8_b64": domain_hops}

    def read_batch_readout(self, session_id: str, root_ids: list[int]) -> dict:
        if len(root_ids) > self.config.max_stimulus_entries:
            raise ServiceError("RESOURCE_LIMIT_EXCEEDED", "Readout root list exceeds the configured limit.", 429)
        session = self.get(session_id)
        if not session.lock.acquire(blocking=False):
            raise ServiceError("SESSION_BUSY", "The session is executing another mutation.", 409)
        try:
            locals_by_request: list[int] = []
            for root_id in root_ids:
                local = session.domain.root_to_local.get(root_id)
                if local is None:
                    raise ServiceError("UNKNOWN_ROOT_ID", "Readout root is not in this session domain.", 404, {"root_id": root_id})
                locals_by_request.append(local)

            return {
                "session_id": session.session_id,
                "simulation_step": session.state.step,
                "simulated_ms": session.state.step * float(session.domain.phase4_config["lif"]["dt_ms"]),
                "returned_count": len(root_ids),
                "neurons": [
                    {
                        "root_id": root_id,
                        "membrane_mV": float(session.state.membrane[local]),
                        "refractory_steps": int(session.state.refractory[local]),
                        "cumulative_spike_count": int(session.total_spike_counts[local]),
                        "first_spike_step": None if session.first_spike_step[local] < 0 else int(session.first_spike_step[local]),
                        "note": "Diagnostic model state; not biological ground truth.",
                    }
                    for root_id, local in zip(root_ids, locals_by_request)
                ],
            }
        finally:
            session.lock.release()

    def _recording_plan(self, session: BrainSession, steps: int, record: RecordingRequest | None) -> RecordingPlan | None:
        """Validate an opt-in recording request before any state is mutated."""
        if record is None:
            return None
        frame_count = -(-steps // record.every_steps)
        if frame_count > self.config.max_record_frames:
            raise ServiceError("RECORDING_LIMIT_EXCEEDED", "Recording would produce more frames than the configured limit.", 422, {"frames": frame_count, "max_record_frames": self.config.max_record_frames})
        membrane, spikes = "membrane" in record.fields, "spikes" in record.fields
        if isinstance(record.roots, TopChangedRoots):
            k = record.roots.top_changed
            if k > self.config.max_record_roots:
                raise ServiceError("RECORDING_LIMIT_EXCEEDED", "Recording covers more roots than the configured limit.", 422, {"roots": k, "max_record_roots": self.config.max_record_roots})
            domain_size = int(session.domain.root_ids.size)
            # Membrane float32 + per-chunk spike count uint16 for every domain root and frame.
            snapshot_bytes = frame_count * domain_size * 6
            limit_bytes = self.config.max_record_snapshot_mb * 1024 * 1024
            if snapshot_bytes > limit_bytes:
                raise ServiceError("RECORDING_LIMIT_EXCEEDED", "A top_changed recording would keep more snapshot memory than the configured limit.", 422, {"snapshot_mb": round(snapshot_bytes / 1048576, 1), "max_record_snapshot_mb": self.config.max_record_snapshot_mb})
            return RecordingPlan(record.every_steps, [], np.empty(0, dtype=np.int64), membrane, spikes, "top_changed", min(k, domain_size))
        if record.roots == "session":
            root_ids = session.sorted_root_ids
        else:
            root_ids = np.asarray(record.roots, dtype=np.int64)
        if root_ids.size > self.config.max_record_roots:
            raise ServiceError("RECORDING_LIMIT_EXCEEDED", "Recording covers more roots than the configured limit.", 422, {"roots": int(root_ids.size), "max_record_roots": self.config.max_record_roots})
        locals_: list[int] = []
        for root_id in root_ids.tolist():
            local = session.domain.root_to_local.get(int(root_id))
            if local is None:
                raise ServiceError("UNKNOWN_ROOT_ID", "Recording root is not in this session domain.", 404, {"root_id": int(root_id)})
            locals_.append(local)
        return RecordingPlan(record.every_steps, "session" if record.roots == "session" else [int(root) for root in root_ids], np.asarray(locals_, dtype=np.int64), membrane, spikes, "session" if record.roots == "session" else "list")

    def step(self, session_id: str, steps: int, stimulus: list[tuple[int, float]], max_events: int, record: RecordingRequest | None = None) -> dict:
        if steps > self.config.max_steps_per_request:
            raise ServiceError("INVALID_STEP_COUNT", "Requested steps exceed the configured limit.", 422, {"max_steps": self.config.max_steps_per_request})
        if len(stimulus) > self.config.max_stimulus_entries:
            raise ServiceError("RESOURCE_LIMIT_EXCEEDED", "Stimulus list exceeds the configured limit.", 429)
        session = self.get(session_id)
        plan = self._recording_plan(session, steps, record)
        if not session.lock.acquire(blocking=False):
            raise ServiceError("SESSION_BUSY", "The session is executing another mutation.", 409)
        whole_acquired = False
        try:
            if session.domain.mode == "whole":
                whole_acquired = self._whole_operation_lock.acquire(blocking=False)
                if not whole_acquired:
                    raise ServiceError("RESOURCE_LIMIT_EXCEEDED", "A whole-brain operation is already active.", 429)
            seen: set[int] = set(); external = np.zeros(session.domain.root_ids.size, dtype=np.float64)
            for root_id, amplitude in stimulus:
                if root_id in seen:
                    raise ServiceError("INVALID_CONFIGURATION", "Duplicate stimulus root IDs are not permitted.", 422, {"root_id": root_id})
                seen.add(root_id)
                if abs(amplitude) > self.config.max_abs_external_current_mV_per_ms:
                    raise ServiceError("RESOURCE_LIMIT_EXCEEDED", "Stimulus amplitude exceeds the configured limit.", 429)
                local = session.domain.root_to_local.get(root_id)
                if local is None:
                    raise ServiceError("UNKNOWN_ROOT_ID", "Stimulus root is not in this session domain.", 404, {"root_id": root_id})
                external[local] = amplitude
            start_step, started, peak_count, event_steps, event_neurons = session.state.step, time.perf_counter(), 0, [], []
            request_counts = np.zeros(session.domain.root_ids.size, dtype=np.uint32)

            def advance(count_steps: int) -> None:
                # Every step goes through the shared engine seam; chunking only
                # decides where the caller looks at the state between steps.
                nonlocal peak_count, request_counts
                for _ in range(count_steps):
                    spikes, candidate_peak = advance_dynamic_state(session.state, session.matrix, external, session.domain.phase4_config, plasticity=session.plasticity)
                    indices = np.flatnonzero(spikes); count = int(indices.size); peak_count = max(peak_count, count)
                    request_counts += spikes; session.total_spike_counts += spikes
                    unseen = spikes & (session.first_spike_step < 0); session.first_spike_step[unseen] = session.state.step - 1
                    session.total_spikes += count
                    remaining = max_events - len(event_steps)
                    if remaining > 0:
                        for index in indices[:remaining]: event_steps.append(session.state.step - 1); event_neurons.append(int(index))
                    status, reason, consecutive = evaluate_safety(membrane=session.state.membrane, current=session.state.current, candidate_peak=candidate_peak, spike_count=count, neuron_spike_counts=session.total_spike_counts, consecutive_synchronous_steps=session.consecutive_synchronous_steps, config=session.domain.phase4_config)
                    session.consecutive_synchronous_steps = consecutive
                    if status is not None:
                        session.safety_status, session.safety_reason = status, reason
                        code = "NUMERICAL_FAILURE" if status == "numerical_failure" else "RUNAWAY_ACTIVITY"
                        raise ServiceError(code, reason or status, 409, {"ending_step": session.state.step})

            recording = None
            if plan is None:
                advance(steps)
            else:
                recording = self._record(session, plan, steps, start_step, advance, lambda: request_counts)
            total_request_spikes = int(request_counts.sum(dtype=np.uint64))
            active = np.flatnonzero(request_counts > 0); dt = float(session.domain.phase4_config["lif"]["dt_ms"])
            response = {"session_id": session_id, "starting_step": start_step, "ending_step": session.state.step, "simulated_ms": steps * dt, "steps_executed": session.state.step - start_step, "total_spikes": total_request_spikes, "unique_spiking_neurons": int(active.size), "active_fraction": float(active.size / session.domain.root_ids.size), "peak_simultaneous_spike_count": peak_count, "peak_simultaneous_spike_fraction": float(peak_count / session.domain.root_ids.size), "safety_status": session.safety_status, "events": [{"step": step, "root_id": int(session.domain.root_ids[index])} for step, index in zip(event_steps, event_neurons)], "events_truncated": total_request_spikes > len(event_steps), "returned_event_count": len(event_steps), "engine_wall_seconds": time.perf_counter() - started}
            if recording is not None:
                response["recording"] = recording
            return response
        finally:
            if whole_acquired:
                self._whole_operation_lock.release()
            session.lock.release()


    def _record(self, session: BrainSession, plan: RecordingPlan, steps: int, start_step: int, advance, counts) -> dict:
        """Run ``steps`` in chunks of ``plan.every_steps`` through ``advance`` and build the recording.

        Recording only observes the state between chunks; every step still goes
        through the shared engine seam, so the dynamics are the same as unrecorded.
        """
        top_changed = plan.selection == "top_changed"
        membrane_snapshots: list[np.ndarray] = []
        spike_snapshots: list[np.ndarray] = []
        frame_steps: list[int] = []
        if top_changed:
            # Keep whole-domain snapshots (bounded by max_record_snapshot_mb) and pick the roots afterwards.
            baseline_full = session.state.membrane.astype(np.float32)
            max_abs_change = np.zeros(baseline_full.size, dtype=np.float32)
        else:
            # The delta reference is the float32 baseline the client receives, so
            # baseline + delta reconstructs the membrane without float32 offset error.
            baseline = session.state.membrane[plan.locals].astype(np.float32).astype(np.float64) if plan.membrane else None
        done = 0
        while done < steps:
            chunk = min(plan.every_steps, steps - done)
            before = counts().copy()
            advance(chunk); done += chunk
            frame_steps.append(session.state.step)
            chunk_counts = counts() - before
            if top_changed:
                snapshot = session.state.membrane.astype(np.float32)
                np.maximum(max_abs_change, np.abs(snapshot - baseline_full), out=max_abs_change)
                membrane_snapshots.append(snapshot)
                spike_snapshots.append(np.minimum(chunk_counts, np.iinfo(np.uint16).max).astype(np.uint16))
            else:
                membrane_snapshots.append(session.state.membrane[plan.locals].copy() if plan.membrane else np.empty(0))
                spike_snapshots.append(chunk_counts[plan.locals].astype(np.uint32))
        if top_changed:
            locals_ = select_top_changed(session.domain.root_ids, counts() > 0, max_abs_change, int(plan.top_changed or 0))
            root_ids_order: str | list[int] = [int(root) for root in session.domain.root_ids[locals_]]
            baseline = baseline_full[locals_].astype(np.float64) if plan.membrane else None
            membrane_frames = [snapshot[locals_] for snapshot in membrane_snapshots]
            spike_frames = [snapshot[locals_] for snapshot in spike_snapshots]
        else:
            locals_, root_ids_order = plan.locals, plan.root_ids_order
            membrane_frames, spike_frames = membrane_snapshots, spike_snapshots
        recording: dict = {"every_steps": plan.every_steps, "root_ids_order": root_ids_order, "roots_selection": plan.selection, "recorded_root_count": int(locals_.size), "fields": [name for name, wanted in (("membrane", plan.membrane), ("spikes", plan.spikes)) if wanted], "membrane_unit": "mV", "membrane_encoding": MEMBRANE_ENCODING, "membrane_baseline_encoding": MEMBRANE_BASELINE_ENCODING, "baseline_step": start_step, "baseline_membrane_f32_b64": None if baseline is None else encode_baseline(baseline), "frames": []}
        for step, membrane, chunk_counts in zip(frame_steps, membrane_frames, spike_frames):
            frame: dict = {"step": step}
            if plan.membrane:
                frame["membrane_delta_f16_b64"] = encode_delta(membrane.astype(np.float64), baseline)
            if plan.spikes:
                indices = np.flatnonzero(chunk_counts)
                frame["spike_indices"] = indices.tolist()
                if plan.every_steps > 1:
                    frame["spike_counts"] = chunk_counts[indices].astype(int).tolist()
            recording["frames"].append(frame)
        return recording

    # ---- plasticity (task 0011 L3) ------------------------------------------------------------------------------
    def _plastic(self, session_id: str) -> BrainSession:
        session = self.get(session_id)
        if session.plasticity is None:
            raise ServiceError("PLASTICITY_NOT_ENABLED", "The session was created without plasticity (\"plasticity\": true, mushroom_body only).", 409)
        return session

    def _locked(self, session: BrainSession):
        if not session.lock.acquire(blocking=False):
            raise ServiceError("SESSION_BUSY", "The session is executing another mutation.", 409)
        return session.lock

    @staticmethod
    def _weights_sha256(plastic: PlasticityState) -> str:
        return hashlib.sha256(export_plastic_weights(plastic).tobytes()).hexdigest()

    def reward(self, session_id: str, value: float, compartments: dict[str, float] | None) -> dict:
        """Applies one reward to the session's traces (spec 6.3-6.4). The dynamic state is not touched."""
        session = self._plastic(session_id)
        layout = session.plasticity.layout
        if not isinstance(value, (int, float)) or isinstance(value, bool) or not math.isfinite(value) or not -1.0 <= value <= 1.0:
            raise ServiceError("INVALID_REWARD", "value must be a finite number in [-1, 1].", 422, {"value": str(value)})
        for name, level in (compartments or {}).items():
            if name not in layout.compartments:
                raise ServiceError("UNKNOWN_COMPARTMENT", "Unknown compartment (see GET /api/v1/brain/domains/mushroom_body).", 422, {"compartment": name})
            if not isinstance(level, (int, float)) or not math.isfinite(level) or not 0.0 <= level <= 1.0:
                raise ServiceError("INVALID_REWARD", "Explicit compartment dopamine must be a finite number in [0, 1].", 422, {"compartment": name})
        lock = self._locked(session)
        try:
            started = time.perf_counter()
            dopamine = dopamine_levels(layout, float(value), compartments)
            result = apply_reward(session.plasticity, dopamine)
            elapsed = time.perf_counter() - started
            return {"session_id": session_id, "value": float(value), "dopamine": {name: float(level) for name, level in zip(layout.compartments, dopamine)},
                    **result, "weights": weight_summary(session.plasticity), "weights_sha256": self._weights_sha256(session.plasticity),
                    "reward_count": session.plasticity.reward_count, "trial_count": session.plasticity.trial_count, "reward_wall_seconds": elapsed}
        finally:
            lock.release()

    def compartment_weights(self, session_id: str) -> dict:
        """Read-only w/w0 summary per compartment (task 0011 L4 viewer overlay)."""
        session = self._plastic(session_id)
        lock = self._locked(session)
        try:
            plastic = session.plasticity
            weights, weights_sha256 = plastic.weights.copy(), self._weights_sha256(plastic)
            rewards, trials = plastic.reward_count, plastic.trial_count
        finally:
            lock.release()
        layout = plastic.layout
        ratio = weights / layout.w0
        count = len(layout.compartments)
        pairs = np.bincount(layout.pair_compartment, minlength=count)
        sums = np.bincount(layout.pair_compartment, weights=ratio, minlength=count)
        below = np.bincount(layout.pair_compartment, weights=(ratio < 1.0).astype(np.float64), minlength=count)
        minimum = np.ones(count)
        np.minimum.at(minimum, layout.pair_compartment, ratio)
        return {"session_id": session_id, "weights_sha256": weights_sha256, "reward_count": rewards, "trial_count": trials,
                "compartments": [{"compartment": name, "share_pam": float(layout.share_pam[i]), "share_ppl1": float(layout.share_ppl1[i]), "pairs": int(pairs[i]),
                                  "mean_ratio": float(sums[i] / pairs[i]) if pairs[i] else 1.0, "min_ratio": float(minimum[i]), "pairs_below_w0": int(round(below[i]))}
                                 for i, name in enumerate(layout.compartments)]}

    def _identity(self) -> dict:
        config, config_sha = self.runtime.plasticity()
        return {"format": PLASTIC_WEIGHTS_FORMAT, "version": 1, "rule": PLASTICITY_RULE, "parameters": plasticity_parameters(config), "plasticity_config_version": config["version"],
                "plasticity_config_sha256": config_sha, "domain_fingerprint": self.runtime.mushroom_body_fingerprint(), "calibration_fingerprint": self.runtime.calibration_fingerprint()}

    def export_weights(self, session_id: str) -> dict:
        session = self._plastic(session_id)
        lock = self._locked(session)
        try:
            plastic = session.plasticity
            values = export_plastic_weights(plastic)
            return {**self._identity(), "pair_count": int(values.size), "pairs_order": PLASTIC_PAIRS_ORDER, "w0_sha256": plastic.layout.w0_sha256,
                    "weights_f32_b64": base64.b64encode(values.tobytes()).decode("ascii"), "weights_sha256": hashlib.sha256(values.tobytes()).hexdigest(),
                    "reward_count": plastic.reward_count, "trial_count": plastic.trial_count,
                    "note": "Learned KC->MBON weights of a simplified model: model state, not biological memory."}
        finally:
            lock.release()

    def import_weights(self, session_id: str, body: dict) -> dict:
        """Imports exported weights after checking every fingerprint, the checksum and the bounds. Traces and the
        dynamic state are not touched; the counters are taken from the file."""
        session = self._plastic(session_id)
        plastic = session.plasticity
        expected = {**self._identity(), "pair_count": int(plastic.layout.w0.size), "pairs_order": PLASTIC_PAIRS_ORDER, "w0_sha256": plastic.layout.w0_sha256}
        mismatched = sorted(key for key, value in expected.items() if body.get(key) != value)
        if mismatched:
            raise ServiceError("WEIGHTS_FINGERPRINT_MISMATCH", "The weight file belongs to another domain, calibration, rule or parameter set.", 409,
                               {"fields": mismatched, **{f"expected_{key}": expected[key] for key in mismatched if key.endswith(("fingerprint", "sha256"))}})
        try:
            raw = base64.b64decode(body.get("weights_f32_b64", ""), validate=True)
        except (ValueError, TypeError) as exc:
            raise ServiceError("WEIGHTS_INVALID", "weights_f32_b64 is not valid base64.", 422) from exc
        if len(raw) != 4 * plastic.layout.w0.size:
            raise ServiceError("WEIGHTS_INVALID", "weights_f32_b64 has the wrong length.", 422, {"bytes": len(raw), "expected_bytes": 4 * int(plastic.layout.w0.size)})
        if hashlib.sha256(raw).hexdigest() != body.get("weights_sha256"):
            raise ServiceError("WEIGHTS_CHECKSUM_MISMATCH", "weights_sha256 does not match the weights.", 422)
        counters = [body.get("reward_count"), body.get("trial_count")]
        if any(not isinstance(c, int) or isinstance(c, bool) or c < 0 for c in counters):
            raise ServiceError("WEIGHTS_INVALID", "reward_count and trial_count must be non-negative integers.", 422)
        lock = self._locked(session)
        try:
            try:
                import_plastic_weights(plastic, np.frombuffer(raw, dtype="<f4"))
            except NeuralDynamicsError as exc:
                raise ServiceError("WEIGHTS_OUT_OF_BOUNDS", "Weights must be finite and within [0, w0] per pair.", 422) from exc
            plastic.reward_count, plastic.trial_count = counters
            return {"session_id": session_id, "status": "imported", "weights": weight_summary(plastic), "weights_sha256": self._weights_sha256(plastic),
                    "reward_count": plastic.reward_count, "trial_count": plastic.trial_count}
        finally:
            lock.release()

    def reset_weights(self, session_id: str) -> dict:
        """w = w0 and counters zero; the dynamic state and the traces are not touched (spec 6.5)."""
        session = self._plastic(session_id)
        lock = self._locked(session)
        try:
            reset_plastic_weights(session.plasticity)
            return {"session_id": session_id, "status": "weights_reset", "weights": weight_summary(session.plasticity), "weights_sha256": self._weights_sha256(session.plasticity),
                    "reward_count": 0, "trial_count": 0}
        finally:
            lock.release()

    def close(self) -> None:
        with self._registry_lock:
            self._sessions.clear()
