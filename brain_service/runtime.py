from __future__ import annotations

import json
import os
import time
from dataclasses import dataclass
from pathlib import Path

import numpy as np
import scipy.sparse as sp

from brain_service.config import ServiceConfig
from brain_service.errors import ServiceError
from brain_service.layout import LayoutProvider
from scripts.brain_positions import BrainPositions
from scripts.neural_dynamics import NeuralDynamicsError, PlasticLayout, _load_graph, default_config_path, default_data_dir, load_config, load_plasticity_config, repository_root, validate_config
from scripts.mushroom_body_domain import DOMAIN_NAME as MUSHROOM_BODY, REQUIRED_TRANSMITTER_MODE as MUSHROOM_BODY_TRANSMITTER_MODE, MushroomBodyDomain, plastic_layout, select_mushroom_body
from scripts.whole_brain_scaling import WHOLE_NODES, WholeTier, load_whole_config, select_tier


def process_memory_bytes() -> dict[str, int] | None:
    """Working set and peak working set of this process (Windows; None elsewhere or on failure). Diagnostics only."""
    if os.name != "nt":
        return None
    try:
        import ctypes
        from ctypes import wintypes

        class Counters(ctypes.Structure):
            _fields_ = [("cb", wintypes.DWORD), ("PageFaultCount", wintypes.DWORD), ("PeakWorkingSetSize", ctypes.c_size_t), ("WorkingSetSize", ctypes.c_size_t),
                        ("QuotaPeakPagedPoolUsage", ctypes.c_size_t), ("QuotaPagedPoolUsage", ctypes.c_size_t), ("QuotaPeakNonPagedPoolUsage", ctypes.c_size_t),
                        ("QuotaNonPagedPoolUsage", ctypes.c_size_t), ("PagefileUsage", ctypes.c_size_t), ("PeakPagefileUsage", ctypes.c_size_t)]

        kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)
        kernel32.GetCurrentProcess.restype = wintypes.HANDLE
        query = kernel32.K32GetProcessMemoryInfo
        query.argtypes = [wintypes.HANDLE, ctypes.POINTER(Counters), wintypes.DWORD]
        query.restype = wintypes.BOOL
        counters = Counters(); counters.cb = ctypes.sizeof(counters)
        if not query(kernel32.GetCurrentProcess(), ctypes.byref(counters), counters.cb):
            return None
        return {"working_set": int(counters.WorkingSetSize), "peak_working_set": int(counters.PeakWorkingSetSize)}
    except (OSError, AttributeError):
        return None


@dataclass(frozen=True)
class PreparedDomain:
    mode: str
    root_ids: np.ndarray
    root_to_local: dict[int, int]
    matrix: sp.csr_matrix
    input_local: np.ndarray
    graph_metadata: dict
    row_edge_count: int
    represented_synapses: int
    csr_pair_count: int
    phase4_config: dict
    # Hop label per local root from the domain selection (distance from the domain's input roots), -1 unknown.
    hop: np.ndarray | None = None
    # mushroom_body only (task 0011 L1): channels, compartments, plastic pair list and counts.
    mushroom_body: MushroomBodyDomain | None = None


