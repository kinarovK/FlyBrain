"""Task 0011 L2: calibration runner (fixture graph and synthetic cases) and the committed artifact's schema."""
from __future__ import annotations

import json
import sys
from itertools import combinations
from pathlib import Path

import numpy as np
import pytest
import scipy.sparse as sp

sys.path.insert(0, str(Path(__file__).resolve().parent))

from mushroom_body_fixture import write_fixture
from scripts import mb_calibration as mb
from scripts.mushroom_body_domain import select_mushroom_body
from scripts.neural_dynamics import load_config, repository_root
from scripts.whole_brain_scaling import load_whole_config

ARTIFACTS = [path for path in (repository_root() / mb.ARTIFACT, repository_root() / mb.DIAGNOSTIC_ARTIFACT, *(repository_root() / p for p in mb.HISTORY_DIAGNOSTIC_ARTIFACTS)) if path.exists()]


def fixture_domain(tmp_path: Path):
    config = load_config(sign_mode="transmitter")
    return select_mushroom_body(tmp_path, config, load_whole_config(), graph=write_fixture(tmp_path)), config


def test_shared_drive_prefix_gives_the_same_results_as_separate_runs(tmp_path: Path) -> None:
    domain, config = fixture_domain(tmp_path)
    runner = mb.TrialRunner(domain.matrix, domain.groups, config)
    external = np.zeros(runner.size); external[domain.input_local] = 100.0
    shared = runner.run_durations(external, [30, 10, 20], 15)
    for duration, result in zip([30, 10, 20], shared):
        alone = runner.run(external, duration, 15)
        assert np.array_equal(result.kc_active, alone.kc_active) and result.total_spikes == alone.total_spikes and result.safety_status == alone.safety_status
    assert shared[0].total_spikes > shared[1].total_spikes > 0  # the PNs spike, more with a longer drive


def test_no_drive_control_is_silent(tmp_path: Path) -> None:
    domain, config = fixture_domain(tmp_path)
    assert mb.TrialRunner(domain.matrix, domain.groups, config).no_drive(1000) == 0


def test_kc_fraction_counts_kenyon_cells_with_at_least_one_spike() -> None:
    config = load_config(sign_mode="transmitter")
    groups = np.array(["PN", "KCg", "KCab", "KCapbp", "MBON"])
    dense = np.zeros((5, 5)); dense[0, 1] = 50.0; dense[1, 4] = 50.0  # PN -> one KC -> MBON
    runner = mb.TrialRunner(sp.csr_matrix(dense), groups, config)
    external = np.zeros(5); external[0] = 100.0
    result = runner.run(external, 20, 20)
    assert result.kc_active.tolist() == [1] and result.kc_fraction == pytest.approx(1 / 3) and result.mbon_active == 1 and result.safe


def test_unsafe_dynamics_are_recorded_not_raised() -> None:
    config = load_config(sign_mode="transmitter")
    config["safety"]["max_spikes_per_neuron"] = 3  # the engine's per-neuron limit, reached by a 20 ms drive
    groups = np.array(["PN", "KCg", "KCab"])
    runner = mb.TrialRunner(sp.csr_matrix((3, 3)), groups, config)
    external = np.zeros(3); external[0] = 100.0
    result = runner.run(external, 200, 50)
    assert (result.safety_status, result.safety_reason) == ("runaway_activity", "per-neuron spike limit exceeded")
    assert not result.safe and not mb.in_band(result)


def test_jaccard_and_greedy_selection_respect_the_overlap_limits() -> None:
    sets = {0: np.arange(0, 10), 1: np.arange(5, 15), 2: np.arange(100, 110), 3: np.arange(0, 9), 4: np.arange(200, 210)}
    assert mb.jaccard(sets[0], sets[1]) == pytest.approx(5 / 15)
    chosen = mb.select_odours([0, 1, 2, 3, 4], sets)
    assert chosen == [0, 2, 4]  # 1 would push the mean above 0.20, 3 overlaps 0 by 0.9 > 0.40
    values = [mb.jaccard(sets[a], sets[b]) for a, b in combinations(chosen, 2)]
    assert max(values) <= mb.MAX_JACCARD_MAX and np.mean(values) <= mb.MEAN_JACCARD_MAX


