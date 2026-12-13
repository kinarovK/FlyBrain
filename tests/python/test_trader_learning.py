"""Task 0011 L6: the pre-registered trader-v1 protocol and the analysis script on a synthetic fixture (known verdicts)."""

from __future__ import annotations

import copy
import hashlib
import json
from pathlib import Path

import pytest

from scripts import analyze_trader_learning as analysis

ROOT = Path(__file__).resolve().parents[2]
PROTOCOL = ROOT / "modules" / "learning" / "experiments" / "trader-v1" / "protocol.json"
LABELS = [f"{r} {t}" for r in ("R--", "R-", "R0", "R+", "R++") for t in ("T-", "T0", "T+")]


def test_committed_protocol_holds_the_spec_rules():
    protocol = json.loads(PROTOCOL.read_text(encoding="utf-8"))
    assert protocol["format"] == "flybrain-trader-learning-protocol" and protocol["id"] == "trader-v1"
    assert protocol["inputs"]["calibration"]["sha256"] == hashlib.sha256((ROOT / protocol["inputs"]["calibration"]["path"]).read_bytes()).hexdigest()
    assert protocol["inputs"]["readout_config"]["sha256"] == hashlib.sha256((ROOT / protocol["inputs"]["readout_config"]["path"]).read_bytes()).hexdigest()
    assert protocol["inputs"]["frozen_trader_config"]["sha256"] == hashlib.sha256((ROOT / protocol["inputs"]["frozen_trader_config"]["path"]).read_bytes()).hexdigest()
    assert protocol["readout"]["mixed_compartments"] == "unused"  # decision 15
    assert (protocol["split"]["train_from"], protocol["split"]["test_from"], protocol["split"]["test_to"]) == ("2024-01-01T00:00:00Z", "2024-07-01T00:00:00Z", "2025-01-01T00:00:00Z")
    assert [s["label"] for s in protocol["tokens"]["states"]] == LABELS
    calibration = json.loads((ROOT / protocol["inputs"]["calibration"]["path"]).read_text(encoding="utf-8"))
    assert [s["odour_id"] for s in protocol["tokens"]["states"]] == [s["odour_id"] for s in calibration["trader_learning_states"]["states"]]
    assert sum(protocol["schedule"]["train_state_counts"]) == protocol["schedule"]["train_trials"] == protocol["schedule"]["rewarded_trials"] + 1
    assert protocol["action_rule"]["dead_zone_fraction"] == 0.1
    assert (protocol["trading"]["initial_cash_usdt"], protocol["trading"]["fee_rate"]) == (10000, 0.001)
    assert [s["seed"] for s in protocol["conditions"]["shuffled_reward"]["seeds"]] == [1, 2, 3, 4, 5]
    assert protocol["conditions"]["random"]["seeds"] == list(range(1, 21))
    assert [c["id"] for c in protocol["pass_criteria"]] == ["frozen_fly", "zero_reward", "shuffled_reward", "random_median"]
    assert (protocol["execution"]["instances"], protocol["execution"]["ports"]) == (3, [8766, 8767, 8768])  # decision 16


@pytest.mark.parametrize(("approach", "avoid", "expected"), [(3.0, 2.0, "BUY"), (2.2, 2.0, "HOLD"), (1.0, 2.0, "SELL"), (0.0, 0.0, "HOLD")])
def test_action_rule_matches_spec_section_7(approach, avoid, expected):
    assert analysis.decide(approach, avoid, 0.1) == expected


# ---- synthetic fixture -------------------------------------------------------------------------------------------

TRAIN = 4


def _protocol(tmp: Path) -> tuple[Path, dict]:
    protocol = {
        "format": "flybrain-trader-learning-protocol", "version": 1, "id": "trader-fx",
        "tokens": {"states": [{"state_index": i, "label": LABELS[i], "odour_id": f"odour-{i + 1:02d}"} for i in range(15)]},
        "schedule": {"train_trials": TRAIN, "rewarded_trials": TRAIN - 1, "test_hours": 48, "train_schedule_sha256": "L" * 64,
                     "train_state_counts": [2, 2] + [0] * 13},
        "action_rule": {"dead_zone_fraction": 0.1},
        "conditions": {"shuffled_reward": {"seeds": [{"seed": s, "rewards_sha256": f"S{s}" * 32} for s in range(1, 6)]},
                       "random": {"seeds": list(range(1, 21))}},
        "pass_criteria": [{"id": i, "rule": f"rule {i}"} for i in ("frozen_fly", "zero_reward", "shuffled_reward", "random_median")],
    }
    path = tmp / "protocol.json"
    path.write_text(json.dumps(protocol), encoding="utf-8")
    return path, protocol