class BrainRuntime:
    def __init__(self, service_config: ServiceConfig, data_dir: Path | None = None) -> None:
        self.config = service_config
        self.data_dir = default_data_dir() if data_dir is None else data_dir
        self.status = "starting"
        self.failure_reason: str | None = None
        self.started_at = time.perf_counter()
        self.startup_timings: dict[str, float] = {}
        self.phase4_config: dict | None = None
        self.whole_config: dict | None = None
        self.graph_metadata: dict | None = None
        self._graph: tuple[dict, dict] | None = None
        self._domains: dict[tuple[str, str], PreparedDomain] = {}
        # Process working set around lazy domain preparations (reported by /domains/mushroom_body).
        self.preparation_memory: dict[str, dict[str, int | None]] = {}
        self._layout = LayoutProvider(self.data_dir, self._canonical_root_ids)
        # L2 calibration artifact (read-only); served by /domains/mushroom_body/odours when it matches the prepared domain.
        self.calibration_path = repository_root() / "modules" / "learning" / "config" / "mb-calibration-v1.json"
        self._mushroom_body_fingerprint: str | None = None
        # L3 plasticity (mushroom_body only): versioned parameters and the shared, immutable plastic-pair layout.
        self.plasticity_config_path = repository_root() / "brain" / "configs" / "plasticity-v1.default.json"
        self._plasticity: tuple[dict, str] | None = None
        self._plastic_layout: PlasticLayout | None = None

    def start(self) -> None:
        started = time.perf_counter()
        try:
            phase4 = load_config(default_config_path())
            whole = load_whole_config()
            validate_config(phase4)
            graph_started = time.perf_counter()
            metadata, arrays = _load_graph(self.data_dir, phase4)
            self.startup_timings["graph_validation_seconds"] = time.perf_counter() - graph_started
            if metadata.get("dataset") != "FlyWire FAFB v783" or int(arrays["root_ids"].size) != WHOLE_NODES:
                raise NeuralDynamicsError("Required real FAFB v783 canonical graph is unavailable.")
            self.phase4_config, self.whole_config, self.graph_metadata, self._graph = phase4, whole, metadata, (metadata, arrays)
            # The reference domain is always prepared before readiness. The whole
            # domain (~1.4 GB) is prepared eagerly only when configured; otherwise
            # it is prepared on the first whole-session request.
            self.status = "ready"
            self.domain("reference")
            if self.config.eager_whole_domain:
                self.domain("whole")
            self.startup_timings["startup_seconds"] = time.perf_counter() - started
        except Exception as exc:
            self.status, self.failure_reason = "failed", "real graph/configuration validation failed"
            self.startup_timings["startup_seconds"] = time.perf_counter() - started

    def ready_info(self) -> dict:
        metadata = self.graph_metadata or {}
        return {"status": self.status, "dataset": metadata.get("dataset"), "graph_format": metadata.get("format"), "canonical_neuron_count": None if self.status != "ready" else WHOLE_NODES, "startup_timings": self.startup_timings}

    def require_ready(self) -> None:
        if self.status != "ready" or self.phase4_config is None or self.whole_config is None:
            raise ServiceError("GRAPH_NOT_READY", "The validated real graph is not ready.", 503)

    def domain(self, mode: str, transmitter_mode: str = "unsigned") -> PreparedDomain:
        self.require_ready()
        key = (mode, transmitter_mode)
        if key in self._domains:
            return self._domains[key]
        if mode == MUSHROOM_BODY:
            return self._mushroom_body(transmitter_mode)
        try:
            phase4 = load_config(default_config_path(), sign_mode=transmitter_mode)
            tier: WholeTier = select_tier(self.data_dir, self.whole_config, phase4, mode, graph=self._graph)
            if "preflight" in tier.sign_counts:
                raise NeuralDynamicsError("whole-domain resource preflight refused preparation")
            domain = PreparedDomain(
                mode=mode, root_ids=tier.root_ids, root_to_local={int(root): index for index, root in enumerate(tier.root_ids)},
                matrix=tier.matrix, input_local=tier.input_local, graph_metadata=tier.graph_metadata,
                row_edge_count=tier.row_edge_count, represented_synapses=tier.represented_synapses,
                csr_pair_count=tier.csr_pair_count, phase4_config=phase4,
                hop=None if tier.hop is None else np.asarray(tier.hop, dtype=np.int16),
            )
            self._domains[key] = domain
            return domain
        except NeuralDynamicsError as exc:
            raise ServiceError("GRAPH_NOT_READY", "The requested real graph domain cannot be prepared.", 503) from exc

    def _mushroom_body(self, transmitter_mode: str) -> PreparedDomain:
        """Lazily prepares the mushroom_body domain (learning spec sections 2-5); transmitter mode only."""
        if transmitter_mode != MUSHROOM_BODY_TRANSMITTER_MODE:
            raise ServiceError("UNSUPPORTED_MODE", "The mushroom_body domain requires transmitter_mode 'transmitter': in unsigned mode APL feedback excites Kenyon cells and sparse coding is lost.", 422, {"execution_mode": MUSHROOM_BODY, "required_transmitter_mode": MUSHROOM_BODY_TRANSMITTER_MODE})
        before = process_memory_bytes()
        try:
            phase4 = load_config(default_config_path(), sign_mode=transmitter_mode)
            built = select_mushroom_body(self.data_dir, phase4, self.whole_config, graph=self._graph)
        except NeuralDynamicsError as exc:
            raise ServiceError("GRAPH_NOT_READY", "The requested real graph domain cannot be prepared.", 503) from exc
        domain = PreparedDomain(
            mode=MUSHROOM_BODY, root_ids=built.root_ids, root_to_local={int(root): index for index, root in enumerate(built.root_ids)},
            matrix=built.matrix, input_local=built.input_local, graph_metadata=built.graph_metadata,
            row_edge_count=built.row_edge_count, represented_synapses=built.represented_synapses,
            csr_pair_count=built.csr_pair_count, phase4_config=phase4, hop=built.hop, mushroom_body=built,
        )
        self._domains[(MUSHROOM_BODY, transmitter_mode)] = domain
        after = process_memory_bytes()
        self.preparation_memory[MUSHROOM_BODY] = {
            "rss_before_bytes": None if before is None else before["working_set"],
            "rss_after_bytes": None if after is None else after["working_set"],
            "peak_rss_after_bytes": None if after is None else after["peak_working_set"],
        }
        return domain

    def mushroom_body(self) -> PreparedDomain:
        """The prepared mushroom_body domain (prepared on first use)."""
        return self.domain(MUSHROOM_BODY, MUSHROOM_BODY_TRANSMITTER_MODE)

    def mushroom_body_fingerprint(self) -> str:
        """Fingerprint of the prepared mushroom_body domain (the one recorded by the L2 calibration)."""
        from scripts.mb_calibration import domain_fingerprint
        prepared = self.mushroom_body()
        if self._mushroom_body_fingerprint is None:
            self._mushroom_body_fingerprint = domain_fingerprint(prepared.mushroom_body, MUSHROOM_BODY_TRANSMITTER_MODE)["fingerprint"]
        return self._mushroom_body_fingerprint

    def plasticity(self) -> tuple[dict, str]:
        """(plasticity config, sha256 of its canonical JSON); loaded once."""
        if self._plasticity is None:
            import hashlib
            try:
                config = load_plasticity_config(self.plasticity_config_path)
            except NeuralDynamicsError as exc:
                raise ServiceError("GRAPH_NOT_READY", "The plasticity configuration is invalid.", 503) from exc
            self._plasticity = (config, hashlib.sha256(json.dumps(config, sort_keys=True).encode("utf-8")).hexdigest())
        return self._plasticity

    def plastic_layout(self) -> PlasticLayout:
        """The shared plastic-pair layout of the mushroom_body domain (built once, never modified)."""
        if self._plastic_layout is None:
            self._plastic_layout = plastic_layout(self.mushroom_body().mushroom_body)
        return self._plastic_layout

    def calibration_fingerprint(self) -> str | None:
        """sha256 of the L2 calibration file, or None without one (recorded in exported weights)."""
        import hashlib
        try:
            return hashlib.sha256(self.calibration_path.read_bytes()).hexdigest()
        except OSError:
            return None

    def mushroom_body_calibration(self) -> tuple[PreparedDomain, dict, str]:
        """The L2 calibration artifact, checked against the prepared mushroom_body domain: (domain, artifact, fingerprint)."""
        from scripts.mb_calibration import FORMAT, VERSION
        prepared = self.mushroom_body()
        try:
            artifact = json.loads(self.calibration_path.read_text(encoding="utf-8"))
        except (OSError, ValueError) as exc:
            raise ServiceError("CALIBRATION_NOT_READY", "No calibration artifact for the mushroom_body domain (modules/learning/config/mb-calibration-v1.json, written by sprint L2).", 503) from exc
        fingerprint = self.mushroom_body_fingerprint()
        recorded = artifact.get("domain", {}).get("fingerprint") if isinstance(artifact, dict) else None
        if not isinstance(artifact, dict) or (artifact.get("format"), artifact.get("version")) != (FORMAT, VERSION) or artifact.get("result") != "targets_met" or recorded != fingerprint:
            raise ServiceError("CALIBRATION_MISMATCH", "The calibration artifact does not belong to the prepared mushroom_body domain or does not meet its targets; rerun scripts/mb_calibration.py.", 409,
                               {"domain_fingerprint": fingerprint, "artifact_fingerprint": recorded})
        return prepared, artifact, fingerprint

    def _canonical_root_ids(self) -> np.ndarray:
        if self._graph is None:
            raise ServiceError("GRAPH_NOT_READY", "The validated real graph is not ready.", 503)
        return np.asarray(self._graph[1]["root_ids"])

    def layout(self) -> BrainPositions:
        """Validated neuron positions, loaded lazily on first use (see LayoutProvider)."""
        self.require_ready()
        return self._layout.positions()

    def close(self) -> None:
        self.status = "stopping"
        self._domains.clear(); self._graph = None
