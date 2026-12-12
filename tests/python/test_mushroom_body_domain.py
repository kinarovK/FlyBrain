"""Task 0011 L1: mushroom_body domain selection, construction choices and API (fixture graph)."""
from __future__ import annotations

import sys
from pathlib import Path

import numpy as np
import pytest
import scipy.sparse as sp

sys.path.insert(0, str(Path(__file__).resolve().parent))

from mushroom_body_fixture import EDGES, NONE, client, write_fixture
from scripts.mushroom_body_domain import CLUSTER_LABEL_SHARE, MODULATORY_GROUPS, golden_view, select_mushroom_body
from scripts.whole_brain_scaling import _build_weighted_matrix
from scripts.neural_dynamics import NeuralDynamicsError, _row_weights, _transmitter_signs, advance_dynamic_state, initialize_dynamic_state, load_config
from scripts.whole_brain_scaling import load_whole_config


def build(tmp_path: Path, mode: str = "transmitter"):
    graph = write_fixture(tmp_path)
    return select_mushroom_body(tmp_path, load_config(sign_mode=mode), load_whole_config(), graph=graph), graph


def test_selection_rule_groups_order_and_hops(tmp_path: Path) -> None:
    domain, _ = build(tmp_path)
    assert domain.root_ids.tolist() == [101, 102, 103, 201, 202, 203, 301, 302, 303, 401, 402, 403, 501, 502]
    assert domain.groups.tolist() == ["PN", "PN", "PN", "KCg", "KCab", "KCapbp", "MBON", "MBON", "MBON", "PAM", "PPL1", "PPL2", "APL", "DPM"]
    # 104 has no KC output, 105 is multiglomerular, 106 is GABAergic, 900 is not a mushroom-body neuron.
    assert domain.summary["uniglomerular_cholinergic_pns_without_kc_output"] == 1
    assert domain.input_local.tolist() == [0, 1, 2]
    assert domain.hop.tolist() == [0, 0, 0, 1, 1, 1, 2, 2, 2, 2, 2, 2, 1, 2]
    assert domain.summary["neurons_by_group"] == {"PN": 3, "KCg": 1, "KCab": 1, "KCapbp": 1, "MBON": 3, "PAM": 1, "PPL1": 1, "PPL2": 1, "APL": 1, "DPM": 1}


def test_modulatory_rows_are_excluded_from_propagation_only(tmp_path: Path) -> None:
    domain, graph = build(tmp_path)
    local = {int(root): i for i, root in enumerate(domain.root_ids)}
    induced = [e for e in EDGES if e[0] in local and e[1] in local]
    modulatory = [e for e in induced if domain.groups[local[e[0]]] in MODULATORY_GROUPS]
    assert len(modulatory) == 6 and domain.summary["excluded_modulatory_rows"] == 6
    assert domain.summary["induced_rows"] == len(induced) and domain.row_edge_count == len(induced) - 6 - 2
    for group in MODULATORY_GROUPS:
        for i in np.flatnonzero(domain.groups == group):
            assert domain.matrix[i].nnz == 0  # no fast output
    # The DAN rows still define the compartments.
    labels = {c["compartment"]: c for c in domain.compartments}
    assert labels["MBON01"]["label"] == "PAM" and labels["MBON01"]["dan_synapses"]["PAM"] == 20
    assert labels["MBON11"]["label"] == "PPL1" and labels["MBON11"]["share_ppl1"] == pytest.approx(0.9)
    assert labels["MBON22"]["label"] == "mixed" and labels["MBON22"]["share_ppl2"] == 1.0  # PPL2 never labels a compartment
    assert CLUSTER_LABEL_SHARE == 0.75


def test_matrix_uses_the_engine_weight_transform_and_signs(tmp_path: Path) -> None:
    domain, graph = build(tmp_path)
    config = load_config(sign_mode="transmitter")
    local = {int(root): i for i, root in enumerate(domain.root_ids)}
    induced = [e for e in EDGES if e[0] in local and e[1] in local]
    rows = np.array([EDGES.index(e) for e in induced])
    weights, _ = _row_weights(graph[1]["edge_syn_count"][rows], config)
    signs, _ = _transmitter_signs(graph[1]["edge_transmitter_avg"][rows], config)
    keep = np.array([domain.groups[local[e[0]]] not in MODULATORY_GROUPS and not (e[0] == 501 and e[3] == NONE) for e in induced])
    expected = sp.coo_matrix(((weights * signs)[keep], ([local[e[0]] for e, k in zip(induced, keep) if k], [local[e[1]] for e, k in zip(induced, keep) if k])), shape=domain.matrix.shape).tocsr()
    assert (domain.matrix != expected).nnz == 0
    assert domain.matrix[local[501], local[201]] < 0 < domain.matrix[local[201], local[301]]  # APL inhibits, KC excites


