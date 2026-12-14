"""Task 0011 closeout: unit tests of the read-only L6 diagnosis helpers (no raw runs needed)."""

import json
from pathlib import Path

import numpy as np

from scripts.diagnose_trader_learning import LABELS, REPRESENTATIVE, ratio_stats, state_of_odour

ROOT = Path(__file__).resolve().parents[2]


def test_states_come_from_the_committed_protocol():
    protocol = json.loads((ROOT / "modules/learning/experiments/trader-v1/protocol.json").read_text(encoding="utf-8"))
    states = state_of_odour(protocol)
    assert sorted(states.values()) == list(range(15))
    assert [row["label"] for row in protocol["tokens"]["states"]] == LABELS
    assert [LABELS[s] for s in REPRESENTATIVE] == ["R-- T0", "R- T0", "R++ T+"]


def test_ratio_stats():
    stats = ratio_stats(np.array([0.0, 0.05, 0.5, 1.0]))
    assert stats["pairs"] == 4
    assert stats["median"] == 0.275
    assert stats["below_0_1"] == 0.5
    assert stats["unchanged"] == 0.25
    assert abs(stats["mean"] - 0.3875) < 1e-12