def test_odour_candidates_are_seeded_unique_and_have_4_to_8_glomeruli() -> None:
    first, second = mb.generate_odours(54), mb.generate_odours(54)
    assert first == second and len(first) == 32 and len(set(first)) == 32
    assert all(mb.K_MIN <= len(combo) <= mb.K_MAX and len(set(combo)) == len(combo) and max(combo) < 54 for combo in first)
    assert mb.generate_odours(54, seed=1) != first
    with pytest.raises(ValueError):
        mb.generate_odours(2, count=2)


def test_trader_learning_states_map_return_x_trend_to_15_distinct_odours() -> None:
    ids = [f"odour-{i:02d}" for i in range(1, 17)]
    mapping = mb.trader_learning_states(ids)
    states = mapping["states"]
    assert mapping["available"] and len(states) == 15 and len({s["odour_id"] for s in states}) == 15
    assert [s["state_index"] for s in states] == list(range(15)) and [s["odour_rank"] for s in states] == list(range(1, 16))
    assert states[0] == {"state_index": 0, "return_token": "ReturnStrongDown", "trend_token": "TrendDown", "odour_id": "odour-01", "odour_rank": 1}
    assert states[4]["return_token"] == "ReturnDown" and states[4]["trend_token"] == "TrendFlat"  # index = 3 x return + trend
    assert states[14] == {"state_index": 14, "return_token": "ReturnStrongUp", "trend_token": "TrendUp", "odour_id": "odour-15", "odour_rank": 15}
    assert mapping["spare_odour_ids"] == ["odour-16"] and mb.trader_learning_states(ids) == mapping
    assert mb.trader_learning_states(ids[:14]) == {"available": False, "reason": "15 odours needed, 14 calibrated"}


def test_calibration_artifact_is_deterministic_and_reports_unmet_targets(tmp_path: Path) -> None:
    domain, config = fixture_domain(tmp_path)
    kwargs = dict(amplitudes=(20.0, 100.0), durations_ms=(1, 2), settle_ms=1, factors=(0.5, 1.0, 2.0), candidate_count=1)
    first, _ = mb.calibrate(domain, config, **kwargs)
    second, _ = mb.calibrate(domain, config, **kwargs)
    assert mb.dumps(first) == mb.dumps(second)
    assert first["format"] == mb.FORMAT and first["version"] == 1 and first["result"] == "targets_not_met"
    assert first["domain"]["fingerprint"] == mb.domain_fingerprint(domain)["fingerprint"] and first["measurement"]["no_drive_spikes"] == 0
    assert first["grids"]["durations_ms"] == [1, 2] and len(first["part_b_grid"]) == 4 and first["part_a"]["best_global"]["of"] == 2
    assert first["candidates"]["list"][0]["glomeruli"] == ["VA2", "DA1"]
    assert "triples" not in first and "triple_fraction_target" not in first["targets"] and first["targets"]["min_odours"] == 15  # decision 14
    assert first["trader_learning_states"]["available"] is False


def test_domain_fingerprint_follows_the_matrix(tmp_path: Path) -> None:
    domain, _ = fixture_domain(tmp_path)
    base = mb.domain_fingerprint(domain)
    changed = sp.csr_matrix(domain.matrix.copy()); changed.data[0] += 1e-9
    assert mb.matrix_sha256(changed) != base["matrix_sha256"]
    assert mb.domain_fingerprint(domain) == base and len(base["fingerprint"]) == 64


