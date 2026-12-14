"""Analysis of the L6 learning Trader (task 0011, learning spec 9.3, pre-registered protocol.json).

Reads the raw runs written by the .NET runner (data/learning/trader/<protocol>-<condition>[-s<seed>]/: trader.json,
metadata.json, trials.jsonl) and the backtests it wrote (data/learning/trader/<protocol>-backtests/backtests.json and
equity-test.csv), checks the runs (protocol hash, completion, frozen test half, reward/weight rule), recomputes every
fly's test-state action table from its raw trials, applies the four pre-registered criteria to the test-half net
returns, and writes summary.json, results.md and equity-test-daily.csv next to the protocol.

Usage:
    python scripts/analyze_trader_learning.py [--protocol PATH] [--runs DIR] [--out DIR]
"""

from __future__ import annotations

import argparse
import csv
import hashlib
import json
import statistics
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
DEFAULT_PROTOCOL = ROOT / "modules" / "learning" / "experiments" / "trader-v1" / "protocol.json"
DEFAULT_RUNS = ROOT / "data" / "learning" / "trader"
STATES = 15
RARE_THRESHOLD = 20


class AnalysisError(Exception):
    pass


def jobs(protocol: dict) -> list[tuple[str, int | None]]:
    """(condition, seed) in the runner's order: learning, shuffled 1-5, zero reward, frozen fly."""
    shuffled = [("shuffled_reward", s["seed"]) for s in protocol["conditions"]["shuffled_reward"]["seeds"]]
    return [("learning", None), *shuffled, ("zero_reward", None), ("frozen_fly", None)]


def run_id(protocol_id: str, condition: str, seed: int | None) -> str:
    return f"{protocol_id}-shuffled_reward-s{seed}" if condition == "shuffled_reward" else f"{protocol_id}-{condition}"


def decide(approach: float, avoid: float, dead_zone: float) -> str:
    """Spec section 7: BUY if V > delta, SELL if V < -delta, else HOLD; delta = dead_zone x (|approach| + |avoid|)."""
    v = approach - avoid
    delta = dead_zone * (abs(approach) + abs(avoid))
    return "BUY" if v > delta else "SELL" if v < -delta else "HOLD"


def read_run(directory: Path, protocol: dict, protocol_sha: str, condition: str, seed: int | None) -> dict:
    info_path = directory / "trader.json"
    if not info_path.exists():
        raise AnalysisError(f"missing run {directory.name}")
    info = json.loads(info_path.read_text(encoding="utf-8"))
    if info.get("protocol_sha256") != protocol_sha:
        raise AnalysisError(f"{directory.name} was run with protocol {info.get('protocol_sha256')}, not {protocol_sha}")
    if info.get("condition") != condition or info.get("seed") != seed:
        raise AnalysisError(f"{directory.name} holds {info.get('condition')} seed {info.get('seed')}")
    if not info.get("completed") or not info.get("official"):
        raise AnalysisError(f"{directory.name} is not a completed official run")
    if condition == "frozen_fly":
        return {"info": info, "trials": []}

    metadata = json.loads((directory / "metadata.json").read_text(encoding="utf-8"))
    lines = [line for line in (directory / "trials.jsonl").read_text(encoding="utf-8").splitlines() if line]
    trials = [json.loads(line) for line in lines[: metadata["trial_count"]]]
    train = protocol["schedule"]["train_trials"] if condition in ("learning", "shuffled_reward") else 0
    if info["train_trials"] != train or len(trials) != train + STATES:
        raise AnalysisError(f"{directory.name} has {len(trials)} trials ({info['train_trials']} train), expected {train} + {STATES}")
    if info.get("weights_frozen_in_test") is not True:
        raise AnalysisError(f"{directory.name}: the weights changed in the test half")
    if info.get("reward_weight_violations", 0) != 0:
        raise AnalysisError(f"{directory.name}: {info['reward_weight_violations']} reward calls broke 'weights change exactly when r != 0'")
    if condition == "zero_reward" and info.get("final_weights_sha256") != info.get("initial_weights_sha256"):
        raise AnalysisError(f"{directory.name}: the zero-reward fly's weights are not w0")
    if condition in ("learning", "shuffled_reward"):
        if info.get("reward_calls") != protocol["schedule"]["rewarded_trials"]:
            raise AnalysisError(f"{directory.name}: {info.get('reward_calls')} reward calls, expected {protocol['schedule']['rewarded_trials']}")
        if [t["phase"] for t in trials[:train]] != ["train"] * train:
            raise AnalysisError(f"{directory.name}: the train trials are not marked train")
    if condition == "learning" and info.get("rewards_sha256") != protocol["schedule"]["train_schedule_sha256"]:
        raise AnalysisError(f"{directory.name}: the learning rewards differ from the pre-registered schedule")
    if condition == "shuffled_reward":
        expected = {s["seed"]: s["rewards_sha256"] for s in protocol["conditions"]["shuffled_reward"]["seeds"]}[seed]
        if info.get("rewards_sha256") != expected:
            raise AnalysisError(f"{directory.name}: the shuffled rewards differ from the pre-registered permutation")
    return {"info": info, "trials": trials}


