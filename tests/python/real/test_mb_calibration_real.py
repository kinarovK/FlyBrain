"""Task 0011 L2 real-data checks of the calibration artifact (FLYBRAIN_REAL=1; gate step real-pytest).

The odours recorded in the calibration artifact (or, without one, in the
diagnostic artifact) are re-measured through the service API on the real
mushroom_body domain: same KC sets, no unsafe status, silent no-drive control,
identical replay. When the artifact says the targets are met, the band, the
overlap limits and the highest Trader triple (<= 20 % of KCs) are asserted. FLYBRAIN_RUN_MB_CALIBRATION=1 additionally re-runs the whole
calibration (about 20 minutes) and compares it byte for byte.
"""
from __future__ import annotations

import hashlib
import json
import os
import sys
from itertools import combinations
from pathlib import Path

import numpy as np
import pytest

ROOT = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT))

from scripts import mb_calibration as mb
from scripts.neural_dynamics import default_data_dir

ARTIFACT = next((ROOT / path for path in (mb.ARTIFACT, mb.DIAGNOSTIC_ARTIFACT) if (ROOT / path).exists()), None)
pytestmark = pytest.mark.skipif(
    os.environ.get("FLYBRAIN_REAL") != "1" or ARTIFACT is None or not (default_data_dir() / "derived" / "flytrader-sparse-v1" / "metadata.json").exists(),
    reason="real FlyWire data and a calibration artifact are needed (FLYBRAIN_REAL=1; the gate sets it)",
)


@pytest.fixture(scope="module")
def artifact() -> dict:
    return json.loads(ARTIFACT.read_text(encoding="utf-8"))


@pytest.fixture(scope="module")
def api():
    from fastapi.testclient import TestClient
    from brain_service.api import create_app
    from brain_service.config import load_service_config
    with TestClient(create_app(config=load_service_config())) as client:
        yield client


def measure(api, session: str, odour: dict | list[dict], selected: dict, kc_roots: set[int], order: list[int]) -> tuple[list[int], str]:
    """Reset, drive the PN roots of one odour (or several together, larger amplitude on shared PNs), settle; return the KC active roots and the safety status."""
    assert api.post(f"/api/v1/brain/sessions/{session}/reset").status_code == 200
    spiked: set[int] = set()
    drive: dict[int, float] = {}
    for item in (odour if isinstance(odour, list) else [odour]):
        for root in item["pn_root_ids"]:
            drive[root] = max(drive.get(root, 0.0), item["amplitude_mV_per_ms"])
    stimulus = [{"root_id": root, "amplitude": amplitude} for root, amplitude in sorted(drive.items())]
    status = "completed"
    for steps, stim in ((selected["drive_steps"], stimulus), (selected["settle_steps"], [])):
        response = api.post(f"/api/v1/brain/sessions/{session}/step", json={"steps": steps, "stimulus": stim, "max_returned_events": 1, "record": {"every_steps": 100, "roots": "session", "fields": ["spikes"]}})
        if response.status_code != 200:
            return sorted(spiked), response.json()["error"]["code"]
        for frame in response.json()["recording"]["frames"]:
            spiked.update(order[i] for i in frame["spike_indices"])
    return sorted(root for root in spiked if root in kc_roots), status


def test_artifact_matches_the_current_domain(artifact) -> None:
    domain, config = mb.load_domain()
    assert artifact["domain"]["fingerprint"] == mb.domain_fingerprint(domain, config["transmitter"]["mode"])["fingerprint"]
    assert artifact["domain"]["kenyon_cells"] == 5177 and artifact["measurement"]["no_drive_spikes"] == 0


def test_recorded_odours_replay_identically_through_the_service(api, artifact) -> None:
    selected, odours = artifact["selected"], artifact["odours"]
    assert odours, "the artifact records no odour to re-measure"
    session = api.post("/api/v1/brain/sessions", json={"execution_mode": "mushroom_body", "transmitter_mode": "transmitter"}).json()["session_id"]
    roots: list[int] = []
    offset = 0
    while True:
        page = api.get(f"/api/v1/brain/sessions/{session}/roots", params={"offset": offset, "limit": 256}).json()
        roots += page["root_ids"]; offset += page["returned_count"]
        if offset >= page["total_root_count"]:
            break
    domain, _ = mb.load_domain()
    kc_roots = {int(root) for root, group in zip(domain.root_ids, domain.groups) if group in mb.KC_GROUPS}
    local = {int(root): i for i, root in enumerate(domain.root_ids)}
    sets = {}
    for odour in odours:
        active, status = measure(api, session, odour, selected, kc_roots, roots)
        assert status == "completed" == odour["safety_status"]
        assert len(active) == odour["kc_active"] and round(len(active) / 5177, 6) == odour["kc_fraction"]
        locals_ = np.array(sorted(local[root] for root in active), dtype=np.int32)
        assert hashlib.sha256(locals_.tobytes()).hexdigest() == odour["kc_active_sha256"]
        sets[odour["odour_id"]] = set(active)
    again, _ = measure(api, session, odours[0], selected, kc_roots, roots)
    assert set(again) == sets[odours[0]["odour_id"]]  # identical replay
    # No-drive control through the service.
    assert api.post(f"/api/v1/brain/sessions/{session}/reset").status_code == 200
    assert api.post(f"/api/v1/brain/sessions/{session}/step", json={"steps": 1000}).json()["total_spikes"] == 0
    if artifact["result"] == "targets_met":
        assert len(odours) >= 10
        assert all(0.02 <= odour["kc_fraction"] <= 0.10 for odour in odours)
        pairs = [len(sets[a] & sets[b]) / len(sets[a] | sets[b]) for a, b in combinations(sets, 2)]
        assert max(pairs) <= 0.40 and float(np.mean(pairs)) <= 0.20
        # The highest Trader triple (three odours driven together) is reproduced through the service and stays <= 20 %.
        by_id = {odour["odour_id"]: odour for odour in odours}
        worst = max(artifact["triples"]["trader"]["triples"], key=lambda t: t["kc_fraction"])
        active, status = measure(api, session, [by_id[o] for o in worst["odours"]], selected, kc_roots, roots)
        assert status == "completed" and len(active) == worst["kc_active"] and len(active) / 5177 <= 0.20


@pytest.mark.skipif(os.environ.get("FLYBRAIN_RUN_MB_CALIBRATION") != "1", reason="full calibration run (about 20 minutes): set FLYBRAIN_RUN_MB_CALIBRATION=1")
def test_full_calibration_reproduces_the_artifact_byte_for_byte(artifact) -> None:
    domain, config = mb.load_domain()
    rerun, _ = mb.calibrate(domain, config, workers=max(1, min(12, (os.cpu_count() or 2) - 2)))
    assert mb.dumps(rerun) == ARTIFACT.read_text(encoding="utf-8")
