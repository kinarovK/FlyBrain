"""Analysis of the L5 Conditioning experiment (task 0011, learning spec 9.2, pre-registered protocol.json).

Reads the raw runs written by the .NET runner (data/learning/conditioning/<protocol>-s<seed>-<condition>/: metadata.json,
trials.jsonl, conditioning.json), computes the discrimination index per seed and condition, runs the pre-registered
one-sided exact Wilcoxon signed-rank tests of DI(learning) against each control with Holm correction, checks every pass
criterion, and writes summary.json and results.md next to the protocol.

Usage:
    python scripts/analyze_conditioning.py [--protocol PATH] [--runs DIR] [--out DIR]
"""

from __future__ import annotations

import argparse
import hashlib
import json
import statistics
import sys
from pathlib import Path

import numpy as np
import scipy
from scipy.stats import wilcoxon

ROOT = Path(__file__).resolve().parents[1]
DEFAULT_PROTOCOL = ROOT / "modules" / "learning" / "experiments" / "conditioning-v1" / "protocol.json"
DEFAULT_RUNS = ROOT / "data" / "learning" / "conditioning"
CONDITIONS = ["learning", "shuffled_reward", "zero_reward", "plasticity_off", "random_perturbation"]
CONTROLS = CONDITIONS[1:]


class AnalysisError(Exception):
    pass


def run_id(protocol_id: str, seed: int, condition: str) -> str:
    return f"{protocol_id}-s{seed:02d}-{condition}"


def read_run(directory: Path, protocol_sha256: str, seed: int, condition: str) -> dict:
    """One run's records, info and metadata; refuses incomplete runs and runs of another protocol."""
    info_path = directory / "conditioning.json"
    if not info_path.exists():
        raise AnalysisError(f"missing run {directory.name}")
    info = json.loads(info_path.read_text(encoding="utf-8"))
    metadata = json.loads((directory / "metadata.json").read_text(encoding="utf-8"))
    if info.get("protocol_sha256") != protocol_sha256:
        raise AnalysisError(f"{directory.name} was run with protocol {info.get('protocol_sha256')}, not {protocol_sha256}")
    if info.get("seed") != seed or info.get("condition") != condition:
        raise AnalysisError(f"{directory.name} holds seed {info.get('seed')} {info.get('condition')}")
    if not info.get("completed"):
        raise AnalysisError(f"{directory.name} is not complete")
    lines = [line for line in (directory / "trials.jsonl").read_text(encoding="utf-8").splitlines() if line]
    trials = [json.loads(line) for line in lines[: metadata["trial_count"]]]
    if len(trials) != info["trial_count"]:
        raise AnalysisError(f"{directory.name} has {len(trials)} trials, expected {info['trial_count']}")
    return {"info": info, "metadata": metadata, "trials": trials}


def outcome(trials: list[dict], odour_a: str, odour_b: str) -> dict:
    def find(phase: str, odour: str) -> dict:
        matches = [t for t in trials if t.get("phase") == phase and t["odour_id"] == odour]
        if not matches:
            raise AnalysisError(f"no {phase} trial of {odour}")
        return matches[-1]

    pre_a, pre_b, post_a, post_b = find("pre", odour_a), find("pre", odour_b), find("post", odour_a), find("post", odour_b)
    di = (post_a["valence"] - pre_a["valence"]) - (post_b["valence"] - pre_b["valence"])
    return {
        "v_pre_a": pre_a["valence"], "v_post_a": post_a["valence"], "v_pre_b": pre_b["valence"], "v_post_b": post_b["valence"],
        "di": di,
        "di_normalised": di / (abs(pre_a["valence"]) + abs(pre_b["valence"]) + 1e-9),
        "d_approach_a": post_a["approach"] - pre_a["approach"], "d_avoid_a": post_a["avoid"] - pre_a["avoid"],
        "d_approach_b": post_b["approach"] - pre_b["approach"], "d_avoid_b": post_b["avoid"] - pre_b["avoid"],
    }


def holm(p_values: list[float]) -> list[float]:
    """Holm step-down adjusted p values (same order as the input)."""
    m = len(p_values)
    order = sorted(range(m), key=lambda i: p_values[i])
    adjusted = [0.0] * m
    running = 0.0
    for rank, index in enumerate(order):
        running = max(running, min(1.0, (m - rank) * p_values[index]))
        adjusted[index] = running
    return adjusted


def signed_rank(differences: list[float]) -> dict:
    """One-sided exact Wilcoxon signed-rank test (alternative 'greater', zeros dropped as pre-registered)."""
    nonzero = sum(1 for d in differences if d != 0)
    if nonzero == 0:
        return {"n": len(differences), "n_nonzero": 0, "statistic": None, "p": 1.0}
    result = wilcoxon(np.asarray(differences, dtype=float), alternative="greater", method="exact", zero_method="wilcox")
    return {"n": len(differences), "n_nonzero": nonzero, "statistic": float(result.statistic), "p": float(result.pvalue)}