def state_table(run: dict, protocol: dict) -> list[dict]:
    """The fly's test-state table recomputed from its raw test trials; checked against trader.json."""
    states = protocol["tokens"]["states"]
    dead_zone = protocol["action_rule"]["dead_zone_fraction"]
    train = run["info"]["train_trials"]
    table = []
    for index, state in enumerate(states):
        trial = run["trials"][train + index]
        if trial["phase"] != "test" or trial["odour_id"] != state["odour_id"] or trial.get("reward") is not None:
            raise AnalysisError(f"{run['info']['run_id']}: test trial {index} is not state {state['label']} without reward")
        row = {
            "state_index": index, "label": state["label"], "odour_id": state["odour_id"],
            "approach": trial["approach"], "avoid": trial["avoid"], "valence": trial["valence"],
            "delta": dead_zone * (abs(trial["approach"]) + abs(trial["avoid"])),
            "action": decide(trial["approach"], trial["avoid"], dead_zone),
        }
        stored = run["info"]["state_table"][index]
        if stored["action"] != row["action"] or abs(stored["valence"] - row["valence"]) > 1e-9:
            raise AnalysisError(f"{run['info']['run_id']}: trader.json state {index} disagrees with its raw trial")
        table.append(row)
    return table


def analyse(protocol_path: Path, runs_dir: Path) -> dict:
    protocol_bytes = protocol_path.read_bytes()
    protocol_sha = hashlib.sha256(protocol_bytes).hexdigest()
    protocol = json.loads(protocol_bytes)
    if protocol.get("format") != "flybrain-trader-learning-protocol" or protocol.get("version") != 1:
        raise AnalysisError(f"{protocol_path} is not a flybrain-trader-learning-protocol v1 file")
    pid = protocol["id"]

    runs = {}
    for condition, seed in jobs(protocol):
        rid = run_id(pid, condition, seed)
        runs[rid] = read_run(runs_dir / rid, protocol, protocol_sha, condition, seed) | {"condition": condition, "seed": seed}

    backtests_dir = runs_dir / f"{pid}-backtests"
    backtests = json.loads((backtests_dir / "backtests.json").read_text(encoding="utf-8"))
    if backtests.get("protocol_sha256") != protocol_sha:
        raise AnalysisError("backtests.json belongs to another protocol")
    results = backtests["results"]
    if backtests["test_hours"] != protocol["schedule"]["test_hours"] or backtests["train_hours"] != protocol["schedule"]["train_trials"]:
        raise AnalysisError("backtests.json covers other hours than the protocol")

    def one(half: str, condition: str, seed: int | None = None) -> dict:
        found = [r for r in results if r["half"] == half and r["condition"] == condition and r.get("seed") == seed]
        if len(found) != 1:
            raise AnalysisError(f"backtests.json has {len(found)} {half} results for {condition} seed {seed}")
        return found[0]

    def metrics(r: dict) -> dict:
        return {k: r[k] for k in ("strategy", "return_percent", "max_drawdown_percent", "trades", "hourly_sharpe", "final_equity", "buy_signals", "sell_signals", "hold_signals")}

    random_seeds = protocol["conditions"]["random"]["seeds"]
    shuffled_seeds = [s["seed"] for s in protocol["conditions"]["shuffled_reward"]["seeds"]]
    halves = {}
    for half in ("train", "test"):
        rows = {
            "learning": metrics(one(half, "learning")),
            **{f"shuffled_reward_s{s}": metrics(one(half, "shuffled_reward", s)) for s in shuffled_seeds},
            "zero_reward": metrics(one(half, "zero_reward")),
            "frozen_fly": metrics(one(half, "frozen_fly")),
            "buy_and_hold": metrics(one(half, "buy_and_hold")),
            "momentum_24h": metrics(one(half, "momentum_24h")),
            "momentum_trend_token": metrics(one(half, "momentum_trend_token")),
        }
        random_returns = [one(half, "random", s)["return_percent"] for s in random_seeds]
        halves[half] = {
            "strategies": rows,
            "random": {
                "median_return_percent": statistics.median(random_returns),
                "min_return_percent": min(random_returns), "max_return_percent": max(random_returns),
                "median_max_drawdown_percent": statistics.median(one(half, "random", s)["max_drawdown_percent"] for s in random_seeds),
                "median_trades": statistics.median(one(half, "random", s)["trades"] for s in random_seeds),
                "returns_percent": dict(zip([str(s) for s in random_seeds], random_returns)),
            },
        }

    test = halves["test"]
    learning_return = test["strategies"]["learning"]["return_percent"]
    shuffled_returns = [test["strategies"][f"shuffled_reward_s{s}"]["return_percent"] for s in shuffled_seeds]
    criteria = [
        {"id": "frozen_fly", "learning": learning_return, "control": test["strategies"]["frozen_fly"]["return_percent"]},
        {"id": "zero_reward", "learning": learning_return, "control": test["strategies"]["zero_reward"]["return_percent"]},
        {"id": "shuffled_reward", "learning": learning_return, "control": max(shuffled_returns), "control_all": shuffled_returns},
        {"id": "random_median", "learning": learning_return, "control": test["random"]["median_return_percent"]},
    ]
    rules = {c["id"]: c["rule"] for c in protocol["pass_criteria"]}
    if [c["id"] for c in criteria] != list(rules):
        raise AnalysisError("the protocol's pass criteria are not the four of spec 9.3")
    for c in criteria:
        c["rule"] = rules[c["id"]]
        c["met"] = bool(c["learning"] > c["control"])
    verdict = "POSITIVE" if all(c["met"] for c in criteria) else "NEGATIVE"

    tables = {rid: state_table(run, protocol) for rid, run in runs.items() if run["condition"] != "frozen_fly"}
    counts = protocol["schedule"]["train_state_counts"]
    learning_id = run_id(pid, "learning", None)
    learned = []
    zero_table = tables[run_id(pid, "zero_reward", None)]
    for row, zero, count in zip(tables[learning_id], zero_table, counts):
        learned.append(row | {
            "train_trials": count, "rare": count < RARE_THRESHOLD,
            "valence_w0": zero["valence"], "valence_change": row["valence"] - zero["valence"], "action_w0": zero["action"],
            "test_hours": backtests["test_state_counts"][row["state_index"]],
        })

    train_rewards = [t["reward"] for t in runs[learning_id]["trials"] if t["phase"] == "train" and t.get("reward") is not None]
    reward_by_state = [[] for _ in range(STATES)]
    state_of_odour = {s["odour_id"]: s["state_index"] for s in protocol["tokens"]["states"]}
    for t in runs[learning_id]["trials"]:
        if t["phase"] == "train" and t.get("reward") is not None:
            reward_by_state[state_of_odour[t["odour_id"]]].append(t["reward"])
    for row in learned:
        rewards = reward_by_state[row["state_index"]]
        row["train_reward_sum"] = sum(rewards)
        row["train_reward_mean"] = sum(rewards) / len(rewards) if rewards else 0.0

    frozen = runs[run_id(pid, "frozen_fly", None)]["info"]
    fingerprints = []
    for rid, run in runs.items():
        info = run["info"]
        fingerprints.append({
            "run_id": rid, "condition": run["condition"], "seed": run["seed"], "instance": info.get("instance"),
            "trials": len(run["trials"]), "reward_calls": info.get("reward_calls", 0), "rewards_sha256": info.get("rewards_sha256"),
            "initial_weights_sha256": info.get("initial_weights_sha256"), "trained_weights_sha256": info.get("trained_weights_sha256"),
            "final_weights_sha256": info.get("final_weights_sha256"), "weights_frozen_in_test": info.get("weights_frozen_in_test"),
            "nonzero_rewards_changed_weights": info.get("nonzero_rewards_changed_weights", 0), "zero_rewards_kept_weights": info.get("zero_rewards_kept_weights", 0),
            "started_utc": info["started_utc"], "completed_utc": info["completed_utc"],
            "active_seconds": info.get("active_seconds", 0.0), "engine_seconds": info.get("engine_seconds", 0.0),
            "seconds_per_trial": info.get("active_seconds", 0.0) / len(run["trials"]) if run["trials"] else None,
        })
    starts = sorted(f["started_utc"] for f in fingerprints)
    ends = sorted(f["completed_utc"] for f in fingerprints)

    try:
        shown_path = protocol_path.resolve().relative_to(ROOT).as_posix()
    except ValueError:
        shown_path = protocol_path.name
    return {
        "format": "flybrain-trader-learning-summary",
        "version": 1,
        "protocol": {"id": pid, "path": shown_path, "sha256": protocol_sha},
        "analysis": {"script": "scripts/analyze_trader_learning.py", "python": sys.version.split()[0]},
        "verdict": verdict,
        "criteria": criteria,
        "split": {
            "train_first_hour": backtests["train_first_hour"], "train_hours": backtests["train_hours"],
            "test_first_hour": backtests["test_first_hour"], "test_hours": backtests["test_hours"],
        },
        "halves": halves,
        "learned_states": learned,
        "rare_states": [r["label"] for r in learned if r["rare"]],
        "train_reward": {
            "count": len(train_rewards), "mean": sum(train_rewards) / len(train_rewards) if train_rewards else 0.0,
            "positive": sum(r > 0 for r in train_rewards), "negative": sum(r < 0 for r in train_rewards), "zero": sum(r == 0 for r in train_rewards),
            "clipped": sum(abs(r) >= 1.0 for r in train_rewards),
        },
        "action_tables": {rid: [r["action"] for r in table] for rid, table in tables.items()},
        "frozen_fly_actions": {r["tokens"]: r["action"] for r in frozen["frozen_tokens"]},
        "runs": fingerprints,
        "timings": {
            "first_start_utc": starts[0], "last_completion_utc": ends[-1],
            "active_seconds_total": sum(f["active_seconds"] for f in fingerprints),
            "instances": sorted({f["instance"] for f in fingerprints if f["instance"]}),
        },
    }


