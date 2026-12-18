"""Task 0011 L3: plastic KC->MBON weights and eligibility traces (rule kc-mbon-three-factor-v1) on the fixture graph.

Engine level (the shared seam in scripts/neural_dynamics.py) and API level (brain_service). The fixture has three KCs
and five KC->MBON pairs in three compartments: MBON01 (PAM), MBON11 (PPL1) and MBON22 (mixed, PPL2 only).
"""
from __future__ import annotations

import base64
import hashlib
import json
import os
import sys
from pathlib import Path

import numpy as np
import pytest

sys.path.insert(0, str(Path(__file__).resolve().parent))

from mushroom_body_fixture import client, write_fixture
from scripts.mushroom_body_domain import plastic_layout, select_mushroom_body
from scripts.neural_dynamics import (DynamicState, apply_reward, advance_dynamic_state, clear_eligibility, dopamine_levels, evaluate_safety, export_plastic_weights,
                                     import_plastic_weights, initialize_dynamic_state, initialize_plasticity, load_config, load_plasticity_config, NeuralDynamicsError,
                                     reset_plastic_weights, update_eligibility)
from scripts.whole_brain_scaling import load_whole_config

ROOT = Path(__file__).resolve().parents[2]
GOLDEN = ROOT / "tests" / "golden" / "plastic-weights-v1.json"
PN_ROOTS = (101, 102, 103)
MB = {"execution_mode": "mushroom_body", "transmitter_mode": "transmitter"}


def fixture_domain(tmp_path: Path):
    config = load_config(sign_mode="transmitter")
    return select_mushroom_body(tmp_path, config, load_whole_config(), graph=write_fixture(tmp_path)), config


def drive_vector(domain, amplitude: float = 100.0) -> np.ndarray:
    external = np.zeros(domain.root_ids.size)
    local = {int(root): i for i, root in enumerate(domain.root_ids)}
    for root in PN_ROOTS:
        external[local[root]] = amplitude
    return external


def run_engine(state: DynamicState, matrix, external: np.ndarray, steps: int, config: dict, plastic=None) -> list[np.ndarray]:
    return [advance_dynamic_state(state, matrix, external, config, plasticity=plastic)[0].copy() for _ in range(steps)]


def state_bytes(state: DynamicState) -> bytes:
    return b"".join(np.ascontiguousarray(a).tobytes() for a in (state.membrane, state.current, state.refractory, state.previous_spikes)) + state.step.to_bytes(8, "little")


# ---- engine level -------------------------------------------------------------------------------------------------
def test_layout_covers_every_pair_with_its_compartment_and_effective_shares(tmp_path: Path) -> None:
    domain, _ = fixture_domain(tmp_path)
    layout = plastic_layout(domain)
    assert layout.compartments == ("MBON01", "MBON11", "MBON22") and layout.w0.size == 5
    assert np.array_equal(layout.w0, domain.matrix.data[layout.positions]) and (layout.w0 > 0).all()
    assert layout.pair_compartment.tolist() == [0, 0, 1, 1, 2] and layout.pair_kc.tolist() == [0, 1, 1, 2, 2]
    assert layout.share_pam.tolist() == [1.0, 0.0, 0.0] and layout.share_ppl1.tolist() == [0.0, 1.0, 0.0]  # MBON22: PPL2 only, contributes nothing
    assert not layout.w0.flags.writeable


def test_plastic_session_without_reward_is_bit_identical_to_the_frozen_engine(tmp_path: Path) -> None:
    domain, config = fixture_domain(tmp_path)
    plastic = initialize_plasticity(domain.matrix, plastic_layout(domain), load_plasticity_config(), config)
    # The session owns only its CSR data; the structure arrays are shared with the domain (memory per session).
    assert not np.shares_memory(plastic.matrix.data, domain.matrix.data)
    assert np.shares_memory(plastic.matrix.indices, domain.matrix.indices) and np.shares_memory(plastic.matrix.indptr, domain.matrix.indptr)
    frozen, learning = initialize_dynamic_state(domain.root_ids.size, config), initialize_dynamic_state(domain.root_ids.size, config)
    external = drive_vector(domain)
    for phase, ext in ((300, external), (200, np.zeros_like(external))):
        a = run_engine(frozen, domain.matrix, ext, phase, config)
        b = run_engine(learning, plastic.matrix, ext, phase, config, plastic)
        assert all(np.array_equal(x, y) for x, y in zip(a, b))
        assert state_bytes(frozen) == state_bytes(learning)
    assert plastic.trace.max() > 0  # KCs spiked, so the traces moved, and the dynamics still did not
    assert np.array_equal(domain.matrix.data[plastic.layout.positions], plastic.layout.w0)  # the shared matrix is untouched


