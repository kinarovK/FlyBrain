"""Task 0011 L1 real-data tests of the mushroom_body domain (FLYBRAIN_REAL=1, local FlyWire data).

Run by the gate's real-pytest step. FLYBRAIN_RECORD_GOLDEN=1 writes
tests/golden/mushroom-body-domain-v1.json instead of comparing (record once,
re-record only for an intended, explained change of the domain rule).
"""
from __future__ import annotations

import json
import os
import sys
from pathlib import Path

import numpy as np
import pytest

ROOT = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT))

from scripts.mushroom_body_domain import MODULATORY_GROUPS, golden_view, select_mushroom_body
from scripts.neural_dynamics import _load_graph, advance_dynamic_state, default_data_dir, initialize_dynamic_state, load_config
from scripts.whole_brain_scaling import load_whole_config

DATA = default_data_dir()
GOLDEN = ROOT / "tests" / "golden" / "mushroom-body-domain-v1.json"
pytestmark = pytest.mark.skipif(
    os.environ.get("FLYBRAIN_REAL") != "1" or not (DATA / "derived" / "flytrader-sparse-v1" / "metadata.json").exists(),
    reason="real FlyWire data test (set FLYBRAIN_REAL=1; the gate does)",
)


@pytest.fixture(scope="module")
def graph():
    return _load_graph(DATA, load_config())


@pytest.fixture(scope="module")
def domain(graph):
    return select_mushroom_body(DATA, load_config(sign_mode="transmitter"), load_whole_config(), graph=graph)


def test_counts_match_the_spec(domain) -> None:
    s = domain.summary
    assert s["neurons"] == 5837 and s["kenyon_cells"] == 5177 and s["dans"] == 331
    assert s["neurons_by_group"] == {"PN": 229, "KCg": 2489, "KCab": 1771, "KCapbp": 917, "MBON": 96, "PAM": 307, "PPL1": 16, "PPL2": 8, "APL": 2, "DPM": 2}
    assert (s["induced_rows"], s["induced_synapses"], s["induced_pairs"]) == (685884, 1545788, 554489)
    assert (s["kc_mbon_rows"], s["kc_mbon_pairs"], s["kc_mbon_synapses"]) == (89315, 62261, 256719)
    assert s["excluded_modulatory_rows"] == 63071 and s["propagated_rows"] == 685884 - 63071
    assert s["p99_syn_count"] == 19.0 and s["channels"] == 54
    assert s["compartments"] == 35 and s["compartments_by_label"] == {"PAM": 14, "PPL1": 19, "mixed": 2}
    assert [c["glomerulus"] for c in domain.channels[:3]] == ["DP1m", "DM1", "DC1"] and domain.channels[-1]["glomerulus"] == "DL4"


def test_golden_counts_file(domain) -> None:
    view = json.loads(json.dumps(golden_view(domain)))
    if os.environ.get("FLYBRAIN_RECORD_GOLDEN") == "1":
        GOLDEN.write_text(json.dumps(view, indent=1) + "\n", encoding="utf-8")
        pytest.skip(f"recorded {GOLDEN.name}")
    assert GOLDEN.exists(), "record tests/golden/mushroom-body-domain-v1.json once with FLYBRAIN_RECORD_GOLDEN=1"
    assert view == json.loads(GOLDEN.read_text(encoding="utf-8"))


def test_selection_is_deterministic(graph, domain) -> None:
    again = select_mushroom_body(DATA, load_config(sign_mode="transmitter"), load_whole_config(), graph=graph)
    assert golden_view(again) == golden_view(domain)
    assert (again.matrix != domain.matrix).nnz == 0