def test_apl_rows_without_a_confident_transmitter_are_excluded_decision_13(tmp_path: Path) -> None:
    domain, graph = build(tmp_path)
    config = load_config(sign_mode="transmitter")
    local = {int(root): i for i, root in enumerate(domain.root_ids)}
    s = domain.summary
    assert (s["excluded_apl_unconfident_rows"], s["excluded_apl_unconfident_synapses"]) == (2, 6 + 3)
    assert s["excluded_apl_unconfident_rows_by_post_group"] == {"KCapbp": 1, "MBON": 1} and "decision 13" in s["excluded_apl_unconfident_reason"]
    assert s["propagated_rows"] == s["induced_rows"] - s["excluded_modulatory_rows"] - 2 and "decision 13" in s["matrix_note"]
    # Only the unconfident APL rows go: the GABA row of the same APL->KC pair stays (inhibitory) and the confident ACh APL row stays.
    induced = [i for i, e in enumerate(EDGES) if e[0] in local and e[1] in local]
    weights, _ = _row_weights(graph[1]["edge_syn_count"][induced], config)
    gaba_row = [EDGES[i] for i in induced].index((501, 203, 15, 0))
    assert domain.matrix[local[501], local[203]] == pytest.approx(-weights[gaba_row])
    assert domain.matrix[local[501], local[301]] == 0 and domain.matrix[local[501], local[302]] > 0
    # An unconfident row of another group keeps the fallback sign (+1) in this domain.
    assert domain.matrix[local[303], local[201]] > 0
    # The sign counts of the induced rows are unchanged by the exclusion (it is not a sign policy change).
    assert s["sign_counts_induced_rows"] == _transmitter_signs(graph[1]["edge_transmitter_avg"][induced], config)[1]


def test_other_domains_keep_the_fallback_apl_rows(tmp_path: Path) -> None:
    """The exclusion is a mushroom_body construction choice: the whole-graph builder still propagates the rows (fallback +1)."""
    domain, (_, arrays) = build(tmp_path)
    index = {int(root): i for i, root in enumerate(arrays["root_ids"])}
    local = {int(root): i for i, root in enumerate(domain.root_ids)}
    matrix, rows, *_ = _build_weighted_matrix(arrays, np.arange(arrays["root_ids"].size), load_config(sign_mode="transmitter"), whole=True)
    assert rows == len(EDGES)
    assert matrix[index[501], index[301]] > 0 == domain.matrix[local[501], local[301]]  # APL -> MBON fallback row: +1 outside mushroom_body
    assert matrix[index[501], index[203]] > domain.matrix[local[501], local[203]]  # the fallback row adds excitation to the GABA pair there


def test_no_drive_control_is_silent_after_decision_13_and_apl_still_inhibits(tmp_path: Path) -> None:
    domain, _ = build(tmp_path)
    config = load_config(sign_mode="transmitter")
    apl = int(np.flatnonzero(domain.groups == "APL")[0])
    row = domain.matrix[apl]
    kc = np.isin(domain.groups[row.indices], ("KCg", "KCab", "KCapbp"))
    assert kc.any() and (row.data[kc] < 0).all()  # every propagated APL->KC pair is inhibitory in the fixture
    state = initialize_dynamic_state(domain.root_ids.size, config)
    assert sum(int(advance_dynamic_state(state, domain.matrix, 0.0, config)[0].sum()) for _ in range(1000)) == 0


def test_unsigned_mode_is_refused(tmp_path: Path) -> None:
    with pytest.raises(NeuralDynamicsError, match="transmitter"):
        build(tmp_path, "unsigned")


def test_selection_is_deterministic(tmp_path: Path) -> None:
    first, _ = build(tmp_path / "a")
    second, _ = build(tmp_path / "b")
    assert golden_view(first) == golden_view(second)
    assert (first.matrix != second.matrix).nnz == 0
    assert np.array_equal(first.kc_mbon_pre_local, second.kc_mbon_pre_local) and np.array_equal(first.kc_mbon_post_local, second.kc_mbon_post_local)