def test_eligibility_follows_spikes_decays_with_tau_e_and_is_capped(tmp_path: Path) -> None:
    domain, config = fixture_domain(tmp_path)
    plastic = initialize_plasticity(domain.matrix, plastic_layout(domain), load_plasticity_config(), config)
    assert plastic.decay == pytest.approx(np.exp(-0.1 / 50.0))
    spikes = np.zeros(domain.root_ids.size, dtype=bool); spikes[plastic.layout.kc_local[0]] = True
    update_eligibility(plastic, spikes)
    assert plastic.trace.tolist() == [1.0, 0.0, 0.0]
    update_eligibility(plastic, np.zeros_like(spikes))
    assert plastic.trace[0] == pytest.approx(np.exp(-0.1 / 50.0))
    for _ in range(100):
        update_eligibility(plastic, spikes)
    assert plastic.trace[0] == 5.0
    clear_eligibility(plastic)
    assert not plastic.trace.any()


def test_reward_zero_leaves_weights_traces_and_state_bit_identical(tmp_path: Path) -> None:
    domain, config = fixture_domain(tmp_path)
    plastic = initialize_plasticity(domain.matrix, plastic_layout(domain), load_plasticity_config(), config)
    state = initialize_dynamic_state(domain.root_ids.size, config)
    run_engine(state, plastic.matrix, drive_vector(domain), 300, config, plastic)
    before = (plastic.matrix.data.tobytes(), plastic.trace.tobytes(), state_bytes(state))
    result = apply_reward(plastic, dopamine_levels(plastic.layout, 0.0))
    assert result["pairs_changed"] == 0 and result["sum_abs_dw"] == 0.0 and plastic.reward_count == 1
    assert (plastic.matrix.data.tobytes(), plastic.trace.tobytes(), state_bytes(state)) == before


def test_only_pairs_of_eligible_kcs_in_compartments_with_dopamine_change_and_pam_ppl1_signs(tmp_path: Path) -> None:
    domain, config = fixture_domain(tmp_path)
    plastic = initialize_plasticity(domain.matrix, plastic_layout(domain), load_plasticity_config(), config)
    layout = plastic.layout
    plastic.trace[:] = [2.0, 0.0, 1.0]  # KC 0 and KC 2 eligible
    # Reward (r = +1): PAM compartment MBON01 only; KC 0's pair there changes, KC 1's (trace 0) does not.
    apply_reward(plastic, dopamine_levels(layout, 1.0))
    w = plastic.weights
    assert w[0] == pytest.approx(layout.w0[0] * (1 - 0.05 * 2.0), rel=1e-6) and w[0] < layout.w0[0]
    assert np.array_equal(w[1:], layout.w0[1:])
    # Punishment (r = -1): PPL1 compartment MBON11 only; KC 2's pair there changes (pair 3), KC 1's does not.
    apply_reward(plastic, dopamine_levels(layout, -1.0))
    w = plastic.weights
    assert w[3] == pytest.approx(layout.w0[3] * (1 - 0.05 * 1.0), rel=1e-6)
    assert np.array_equal(w[[1, 2, 4]], layout.w0[[1, 2, 4]])  # MBON22 (PPL2 only) never changes from r
    # Explicit dopamine reaches the mixed compartment.
    apply_reward(plastic, dopamine_levels(layout, 0.0, {"MBON22": 1.0}))
    assert plastic.weights[4] < layout.w0[4] and plastic.weights[2] == layout.w0[2]


