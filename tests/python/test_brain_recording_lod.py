"""Sprint V4: level-of-detail recording ("top_changed"), per-frame spike counts, hop distances and limits."""
from __future__ import annotations

import base64
import sys
from pathlib import Path
from types import SimpleNamespace

import numpy as np
import pytest

sys.path.insert(0, str(Path(__file__).resolve().parent))

from recording_fixture import INPUT_ROOT, ROOT_IDS, client, fixture_matrix, normalize_wall_time
from brain_service.errors import ServiceError
from brain_service.schemas import RecordingRequest
from brain_service.sessions import SessionManager, positions_checksum, select_top_changed
from scripts.neural_dynamics import advance_dynamic_state, initialize_dynamic_state, load_config
from test_brain_recording import decode, decode_baseline, new_session, session_state, step

SEQUENCE = [
    {"steps": 1, "stimulus": [{"root_id": INPUT_ROOT, "amplitude": 100.0}]},
    {"steps": 22},
    {"steps": 60, "stimulus": [{"root_id": INPUT_ROOT, "amplitude": 100.0}]},
]


def brute_force(sequence: list[dict], every_steps: int, k: int) -> list[list[int]]:
    """Per request: the k most changed roots by direct engine simulation and plain sorting."""
    config = load_config(); matrix = fixture_matrix()
    state = initialize_dynamic_state(ROOT_IDS.size, config)
    selections = []
    for request in sequence:
        external = np.zeros(ROOT_IDS.size)
        for entry in request.get("stimulus", []):
            external[int(np.flatnonzero(ROOT_IDS == entry["root_id"])[0])] = entry["amplitude"]
        baseline = state.membrane.astype(np.float32)
        max_change = np.zeros(ROOT_IDS.size, dtype=np.float32); spiked = np.zeros(ROOT_IDS.size, dtype=bool)
        done = 0
        while done < request["steps"]:
            for _ in range(min(every_steps, request["steps"] - done)):
                spikes, _ = advance_dynamic_state(state, matrix, external, config)
                spiked |= spikes.astype(bool)
            done += min(every_steps, request["steps"] - done)
            max_change = np.maximum(max_change, np.abs(state.membrane.astype(np.float32) - baseline))
        ranked = sorted(range(ROOT_IDS.size), key=lambda i: (not spiked[i], -float(max_change[i]), int(ROOT_IDS[i])))
        selections.append(sorted(int(ROOT_IDS[i]) for i in ranked[:k]))
    return selections