def analyse(protocol_path: Path, runs_dir: Path) -> dict:
    protocol_bytes = protocol_path.read_bytes()
    protocol_sha = hashlib.sha256(protocol_bytes).hexdigest()
    protocol = json.loads(protocol_bytes)
    alpha = protocol["statistics"]["alpha"]
    seeds = protocol["seeds"]
    per_seed = []
    runs = []
    for plan in seeds:
        seed = plan["seed"]
        row = {"seed": seed, "odour_a": plan["odour_a"], "odour_b": plan["odour_b"], "kc_jaccard": plan["kc_jaccard"], "conditions": {}}
        for condition in CONDITIONS:
            rid = run_id(protocol["id"], seed, condition)
            run = read_run(runs_dir / rid, protocol_sha, seed, condition)
            info, metadata = run["info"], run["metadata"]
            if (info["odour_a"], info["odour_b"], info["training_order"]) != (plan["odour_a"], plan["odour_b"], plan["training_order"]):
                raise AnalysisError(f"{rid} used other odours or another training order than the protocol")
            values = outcome(run["trials"], plan["odour_a"], plan["odour_b"])
            values["weights_bit_identical"] = info.get("weights_bit_identical")
            values["reward_calls"] = info.get("reward_calls")
            values["plastic"] = info.get("plastic")
            row["conditions"][condition] = values
            runs.append({
                "run_id": rid, "seed": seed, "condition": condition, "plastic": info.get("plastic"),
                "domain_fingerprint": metadata["domain_fingerprint"], "calibration_fingerprint": metadata["calibration_fingerprint"],
                "rule": metadata["rule"], "plasticity_config_sha256": metadata["plasticity_config_sha256"], "mixed_compartments": metadata["mixed_compartments"],
                "initial_weights_sha256": info.get("initial_weights_sha256"), "final_weights_sha256": info.get("final_weights_sha256"),
                "perturbation": info.get("perturbation"),
                "started_utc": info.get("started_utc"), "completed_utc": info.get("completed_utc"),
                "active_seconds": info.get("active_seconds"), "engine_seconds": info.get("engine_seconds"),
            })
        per_seed.append(row)

    di = {c: [row["conditions"][c]["di"] for row in per_seed] for c in CONDITIONS}
    tests = {}
    for control in CONTROLS:
        tests[control] = signed_rank([a - b for a, b in zip(di["learning"], di[control])])
    adjusted = holm([tests[c]["p"] for c in CONTROLS])
    for control, p_adj in zip(CONTROLS, adjusted):
        tests[control]["p_holm"] = p_adj

    median_learning = statistics.median(di["learning"])
    positive = sum(1 for value in di["learning"] if value > 0)
    required_positive = 10 if len(seeds) == 12 else int(np.ceil(10 / 12 * len(seeds)))
    sanity_rows = []
    for row in per_seed:
        zero, off = row["conditions"]["zero_reward"], row["conditions"]["plasticity_off"]
        sanity_rows.append(zero["weights_bit_identical"] is True and zero["di"] == 0.0 and off["di"] == 0.0 and off["plastic"] is False and off["reward_calls"] == 0)
    criteria = [
        {"id": "holm", "rule": "Holm-adjusted p < 0.01 for all four controls", "value": {c: tests[c]["p_holm"] for c in CONTROLS},
         "passed": all(tests[c]["p_holm"] < alpha for c in CONTROLS)},
        {"id": "median", "rule": "median DI_learning > 0", "value": median_learning, "passed": median_learning > 0},
        {"id": "seeds_positive", "rule": f"at least {required_positive} of {len(seeds)} seeds have DI_learning > 0", "value": positive, "passed": positive >= required_positive},
        {"id": "sanity", "rule": "zero_reward and plasticity_off leave the weights bit-identical and their DI is exactly 0", "value": sum(sanity_rows),
         "passed": all(sanity_rows)},
    ]

    def med(condition: str, key: str) -> float:
        return statistics.median(row["conditions"][condition][key] for row in per_seed)

    medians = {c: {"di": med(c, "di"), "di_normalised": med(c, "di_normalised"), "seeds_positive": sum(1 for v in di[c] if v > 0)} for c in CONDITIONS}
    group_changes = {c: {key: med(c, key) for key in ("d_approach_a", "d_avoid_a", "d_approach_b", "d_avoid_b")} for c in CONDITIONS}
    active = sum(r["active_seconds"] or 0 for r in runs)
    passed = all(c["passed"] for c in criteria)
    return {
        "format": "flybrain-conditioning-summary",
        "version": 1,
        "protocol": {"id": protocol["id"], "path": protocol_path.relative_to(ROOT).as_posix() if protocol_path.is_relative_to(ROOT) else str(protocol_path), "sha256": protocol_sha},
        "result": "PASS" if passed else "FAIL",
        "criteria": criteria,
        "statistics": {"test": protocol["statistics"].get("test"), "alpha": alpha, "controls": tests},
        "medians": medians,
        "group_changes_median": group_changes,
        "group_changes_note": "post - pre of score(approach) and score(avoid); reported as measured, not corrected (decision 15)",
        "per_seed": per_seed,
        "runs": runs,
        "timings": {"active_seconds_total": active, "engine_seconds_total": sum(r["engine_seconds"] or 0 for r in runs),
                    "first_started_utc": min(r["started_utc"] for r in runs), "last_completed_utc": max(r["completed_utc"] for r in runs)},
        "software": {"scipy": scipy.__version__, "numpy": np.__version__, "analysis": "scripts/analyze_conditioning.py"},
    }


