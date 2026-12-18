"""Pre-registered L5 Conditioning protocol (task 0011, learning spec section 9.2).

Writes modules/learning/experiments/conditioning-v1/protocol.json: every parameter, the seeded draws (odour pair,
training order, shuffled-reward trials, perturbation seed) materialised per seed with numpy.random.default_rng(seed),
the metric, the controls, the statistics and the pass criteria. The .NET runner reads the draws from the file; this
script and tests/python/test_conditioning_protocol.py check that the file equals a fresh generation.

Usage:
    python scripts/conditioning_protocol.py --write   # (re)generate; only before the protocol is committed
    python scripts/conditioning_protocol.py --check   # exit 1 when the committed file differs from a fresh generation
"""

from __future__ import annotations

import argparse
import hashlib
import json
import sys
from pathlib import Path

import numpy as np

ROOT = Path(__file__).resolve().parents[1]
PROTOCOL_PATH = ROOT / "modules" / "learning" / "experiments" / "conditioning-v1" / "protocol.json"
CALIBRATION_PATH = ROOT / "modules" / "learning" / "config" / "mb-calibration-v1.json"
READOUT_PATH = ROOT / "modules" / "learning" / "config" / "learning-client-v1.json"
PLASTICITY_PATH = ROOT / "brain" / "configs" / "plasticity-v1.default.json"

OFFICIAL_SEEDS = list(range(1, 13))
SMOKE_SEEDS = [1001, 1002]
TRAINING_PER_ODOUR = 10
SMOKE_TRAINING_PER_ODOUR = 3
CONDITIONS = ["learning", "shuffled_reward", "zero_reward", "plasticity_off", "random_perturbation"]
CONTROLS = CONDITIONS[1:]


def _sha256(path: Path) -> str:
    return hashlib.sha256(path.read_bytes()).hexdigest()


def _relative(path: Path) -> str:
    return path.relative_to(ROOT).as_posix()


def draw(seed: int, odour_ids: list[str], jaccard: dict[tuple[str, str], float], per_odour: int) -> dict:
    """The seeded draws of one seed. Order of calls is part of the protocol: pair, training order, shuffled trials,
    perturbation seed, all from one numpy.random.default_rng(seed)."""
    rng = np.random.default_rng(seed)
    a_index, b_index = (int(i) for i in rng.choice(len(odour_ids), size=2, replace=False))
    order = rng.permutation(np.array(["A"] * per_odour + ["B"] * per_odour))
    shuffled = np.sort(rng.choice(2 * per_odour, size=per_odour, replace=False))
    perturbation_seed = int(rng.integers(1, 2**31 - 1))
    a, b = odour_ids[a_index], odour_ids[b_index]
    return {
        "seed": seed,
        "odour_a": a,
        "odour_b": b,
        "kc_jaccard": jaccard[(a, b)],
        "training_order": "".join(str(x) for x in order),
        "shuffled_rewarded_trials": [int(i) for i in shuffled],
        "perturbation_seed": perturbation_seed,
    }


