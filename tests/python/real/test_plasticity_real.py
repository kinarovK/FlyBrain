"""Task 0011 L3 real-data checks of the plasticity engine (FLYBRAIN_REAL=1; gate step real-pytest).

On the real mushroom_body domain, through the in-process service:

- a plastic session without a reward is bit-identical to a frozen session (steps, recordings, state);
- direct engine and API agree with plasticity on (trial, reward, trial);
- A/B sanity check (a preview of L5, not its metric): two calibrated odours with the lowest overlap; pre-test, five
  A trials each followed by reward +1, post-test. KC->MBON weights of A-active KCs in PAM compartments go down, PAM-MBON
  responses to A go down, B's change much less. The final weights checksum is pinned in tests/golden/plastic-weights-v1.json;
- step time with plasticity off vs on, memory per plastic session and reward-call time are measured and reported.
"""
from __future__ import annotations

import base64
import hashlib
import json
import os
import sys
import time
from pathlib import Path

import numpy as np
import pytest

ROOT = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT))

from scripts import mb_calibration as mb
from scripts.mushroom_body_domain import plastic_layout
from scripts.neural_dynamics import (advance_dynamic_state, apply_reward, clear_eligibility, default_data_dir, dopamine_levels, export_plastic_weights,
                                     initialize_dynamic_state, initialize_plasticity, load_plasticity_config)

CALIBRATION = ROOT / mb.ARTIFACT
GOLDEN = ROOT / "tests" / "golden" / "plastic-weights-v1.json"
MB = {"execution_mode": "mushroom_body", "transmitter_mode": "transmitter"}
pytestmark = pytest.mark.skipif(
    os.environ.get("FLYBRAIN_REAL") != "1" or not CALIBRATION.exists() or not (default_data_dir() / "derived" / "flytrader-sparse-v1" / "metadata.json").exists(),
    reason="real FlyWire data and the L2 calibration are needed (FLYBRAIN_REAL=1; the gate sets it)",
)


def record_measurement(name: str, value: str) -> None:
    """Appends a row to the gate report's Measurements table (FLYBRAIN_GATE_MEASUREMENTS, set by the gate)."""
    path = os.environ.get("FLYBRAIN_GATE_MEASUREMENTS")
    print(f"{name}: {value}")
    if path:
        with open(path, "a", encoding="utf-8") as handle:
            handle.write(f"| {name} | {value.replace('|', '/')} |\n")


@pytest.fixture(scope="module")
def calibration() -> dict:
    return json.loads(CALIBRATION.read_text(encoding="utf-8"))


@pytest.fixture(scope="module")
def domain():
    return mb.load_domain()


@pytest.fixture(scope="module")
def api():
    from fastapi.testclient import TestClient
    from brain_service.api import create_app
    from brain_service.config import load_service_config
    with TestClient(create_app(config=load_service_config())) as client:
        yield client


@pytest.fixture(scope="module")
def odours(calibration) -> tuple[dict, dict]:
    """A and B: the pair of calibrated odours with the lowest KC-set overlap (first such pair in rank order)."""
    jaccard = np.array(calibration["overlap"]["jaccard"]) + np.eye(len(calibration["odours"])) * 9
    a, b = np.unravel_index(int(jaccard.argmin()), jaccard.shape)
    return calibration["odours"][int(a)], calibration["odours"][int(b)]


def stimulus(odour: dict) -> list[dict]:
    return [{"root_id": root, "amplitude": odour["amplitude_mV_per_ms"]} for root in odour["pn_root_ids"]]