def test_bounds_hold_under_many_rewards_and_weights_stop_at_zero(tmp_path: Path) -> None:
    domain, config = fixture_domain(tmp_path)
    plastic = initialize_plasticity(domain.matrix, plastic_layout(domain), load_plasticity_config(), config)
    plastic.trace[:] = 5.0
    rng = np.random.default_rng(7)
    for _ in range(60):
        apply_reward(plastic, dopamine_levels(plastic.layout, float(rng.uniform(-1, 1)), {"MBON22": float(rng.uniform(0, 1))}))
        w = plastic.weights
        assert (w >= 0).all() and (w <= plastic.layout.w0).all()
    assert (plastic.weights == 0).all()  # e = 5, eta = 0.05: a quarter of w0 per full reward
    reset_plastic_weights(plastic)
    assert np.array_equal(plastic.weights, plastic.layout.w0) and plastic.reward_count == 0


def test_export_import_is_an_exact_round_trip_and_checks_bounds(tmp_path: Path) -> None:
    domain, config = fixture_domain(tmp_path)
    layout = plastic_layout(domain)
    source, target = (initialize_plasticity(domain.matrix, layout, load_plasticity_config(), config) for _ in range(2))
    source.trace[:] = [1.3, 0.7, 2.2]
    apply_reward(source, dopamine_levels(layout, 1.0)); apply_reward(source, dopamine_levels(layout, -0.4))
    import_plastic_weights(target, export_plastic_weights(source))
    assert target.matrix.data.tobytes() == source.matrix.data.tobytes()  # unchanged pairs keep the exact float64 w0
    too_big = export_plastic_weights(source).copy(); too_big[0] = layout.w0_f32[0] * 2
    with pytest.raises(NeuralDynamicsError):
        import_plastic_weights(target, too_big)
    with pytest.raises(NeuralDynamicsError):
        import_plastic_weights(target, too_big[:3])


# ---- API level ----------------------------------------------------------------------------------------------------
def odour(amplitude: float = 100.0) -> list[dict]:
    return [{"root_id": root, "amplitude": amplitude} for root in PN_ROOTS]


def comparable(response: dict) -> dict:
    return {key: value for key, value in response.items() if key not in ("engine_wall_seconds", "session_id")}


def full_state(api, session: str) -> list[dict]:
    roots = api.get(f"/api/v1/brain/sessions/{session}/roots", params={"limit": 256}).json()["root_ids"]
    return api.post(f"/api/v1/brain/sessions/{session}/readout", json={"root_ids": roots}).json()["neurons"]


def trial(api, session: str, drive: int = 300, settle: int = 200, record: dict | None = None) -> list[dict]:
    out = []
    for steps, stimulus in ((drive, odour()), (settle, [])):
        body = {"steps": steps, "stimulus": stimulus, **({"record": record} if record else {})}
        response = api.post(f"/api/v1/brain/sessions/{session}/step", json=body)
        assert response.status_code == 200, response.text
        out.append(comparable(response.json()))
    return out


def weights(api, session: str) -> dict:
    response = api.get(f"/api/v1/brain/sessions/{session}/plastic-weights")
    assert response.status_code == 200, response.text
    return response.json()


def test_api_plastic_and_frozen_sessions_give_identical_steps_state_and_recordings(tmp_path: Path) -> None:
    with client(tmp_path) as api:
        frozen = api.post("/api/v1/brain/sessions", json=MB).json()
        plastic = api.post("/api/v1/brain/sessions", json={**MB, "plasticity": True}).json()
        assert (frozen["plasticity"], plastic["plasticity"]) == (False, True)
        assert api.get(f"/api/v1/brain/sessions/{plastic['session_id']}").json()["plasticity"] is True
        record = {"every_steps": 10, "roots": "session", "fields": ["membrane", "spikes"]}
        for _ in range(2):
            a, b = trial(api, frozen["session_id"], record=record), trial(api, plastic["session_id"], record=record)
            assert a == b and a[0]["total_spikes"] > 0
            assert full_state(api, frozen["session_id"]) == full_state(api, plastic["session_id"])
            for session in (frozen, plastic):
                assert api.post(f"/api/v1/brain/sessions/{session['session_id']}/reset").status_code == 200


