"""Task 0011 L5: the pre-registered Conditioning protocol and the analysis on a synthetic fixture (known p values)."""

from __future__ import annotations

import hashlib
import json
from pathlib import Path

import numpy as np
import pytest

from scripts import analyze_conditioning as analysis
from scripts import conditioning_protocol as protocol_script

ROOT = Path(__file__).resolve().parents[2]


def test_committed_protocol_equals_a_fresh_generation_from_the_spec_rule():
    assert protocol_script.main(["--check"]) == 0
    protocol = json.loads(protocol_script.PROTOCOL_PATH.read_text(encoding="utf-8"))
    calibration = json.loads(protocol_script.CALIBRATION_PATH.read_text(encoding="utf-8"))
    ids = [o["odour_id"] for o in sorted(calibration["odours"], key=lambda o: o["rank"])]
    assert [s["seed"] for s in protocol["seeds"]] == list(range(1, 13))
    for plan in protocol["seeds"]:
        rng = np.random.default_rng(plan["seed"])
        a, b = rng.choice(16, size=2, replace=False)
        assert (plan["odour_a"], plan["odour_b"]) == (ids[a], ids[b])
        assert sorted(plan["training_order"]) == ["A"] * 10 + ["B"] * 10
        assert len(plan["shuffled_rewarded_trials"]) == 10 == len(set(plan["shuffled_rewarded_trials"]))
        assert plan["kc_jaccard"] <= 0.40
    assert protocol["inputs"]["calibration"]["sha256"] == hashlib.sha256(protocol_script.CALIBRATION_PATH.read_bytes()).hexdigest()
    assert protocol["readout"]["mixed_compartments"] == "unused"  # decision 15
    assert protocol["statistics"]["alpha"] == 0.01
    assert [c["id"] for c in protocol["pass_criteria"]] == ["holm", "median", "seeds_positive", "sanity"]
    assert protocol["condition_order"] == analysis.CONDITIONS


def _write_run(directory: Path, protocol_sha: str, seed: int, condition: str, plan: dict, v: dict, *, bit_identical=None, plastic=True, rewards=0):
    directory.mkdir(parents=True)
    trials = []
    for phase, odour, key in [("pre", plan["odour_a"], "pre_a"), ("pre", plan["odour_b"], "pre_b"), ("post", plan["odour_a"], "post_a"), ("post", plan["odour_b"], "post_b")]:
        trials.append({"trial_index": len(trials), "odour_id": odour, "phase": phase, "approach": v[key] + 5.0, "avoid": 5.0, "valence": v[key]})
    (directory / "trials.jsonl").write_text("\n".join(json.dumps(t) for t in trials) + "\n", encoding="utf-8")
    (directory / "metadata.json").write_text(json.dumps({
        "trial_count": len(trials), "domain_fingerprint": "d" * 64, "calibration_fingerprint": "c" * 64, "rule": "r",
        "plasticity_config_sha256": "p" * 64, "mixed_compartments": "unused"}), encoding="utf-8")
    (directory / "conditioning.json").write_text(json.dumps({
        "protocol_sha256": protocol_sha, "seed": seed, "condition": condition, "completed": True, "trial_count": len(trials),
        "odour_a": plan["odour_a"], "odour_b": plan["odour_b"], "training_order": plan["training_order"], "plastic": plastic,
        "weights_bit_identical": bit_identical, "reward_calls": rewards, "initial_weights_sha256": "0", "final_weights_sha256": "0",
        "started_utc": "2026-12-12T00:00:00+00:00", "completed_utc": "2026-12-12T00:01:00+00:00", "active_seconds": 60.0, "engine_seconds": 30.0}), encoding="utf-8")


def _fixture(tmp_path: Path, learning_di: list[float], shuffled_di: list[float], zero_di: float = 0.0) -> tuple[Path, Path]:
    seeds = [{"seed": s, "odour_a": "odour-01", "odour_b": "odour-03", "kc_jaccard": 0.1, "training_order": "AB" * 10} for s in range(1, 13)]
    protocol = {"id": "fixture-v1", "statistics": {"alpha": 0.01, "test": "wilcoxon"}, "seeds": seeds}
    protocol_path = tmp_path / "protocol.json"
    protocol_path.write_text(json.dumps(protocol), encoding="utf-8")
    sha = hashlib.sha256(protocol_path.read_bytes()).hexdigest()
    runs = tmp_path / "runs"
    for index, plan in enumerate(seeds):
        di_by_condition = {"learning": learning_di[index], "shuffled_reward": shuffled_di[index], "zero_reward": zero_di, "plasticity_off": 0.0, "random_perturbation": 0.25}
        for condition, di in di_by_condition.items():
            # V_pre(A) = -1, V_pre(B) = -2, V_post(B) = -2: DI = V_post(A) + 1.
            values = {"pre_a": -1.0, "pre_b": -2.0, "post_a": -1.0 + di, "post_b": -2.0}
            _write_run(runs / analysis.run_id("fixture-v1", plan["seed"], condition), sha, plan["seed"], condition, plan, values,
                       bit_identical=(True if condition == "zero_reward" else False), plastic=condition != "plasticity_off",
                       rewards=0 if condition == "plasticity_off" else 20)
    return protocol_path, runs