def _trial(index: int, odour: str, phase: str, approach: float, avoid: float, reward=None) -> dict:
    return {"trial_index": index, "odour_id": odour, "phase": phase, "approach": approach, "avoid": avoid, "valence": approach - avoid, "reward": reward}


def _write_runs(runs: Path, protocol: dict, sha: str, learned_buy_states=(0, 1)) -> None:
    pid = protocol["id"]
    for condition, seed in analysis.jobs(protocol):
        directory = runs / analysis.run_id(pid, condition, seed)
        directory.mkdir(parents=True)
        info = {"protocol_sha256": sha, "condition": condition, "seed": seed, "completed": True, "official": True, "run_id": directory.name,
                "started_utc": "2026-12-13T20:00:00Z", "completed_utc": "2026-12-13T22:00:00Z", "active_seconds": 100.0, "instance": "127.0.0.1:8766"}
        if condition == "frozen_fly":
            info["frozen_tokens"] = [{"tokens": "R0 T0 Vlo", "action": "HOLD", "buy_score": 0, "sell_score": 0}]
            (directory / "trader.json").write_text(json.dumps(info), encoding="utf-8")
            continue
        train = TRAIN if condition != "zero_reward" else 0
        trials = [_trial(i, f"odour-{i % 2 + 1:02d}", "train", 1.0, 3.0, 0.5 if i < TRAIN - 1 else None) for i in range(train)]
        table = []
        for state in range(15):
            buy = condition == "learning" and state in learned_buy_states
            approach, avoid = (3.0, 1.0) if buy else (1.0, 3.0)
            trials.append(_trial(train + state, f"odour-{state + 1:02d}", "test", approach, avoid))
            table.append({"state_index": state, "valence": approach - avoid, "action": "BUY" if buy else "SELL"})
        info |= {"train_trials": train, "weights_frozen_in_test": True, "reward_weight_violations": 0, "state_table": table,
                 "reward_calls": TRAIN - 1 if train else 0, "initial_weights_sha256": "w0", "trained_weights_sha256": "w1" if train else "w0",
                 "final_weights_sha256": "w1" if train else "w0",
                 "rewards_sha256": {"learning": "L" * 64, "shuffled_reward": f"S{seed}" * 32}.get(condition)}
        (directory / "trader.json").write_text(json.dumps(info), encoding="utf-8")
        (directory / "metadata.json").write_text(json.dumps({"trial_count": len(trials)}), encoding="utf-8")
        (directory / "trials.jsonl").write_text("".join(json.dumps(t) + "\n" for t in trials), encoding="utf-8")


def _write_backtests(runs: Path, protocol: dict, sha: str, returns: dict) -> None:
    results = []
    for half in ("train", "test"):
        def add(condition, seed=None, value=0.0):
            results.append({"half": half, "strategy": f"{condition} {seed}", "condition": condition, "seed": seed, "hours": 48, "final_equity": 10000 * (1 + value / 100),
                            "return_percent": value, "max_drawdown_percent": 5.0, "trades": 3, "fees": 1.0, "hourly_sharpe": 0.01,
                            "buy_signals": 1, "sell_signals": 1, "hold_signals": 46})
        add("learning", value=returns["learning"])
        for s in range(1, 6):
            add("shuffled_reward", s, returns["shuffled"][s - 1])
        add("zero_reward", value=returns["zero"])
        add("frozen_fly", value=returns["frozen"])
        add("buy_and_hold", value=returns["buy_and_hold"])
        add("momentum_24h", value=1.0)
        add("momentum_trend_token", value=1.5)
        for s in range(1, 21):
            add("random", s, returns["random"][s - 1])
    directory = runs / f"{protocol['id']}-backtests"
    directory.mkdir(parents=True)
    (directory / "backtests.json").write_text(json.dumps({
        "protocol_sha256": sha, "train_hours": TRAIN, "test_hours": 48, "train_first_hour": "2024-02-01T01:00:00Z", "test_first_hour": "2024-07-01T00:00:00Z",
        "test_state_counts": [24, 24] + [0] * 13, "results": results}), encoding="utf-8")
    rows = ["time_utc,close,Learning fly"] + [f"2024-07-{1 + h // 24:02d}T{h % 24:02d}:00:00Z,60000,{10000 + h}" for h in range(48)]
    (directory / "equity-test.csv").write_text("\n".join(rows) + "\n", encoding="utf-8")


POSITIVE = {"learning": 5.0, "shuffled": [1.0, -2.0, 4.9, 0.0, 3.0], "zero": 0.0, "frozen": -1.0, "buy_and_hold": 20.0,
            "random": [float(x) for x in range(-10, 10)]}  # median -0.5