def test_every_canonical_kc_mbon_pair_is_present_and_excitatory(graph, domain) -> None:
    _, arrays = graph
    indptr, indices = np.asarray(arrays["csr_indptr"]), np.asarray(arrays["csr_indices"])
    full_to_local = {int(full): local for local, full in enumerate(domain.full_indices)}
    mbon_full = set(int(domain.full_indices[i]) for i in np.flatnonzero(domain.groups == "MBON"))
    expected = set()
    for kc in np.flatnonzero(np.isin(domain.groups, ("KCg", "KCab", "KCapbp"))):
        full = int(domain.full_indices[kc])
        for target in indices[indptr[full]:indptr[full + 1]].tolist():
            if target in mbon_full:
                expected.add((int(kc), full_to_local[target]))
    actual = set(zip(domain.kc_mbon_pre_local.tolist(), domain.kc_mbon_post_local.tolist()))
    assert actual == expected and len(actual) == 62261
    assert np.all(np.asarray(domain.matrix[domain.kc_mbon_pre_local, domain.kc_mbon_post_local]).reshape(-1) > 0)


def test_modulatory_fast_edges_are_excluded_only_in_this_domain(graph, domain) -> None:
    for group in MODULATORY_GROUPS:
        rows = np.flatnonzero(domain.groups == group)
        assert rows.size > 0 and domain.matrix[rows].nnz == 0
    # The canonical graph keeps them, and the reference domain still propagates its DAN rows.
    _, arrays = graph
    indptr = np.asarray(arrays["csr_indptr"])
    pam = np.flatnonzero(domain.groups == "PAM")
    assert sum(int(indptr[domain.full_indices[i] + 1] - indptr[domain.full_indices[i]]) for i in pam) > 0
    from scripts.whole_brain_scaling import select_tier
    reference = select_tier(DATA, load_whole_config(), load_config(), "reference", graph=graph)
    import csv
    with (DATA / "annotations" / "Supplemental_file1_neuron_annotations.tsv").open(encoding="utf-8") as handle:
        dans = {int(row["root_id"]) for row in csv.DictReader(handle, delimiter="\t") if row["cell_class"] == "DAN"}
    reference_dans = [i for i, root in enumerate(reference.root_ids.tolist()) if root in dans]
    assert reference_dans and sum(reference.matrix[i].nnz for i in reference_dans) > 0


def test_no_drive_control_is_silent(domain) -> None:
    config = load_config(sign_mode="transmitter")
    state = initialize_dynamic_state(domain.root_ids.size, config)
    assert sum(int(advance_dynamic_state(state, domain.matrix, 0.0, config)[0].sum()) for _ in range(1000)) == 0


def test_direct_engine_and_api_are_equal(domain) -> None:
    from fastapi.testclient import TestClient
    from brain_service.api import create_app
    from brain_service.config import load_service_config
    config = load_config(sign_mode="transmitter")
    channel = next(c for c in domain.channels if c["glomerulus"] == "DA1")
    local = {int(root): i for i, root in enumerate(domain.root_ids)}
    external = np.zeros(domain.root_ids.size); external[[local[root] for root in channel["root_ids"]]] = 20.0
    state = initialize_dynamic_state(domain.root_ids.size, config)
    direct = [int(advance_dynamic_state(state, domain.matrix, external if step < 400 else 0.0, config)[0].sum()) for step in range(600)]
    with TestClient(create_app(config=load_service_config())) as api:
        session = api.post("/api/v1/brain/sessions", json={"execution_mode": "mushroom_body", "transmitter_mode": "transmitter"}).json()["session_id"]
        stimulus = [{"root_id": root, "amplitude": 20.0} for root in channel["root_ids"]]
        first = api.post(f"/api/v1/brain/sessions/{session}/step", json={"steps": 400, "stimulus": stimulus}).json()
        second = api.post(f"/api/v1/brain/sessions/{session}/step", json={"steps": 200}).json()
        assert first["total_spikes"] == sum(direct[:400]) and second["total_spikes"] == sum(direct[400:]) and sum(direct) > 0
        membrane = []
        for start in range(0, domain.root_ids.size, 256):
            roots = domain.root_ids[start:start + 256].tolist()
            membrane += [n["membrane_mV"] for n in api.post(f"/api/v1/brain/sessions/{session}/readout", json={"root_ids": roots}).json()["neurons"]]
        assert membrane == state.membrane.tolist()
        assert api.post("/api/v1/brain/sessions", json={"execution_mode": "mushroom_body", "transmitter_mode": "unsigned"}).json()["error"]["code"] == "UNSUPPORTED_MODE"