def direct_engine_run(tmp_path: Path, sequence) -> tuple[bytes, list[int], np.ndarray]:
    """The same trial/reward sequence on the engine directly, with the service's safety evaluation per step."""
    domain, config = fixture_domain(tmp_path / "direct")
    plastic = initialize_plasticity(domain.matrix, plastic_layout(domain), load_plasticity_config(), config)
    external = drive_vector(domain)
    totals = []
    for item in sequence:
        if item == "reset":
            clear_eligibility(plastic); state = initialize_dynamic_state(domain.root_ids.size, config); counts = np.zeros(domain.root_ids.size, dtype=np.uint64)
            continue
        if isinstance(item, float):
            apply_reward(plastic, dopamine_levels(plastic.layout, item)); continue
        steps, drive = item
        spikes_total = 0
        for _ in range(steps):
            spikes, peak = advance_dynamic_state(state, plastic.matrix, external if drive else np.zeros_like(external), config, plasticity=plastic)
            counts += spikes; spikes_total += int(spikes.sum())
            assert evaluate_safety(membrane=state.membrane, current=state.current, candidate_peak=peak, spike_count=int(spikes.sum()), neuron_spike_counts=counts, consecutive_synchronous_steps=0, config=config)[0] is None
        totals.append(spikes_total)
    return export_plastic_weights(plastic).tobytes(), totals, state.membrane.copy()


SEQUENCE = ["reset", (300, True), (200, False), 1.0, "reset", (300, True), (200, False), -0.5, "reset", (300, True), (200, False), 0.75, "reset", (300, True), (200, False)]


def api_run(api, session: str) -> tuple[bytes, list[int], np.ndarray]:
    totals = []
    for item in SEQUENCE:
        if item == "reset":
            assert api.post(f"/api/v1/brain/sessions/{session}/reset").status_code == 200
        elif isinstance(item, float):
            assert api.post(f"/api/v1/brain/sessions/{session}/reward", json={"value": item}).status_code == 200
        else:
            steps, drive = item
            response = api.post(f"/api/v1/brain/sessions/{session}/step", json={"steps": steps, "stimulus": odour() if drive else []})
            assert response.status_code == 200, response.text
            totals.append(response.json()["total_spikes"])
    body = weights(api, session)
    membrane = np.array([n["membrane_mV"] for n in sorted(full_state(api, session), key=lambda n: n["root_id"])])
    return base64.b64decode(body["weights_f32_b64"]), totals, membrane


def test_direct_engine_and_api_agree_with_plasticity_on_and_replay_is_deterministic(tmp_path: Path) -> None:
    direct_weights, direct_totals, direct_membrane = direct_engine_run(tmp_path, SEQUENCE)
    with client(tmp_path / "api") as api:
        first = api.post("/api/v1/brain/sessions", json={**MB, "plasticity": True}).json()["session_id"]
        second = api.post("/api/v1/brain/sessions", json={**MB, "plasticity": True}).json()["session_id"]
        run1, run2 = api_run(api, first), api_run(api, second)
    assert run1[0] == run2[0] and run1[1] == run2[1] and np.array_equal(run1[2], run2[2])  # deterministic replay
    assert run1[0] == direct_weights and run1[1] == direct_totals and np.array_equal(run1[2], direct_membrane)  # one implementation
    assert run1[0] != np.asarray(plastic_layout(fixture_domain(tmp_path / "w0")[0]).w0, dtype="<f4").tobytes()  # the rewards changed weights
    # Golden weights checksum of this fixed stimulus/reward sequence (recorded once with FLYBRAIN_RECORD_GOLDEN=1).
    digest = hashlib.sha256(run1[0]).hexdigest()
    golden = json.loads(GOLDEN.read_text(encoding="utf-8")) if GOLDEN.exists() else {}
    if os.environ.get("FLYBRAIN_RECORD_GOLDEN") == "1":
        golden["fixture"] = {"sequence": "fixture PNs 101-103 at 100 mV/ms: 4 trials of 300 drive + 200 settle steps, rewards +1, -0.5, +0.75 after trials 1-3", "weights_sha256": digest, "spike_totals": run1[1]}
        GOLDEN.write_text(json.dumps(golden, indent=1) + "\n", encoding="utf-8")
    assert "fixture" in golden, "record tests/golden/plastic-weights-v1.json once with FLYBRAIN_RECORD_GOLDEN=1"
    assert golden["fixture"]["weights_sha256"] == digest and golden["fixture"]["spike_totals"] == run1[1]


