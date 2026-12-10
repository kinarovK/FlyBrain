"""Task 0011 L2: read-only calibrated odour endpoint GET /api/v1/brain/domains/mushroom_body/odours (fixture graph)."""
from __future__ import annotations

import json
import sys
from pathlib import Path

from fastapi.testclient import TestClient

sys.path.insert(0, str(Path(__file__).resolve().parent))

from mushroom_body_fixture import FixtureRuntime, service_config, write_fixture
from brain_service.api import create_app
from scripts import mb_calibration as mb
from scripts.mushroom_body_domain import select_mushroom_body
from scripts.neural_dynamics import load_config
from scripts.whole_brain_scaling import load_whole_config

PATH = "/api/v1/brain/domains/mushroom_body/odours"


def fixture_artifact(tmp_path: Path, **changes) -> dict:
    domain = select_mushroom_body(tmp_path, load_config(sign_mode="transmitter"), load_whole_config(), graph=write_fixture(tmp_path))
    odour = {"odour_id": "odour-01", "rank": 1, "candidate_index": 1, "glomeruli": ["VA2", "DA1"], "channel_ids": ["glom-VA2", "glom-DA1"], "pn_root_ids": [101, 102, 103],
             "amplitude_factor": 1.0, "amplitude_mV_per_ms": 20.0, "kc_active": 1, "kc_fraction": 0.333333, "kc_active_sha256": "x", "mbon_active": 1, "apl_active": 0, "safety_status": "completed"}
    artifact = {"format": mb.FORMAT, "version": mb.VERSION, "result": "targets_met", "domain": {"name": "mushroom_body", **mb.domain_fingerprint(domain)},
                "selected": {"amplitude_mV_per_ms": 20.0, "drive_ms": 30, "drive_steps": 300, "settle_ms": 50, "settle_steps": 500, "mean_jaccard": 0.0, "max_jaccard": 0.0}, "odours": [odour]}
    artifact.update(changes)
    return artifact


def api(tmp_path: Path, artifact: dict | None) -> TestClient:
    settings = service_config()
    runtime = FixtureRuntime(settings, tmp_path)
    runtime.calibration_path = tmp_path / "mb-calibration-v1.json"
    if artifact is not None:
        runtime.calibration_path.write_text(json.dumps(artifact), encoding="utf-8")
    return TestClient(create_app(config=settings, runtime=runtime))


def test_odours_are_served_from_a_matching_artifact(tmp_path: Path) -> None:
    artifact = fixture_artifact(tmp_path)
    with api(tmp_path, artifact) as client:
        response = client.get(PATH)
        assert response.status_code == 200, response.text
        body = response.json()
        assert body["domain_fingerprint"] == artifact["domain"]["fingerprint"] and body["odour_count"] == 1
        assert (body["drive_steps"], body["settle_steps"], body["drive_ms"]) == (300, 500, 30)
        assert body["odours"] == [{"odour_id": "odour-01", "rank": 1, "glomeruli": ["VA2", "DA1"], "channel_ids": ["glom-VA2", "glom-DA1"], "pn_root_ids": [101, 102, 103],
                                   "amplitude_factor": 1.0, "amplitude_mV_per_ms": 20.0, "kc_fraction": 0.333333, "kc_active": 1}]
        assert "not real odours" in body["note"]
        assert client.get(PATH).json() == body  # read-only and repeatable
        schema = client.get("/openapi.json").json()
        assert PATH in schema["paths"] and "CalibratedOdour" in schema["components"]["schemas"] and "get" in schema["paths"][PATH] and len(schema["paths"][PATH]) == 1


def test_missing_artifact_is_503(tmp_path: Path) -> None:
    with api(tmp_path, None) as client:
        response = client.get(PATH)
        assert response.status_code == 503 and response.json()["error"]["code"] == "CALIBRATION_NOT_READY"
        assert "tmp" not in response.json()["error"]["message"].lower()  # no local path in the error


def test_artifact_of_another_domain_or_with_unmet_targets_is_409(tmp_path: Path) -> None:
    other = fixture_artifact(tmp_path)
    other["domain"] = {**other["domain"], "fingerprint": "0" * 64}
    with api(tmp_path / "a", other) as client:
        response = client.get(PATH)
        assert response.status_code == 409 and response.json()["error"]["code"] == "CALIBRATION_MISMATCH"
        assert response.json()["error"]["details"]["artifact_fingerprint"] == "0" * 64
    with api(tmp_path / "b", fixture_artifact(tmp_path / "b", result="targets_not_met")) as client:
        assert client.get(PATH).json()["error"]["code"] == "CALIBRATION_MISMATCH"


def test_repository_artifact_path_is_the_calibration_artifact(tmp_path: Path) -> None:
    runtime = FixtureRuntime(service_config(), tmp_path)
    assert runtime.calibration_path.as_posix().endswith(mb.ARTIFACT.as_posix())