def _fixture(tmp_path: Path, returns: dict, **kwargs) -> tuple[Path, Path]:
    path, protocol = _protocol(tmp_path)
    sha = hashlib.sha256(path.read_bytes()).hexdigest()
    runs = tmp_path / "runs"
    _write_runs(runs, protocol, sha, **kwargs)
    _write_backtests(runs, protocol, sha, returns)
    return path, runs


def test_analysis_reports_positive_when_the_learning_fly_beats_every_control(tmp_path):
    path, runs = _fixture(tmp_path, POSITIVE)
    out = tmp_path / "out"
    assert analysis.main(["--protocol", str(path), "--runs", str(runs), "--out", str(out)]) == 0
    summary = json.loads((out / "summary.json").read_text(encoding="utf-8"))
    assert summary["verdict"] == "POSITIVE"
    assert [(c["id"], c["control"], c["met"]) for c in summary["criteria"]] == [
        ("frozen_fly", -1.0, True), ("zero_reward", 0.0, True), ("shuffled_reward", 4.9, True), ("random_median", -0.5, True)]
    assert summary["halves"]["test"]["random"]["median_return_percent"] == -0.5
    learned = summary["learned_states"]
    assert [r["action"] for r in learned[:3]] == ["BUY", "BUY", "SELL"]
    assert (learned[0]["valence"], learned[0]["valence_w0"], learned[0]["valence_change"]) == (2.0, -2.0, 4.0)
    assert summary["rare_states"] == LABELS  # every fixture state has < 20 train trials
    assert summary["train_reward"]["count"] == TRAIN - 1
    assert summary["action_tables"]["trader-fx-zero_reward"] == ["SELL"] * 15
    assert "# L6 learning Trader result: POSITIVE" in (out / "results.md").read_text(encoding="utf-8")
    daily = (out / "equity-test-daily.csv").read_text(encoding="utf-8").splitlines()
    assert daily[0] == "time_utc,close,Learning fly" and len(daily) == 1 + 1 + 2  # first hour + two 23:00 rows


@pytest.mark.parametrize(("change", "failed"), [
    ({"frozen": 5.0}, "frozen_fly"),                      # a tie is not "higher"
    ({"zero": 6.0}, "zero_reward"),
    ({"shuffled": [1.0, -2.0, 7.0, 0.0, 3.0]}, "shuffled_reward"),
    ({"random": [float(x) for x in range(0, 20)]}, "random_median"),  # median 9.5
])
def test_analysis_reports_negative_when_any_control_is_not_beaten(tmp_path, change, failed):
    path, runs = _fixture(tmp_path, POSITIVE | change)
    summary = analysis.analyse(path, runs)
    assert summary["verdict"] == "NEGATIVE"
    assert [c["id"] for c in summary["criteria"] if not c["met"]] == [failed]


def test_buy_and_hold_is_reported_but_not_required(tmp_path):
    path, runs = _fixture(tmp_path, POSITIVE | {"buy_and_hold": 50.0})
    summary = analysis.analyse(path, runs)
    assert summary["verdict"] == "POSITIVE"
    assert summary["halves"]["test"]["strategies"]["buy_and_hold"]["return_percent"] == 50.0


def test_analysis_refuses_runs_of_another_protocol_unfrozen_tests_and_inconsistent_tables(tmp_path):
    path, runs = _fixture(tmp_path, POSITIVE)
    learning = runs / "trader-fx-learning" / "trader.json"
    original = json.loads(learning.read_text(encoding="utf-8"))

    for mutation, message in [
        (lambda i: i | {"protocol_sha256": "0" * 64}, "was run with protocol"),
        (lambda i: i | {"weights_frozen_in_test": False}, "changed in the test half"),
        (lambda i: i | {"reward_weight_violations": 2}, "broke"),
        (lambda i: i | {"rewards_sha256": "x"}, "differ from the pre-registered schedule"),
        (lambda i: i | {"completed": False}, "not a completed official run"),
        (lambda i: i | {"state_table": [r | {"action": "HOLD"} for r in i["state_table"]]}, "disagrees with its raw trial"),
    ]:
        learning.write_text(json.dumps(mutation(copy.deepcopy(original))), encoding="utf-8")
        with pytest.raises(analysis.AnalysisError, match=message):
            analysis.analyse(path, runs)
    learning.write_text(json.dumps(original), encoding="utf-8")

    zero = runs / "trader-fx-zero_reward" / "trader.json"
    zero.write_text(json.dumps(json.loads(zero.read_text(encoding="utf-8")) | {"final_weights_sha256": "w9"}), encoding="utf-8")
    with pytest.raises(analysis.AnalysisError, match="not w0"):
        analysis.analyse(path, runs)