def test_reward_response_and_zero_reward_through_the_api(tmp_path: Path) -> None:
    with client(tmp_path) as api:
        session = api.post("/api/v1/brain/sessions", json={**MB, "plasticity": True}).json()["session_id"]
        twin = api.post("/api/v1/brain/sessions", json={**MB, "plasticity": True}).json()["session_id"]
        trial(api, session); trial(api, twin)
        initial = weights(api, session)["weights_sha256"]
        zero = api.post(f"/api/v1/brain/sessions/{session}/reward", json={"value": 0}).json()
        assert zero["pairs_changed"] == 0 and zero["weights_sha256"] == initial and zero["reward_count"] == 1 and set(zero["dopamine"].values()) == {0.0}
        assert full_state(api, session) == full_state(api, twin)  # the dynamic state is not touched by a reward
        assert trial(api, session) == trial(api, twin)  # and the continuation is bit-identical
        reward = api.post(f"/api/v1/brain/sessions/{session}/reward", json={"value": 1}).json()
        assert reward["dopamine"] == {"MBON01": 1.0, "MBON11": 0.0, "MBON22": 0.0} and reward["pairs_changed"] > 0
        assert 0 <= reward["weights"]["min_ratio"] < 1.0 == reward["weights"]["max_ratio"] and reward["weights_sha256"] != initial
        assert reward["reward_wall_seconds"] >= 0 and reward["trial_count"] == 0


def test_reset_keeps_weights_and_clears_traces_reset_weights_restores_w0(tmp_path: Path) -> None:
    with client(tmp_path) as api:
        session = api.post("/api/v1/brain/sessions", json={**MB, "plasticity": True}).json()["session_id"]
        initial = weights(api, session)["weights_sha256"]
        trial(api, session)
        learned = api.post(f"/api/v1/brain/sessions/{session}/reward", json={"value": 1}).json()["weights_sha256"]
        assert api.post(f"/api/v1/brain/sessions/{session}/reset").status_code == 200
        exported = weights(api, session)
        assert exported["weights_sha256"] == learned and exported["trial_count"] == 1 and exported["reward_count"] == 1
        assert api.post(f"/api/v1/brain/sessions/{session}/reward", json={"value": 1}).json()["pairs_changed"] == 0  # traces cleared
        trial(api, session)
        assert api.post(f"/api/v1/brain/sessions/{session}/reset", json={"reset_weights": True}).status_code == 200
        assert weights(api, session)["weights_sha256"] == initial and weights(api, session)["trial_count"] == 0
        # reset-weights does not touch the dynamic state (and keeps the traces).
        trial(api, session)
        step_before = api.get(f"/api/v1/brain/sessions/{session}").json()["simulation_step"]
        api.post(f"/api/v1/brain/sessions/{session}/reward", json={"value": 1})
        body = api.post(f"/api/v1/brain/sessions/{session}/reset-weights").json()
        assert body["status"] == "weights_reset" and body["weights_sha256"] == initial and body["weights"]["min_ratio"] == 1.0
        assert api.get(f"/api/v1/brain/sessions/{session}").json()["simulation_step"] == step_before
        assert api.post(f"/api/v1/brain/sessions/{session}/reward", json={"value": 1}).json()["pairs_changed"] > 0  # traces kept