class Recorder:
    """Runs one calibrated trial through the API and counts spikes of every KC and every MBON with KC input."""

    def __init__(self, api, domain, calibration) -> None:
        built, _ = domain
        self.api, self.selected = api, calibration["selected"]
        self.kc_roots = [int(r) for r, g in zip(built.root_ids, built.groups) if g in mb.KC_GROUPS]
        compartment_of_post = {int(built.root_ids[p]): str(c) for p, c in zip(built.kc_mbon_post_local, built.kc_mbon_compartment)}
        label = {c["compartment"]: c["label"] for c in built.compartments}
        self.mbon_roots = sorted(compartment_of_post)
        self.mbon_label = np.array([label[compartment_of_post[r]] for r in self.mbon_roots])
        self.roots = self.kc_roots + self.mbon_roots

    def trial(self, session: str, odour: dict) -> dict:
        assert self.api.post(f"/api/v1/brain/sessions/{session}/reset").status_code == 200
        counts = np.zeros(len(self.roots))
        responses = []
        for steps, stim in ((self.selected["drive_steps"], stimulus(odour)), (self.selected["settle_steps"], [])):
            response = self.api.post(f"/api/v1/brain/sessions/{session}/step", json={"steps": steps, "stimulus": stim, "max_returned_events": 1, "record": {"every_steps": 100, "roots": self.roots, "fields": ["spikes"]}})
            assert response.status_code == 200, response.text
            body = response.json()
            responses.append({k: v for k, v in body.items() if k not in ("engine_wall_seconds", "session_id")})
            for frame in body["recording"]["frames"]:
                counts[frame["spike_indices"]] += frame.get("spike_counts", [1] * len(frame["spike_indices"]))
        kc, mbon = counts[: len(self.kc_roots)], counts[len(self.kc_roots):]
        return {"kc_active": {r for r, c in zip(self.kc_roots, kc) if c > 0}, "pam": float(mbon[self.mbon_label == "PAM"].sum()), "ppl1": float(mbon[self.mbon_label == "PPL1"].sum()), "responses": responses}


def create(api, plasticity: bool) -> str:
    response = api.post("/api/v1/brain/sessions", json={**MB, "plasticity": plasticity})
    assert response.status_code == 201, response.text
    return response.json()["session_id"]


def test_plastic_session_without_reward_matches_the_frozen_session_on_real_data(api, domain, calibration, odours) -> None:
    recorder = Recorder(api, domain, calibration)
    frozen, plastic = create(api, False), create(api, True)
    try:
        for odour in odours:
            a, b = recorder.trial(frozen, odour), recorder.trial(plastic, odour)
            assert a["responses"] == b["responses"] and a["kc_active"] == b["kc_active"] and a["kc_active"]
        assert api.post(f"/api/v1/brain/sessions/{plastic}/reset").status_code == 200
        assert api.post(f"/api/v1/brain/sessions/{plastic}/step", json={"steps": 1000}).json()["total_spikes"] == 0  # silent no-drive control
    finally:
        for session in (frozen, plastic):
            api.delete(f"/api/v1/brain/sessions/{session}")


def test_direct_engine_and_api_agree_with_plasticity_on(api, domain, calibration, odours) -> None:
    built, config = domain
    a = odours[0]
    selected = calibration["selected"]
    local = {int(r): i for i, r in enumerate(built.root_ids)}
    external = np.zeros(built.root_ids.size); external[[local[r] for r in a["pn_root_ids"]]] = a["amplitude_mV_per_ms"]
    plastic = initialize_plasticity(built.matrix, plastic_layout(built), load_plasticity_config(), config)
    totals = []
    for reward in (1.0, None):
        state = initialize_dynamic_state(built.root_ids.size, config); clear_eligibility(plastic)
        for steps, ext in ((selected["drive_steps"], external), (selected["settle_steps"], np.zeros_like(external))):
            total = 0
            for _ in range(steps):
                total += int(advance_dynamic_state(state, plastic.matrix, ext, config, plasticity=plastic)[0].sum())
            totals.append(total)
        if reward is not None:
            apply_reward(plastic, dopamine_levels(plastic.layout, reward))
    session = create(api, True)
    try:
        api_totals = []
        for reward in (1.0, None):
            api.post(f"/api/v1/brain/sessions/{session}/reset")
            for steps, stim in ((selected["drive_steps"], stimulus(a)), (selected["settle_steps"], [])):
                api_totals.append(api.post(f"/api/v1/brain/sessions/{session}/step", json={"steps": steps, "stimulus": stim, "max_returned_events": 1}).json()["total_spikes"])
            if reward is not None:
                assert api.post(f"/api/v1/brain/sessions/{session}/reward", json={"value": reward}).status_code == 200
        exported = api.get(f"/api/v1/brain/sessions/{session}/plastic-weights").json()
        assert api_totals == totals
        assert base64.b64decode(exported["weights_f32_b64"]) == export_plastic_weights(plastic).tobytes()
        membrane = api.post(f"/api/v1/brain/sessions/{session}/readout", json={"root_ids": [int(r) for r in built.root_ids[:200]]}).json()["neurons"]
        assert [n["membrane_mV"] for n in membrane] == state.membrane[:200].tolist()
    finally:
        api.delete(f"/api/v1/brain/sessions/{session}")


