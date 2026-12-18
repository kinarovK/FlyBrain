"""A small synthetic connectome with the shape of the mushroom-body data (task 0011 L1).

Root ids, annotations and edge arrays follow the real files, so the real
selection code and the real runtime path run unchanged on it.
"""
from __future__ import annotations

import csv
import sys
from dataclasses import replace
from pathlib import Path

import numpy as np
from fastapi.testclient import TestClient

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT))

from brain_service.api import create_app
from brain_service.config import ServiceConfig
from brain_service.runtime import BrainRuntime
from scripts.neural_dynamics import ANNOTATION_FIELDS
from scripts.whole_brain_scaling import load_whole_config

GABA, ACH, DA = 0, 1, 5
NONE = -1  # no confident transmitter prediction (every column below the 0.7 threshold)

# root id: (cell_class, cell_sub_class, cell_type, top_nt). Root ids are ascending in this list.
NEURONS = {
    101: ("ALPN", "uniglomerular", "DA1_lPN", "acetylcholine"),
    102: ("ALPN", "uniglomerular", "DA1_lPN", "acetylcholine"),
    103: ("ALPN", "uniglomerular", "VA2_adPN", "acetylcholine"),
    104: ("ALPN", "uniglomerular", "DL3_lPN", "acetylcholine"),    # no KC output: dropped
    105: ("ALPN", "multiglomerular", "M_vPNml53", "acetylcholine"),  # multiglomerular: not a PN input
    106: ("ALPN", "uniglomerular", "DA1_vPN", "gaba"),             # GABAergic: not a PN input
    201: ("Kenyon_Cell", "KCg", "KCg-m", "dopamine"),
    202: ("Kenyon_Cell", "KCab", "KCab", "dopamine"),
    203: ("Kenyon_Cell", "", "KCapbp-m", "dopamine"),
    301: ("MBON", "", "MBON01", "glutamate"),
    302: ("MBON", "", "MBON11", "gaba"),
    303: ("MBON", "", "MBON22", "acetylcholine"),
    401: ("DAN", "", "PAM01", "dopamine"),
    402: ("DAN", "", "PPL101", "dopamine"),
    403: ("DAN", "", "PPL201", "dopamine"),
    501: ("MBIN", "", "APL", "gaba"),
    502: ("MBIN", "", "DPM", "dopamine"),
    900: ("LHLN", "", "LHPV1", "acetylcholine"),                 # outside the domain
}

# (pre, post, synapses, transmitter column)
EDGES = [
    (101, 201, 12, ACH), (101, 202, 5, ACH), (102, 201, 7, ACH), (103, 203, 9, ACH), (103, 202, 30, ACH),
    (105, 201, 4, ACH), (106, 202, 3, GABA), (104, 900, 6, ACH),
    (201, 301, 8, ACH), (202, 301, 3, ACH), (202, 302, 6, ACH), (203, 302, 2, ACH), (203, 303, 4, ACH), (201, 201, 2, ACH),
    (201, 501, 10, ACH), (202, 501, 10, ACH), (501, 201, 15, GABA), (501, 202, 15, GABA), (501, 203, 15, GABA),
    (401, 301, 20, DA), (401, 302, 1, DA), (402, 302, 9, DA), (403, 303, 3, DA), (401, 201, 5, DA), (502, 202, 7, DA),
    (301, 401, 4, ACH), (900, 201, 50, ACH), (201, 900, 50, ACH),
    # Owner decision 13: APL rows without a confident prediction (to a KC, next to its GABA row, and to an MBON) are not
    # propagated; a confident ACh APL row is; an unconfident non-APL row keeps the fallback sign.
    (501, 203, 6, NONE), (501, 301, 3, NONE), (501, 302, 4, ACH), (303, 201, 3, NONE),
]


def write_fixture(directory: Path) -> tuple[dict, dict]:
    """Writes the annotation TSV under ``directory`` and returns (graph metadata, arrays) for ``graph=``."""
    annotations = directory / "annotations"
    annotations.mkdir(parents=True, exist_ok=True)
    with (annotations / "Supplemental_file1_neuron_annotations.tsv").open("w", encoding="utf-8", newline="") as handle:
        writer = csv.DictWriter(handle, fieldnames=list(ANNOTATION_FIELDS), delimiter="\t")
        writer.writeheader()
        for root, (cell_class, sub_class, cell_type, top_nt) in NEURONS.items():
            writer.writerow({"root_id": root, "flow": "intrinsic", "super_class": "central", "cell_class": cell_class, "cell_sub_class": sub_class, "supertype": "", "cell_type": cell_type, "top_nt": top_nt, "top_nt_conf": "0.9", "side": "left"})
    roots = np.array(sorted(NEURONS), dtype=np.int64)
    index = {int(root): i for i, root in enumerate(roots)}
    transmitters = np.full((len(EDGES), 6), 0.02, dtype=np.float32)
    for row, (_, _, _, column) in enumerate(EDGES):
        if column == NONE:
            transmitters[row, :2] = 0.45
        else:
            transmitters[row, column] = 0.9
    arrays = {
        "root_ids": roots,
        "edge_pre_index": np.array([index[e[0]] for e in EDGES], dtype=np.uint32),
        "edge_post_index": np.array([index[e[1]] for e in EDGES], dtype=np.uint32),
        "edge_syn_count": np.array([e[2] for e in EDGES], dtype=np.uint32),
        "edge_transmitter_avg": transmitters,
    }
    metadata = {"dataset": "FlyWire FAFB v783", "format": "flytrader-sparse-v1", "source_manifest_sha256": "fixture", "source_statistics": {"retained_edges": len(EDGES), "retained_synapses": int(sum(e[2] for e in EDGES))}, "csr_pair_count": len(EDGES)}
    return metadata, arrays


class FixtureRuntime(BrainRuntime):
    """The real runtime on the fixture graph (only the startup check for the 139,255-root graph is skipped)."""

    def __init__(self, config: ServiceConfig, data_dir: Path) -> None:
        super().__init__(config, data_dir)
        self._fixture = write_fixture(data_dir)

    def start(self) -> None:
        from scripts.neural_dynamics import default_config_path, load_config
        self.phase4_config, self.whole_config = load_config(default_config_path()), load_whole_config()
        self.graph_metadata, self._graph = self._fixture[0], self._fixture
        self.status = "ready"


def service_config(**overrides) -> ServiceConfig:
    return replace(ServiceConfig("127.0.0.1", 8765, 4, 1, 1000, 16, 10000, 100.0, 1.0, "INFO"), **overrides)


def client(data_dir: Path, **overrides) -> TestClient:
    settings = service_config(**overrides)
    return TestClient(create_app(config=settings, runtime=FixtureRuntime(settings, data_dir)))