def test_analysis_of_a_clear_effect_gives_the_smallest_exact_p_and_passes(tmp_path):
    learning = [float(s) for s in range(1, 13)]           # DI 1..12, all positive
    protocol_path, runs = _fixture(tmp_path, learning, [-0.1] * 12)
    summary = analysis.analyse(protocol_path, runs)

    tests = summary["statistics"]["controls"]
    # Every difference DI_learning - DI_control > 0 for all 12 seeds: exact one-sided p = 1/4096.
    for control in analysis.CONTROLS:
        assert tests[control]["p"] == pytest.approx(1 / 4096)
        assert tests[control]["p_holm"] == pytest.approx(4 / 4096)  # equal p values: Holm gives 4p for all
    assert summary["medians"]["learning"]["di"] == pytest.approx(6.5)
    assert summary["medians"]["learning"]["seeds_positive"] == 12
    assert [c["passed"] for c in summary["criteria"]] == [True, True, True, True]
    assert summary["result"] == "PASS"
    assert summary["per_seed"][0]["conditions"]["learning"]["di_normalised"] == pytest.approx(1 / 3)
    assert summary["timings"]["active_seconds_total"] == pytest.approx(60 * 60)
    assert "# L5 Conditioning result: PASS" in analysis.render_results(summary)


def test_analysis_counts_negative_seeds_applies_holm_and_fails(tmp_path):
    learning = [float(s) for s in range(1, 13)]
    learning[0], learning[1], learning[2] = -0.5, -0.6, -0.7  # 3 seeds negative
    shuffled = [s - 0.05 for s in learning]                      # tiny differences: DI_l - DI_s = 0.05 each (all tied)
    protocol_path, runs = _fixture(tmp_path, learning, shuffled)
    summary = analysis.analyse(protocol_path, runs)
    tests = summary["statistics"]["controls"]
    # Zero-reward / plasticity-off: differences = DI_learning; ranks of |d| = 1..12, negatives at ranks 1, 2, 3:
    # W+ = 78 - 6 = 72; exact P(W+ >= 72) = 14/4096 (14 subsets of ranks 1..12 have sum <= 6).
    assert tests["zero_reward"]["p"] == pytest.approx(14 / 4096)
    assert tests["shuffled_reward"]["p"] == pytest.approx(1 / 4096)
    p_values = [tests[c]["p"] for c in analysis.CONTROLS]
    assert [tests[c]["p_holm"] for c in analysis.CONTROLS] == pytest.approx(analysis.holm(p_values))
    criteria = {c["id"]: c for c in summary["criteria"]}
    assert criteria["seeds_positive"]["value"] == 9 and not criteria["seeds_positive"]["passed"]
    assert criteria["median"]["passed"]
    assert summary["result"] == "FAIL"


def test_holm_is_step_down_and_monotone():
    assert analysis.holm([0.01, 0.04, 0.03, 0.002]) == pytest.approx([0.03, 0.06, 0.06, 0.008])
    assert analysis.holm([0.5, 0.5]) == pytest.approx([1.0, 1.0])


def test_sanity_fails_when_zero_reward_changed_anything(tmp_path):
    protocol_path, runs = _fixture(tmp_path, [float(s) for s in range(1, 13)], [-0.1] * 12, zero_di=0.001)
    summary = analysis.analyse(protocol_path, runs)
    assert not {c["id"]: c for c in summary["criteria"]}["sanity"]["passed"]
    assert summary["result"] == "FAIL"


def test_analysis_refuses_runs_of_another_protocol_and_incomplete_runs(tmp_path):
    protocol_path, runs = _fixture(tmp_path, [1.0] * 12, [0.0] * 12)
    info_path = runs / analysis.run_id("fixture-v1", 3, "learning") / "conditioning.json"
    info = json.loads(info_path.read_text(encoding="utf-8"))
    info_path.write_text(json.dumps({**info, "completed": False}), encoding="utf-8")
    with pytest.raises(analysis.AnalysisError, match="not complete"):
        analysis.analyse(protocol_path, runs)
    info_path.write_text(json.dumps({**info, "protocol_sha256": "0" * 64}), encoding="utf-8")
    with pytest.raises(analysis.AnalysisError, match="protocol"):
        analysis.analyse(protocol_path, runs)
