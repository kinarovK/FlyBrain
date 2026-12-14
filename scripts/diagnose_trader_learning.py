"""Post-hoc diagnosis of the L6 trader-v1 result (task 0011 closeout, owner decision 17).

Read-only: reads the local raw runs in data/learning/trader/ and the mushroom_body domain (pair -> compartment map).
It starts no brain and changes no protocol or result. It prints a Markdown block and writes one small CSV
(V over training for three representative states) next to results.md. Not part of the pre-registered result.
"""

from __future__ import annotations

import argparse
import base64
import csv
import json
import sys
from pathlib import Path
from typing import Any

import numpy as np

ROOT = Path(__file__).resolve().parents[1]
if str(ROOT) not in sys.path:
    sys.path.insert(0, str(ROOT))

RUNS = ROOT / "data" / "learning" / "trader"
OUT_DIR = ROOT / "modules" / "learning" / "experiments" / "trader-v1"
LABELS = [f"R{r} T{t}" for r in ("--", "-", "0", "+", "++") for t in ("-", "0", "+")]
REPRESENTATIVE = (1, 4, 14)  # R-- T0 (highest mean reward), R- T0 (most trials), R++ T+ (lowest mean reward)
RUN_IDS = ("trader-v1-learning", "trader-v1-shuffled_reward-s1")
W0_RUN = "trader-v1-zero_reward"  # never rewarded: its stored weights are w0


def weights(run: str) -> np.ndarray:
    document = json.loads((RUNS / run / "weights.json").read_text(encoding="utf-8"))
    return np.frombuffer(base64.b64decode(document["weights_f32_b64"]), dtype="<f4").astype(np.float64)


def trials(run: str) -> list[dict[str, Any]]:
    with (RUNS / run / "trials.jsonl").open(encoding="utf-8") as handle:
        return [json.loads(line) for line in handle if line.strip()]


def state_of_odour(protocol: dict[str, Any]) -> dict[str, int]:
    return {row["odour_id"]: int(row["state_index"]) for row in protocol["tokens"]["states"]}


def pair_labels() -> tuple[np.ndarray, dict[str, str]]:
    from scripts.mb_calibration import load_domain

    domain, _ = load_domain()
    label = {row["compartment"]: row["label"] for row in domain.compartments}
    return np.array([label[str(c)] for c in domain.kc_mbon_compartment], dtype=object), label


def ratio_stats(ratio: np.ndarray) -> dict[str, float]:
    return {"pairs": int(ratio.size), "mean": float(ratio.mean()), "median": float(np.median(ratio)),
            "below_0_1": float((ratio < 0.1).mean()), "below_0_5": float((ratio < 0.5).mean()), "unchanged": float((ratio >= 0.9999).mean())}


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--csv", type=Path, default=OUT_DIR / "diagnosis-valence-train.csv")
    args = parser.parse_args(argv)

    protocol = json.loads((OUT_DIR / "protocol.json").read_text(encoding="utf-8"))
    odour_state = state_of_odour(protocol)
    labels, compartment_label = pair_labels()
    w0 = weights(W0_RUN)
    assert w0.size == labels.size, (w0.size, labels.size)
    positive = w0 > 0

    result: dict[str, Any] = {"compartment_labels": {k: int(sum(1 for v in compartment_label.values() if v == k)) for k in ("PAM", "PPL1", "mixed")}}
    before = {odour_state[t["odour_id"]]: t for t in trials(W0_RUN) if t["phase"] == "test"}
    rows: list[list[Any]] = []
    for run in RUN_IDS:
        ratio = np.where(positive, weights(run) / np.where(positive, w0, 1.0), 1.0)
        per = {name: ratio_stats(ratio[(labels == name) & positive]) for name in ("PAM", "PPL1", "mixed")}
        records = trials(run)
        train = [t for t in records if t["phase"] == "train"]
        after = {odour_state[t["odour_id"]]: t for t in records if t["phase"] == "test"}
        rewards = np.array([t["reward"] for t in train if t.get("reward") is not None])
        states = []
        for s in range(15):
            b, a = before[s], after[s]
            states.append({"state": LABELS[s], "approach_w0": b["approach"], "avoid_w0": b["avoid"], "v_w0": b["valence"],
                           "approach_learned": a["approach"], "avoid_learned": a["avoid"], "v_learned": a["valence"]})
        # V crossing: first train trial (of any state) after which V stays > 0 for every later trial.
        valences = np.array([t["valence"] for t in train])
        negative_idx = np.flatnonzero(valences <= 0)
        last_negative = int(negative_idx[-1]) if negative_idx.size else -1
        occurrence = {s: 0 for s in REPRESENTATIVE}
        for position, t in enumerate(train):
            s = odour_state[t["odour_id"]]
            if s in occurrence:
                occurrence[s] += 1
                rows.append([run, position, LABELS[s], occurrence[s], round(t["approach"], 4), round(t["avoid"], 4), round(t["valence"], 4),
                             "" if t.get("reward") is None else round(t["reward"], 4)])
        result[run] = {"ratio": per, "states": states, "train_trials": len(train), "last_nonpositive_v_train_trial": last_negative,
                       "positive_reward_sum": float(rewards[rewards > 0].sum()), "negative_reward_sum": float(-rewards[rewards < 0].sum()),
                       "positive_rewards": int((rewards > 0).sum()), "negative_rewards": int((rewards < 0).sum())}

    args.csv.parent.mkdir(parents=True, exist_ok=True)
    with args.csv.open("w", newline="\n", encoding="utf-8") as handle:
        writer = csv.writer(handle, lineterminator="\n")
        writer.writerow(["run_id", "train_position", "state", "occurrence", "approach", "avoid", "valence", "reward_after_trial"])
        writer.writerows(rows)
    print(json.dumps(result, indent=1))
    print(f"CSV: {args.csv} ({len(rows)} rows)", file=sys.stderr)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