@pytest.mark.parametrize("path", ARTIFACTS, ids=lambda path: path.name)
def test_committed_artifact_schema_and_internal_consistency(path: Path) -> None:
    artifact = json.loads(path.read_text(encoding="utf-8"))
    # Only a run that meets the targets may be the calibration that later sprints read.
    assert (artifact["result"] == "targets_met") == (path.name == mb.ARTIFACT.name)
    assert (artifact["format"], artifact["version"]) == (mb.FORMAT, mb.VERSION)
    targets = artifact["targets"]
    assert (targets["kc_fraction_min"], targets["kc_fraction_max"], targets["mean_jaccard_max"], targets["max_jaccard_max"]) == (0.02, 0.10, 0.20, 0.40)
    selected, odours = artifact["selected"], artifact["odours"]
    assert artifact["result"] in ("targets_met", "targets_not_met") and artifact["measurement"]["no_drive_spikes"] == 0
    assert selected["amplitude_mV_per_ms"] <= 100 and 20 <= selected["drive_ms"] <= 80 and selected["odour_count"] == len(odours)
    assert selected["drive_steps"] == round(selected["drive_ms"] / 0.1) and selected["settle_steps"] == round(selected["settle_ms"] / 0.1)
    if artifact["result"] == "targets_met":
        assert len(odours) >= 10
    for odour in odours:
        assert 4 <= len(odour["glomeruli"]) <= 8 and odour["safety_status"] == "completed"
        assert 0.02 <= odour["kc_fraction"] <= 0.10 and 0.5 <= odour["amplitude_factor"] <= 2.0 and odour["amplitude_mV_per_ms"] <= 100
        assert odour["pn_root_ids"] == sorted(set(odour["pn_root_ids"]))
    matrix = np.array(artifact["overlap"]["jaccard"]) if odours else np.zeros((0, 0))
    if len(odours) > 1:
        pairs = matrix[np.triu_indices(len(odours), 1)]
        assert pairs.max() <= 0.40 and pairs.mean() <= 0.20 + 1e-6
        assert selected["max_jaccard"] == pytest.approx(pairs.max(), abs=1e-6) and selected["mean_jaccard"] == pytest.approx(pairs.mean(), abs=1e-6)
    assert len({tuple(c["glomeruli"]) for c in artifact["candidates"]["list"]}) == artifact["candidates"]["count"] == 32
    if artifact["result"] == "targets_met":
        # Owner decision 14: one market hour = one calibrated odour; 15 (return, trend) states on 15 distinct odours.
        assert len(odours) >= 15 and "triples" not in artifact
        assert [o["rank"] for o in odours] == list(range(1, len(odours) + 1)) and len({o["odour_id"] for o in odours}) == len(odours)
        mapping = artifact["trader_learning_states"]
        assert mapping == mb.trader_learning_states([o["odour_id"] for o in odours])
        assert len({s["odour_id"] for s in mapping["states"]}) == 15 and {s["odour_id"] for s in mapping["states"]} <= {o["odour_id"] for o in odours}
        assert {(s["return_token"], s["trend_token"]) for s in mapping["states"]} == {(r, t) for r in mb.TRADER_RETURN_TOKENS for t in mb.TRADER_TREND_TOKENS}


def test_trader_token_names_follow_the_frozen_trader_enum() -> None:
    import re
    source = (repository_root() / "src" / "Trader.Core" / "MarketTokens.cs").read_text(encoding="utf-8")
    body = source[source.index("public enum MarketToken"):]
    names = re.findall(r"^\s+(\w+),", body[body.index("{"):body.index("}")], re.MULTILINE)
    assert tuple(names[:5]) == mb.TRADER_RETURN_TOKENS and tuple(names[5:8]) == mb.TRADER_TREND_TOKENS


def test_writer_writes_explicit_bytes_and_keeps_the_line_ending_of_the_existing_file(tmp_path):
    # The committed calibration is CRLF and hashed by bytes in the pre-registered protocols (ci-fix, 2026-12-16):
    # rewriting it with identical content must give identical bytes.
    import hashlib

    from scripts.mb_calibration import artifact_bytes, dumps, write_artifact

    artifact = {"format": "x", "values": [1, 2], "note": "é"}
    new = tmp_path / "new.json"
    assert write_artifact(new, artifact) == new.read_bytes() == dumps(artifact).encode("utf-8")
    assert b"\r\n" not in new.read_bytes()

    crlf = tmp_path / "crlf.json"
    crlf.write_bytes(artifact_bytes(artifact, b"\r\n"))
    before = hashlib.sha256(crlf.read_bytes()).hexdigest()
    write_artifact(crlf, artifact)
    assert hashlib.sha256(crlf.read_bytes()).hexdigest() == before
    assert crlf.read_bytes().count(b"\r\n") == crlf.read_bytes().count(b"\n")


def test_committed_calibration_regenerates_to_the_same_bytes():
    import hashlib
    import json

    from scripts.mb_calibration import ARTIFACT, artifact_bytes, existing_line_ending
    from scripts.neural_dynamics import repository_root

    path = repository_root() / ARTIFACT
    data = path.read_bytes()
    assert existing_line_ending(path) == b"\r\n"
    assert artifact_bytes(json.loads(data.decode("utf-8")), b"\r\n") == data
    assert hashlib.sha256(data).hexdigest() == "72864f63a6c0effd44a73d7cd7aae9aa08256378818c1c2f95b4dd108b62201f"