@pytest.mark.parametrize("every_steps,k", [(1, 1), (1, 3), (3, 4), (7, 5), (1, 50)])
def test_top_changed_matches_brute_force_selection(every_steps: int, k: int) -> None:
    expected = brute_force(SEQUENCE, every_steps, k)
    with client() as api:
        session_id = new_session(api)
        for request, roots in zip(SEQUENCE, expected):
            body = step(api, session_id, {**request, "record": {"every_steps": every_steps, "roots": {"top_changed": k}}})
            recording = body["recording"]
            assert recording["roots_selection"] == "top_changed"
            assert recording["root_ids_order"] == roots
            assert recording["recorded_root_count"] == len(roots) == min(k, ROOT_IDS.size)
            assert len(recording["frames"]) == -(-request["steps"] // every_steps)


def test_top_changed_frames_match_a_full_recording_of_the_same_roots() -> None:
    with client() as api:
        full_id, lod_id = new_session(api), new_session(api)
        for request in SEQUENCE:
            full = step(api, full_id, {**request, "record": {"every_steps": 2}})["recording"]
            lod = step(api, lod_id, {**request, "record": {"every_steps": 2, "roots": {"top_changed": 3}}})["recording"]
            columns = [int(np.flatnonzero(np.sort(ROOT_IDS) == root)[0]) for root in lod["root_ids_order"]]
            base_full = decode_baseline(full["baseline_membrane_f32_b64"])[columns]
            assert np.array_equal(decode_baseline(lod["baseline_membrane_f32_b64"]), base_full)
            for frame_full, frame_lod in zip(full["frames"], lod["frames"]):
                assert frame_full["step"] == frame_lod["step"]
                membrane_full = base_full + decode(frame_full["membrane_delta_f16_b64"])[columns]
                membrane_lod = base_full + decode(frame_lod["membrane_delta_f16_b64"])
                assert np.allclose(membrane_full, membrane_lod, atol=1e-3)
                spiking_full = [columns.index(i) for i in frame_full["spike_indices"] if i in columns]
                assert frame_lod["spike_indices"] == sorted(spiking_full)


def test_top_changed_leaves_results_and_final_state_unchanged() -> None:
    with client() as api:
        plain_id, lod_id = new_session(api), new_session(api)
        for request in SEQUENCE:
            plain = api.post(f"/api/v1/brain/sessions/{plain_id}/step", json=request).content
            lod = api.post(f"/api/v1/brain/sessions/{lod_id}/step", json={**request, "record": {"every_steps": 4, "roots": {"top_changed": 2}}}).json()
            lod.pop("recording")
            expected = __import__("json").loads(normalize_wall_time(plain))
            lod["engine_wall_seconds"] = 0
            assert {**lod, "session_id": plain_id} == expected
        a, b = session_state(api, plain_id), session_state(api, lod_id)
        for key in a:
            assert np.array_equal(a[key], b[key]) if isinstance(a[key], np.ndarray) else a[key] == b[key]


def test_spike_counts_per_frame_when_every_steps_is_greater_than_one() -> None:
    config = load_config(); matrix = fixture_matrix()
    state = initialize_dynamic_state(ROOT_IDS.size, config)
    external = np.zeros(ROOT_IDS.size); external[int(np.flatnonzero(ROOT_IDS == INPUT_ROOT)[0])] = 100.0
    expected_frames = []
    for _ in range(3):
        counts = np.zeros(ROOT_IDS.size, dtype=int)
        for _ in range(30):
            spikes, _ = advance_dynamic_state(state, matrix, external, config); counts += spikes.astype(int)
        sorted_counts = counts[np.argsort(ROOT_IDS)]
        indices = np.flatnonzero(sorted_counts)
        expected_frames.append((indices.tolist(), sorted_counts[indices].tolist()))
    with client() as api:
        session_id = new_session(api)
        recording = step(api, session_id, {"steps": 90, "stimulus": [{"root_id": INPUT_ROOT, "amplitude": 100.0}], "record": {"every_steps": 30}})["recording"]
        assert [(f["spike_indices"], f["spike_counts"]) for f in recording["frames"]] == expected_frames
        assert max(max(f["spike_counts"]) for f in recording["frames"]) > 1  # several spikes per chunk
        single = step(api, session_id, {"steps": 3, "record": {"every_steps": 1}})["recording"]
        assert all("spike_counts" not in frame for frame in single["frames"])


def test_select_top_changed_tie_break_is_by_root_id() -> None:
    roots = np.array([50, 10, 40, 20, 30], dtype=np.int64)
    spiked = np.array([False, False, True, False, False])
    change = np.array([0.5, 0.5, 0.0, 0.5, 0.1], dtype=np.float32)
    assert roots[select_top_changed(roots, spiked, change, 3)].tolist() == [10, 20, 40]  # 40 spiked, then 10 and 20 tie with 50
    assert roots[select_top_changed(roots, spiked, change, 9)].tolist() == [10, 20, 30, 40, 50]


def test_top_changed_limits_are_checked_before_any_state_change() -> None:
    with client(max_record_roots=3) as api:
        session_id = new_session(api)
        response = api.post(f"/api/v1/brain/sessions/{session_id}/step", json={"steps": 2, "record": {"every_steps": 1, "roots": {"top_changed": 4}}})
        assert response.status_code == 422 and response.json()["error"]["code"] == "RECORDING_LIMIT_EXCEEDED"
        assert response.json()["error"]["details"] == {"roots": 4, "max_record_roots": 3}
        assert api.get(f"/api/v1/brain/sessions/{session_id}").json()["simulation_step"] == 0
        assert api.post(f"/api/v1/brain/sessions/{session_id}/step", json={"steps": 2, "record": {"every_steps": 1, "roots": {"top_changed": 0}}}).status_code == 422
    # Snapshot memory: 512 frames x 400,000 roots x 6 bytes exceeds 512 MiB.
    from recording_fixture import service_config
    manager = SessionManager(runtime=None, config=service_config())
    big = SimpleNamespace(domain=SimpleNamespace(root_ids=np.arange(400_000)), sorted_root_ids=np.arange(400_000))
    with pytest.raises(ServiceError) as error:
        manager._recording_plan(big, 512, RecordingRequest(every_steps=1, roots={"top_changed": 10}))
    assert error.value.code == "RECORDING_LIMIT_EXCEEDED" and error.value.details["max_record_snapshot_mb"] == 512


def test_hops_follow_the_directed_graph_in_roots_order() -> None:
    with client() as api:
        session_id = new_session(api)
        body = api.post(f"/api/v1/brain/sessions/{session_id}/hops", json={"source_root_ids": [INPUT_ROOT], "max_hops": 6}).json()
        hops = np.frombuffer(base64.b64decode(body["graph_hops_i8_b64"]), dtype="<i1").tolist()
        assert hops == [1, 3, -1, 2, 0]  # 3001, 3002, 3003, 3004, 3005
        assert body["hop_counts"][:4] == [1, 1, 1, 1] and body["root_ids_order"] == "session"
        assert body["domain_hops_i8_b64"] is None
        short = api.post(f"/api/v1/brain/sessions/{session_id}/hops", json={"source_root_ids": [INPUT_ROOT], "max_hops": 1}).json()
        assert np.frombuffer(base64.b64decode(short["graph_hops_i8_b64"]), dtype="<i1").tolist() == [1, -1, -1, -1, 0]
        assert api.post(f"/api/v1/brain/sessions/{session_id}/hops", json={"source_root_ids": [999]}).status_code == 404
        assert api.post(f"/api/v1/brain/sessions/{session_id}/hops", json={"source_root_ids": list(range(17))}).status_code in (404, 429)
        assert api.post(f"/api/v1/brain/sessions/{session_id}/hops", json={"source_root_ids": [INPUT_ROOT, INPUT_ROOT]}).status_code == 422


def test_brain_info_reports_service_limits_and_openapi_documents_v4() -> None:
    with client(max_record_roots=7) as api:
        limits = api.get("/api/v1/brain/info").json()["service_limits"]
        assert limits["max_record_roots"] == 7 and limits["max_stimulus_entries"] == 16 and limits["max_record_snapshot_mb"] == 512
        schema = api.get("/openapi.json").json()
        assert "/api/v1/brain/sessions/{session_id}/hops" in schema["paths"]
        assert "TopChangedRoots" in schema["components"]["schemas"]
        assert "spike_counts" in schema["components"]["schemas"]["RecordingFrame"]["properties"]


def test_positions_checksum_is_stable_and_order_independent() -> None:
    a = {"files": {"b.npy": {"sha256": "2"}, "a.npy": {"sha256": "1"}}}
    b = {"files": {"a.npy": {"sha256": "1", "bytes": 5}, "b.npy": {"sha256": "2"}}}
    assert positions_checksum(a) == positions_checksum(b)
    assert positions_checksum(a) != positions_checksum({"files": {"a.npy": {"sha256": "1"}, "b.npy": {"sha256": "3"}}})