def daily_equity(source: Path, target: Path) -> int:
    """Keeps the first row and every 23:00 UTC row of the hourly test-half equity (small enough to commit)."""
    with source.open(encoding="utf-8", newline="") as handle:
        rows = list(csv.reader(handle))
    kept = [rows[0], rows[1]] + [r for r in rows[2:] if r[0].endswith("T23:00:00Z")]
    if rows[-1] not in kept:
        kept.append(rows[-1])
    with target.open("w", encoding="utf-8", newline="\n") as handle:
        csv.writer(handle, lineterminator="\n").writerows(kept)
    return len(kept) - 1


def _pct(value: float) -> str:
    return f"{value:+.2f} %"


def render_results(summary: dict) -> str:
    test, train = summary["halves"]["test"], summary["halves"]["train"]
    labels = {
        "learning": "Learning fly", "zero_reward": "Zero-reward fly", "frozen_fly": "Frozen fly (existing Trader)",
        "buy_and_hold": "Buy & hold", "momentum_24h": "Momentum (24 h return)", "momentum_trend_token": "Momentum (trend token, reported only)",
    }
    order = ["learning", *[k for k in test["strategies"] if k.startswith("shuffled")], "zero_reward", "frozen_fly", "buy_and_hold", "momentum_24h", "momentum_trend_token"]
    lines = [
        f"# L6 learning Trader result: {summary['verdict']}",
        "",
        f"Protocol `{summary['protocol']['path']}` (sha256 `{summary['protocol']['sha256']}`), analysis `{summary['analysis']['script']}`. "
        f"Raw runs stay local in `data/learning/trader/`. Test half: {summary['split']['test_hours']} hours from {summary['split']['test_first_hour'][:10]}; "
        f"train half: {summary['split']['train_hours']} hours from {summary['split']['train_first_hour'][:16].replace('T', ' ')} UTC.",
        "",
        "## Pass criteria (test-half net return)",
        "",
        "| Criterion | Learning fly | Control | Met |",
        "|---|---|---|---|",
    ]
    for c in summary["criteria"]:
        control = _pct(c["control"]) + (f" (best of {', '.join(_pct(v) for v in c['control_all'])})" if "control_all" in c else "")
        lines.append(f"| {c['rule']} | {_pct(c['learning'])} | {control} | {'yes' if c['met'] else 'no'} |")
    lines += ["", "## Strategies and controls", "", "| Strategy | Test return | Test max DD | Test trades | Test hourly Sharpe | Train return | Train trades |", "|---|---|---|---|---|---|---|"]
    for key in order:
        t, r = test["strategies"][key], train["strategies"][key]
        name = labels[key] if key in labels else f"Shuffled-reward fly (seed {key.removeprefix('shuffled_reward_s')})"
        lines.append(f"| {name} | {_pct(t['return_percent'])} | {t['max_drawdown_percent']:.2f} % | {t['trades']} | {t['hourly_sharpe']:+.4f} | {_pct(r['return_percent'])} | {r['trades']} |")
    lines.append(f"| Random, median of 20 | {_pct(test['random']['median_return_percent'])} | {test['random']['median_max_drawdown_percent']:.2f} % | {test['random']['median_trades']:g} | - | {_pct(train['random']['median_return_percent'])} | {train['random']['median_trades']:g} |")
    lines += [
        "",
        "## Learned V and action per state (learning fly, frozen weights)",
        "",
        "| State | Odour | Train trials | Mean train reward | V at w0 | V learned | Change | Action at w0 | Learned action | Test hours |",
        "|---|---|---|---|---|---|---|---|---|---|",
    ]
    for r in summary["learned_states"]:
        rare = " (rare)" if r["rare"] else ""
        lines.append(f"| {r['label']} | {r['odour_id']} | {r['train_trials']}{rare} | {r['train_reward_mean']:+.3f} | {r['valence_w0']:+.3f} | {r['valence']:+.3f} | {r['valence_change']:+.3f} | {r['action_w0']} | {r['action']} | {r['test_hours']} |")
    rare = ", ".join(summary["rare_states"]) or "none"
    tr = summary["train_reward"]
    lines += [
        "",
        f"States with fewer than {RARE_THRESHOLD} train trials: {rare}. Train rewards: {tr['count']} ({tr['positive']} positive, {tr['negative']} negative, "
        f"{tr['zero']} zero, {tr['clipped']} clipped at ±1), mean {tr['mean']:+.4f}.",
        "",
        "## Action tables (B = buy, S = sell, H = hold; states R-- T- ... R++ T+)",
        "",
    ]
    for rid, actions in summary["action_tables"].items():
        lines.append(f"- `{rid}`: {' '.join(a[0] for a in actions)}")
    timing = summary["timings"]
    lines += [
        "",
        f"Runtime: {timing['active_seconds_total'] / 3600:.1f} h of run steps over {len(timing['instances'])} instance(s) "
        f"({timing['first_start_utc'][:19]} to {timing['last_completion_utc'][:19]} UTC).",
        "",
        "This is one rule on one graph in one half-year of one asset. Whatever the verdict, it is not evidence of market skill.",
        "",
    ]
    return "\n".join(lines)


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--protocol", type=Path, default=DEFAULT_PROTOCOL)
    parser.add_argument("--runs", type=Path, default=DEFAULT_RUNS)
    parser.add_argument("--out", type=Path, default=None, help="output directory (default: the protocol's directory)")
    args = parser.parse_args(argv)
    out = args.out or args.protocol.parent
    try:
        summary = analyse(args.protocol, args.runs)
    except (AnalysisError, FileNotFoundError, KeyError) as error:
        print(f"analysis refused: {error}", file=sys.stderr)
        return 1
    out.mkdir(parents=True, exist_ok=True)
    (out / "summary.json").write_text(json.dumps(summary, indent=2) + "\n", encoding="utf-8", newline="\n")
    (out / "results.md").write_text(render_results(summary), encoding="utf-8", newline="\n")
    rows = daily_equity(args.runs / f"{summary['protocol']['id']}-backtests" / "equity-test.csv", out / "equity-test-daily.csv")
    print(f"{summary['verdict']}: summary.json, results.md and equity-test-daily.csv ({rows} rows) in {out}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