def test_channels_and_plastic_pairs(tmp_path: Path) -> None:
    domain, _ = build(tmp_path)
    assert [(c["rank"], c["channel_id"], c["root_ids"], c["pn_kc_synapses"], c["kcs_contacted"]) for c in domain.channels] == [
        (1, "glom-VA2", [103], 39, 2), (2, "glom-DA1", [101, 102], 24, 2)]
    pairs = list(zip(domain.root_ids[domain.kc_mbon_pre_local].tolist(), domain.root_ids[domain.kc_mbon_post_local].tolist()))
    assert pairs == [(201, 301), (202, 301), (202, 302), (203, 302), (203, 303)]
    assert all(domain.matrix[pre, post] > 0 for pre, post in zip(domain.kc_mbon_pre_local, domain.kc_mbon_post_local))


def test_no_drive_control_is_silent(tmp_path: Path) -> None:
    domain, _ = build(tmp_path)
    config = load_config(sign_mode="transmitter")
    state = initialize_dynamic_state(domain.root_ids.size, config)
    spikes = sum(int(advance_dynamic_state(state, domain.matrix, 0.0, config)[0].sum()) for _ in range(1000))
    assert spikes == 0


def test_api_refuses_unsigned_and_serves_sessions_channels_and_compartments(tmp_path: Path) -> None:
    with client(tmp_path) as api:
        refused = api.post("/api/v1/brain/sessions", json={"execution_mode": "mushroom_body", "transmitter_mode": "unsigned"})
        assert refused.status_code == 422 and refused.json()["error"]["code"] == "UNSUPPORTED_MODE"
        assert refused.json()["error"]["details"]["required_transmitter_mode"] == "transmitter"
        created = api.post("/api/v1/brain/sessions", json={"execution_mode": "mushroom_body", "transmitter_mode": "transmitter"})
        assert created.status_code == 201, created.text
        body = created.json()
        assert body["execution_mode"] == "mushroom_body" and body["neuron_count"] == 14 and body["resolved_configuration"]["transmitter_mode"] == "transmitter"
        channels = api.get("/api/v1/brain/domains/mushroom_body/channels").json()
        assert channels["channel_count"] == 2 and channels["channels"][1] == {"channel_id": "glom-DA1", "rank": 2, "glomerulus": "DA1", "pn_cell_types": ["DA1_lPN"], "root_ids": [101, 102], "pn_kc_synapses": 24, "kcs_contacted": 2}
        domain = api.get("/api/v1/brain/domains/mushroom_body").json()
        assert domain["summary"]["neurons"] == 14 and [c["label"] for c in domain["compartments"]] == ["PAM", "PPL1", "mixed"]
        assert domain["required_transmitter_mode"] == "transmitter" and domain["preflight_required_bytes"] > 0
        assert "mushroom_body" in api.get("/api/v1/brain/info").json()["model_configuration"]["supported_execution_modes"]
        hops = api.post(f"/api/v1/brain/sessions/{body['session_id']}/hops", json={"source_root_ids": [101]}).json()
        assert hops["domain_hops_i8_b64"] is not None
        schema = api.get("/openapi.json").json()
        assert "/api/v1/brain/domains/mushroom_body/channels" in schema["paths"] and "GlomerulusChannel" in schema["components"]["schemas"]


def test_direct_engine_and_api_are_equal_in_the_new_domain(tmp_path: Path) -> None:
    domain, _ = build(tmp_path)
    config = load_config(sign_mode="transmitter")
    state = initialize_dynamic_state(domain.root_ids.size, config)
    external = np.zeros(domain.root_ids.size); external[[0, 1]] = 100.0
    direct_spikes = 0
    for step in range(60):
        direct_spikes += int(advance_dynamic_state(state, domain.matrix, external if step < 40 else 0.0, config)[0].sum())
    with client(tmp_path) as api:
        session = api.post("/api/v1/brain/sessions", json={"execution_mode": "mushroom_body", "transmitter_mode": "transmitter"}).json()["session_id"]
        first = api.post(f"/api/v1/brain/sessions/{session}/step", json={"steps": 40, "stimulus": [{"root_id": 101, "amplitude": 100.0}, {"root_id": 102, "amplitude": 100.0}]}).json()
        second = api.post(f"/api/v1/brain/sessions/{session}/step", json={"steps": 20}).json()
        assert first["total_spikes"] + second["total_spikes"] == direct_spikes > 0
        readout = api.post(f"/api/v1/brain/sessions/{session}/readout", json={"root_ids": domain.root_ids.tolist()}).json()
        assert [n["membrane_mV"] for n in readout["neurons"]] == state.membrane.tolist()