def test_export_import_round_trip_and_every_mismatch_is_rejected(tmp_path: Path) -> None:
    with client(tmp_path) as api:
        source = api.post("/api/v1/brain/sessions", json={**MB, "plasticity": True}).json()["session_id"]
        target = api.post("/api/v1/brain/sessions", json={**MB, "plasticity": True}).json()["session_id"]
        trial(api, source); api.post(f"/api/v1/brain/sessions/{source}/reward", json={"value": 1})
        api.post(f"/api/v1/brain/sessions/{source}/reset"); trial(api, source); api.post(f"/api/v1/brain/sessions/{source}/reward", json={"value": -1})
        body = weights(api, source)
        assert body["format"] == "flybrain-plastic-weights" and body["rule"] == "kc-mbon-three-factor-v1" and body["pair_count"] == 5
        assert body["parameters"] == {"tau_e_ms": 50.0, "e_max": 5.0, "eta": 0.05} and len(body["domain_fingerprint"]) == 64
        assert body["calibration_fingerprint"] == hashlib.sha256((ROOT / "modules" / "learning" / "config" / "mb-calibration-v1.json").read_bytes()).hexdigest()
        imported = api.put(f"/api/v1/brain/sessions/{target}/plastic-weights", json=body)
        assert imported.status_code == 200, imported.text
        assert imported.json()["weights_sha256"] == body["weights_sha256"] and imported.json()["reward_count"] == 2
        assert weights(api, target) == body  # exact round trip, counters included
        for session in (source, target):
            api.post(f"/api/v1/brain/sessions/{session}/reset")
        assert trial(api, source) == trial(api, target)  # imported weights propagate exactly like the learned ones

        def put(**changes):
            return api.put(f"/api/v1/brain/sessions/{target}/plastic-weights", json={**body, **changes})

        for field in ("domain_fingerprint", "calibration_fingerprint", "plasticity_config_sha256", "w0_sha256"):
            response = put(**{field: "0" * 64})
            assert (response.status_code, response.json()["error"]["code"]) == (409, "WEIGHTS_FINGERPRINT_MISMATCH") and field in response.json()["error"]["details"]["fields"]
        assert put(parameters={**body["parameters"], "eta": 0.1}).json()["error"]["code"] == "WEIGHTS_FINGERPRINT_MISMATCH"
        assert put(rule="other").json()["error"]["code"] == "WEIGHTS_FINGERPRINT_MISMATCH"
        assert put(weights_sha256="0" * 64).json()["error"]["code"] == "WEIGHTS_CHECKSUM_MISMATCH"
        raw = np.frombuffer(base64.b64decode(body["weights_f32_b64"]), dtype="<f4").copy(); raw[0] = 1.0
        out = put(weights_f32_b64=base64.b64encode(raw.tobytes()).decode(), weights_sha256=hashlib.sha256(raw.tobytes()).hexdigest())
        assert (out.status_code, out.json()["error"]["code"]) == (422, "WEIGHTS_OUT_OF_BOUNDS")
        short = raw[:4].tobytes()
        assert put(weights_f32_b64=base64.b64encode(short).decode(), weights_sha256=hashlib.sha256(short).hexdigest()).json()["error"]["code"] == "WEIGHTS_INVALID"
        assert weights(api, target)["weights_sha256"] == body["weights_sha256"]  # nothing was changed by the rejected imports