def _fmt(value: float) -> str:
    return f"{value:+.3f}"


def _p(value: float) -> str:
    return f"{value:.6f}" if value >= 1e-4 else f"{value:.2e}"


def render_results(summary: dict) -> str:
    names = {"learning": "Learning", "shuffled_reward": "Shuffled reward", "zero_reward": "Zero reward", "plasticity_off": "Plasticity off", "random_perturbation": "Random perturbation"}
    lines = [
        f"# L5 Conditioning result: {summary['result']}",
        "",
        f"Protocol `{summary['protocol']['path']}` (sha256 `{summary['protocol']['sha256']}`), {len(summary['per_seed'])} seeds, "
        f"analysis `scripts/analyze_conditioning.py` (scipy {summary['software']['scipy']}). Raw runs stay local in `data/learning/conditioning/`.",
        "",
        "## Pass criteria",
        "",
        "| Criterion | Value | Met |",
        "|---|---|---|",
    ]
    for criterion in summary["criteria"]:
        value = criterion["value"]
        shown = ", ".join(f"{names[k]} {_p(v)}" for k, v in value.items()) if isinstance(value, dict) else (_fmt(value) if isinstance(value, float) else str(value))
        lines.append(f"| {criterion['rule']} | {shown} | {'yes' if criterion['passed'] else 'no'} |")
    lines += ["", "## DI per condition (median over seeds)", "", "| Condition | Median DI | Median normalised DI | Seeds DI > 0 | p raw | p Holm |", "|---|---|---|---|---|---|"]
    for condition, values in summary["medians"].items():
        test = summary["statistics"]["controls"].get(condition)
        p_raw = _p(test["p"]) if test else "-"
        p_holm = _p(test["p_holm"]) if test else "-"
        lines.append(f"| {names[condition]} | {_fmt(values['di'])} | {_fmt(values['di_normalised'])} | {values['seeds_positive']} | {p_raw} | {p_holm} |")
    lines += ["", "## Approach and avoid group changes (median post - pre)", "",
              "Reported as measured, not corrected (decision 15).", "",
              "| Condition | approach(A) | avoid(A) | approach(B) | avoid(B) |", "|---|---|---|---|---|"]
    for condition, values in summary["group_changes_median"].items():
        lines.append(f"| {names[condition]} | {_fmt(values['d_approach_a'])} | {_fmt(values['d_avoid_a'])} | {_fmt(values['d_approach_b'])} | {_fmt(values['d_avoid_b'])} |")
    lines += ["", "## DI per seed", "", "| Seed | A | B | Learning | Shuffled | Zero | Off | Perturbation |", "|---|---|---|---|---|---|---|---|"]
    for row in summary["per_seed"]:
        c = row["conditions"]
        lines.append(f"| {row['seed']} | {row['odour_a']} | {row['odour_b']} | " + " | ".join(_fmt(c[k]["di"]) for k in CONDITIONS) + " |")
    timings = summary["timings"]
    lines += ["", f"Runtime: {timings['active_seconds_total'] / 60:.1f} min of run steps ({timings['first_started_utc']} to {timings['last_completed_utc']}).", ""]
    return "\n".join(lines)


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--protocol", type=Path, default=DEFAULT_PROTOCOL)
    parser.add_argument("--runs", type=Path, default=DEFAULT_RUNS)
    parser.add_argument("--out", type=Path, default=None, help="output directory (default: the protocol's directory)")
    args = parser.parse_args(argv)
    try:
        summary = analyse(args.protocol.resolve(), args.runs.resolve())
    except AnalysisError as error:
        print(f"analysis refused: {error}", file=sys.stderr)
        return 2
    out = args.out or args.protocol.resolve().parent
    out.mkdir(parents=True, exist_ok=True)
    (out / "summary.json").write_text(json.dumps(summary, indent=2) + "\n", encoding="utf-8", newline="\n")
    (out / "results.md").write_text(render_results(summary), encoding="utf-8", newline="\n")
    print(f"{summary['result']}: median DI(learning) {summary['medians']['learning']['di']:+.3f}, "
          + ", ".join(f"{c} p_holm {summary['statistics']['controls'][c]['p_holm']:.2e}" for c in CONTROLS))
    return 0


if __name__ == "__main__":
    sys.exit(main())
