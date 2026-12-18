"""Shared fixture brain for the step-recording tests (sprint V1).

A five-neuron chain whose local order differs from ascending root-id order, so
tests exercise the mapping between engine order and the public /roots order.
"""
from __future__ import annotations

import re
import sys
from dataclasses import replace
from pathlib import Path

import numpy as np
import scipy.sparse as sp
from fastapi.testclient import TestClient

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT))

from brain_service.api import create_app
from brain_service.config import ServiceConfig
from brain_service.runtime import PreparedDomain
from scripts.neural_dynamics import load_config

# Engine (local) order. Ascending /roots order is 3001, 3002, 3003, 3004, 3005.
ROOT_IDS = np.array([3005, 3001, 3004, 3002, 3003], dtype=np.int64)
INPUT_ROOT = 3005
GOLDEN_STEP_RESPONSES = Path(__file__).resolve().parent / "golden" / "step-responses-pre-v1.json"
# Step sequence whose responses were stored before recording existed.
GOLDEN_SEQUENCE = [
    {"steps": 1, "stimulus": [{"root_id": INPUT_ROOT, "amplitude": 100.0}]},
    {"steps": 22},
    {"steps": 5, "stimulus": [{"root_id": INPUT_ROOT, "amplitude": 60.0}], "max_returned_events": 1},
    {"steps": 7, "stimulus": [{"root_id": 3001, "amplitude": 100.0}, {"root_id": INPUT_ROOT, "amplitude": 100.0}]},
]


def fixture_matrix() -> sp.csr_matrix:
    dense = np.zeros((5, 5))
    dense[0, 1] = 10.0  # 3005 -> 3001 (drives a spike)
    dense[1, 2] = 10.0  # 3001 -> 3004 (drives a spike)
    dense[2, 3] = 0.5   # 3004 -> 3002 (sub-threshold)
    # 3003 is isolated: its membrane never changes.
    return sp.csr_matrix(dense)


class RecordingFixtureRuntime:
    def __init__(self, config: ServiceConfig) -> None:
        self.config, self.status = config, "starting"
        self.phase4_config = load_config()
        self.graph_metadata = {"dataset": "FlyWire FAFB v783", "format": "flytrader-sparse-v1", "source_statistics": {"retained_edges": 3, "retained_synapses": 3}, "csr_pair_count": 3}
        self._domain = PreparedDomain("reference", ROOT_IDS, {int(root): index for index, root in enumerate(ROOT_IDS)}, fixture_matrix(), np.array([0], dtype=np.uint32), self.graph_metadata, 3, 3, 3, self.phase4_config)

    def start(self) -> None: self.status = "ready"
    def close(self) -> None: self.status = "stopping"
    def ready_info(self) -> dict: return {"status": self.status, "dataset": "FlyWire FAFB v783", "graph_format": "flytrader-sparse-v1", "canonical_neuron_count": 139255, "startup_timings": {"startup_seconds": 0.0}}
    def require_ready(self) -> None:
        if self.status != "ready": raise RuntimeError("not ready")
    def domain(self, mode: str, transmitter_mode: str = "unsigned") -> PreparedDomain:
        self.require_ready()
        return replace(self._domain, mode=mode)


def service_config(**overrides) -> ServiceConfig:
    base = ServiceConfig("127.0.0.1", 8765, 4, 1, 1000, 16, 10000, 100.0, 1.0, "INFO")
    return replace(base, **overrides)


def client(**overrides) -> TestClient:
    settings = service_config(**overrides)
    return TestClient(create_app(config=settings, runtime=RecordingFixtureRuntime(settings)))


_WALL = re.compile(rb'"engine_wall_seconds":[-+0-9.eE]+')


def normalize_wall_time(body: bytes) -> bytes:
    """Replace the only non-deterministic field (engine wall time) with 0."""
    return _WALL.sub(b'"engine_wall_seconds":0', body)