def test_plasticity_errors_have_stable_codes(tmp_path: Path) -> None:
    with client(tmp_path) as api:
        response = api.post("/api/v1/brain/sessions", json={"execution_mode": "reference", "plasticity": True})
        assert (response.status_code, response.json()["error"]["code"]) == (422, "PLASTICITY_UNSUPPORTED_MODE")
        frozen = api.post("/api/v1/brain/sessions", json=MB).json()["session_id"]
        for method, path, body in (("post", "reward", {"value": 1}), ("get", "plastic-weights", None), ("post", "reset-weights", None)):
            response = getattr(api, method)(f"/api/v1/brain/sessions/{frozen}/{path}", **({"json": body} if body is not None else {}))
            assert (response.status_code, response.json()["error"]["code"]) == (409, "PLASTICITY_NOT_ENABLED"), path
        assert api.post(f"/api/v1/brain/sessions/{frozen}/reset", json={"reset_weights": True}).json()["error"]["code"] == "PLASTICITY_NOT_ENABLED"
        plastic = api.post("/api/v1/brain/sessions", json={**MB, "plasticity": True}).json()["session_id"]
        for value in (1.5, -1.01):
            response = api.post(f"/api/v1/brain/sessions/{plastic}/reward", json={"value": value})
            assert (response.status_code, response.json()["error"]["code"]) == (422, "INVALID_REWARD")
        assert api.post(f"/api/v1/brain/sessions/{plastic}/reward", content=b'{"value": NaN}', headers={"content-type": "application/json"}).json()["error"]["code"] in ("INVALID_REWARD", "INVALID_CONFIGURATION")
        assert api.post(f"/api/v1/brain/sessions/{plastic}/reward", json={"value": 0.5, "compartments": {"MBON99": 0.5}}).json()["error"]["code"] == "UNKNOWN_COMPARTMENT"
        assert api.post(f"/api/v1/brain/sessions/{plastic}/reward", json={"value": 0.5, "compartments": {"MBON01": 2}}).json()["error"]["code"] == "INVALID_REWARD"
        assert api.post(f"/api/v1/brain/sessions/{plastic}/reward", json={"value": 0.5, "compartments": {"MBON01": 0.25}}).json()["dopamine"]["MBON01"] == 0.25
        api.post("/api/v1/brain/sessions", json={**MB, "plasticity": True})
        limit = api.post("/api/v1/brain/sessions", json={**MB, "plasticity": True})  # max_plastic_sessions = 2
        assert (limit.status_code, limit.json()["error"]["code"]) == (429, "RESOURCE_LIMIT_EXCEEDED")
        assert api.get("/api/v1/brain/info").json()["service_limits"]["max_plastic_sessions"] == 2
        schema = api.get("/openapi.json").json()
        for path in ("reward", "plastic-weights", "reset-weights"):
            assert f"/api/v1/brain/sessions/{{session_id}}/{path}" in schema["paths"]
        assert set(schema["paths"]["/api/v1/brain/sessions/{session_id}/plastic-weights"]) == {"get", "put"}
        assert "plasticity" in schema["components"]["schemas"]["CreateSessionRequest"]["properties"]
        assert "reset_weights" in schema["components"]["schemas"]["ResetRequest"]["properties"]


def test_compartment_weight_summary_and_mbon_roots_per_compartment(tmp_path: Path) -> None:
    """Task 0011 L4 read-only additions: MBON root ids per compartment and the w/w0 summary per compartment."""
    with client(tmp_path) as api:
        domain = api.get("/api/v1/brain/domains/mushroom_body").json()
        assert {c["compartment"]: c["mbon_root_ids"] for c in domain["compartments"]} == {"MBON01": [301], "MBON11": [302], "MBON22": [303]}
        frozen = api.post("/api/v1/brain/sessions", json=MB).json()["session_id"]
        assert api.get(f"/api/v1/brain/sessions/{frozen}/plastic-weights/compartments").json()["error"]["code"] == "PLASTICITY_NOT_ENABLED"
        session = api.post("/api/v1/brain/sessions", json={**MB, "plasticity": True}).json()["session_id"]
        initial = api.get(f"/api/v1/brain/sessions/{session}/plastic-weights/compartments").json()
        assert [(c["compartment"], c["pairs"], c["mean_ratio"], c["min_ratio"], c["pairs_below_w0"]) for c in initial["compartments"]] == [
            ("MBON01", 2, 1.0, 1.0, 0), ("MBON11", 2, 1.0, 1.0, 0), ("MBON22", 1, 1.0, 1.0, 0)]
        trial(api, session)
        reward = api.post(f"/api/v1/brain/sessions/{session}/reward", json={"value": 1}).json()
        after = api.get(f"/api/v1/brain/sessions/{session}/plastic-weights/compartments").json()
        assert after["weights_sha256"] == reward["weights_sha256"] and after["reward_count"] == 1
        by_name = {c["compartment"]: c for c in after["compartments"]}
        assert by_name["MBON01"]["min_ratio"] < 1.0 and by_name["MBON01"]["pairs_below_w0"] == reward["weights"]["pairs_below_w0"] > 0
        assert by_name["MBON11"]["mean_ratio"] == 1.0 and by_name["MBON01"]["min_ratio"] == pytest.approx(reward["weights"]["min_ratio"])
        assert (by_name["MBON01"]["share_pam"], by_name["MBON11"]["share_ppl1"]) == (1.0, 1.0)
