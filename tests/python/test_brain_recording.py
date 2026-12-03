"""Sprint V1: opt-in activity recording on POST .../step."""
from __future__ import annotations

import base64
import json
import sys
from dataclasses import replace
from pathlib import Path

import numpy as np
import pytest

sys.path.insert(0, str(Path(__file__).resolve().parent))

from recording_fixture import GOLDEN_SEQUENCE, GOLDEN_STEP_RESPONSES, INPUT_ROOT, ROOT_IDS, client, fixture_matrix, normalize_wall_time
from brain_service.config import ServiceConfigError, load_service_config
from scripts.neural_dynamics import advance_dynamic_state, initialize_dynamic_state, load_config

SORTED = np.sort(ROOT_IDS)
LOCAL_OF_SORTED = np.array([int(np.flatnonzero(ROOT_IDS == root)[0]) for root in SORTED])
# A sequence with spikes, refractory periods and sub-threshold downstream drive.
SEQUENCE = [
    {"steps": 1, "stimulus": [{"root_id": INPUT_ROOT, "amplitude": 100.0}]},
    {"steps": 22},
    {"steps": 10, "stimulus": [{"root_id": INPUT_ROOT, "amplitude": 100.0}]},
]


def decode(text: str) -> np.ndarray:
    return np.frombuffer(base64.b64decode(text), dtype="<f2")


def new_session(api) -> str:
    return api.post("/api/v1/brain/sessions", json={}).json()["session_id"]


def step(api, session_id: str, request: dict) -> dict:
    response = api.post(f"/api/v1/brain/sessions/{session_id}/step", json=request)
    assert response.status_code == 200, response.text
    return response.json()


def session_state(api, session_id: str) -> dict:
    session = api.app.state.sessions.get(session_id)
    return {
        "membrane": session.state.membrane.copy(), "current": session.state.current.copy(),
        "refractory": session.state.refractory.copy(), "previous_spikes": session.state.previous_spikes.copy(),
        "step": session.state.step, "total_spike_counts": session.total_spike_counts.copy(),
        "first_spike_step": session.first_spike_step.copy(), "total_spikes": session.total_spikes,
        "safety_status": session.safety_status, "consecutive": session.consecutive_synchronous_steps,
    }


def assert_same_state(left: dict, right: dict) -> None:
    for key, value in left.items():
        if isinstance(value, np.ndarray):
            assert np.array_equal(value, right[key]), key
        else:
            assert value == right[key], key


def without_recording(response: dict) -> dict:
    return {key: value for key, value in response.items() if key not in {"recording", "engine_wall_seconds", "session_id"}}


def test_step_without_record_is_byte_identical_to_pre_v1_responses():
    golden = json.loads(GOLDEN_STEP_RESPONSES.read_text(encoding="utf-8"))
    assert golden["requests"] == GOLDEN_SEQUENCE
    with client() as api:
        session_id = new_session(api)
        for request, expected in zip(GOLDEN_SEQUENCE, golden["responses"], strict=True):
            response = api.post(f"/api/v1/brain/sessions/{session_id}/step", json=request)
            assert response.status_code == 200
            body = normalize_wall_time(response.content).decode("utf-8").replace(session_id, "<session_id>")
            assert body == expected
            assert b"recording" not in response.content