def test_ab_sanity_check_reward_depresses_a_in_pam_compartments_only(api, domain, calibration, odours) -> None:
    built, _ = domain
    a, b = odours
    recorder = Recorder(api, domain, calibration)
    layout = plastic_layout(built)
    label = np.array([{c["compartment"]: c["label"] for c in built.compartments}[layout.compartments[i]] for i in layout.pair_compartment])
    pair_kc_root = built.root_ids[layout.kc_local[layout.pair_kc]]
    session = create(api, True)
    try:
        pre_a, pre_b = recorder.trial(session, a), recorder.trial(session, b)
        trained, rewards = [], []
        for _ in range(5):
            trained.append(recorder.trial(session, a)["kc_active"])
            rewards.append(api.post(f"/api/v1/brain/sessions/{session}/reward", json={"value": 1.0}).json())
        post_a, post_b = recorder.trial(session, a), recorder.trial(session, b)
        exported = api.get(f"/api/v1/brain/sessions/{session}/plastic-weights").json()
    finally:
        api.delete(f"/api/v1/brain/sessions/{session}")
    weights = np.frombuffer(base64.b64decode(exported["weights_f32_b64"]), dtype="<f4").astype(np.float64)
    ratio = weights / layout.w0_f32.astype(np.float64)
    always = set.intersection(*trained); ever = set.union(*trained)
    a_pam = np.isin(pair_kc_root, list(always)) & (label == "PAM")
    untouched = ~np.isin(pair_kc_root, list(ever)) | (label == "PPL1")
    assert a_pam.sum() > 100 and (ratio[a_pam] < 1.0).all() and ratio[a_pam].mean() < 0.95
    assert (ratio <= 1.0).all() and (weights >= 0).all()
    assert np.array_equal(weights[untouched], layout.w0_f32[untouched].astype(np.float64))  # no dopamine (PPL1) or no trace: unchanged
    drop_a = (pre_a["pam"] - post_a["pam"]) / pre_a["pam"]
    change_b = abs(post_b["pam"] - pre_b["pam"]) / pre_b["pam"]
    assert pre_a["pam"] > 0 and pre_b["pam"] > 0
    assert drop_a > 0.10, f"PAM-MBON response to A fell by only {drop_a:.1%}"
    assert change_b < 0.5 * drop_a, f"B changed by {change_b:.1%}, A by {drop_a:.1%}"
    jaccard = len(pre_a["kc_active"] & pre_b["kc_active"]) / len(pre_a["kc_active"] | pre_b["kc_active"])
    record_measurement(
        f"L3 A/B sanity check ({a['odour_id']} vs {b['odour_id']}, KC Jaccard {jaccard:.3f}; 5 A trials + reward +1; spikes of PAM- / PPL1-compartment MBONs per trial)",
        f"A: PAM {pre_a['pam']:.0f} -> {post_a['pam']:.0f} ({-drop_a:+.1%}), PPL1 {pre_a['ppl1']:.0f} -> {post_a['ppl1']:.0f}; "
        f"B: PAM {pre_b['pam']:.0f} -> {post_b['pam']:.0f} ({(post_b['pam'] - pre_b['pam']) / pre_b['pam']:+.1%}), PPL1 {pre_b['ppl1']:.0f} -> {post_b['ppl1']:.0f}; "
        f"active KCs A {len(pre_a['kc_active'])} -> {len(post_a['kc_active'])}, B {len(pre_b['kc_active'])} -> {len(post_b['kc_active'])}; "
        f"pairs changed per reward {', '.join(str(r['pairs_changed']) for r in rewards)}; A-active PAM pairs {int(a_pam.sum())}: w/w0 mean {ratio[a_pam].mean():.3f}, min {ratio.min():.3f}; "
        f"pairs below w0 {int((ratio < 1).sum())} of {ratio.size}")
    # Deterministic replay: the final weights are pinned (recorded once with FLYBRAIN_RECORD_GOLDEN=1).
    golden = json.loads(GOLDEN.read_text(encoding="utf-8")) if GOLDEN.exists() else {}
    entry = {"sequence": f"real mushroom_body domain, calibration {exported['calibration_fingerprint'][:12]}: pre-test {a['odour_id']}, {b['odour_id']}; 5 x ({a['odour_id']} trial, reward +1); post-test",
             "domain_fingerprint": exported["domain_fingerprint"], "weights_sha256": exported["weights_sha256"], "pairs_below_w0": int((ratio < 1).sum())}
    if os.environ.get("FLYBRAIN_RECORD_GOLDEN") == "1":
        golden["real_ab"] = entry
        GOLDEN.write_text(json.dumps(golden, indent=1) + "\n", encoding="utf-8")
    assert golden.get("real_ab") == entry, "record tests/golden/plastic-weights-v1.json once with FLYBRAIN_RECORD_GOLDEN=1"