def build() -> dict:
    calibration = json.loads(CALIBRATION_PATH.read_text(encoding="utf-8"))
    odours = sorted(calibration["odours"], key=lambda o: o["rank"])
    odour_ids = [o["odour_id"] for o in odours]
    ids = calibration["overlap"]["odour_ids"]
    matrix = calibration["overlap"]["jaccard"]
    jaccard = {(ids[i], ids[j]): float(matrix[i][j]) for i in range(len(ids)) for j in range(len(ids))}
    readout = json.loads(READOUT_PATH.read_text(encoding="utf-8"))["readout"]
    plasticity = json.loads(PLASTICITY_PATH.read_text(encoding="utf-8"))
    selected = calibration["selected"]
    return {
        "format": "flybrain-conditioning-protocol",
        "version": 1,
        "id": "conditioning-v1",
        "status": "pre-registered before the first real run; protocol, metric and pass criteria must not change afterwards",
        "spec": "docs/project/tasks/0011_VIEWER-AND-LEARNING/learning-spec.md section 9.2; owner decisions 6, 9, 10, 14, 15",
        "generator": "scripts/conditioning_protocol.py",
        "inputs": {
            "calibration": {"path": _relative(CALIBRATION_PATH), "sha256": _sha256(CALIBRATION_PATH), "domain_fingerprint": calibration["domain"]["fingerprint"]},
            "readout_config": {"path": _relative(READOUT_PATH), "sha256": _sha256(READOUT_PATH)},
            "plasticity_config": {"path": _relative(PLASTICITY_PATH), "sha256": _sha256(PLASTICITY_PATH), "rule": plasticity["rule"]},
        },
        "readout": {
            "mixed_compartments": readout["mixed_compartments"]["value"],
            "spike_weight_mV": readout["spike_weight_mV"]["value"],
            "groups": "avoid = MBONs of PAM-labelled compartments, approach = MBONs of PPL1-labelled compartments, mixed unused (decisions 6 and 15)",
            "valence": "V = score(approach) - score(avoid); MBON response = membrane change since the trial start + spike_weight x spikes; group score = mean over the group",
        },
        "trial": {
            "steps": [
                "reset (weights kept; membrane, current, refractory and eligibility cleared)",
                "drive every PN root of the odour at its calibrated amplitude for drive_steps",
                "settle without input for settle_steps",
                "one readout of all 96 MBONs; V over the trial (drive + settle)",
                "reward call if the condition gives one",
            ],
            "drive_steps": selected["drive_steps"],
            "settle_steps": selected["settle_steps"],
            "amplitude_mV_per_ms": selected["amplitude_mV_per_ms"],
        },
        "phases": {
            "pre_test": ["A", "B"],
            "training": {"trials": 2 * TRAINING_PER_ODOUR, "a_trials": TRAINING_PER_ODOUR, "b_trials": TRAINING_PER_ODOUR, "order": "seeded, per seed below"},
            "post_test": ["A", "B"],
            "test_rewards": "none (no reward call in pre-test and post-test)",
        },
        "selection_rule": {
            "rng": "numpy.random.default_rng(seed), calls in this order: choice(16, size=2, replace=False) -> (A, B); "
                   "permutation of 10 'A' + 10 'B' -> training order; sort(choice(20, size=10, replace=False)) -> shuffled-reward trials; "
                   "integers(1, 2**31 - 1) -> perturbation seed",
            "odours": "the 16 calibrated odours of the calibration file in rank order (all 16, including the Trader's spare; decision 14)",
            "low_overlap": "every pair of the 16 calibrated odours meets the calibration overlap limits (KC Jaccard max 0.40, mean <= 0.20; spec 9.1), "
                           "so the spec draws A and B without a further filter; the pair's KC Jaccard is recorded per seed",
        },
        "conditions": [
            {"id": "learning", "session": "plastic", "training_rewards": "r = +1 after every A trial, r = 0 after every B trial"},
            {"id": "shuffled_reward", "session": "plastic", "training_rewards": "r = +1 after the 10 training trials listed in shuffled_rewarded_trials (A or B), r = 0 after the others"},
            {"id": "zero_reward", "session": "plastic", "training_rewards": "r = 0 after every training trial"},
            {"id": "plasticity_off", "session": "frozen (plasticity off)", "training_rewards": "none (a frozen session has no reward call)"},
            {
                "id": "random_perturbation", "session": "plastic", "training_rewards": "no training trials",
                "perturbation": "after the pre-test, import weights in which random KC->MBON pairs are depressed until sum(w0 - w) equals the learning run's "
                                "sum(w0 - w) for the same seed, then the post-test. Generator: SplitMix64(perturbation_seed). Pairs: every pair with w0 > 0 in a "
                                "Fisher-Yates order. Fractions: the learning run's per-pair depressions 1 - w/w0 (pairs with w < w0), in a Fisher-Yates order from the "
                                "same generator. Walk the pairs in order; pair k is depressed by fraction[k mod n] x w0 until the running sum reaches the target; the "
                                "last pair takes the remainder. Weights stay within [0, w0] (float32).",
            },
        ],
        "metric": {
            "name": "discrimination index",
            "formula": "DI = [V_post(A) - V_pre(A)] - [V_post(B) - V_pre(B)]",
            "units": "score units (mV-equivalent)",
            "normalised": "DI / (|V_pre(A)| + |V_pre(B)| + 1e-9), reported only",
            "also_reported": "post - pre changes of score(approach) and score(avoid) for A and B per condition (decision 15: reported, not corrected)",
        },
        "statistics": {
            "test": "scipy.stats.wilcoxon(DI_learning - DI_control, alternative='greater', method='exact', zero_method='wilcox'), paired by seed, one test per control",
            "controls": CONTROLS,
            "correction": "Holm over the 4 controls",
            "alpha": 0.01,
        },
        "pass_criteria": [
            {"id": "holm", "rule": "Holm-adjusted p < 0.01 for all four controls"},
            {"id": "median", "rule": "median DI_learning > 0"},
            {"id": "seeds_positive", "rule": "at least 10 of 12 seeds have DI_learning > 0"},
            {"id": "sanity", "rule": "zero_reward and plasticity_off leave the weights bit-identical and their DI is exactly 0 (spec 9.2 criterion 3)"},
        ],
        "result_rule": "all criteria met = PASS; anything else = FAIL, reported as a negative result (spec 9.2, section 10)",
        "execution": {
            "runner": "dotnet run --project src/Learning.Experiments -- conditioning --protocol modules/learning/experiments/conditioning-v1/protocol.json",
            "sessions": "one brain session at a time, a new session per seed and condition; max_plastic_sessions unchanged (decision 15)",
            "raw_runs": "data/learning/conditioning/<id>-s<seed, 2 digits>-<condition>/ (metadata.json, weights.json, trials.jsonl, conditioning.json; git-ignored)",
            "analysis": "python scripts/analyze_conditioning.py -> summary.json and results.md next to this file",
            "runs_once": "the full protocol runs once; a failure is reported, not rerun with changed parameters",
        },
        "condition_order": CONDITIONS,
        "seeds": [draw(seed, odour_ids, jaccard, TRAINING_PER_ODOUR) for seed in OFFICIAL_SEEDS],
        "smoke_test": {
            "note": "Gate smoke test of the runner on pilot seeds (spec 9.2: pilot runs use seeds 1001+); not the official result",
            "conditions": ["learning", "zero_reward"],
            "training_trials": 2 * SMOKE_TRAINING_PER_ODOUR,
            "seeds": [draw(seed, odour_ids, jaccard, SMOKE_TRAINING_PER_ODOUR) for seed in SMOKE_SEEDS],
        },
    }


def render(protocol: dict) -> str:
    return json.dumps(protocol, indent=2, ensure_ascii=False) + "\n"


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    group = parser.add_mutually_exclusive_group(required=True)
    group.add_argument("--write", action="store_true")
    group.add_argument("--check", action="store_true")
    args = parser.parse_args(argv)
    text = render(build())
    if args.write:
        PROTOCOL_PATH.parent.mkdir(parents=True, exist_ok=True)
        PROTOCOL_PATH.write_text(text, encoding="utf-8", newline="\n")
        print(f"wrote {_relative(PROTOCOL_PATH)} sha256 {hashlib.sha256(text.encode('utf-8')).hexdigest()}")
        return 0
    current = PROTOCOL_PATH.read_text(encoding="utf-8") if PROTOCOL_PATH.exists() else ""
    if current != text:
        print(f"{_relative(PROTOCOL_PATH)} differs from a fresh generation", file=sys.stderr)
        return 1
    print(f"{_relative(PROTOCOL_PATH)} matches; sha256 {hashlib.sha256(PROTOCOL_PATH.read_bytes()).hexdigest()}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