@pytest.mark.parametrize("every_steps", [1, 3, 7, 1000])
def test_recorded_chunked_stepping_equals_one_unrecorded_call(every_steps: int):
    with client() as api:
        plain, recorded = new_session(api), new_session(api)
        for request in SEQUENCE:
            expected = step(api, plain, request)
            actual = step(api, recorded, {**request, "record": {"every_steps": every_steps}})
            assert without_recording(actual) == without_recording(expected)
            assert len(actual["recording"]["frames"]) == -(-request["steps"] // every_steps)
        assert_same_state(session_state(api, recorded), session_state(api, plain))


def test_separate_chunk_calls_reach_the_same_state_and_counters_as_one_call():
    request = {"steps": 12, "stimulus": [{"root_id": INPUT_ROOT, "amplitude": 100.0}]}
    with client() as api:
        whole, chunked = new_session(api), new_session(api)
        single = step(api, whole, request)
        parts = [step(api, chunked, {**request, "steps": 4}) for _ in range(3)]
        assert_same_state(session_state(api, chunked), session_state(api, whole))
        assert sum(part["total_spikes"] for part in parts) == single["total_spikes"]
        assert [event for part in parts for event in part["events"]] == single["events"]
        assert all(part["safety_status"] == single["safety_status"] for part in parts)


def direct_run(every_steps: int) -> tuple[np.ndarray, list[np.ndarray], list[set[int]]]:
    """Reference recording computed with the shared engine, outside the service."""
    config = load_config(); matrix = fixture_matrix()
    state = initialize_dynamic_state(ROOT_IDS.size, config)
    baseline = state.membrane[LOCAL_OF_SORTED].copy(); frames, spikes = [], []
    for request in SEQUENCE:
        external = np.zeros(ROOT_IDS.size)
        for entry in request.get("stimulus", []):
            external[int(np.flatnonzero(ROOT_IDS == entry["root_id"])[0])] = entry["amplitude"]
        chunk_spikes: set[int] = set()
        for index in range(request["steps"]):
            fired, _ = advance_dynamic_state(state, matrix, external, config)
            chunk_spikes |= {int(np.flatnonzero(LOCAL_OF_SORTED == local)[0]) for local in np.flatnonzero(fired)}
            if (index + 1) % every_steps == 0 or index + 1 == request["steps"]:
                frames.append(state.membrane[LOCAL_OF_SORTED].copy()); spikes.append(chunk_spikes); chunk_spikes = set()
    return baseline, frames, spikes


@pytest.mark.parametrize("every_steps", [1, 4])
def test_frames_match_direct_engine_membrane_and_spikes(every_steps: int):
    baseline, direct_frames, direct_spikes = direct_run(every_steps)
    with client() as api:
        session_id = new_session(api); recordings = [step(api, session_id, {**request, "record": {"every_steps": every_steps, "roots": "session"}})["recording"] for request in SEQUENCE]
    first = recordings[0]
    assert first["root_ids_order"] == "session" and first["recorded_root_count"] == ROOT_IDS.size
    assert first["membrane_unit"] == "mV" and first["membrane_encoding"] == "float16-le-base64" and first["baseline_step"] == 0
    assert np.array_equal(decode(first["baseline_membrane_f16_b64"]), baseline.astype(np.float16))
    frames = [frame for recording in recordings for frame in recording["frames"]]
    assert len(frames) == len(direct_frames)
    for frame, expected, expected_spikes in zip(frames, direct_frames, direct_spikes):
        membrane = decode(frame["membrane_f16_b64"])
        assert membrane.size == ROOT_IDS.size
        assert np.array_equal(membrane, expected.astype(np.float16))
        assert np.all(np.abs(membrane.astype(np.float64) - expected) <= np.spacing(np.abs(expected).astype(np.float16)).astype(np.float64))
        assert frame["spike_indices"] == sorted(expected_spikes)
    assert [frame["step"] for frame in frames] == sorted({frame["step"] for frame in frames})
    assert any(frame["spike_indices"] for frame in frames)


def test_explicit_root_list_order_and_field_selection():
    roots = [3002, INPUT_ROOT, 3001]
    with client() as api:
        session_id = new_session(api)
        recording = step(api, session_id, {**SEQUENCE[0], "record": {"every_steps": 1, "roots": roots, "fields": ["spikes"]}})["recording"]
        assert recording["root_ids_order"] == roots and recording["fields"] == ["spikes"]
        assert "baseline_membrane_f16_b64" not in recording
        assert recording["frames"] == [{"step": 1, "spike_indices": [1]}]  # INPUT_ROOT is index 1 of the list
        membrane_only = step(api, session_id, {"steps": 2, "record": {"every_steps": 1, "roots": roots, "fields": ["membrane"]}})["recording"]
        assert all(set(frame) == {"step", "membrane_f16_b64"} for frame in membrane_only["frames"])
        assert decode(membrane_only["frames"][0]["membrane_f16_b64"]).size == 3


def test_recording_limits_and_errors_leave_the_session_untouched():
    with client(max_record_frames=4, max_record_roots=3) as api:
        session_id = new_session(api); url = f"/api/v1/brain/sessions/{session_id}/step"
        too_many_frames = api.post(url, json={"steps": 9, "record": {"every_steps": 2}})
        assert too_many_frames.status_code == 422 and too_many_frames.json()["error"]["code"] == "RECORDING_LIMIT_EXCEEDED"
        assert too_many_frames.json()["error"]["details"] == {"frames": 5, "max_record_frames": 4}
        too_many_roots = api.post(url, json={"steps": 1, "record": {"every_steps": 1, "roots": "session"}})
        assert too_many_roots.status_code == 422 and too_many_roots.json()["error"]["code"] == "RECORDING_LIMIT_EXCEEDED"
        unknown = api.post(url, json={"steps": 1, "record": {"every_steps": 1, "roots": [3001, 4242]}})
        assert unknown.status_code == 404 and unknown.json()["error"]["code"] == "UNKNOWN_ROOT_ID" and unknown.json()["error"]["details"] == {"root_id": 4242}
        for record in ({"every_steps": 0}, {"every_steps": 1, "roots": []}, {"every_steps": 1, "roots": [3001, 3001]},
                       {"every_steps": 1, "fields": []}, {"every_steps": 1, "fields": ["current"]}, {"every_steps": 1, "fields": ["spikes", "spikes"]},
                       {"every_steps": 1, "roots": "all"}, {"every_steps": 1, "extra": True}):
            invalid = api.post(url, json={"steps": 1, "record": record})
            assert invalid.status_code == 422 and invalid.json()["error"]["code"] == "INVALID_CONFIGURATION", record
        assert api.get(f"/api/v1/brain/sessions/{session_id}").json()["simulation_step"] == 0
        assert api.post(url, json={"steps": 8, "record": {"every_steps": 2, "roots": [3001, 3002, 3003]}}).status_code == 200


def test_safety_failure_while_recording_keeps_the_stable_error_code():
    with client() as api:
        safety = api.app.state.runtime._domain.phase4_config["safety"]
        safety["max_consecutive_synchronous_steps"], safety["max_simultaneous_spike_fraction"] = 1, 0.1
        session_id = new_session(api)
        response = api.post(f"/api/v1/brain/sessions/{session_id}/step", json={**SEQUENCE[0], "record": {"every_steps": 1}})
        assert response.status_code == 409 and response.json()["error"]["code"] == "RUNAWAY_ACTIVITY"


def test_openapi_describes_record_request_and_recording_response():
    with client() as api:
        schema = api.get("/openapi.json").json()
    components = schema["components"]["schemas"]
    assert "record" in components["StepRequest"]["properties"]
    assert "recording" in components["StepResponse"]["properties"]
    assert {"every_steps", "roots", "fields"} <= set(components["RecordingRequest"]["properties"])
    assert {"every_steps", "root_ids_order", "frames", "baseline_membrane_f16_b64"} <= set(components["StepRecording"]["properties"])
    assert {"step", "membrane_f16_b64", "spike_indices"} <= set(components["RecordingFrame"]["properties"])
    assert "422" in schema["paths"]["/api/v1/brain/sessions/{session_id}/step"]["post"]["responses"]


def test_default_service_config_bounds_recordings(tmp_path: Path):
    config = load_service_config()
    assert config.max_record_frames == 512 and config.max_record_roots == 20000
    raw = json.loads((Path(__file__).resolve().parents[2] / "brain" / "configs" / "brain-service-v1.default.json").read_text(encoding="utf-8"))
    for key in ("max_record_frames", "max_record_roots"):
        broken = tmp_path / f"{key}.json"; broken.write_text(json.dumps({**raw, key: 0}), encoding="utf-8")
        with pytest.raises(ServiceConfigError):
            load_service_config(broken)
    legacy = tmp_path / "legacy.json"; legacy.write_text(json.dumps({k: v for k, v in raw.items() if k not in {"max_record_frames", "max_record_roots"}}), encoding="utf-8")
    assert replace(load_service_config(legacy)).max_record_frames == 512