def test_performance_and_memory_of_plastic_sessions(api, domain, calibration, odours) -> None:
    from brain_service.runtime import process_memory_bytes
    a = odours[0]
    selected = calibration["selected"]
    frozen = create(api, False)
    before = process_memory_bytes()
    plastic = create(api, True)
    after = process_memory_bytes()
    try:
        timings = {frozen: [], plastic: []}
        for _ in range(3):
            for session in (frozen, plastic):  # alternate, so both see the same machine load
                api.post(f"/api/v1/brain/sessions/{session}/reset")
                wall = 0.0
                for steps, stim in ((selected["drive_steps"], stimulus(a)), (selected["settle_steps"], [])):
                    wall += api.post(f"/api/v1/brain/sessions/{session}/step", json={"steps": steps, "stimulus": stim, "max_returned_events": 1}).json()["engine_wall_seconds"]
                timings[session].append(wall)
        steps = selected["drive_steps"] + selected["settle_steps"]
        off, on = min(timings[frozen]) / steps * 1000, min(timings[plastic]) / steps * 1000
        started = time.perf_counter()
        reward = api.post(f"/api/v1/brain/sessions/{plastic}/reward", json={"value": 1.0}).json()
        reward_http = time.perf_counter() - started
        started = time.perf_counter()
        api.get(f"/api/v1/brain/sessions/{plastic}/plastic-weights")
        export_http = time.perf_counter() - started
    finally:
        for session in (frozen, plastic):
            api.delete(f"/api/v1/brain/sessions/{session}")
    built, config = domain
    layout = plastic_layout(built)
    state = initialize_plasticity(built.matrix, layout, load_plasticity_config(), config)
    owned = state.matrix.data.nbytes + state.trace.nbytes
    shared = sum(getattr(layout, name).nbytes for name in ("positions", "w0", "lower", "upper", "w0_f32", "kc_local", "pair_kc", "pair_compartment"))
    delta = None if before is None or after is None else (after["working_set"] - before["working_set"]) / 1048576
    overhead = (on - off) / off
    record_measurement("L3 step time, mushroom_body, calibrated odour trial (best of 3, engine wall time per step)",
                       f"plasticity off {off:.3f} ms, on {on:.3f} ms ({overhead:+.1%}; target <= +25 %)")
    record_measurement("L3 memory per plastic session",
                       f"owned arrays {owned / 1048576:.2f} MiB (CSR data copy {state.matrix.data.nbytes / 1048576:.2f} MiB + KC traces); shared pair layout {shared / 1048576:.2f} MiB once per domain; "
                       f"process working set at session creation {'n/a' if delta is None else f'{delta:+.1f} MiB'}")
    record_measurement("L3 reward call", f"engine {reward['reward_wall_seconds'] * 1000:.2f} ms ({reward['pairs_changed']} pairs changed), HTTP round trip {reward_http * 1000:.1f} ms; weight export {export_http * 1000:.1f} ms")
    assert overhead <= 0.25, f"plasticity overhead {overhead:.1%} per step"
    assert owned < 8 * 1048576


def test_every_mbon_is_listed_under_its_compartment(api) -> None:
    """Task 0011 L4: the domain endpoint lists the MBON roots of each compartment (all 96 MBONs, each once)."""
    body = api.get("/api/v1/brain/domains/mushroom_body").json()
    listed = [root for item in body["compartments"] for root in item["mbon_root_ids"]]
    assert all(len(item["mbon_root_ids"]) == item["mbon_count"] for item in body["compartments"])
    assert len(listed) == len(set(listed)) == body["summary"]["neurons_by_group"]["MBON"] == 96
