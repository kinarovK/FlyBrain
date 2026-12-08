"""Task 0011 sprint L2: calibration of sparse Kenyon-cell coding in the mushroom_body domain.

Drives single glomerulus channels (Part A, diagnostic) and seeded odour channels
of 4-8 glomeruli (Part B, owner decision 12) through the shared engine seam
(``advance_dynamic_state`` + ``evaluate_safety``) on the unchanged domain
matrix, measures the Kenyon-cell (KC) active fraction (>= 1 spike in the drive +
settle window), and writes the versioned, deterministic artifact
``modules/learning/config/mb-calibration-v1.json``.

No plasticity, no change to LIF, propagation, safety or the domain selection.
The artifact holds no timestamps: the same inputs give the same bytes.

Usage::

    .venv\\Scripts\\python.exe scripts\\mb_calibration.py            # run and print the summary
    .venv\\Scripts\\python.exe scripts\\mb_calibration.py --write    # also write the artifact
"""
from __future__ import annotations

import argparse
import hashlib
import json
import os
import sys
import time
from concurrent.futures import ProcessPoolExecutor
from dataclasses import dataclass
from itertools import combinations
from pathlib import Path
from typing import Any, Sequence

import numpy as np
import scipy.sparse as sp

if __package__ in (None, ""):  # direct script execution
    sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

from scripts.mushroom_body_domain import KC_GROUPS, MushroomBodyDomain, select_mushroom_body
from scripts.neural_dynamics import advance_dynamic_state, default_data_dir, evaluate_safety, initialize_dynamic_state, load_config, repository_root
from scripts.whole_brain_scaling import load_whole_config

FORMAT = "flybrain-mb-calibration"
VERSION = 1
ARTIFACT = Path("modules") / "learning" / "config" / "mb-calibration-v1.json"
# A run that does not meet the targets is kept as a diagnostic result, never as the calibration that L3+ reads.
# One file per domain version: the first (before owner decision 13) is kept as history.
CALIBRATION_DIR = Path("docs") / "project" / "tasks" / "0011_VIEWER-AND-LEARNING" / "calibration"
DIAGNOSTIC_ARTIFACT = CALIBRATION_DIR / "mb-calibration-v1.decision13.diagnostic.json"
HISTORY_DIAGNOSTIC_ARTIFACTS = (CALIBRATION_DIR / "mb-calibration-v1.diagnostic.json",)

# Targets (learning spec 9.1) - never loosened here.
KC_FRACTION_MIN, KC_FRACTION_MAX = 0.02, 0.10
MEAN_JACCARD_MAX, MAX_JACCARD_MAX = 0.20, 0.40
TRIPLE_FRACTION_TARGET = 0.20
MIN_ODOURS, AIM_ODOURS = 10, 16

# Search grids (modelling choices, recorded in the artifact).
AMPLITUDES = (2.0, 3.0, 5.0, 10.0, 20.0, 40.0, 100.0)     # mV/ms, <= service limit 100
DURATIONS_MS = (20, 30, 40, 50, 60, 80)                     # drive duration D
SETTLE_MS = 50                                              # settle S; window = D + S
FACTORS = (0.5, 0.63, 0.79, 1.0, 1.26, 1.59, 2.0)          # per-odour amplitude factor (only if needed)
MAX_AMPLITUDE = 100.0
CANDIDATE_SEED, CANDIDATE_COUNT, K_MIN, K_MAX = 20261208, 32, 4, 8
# Triples (three odours driven together = one Trader hour, decision 7): all Trader token triples (odours 1-5 x 6-8 x 9-10)
# plus a seeded sample of all triples of the selected set (every triple while there are at most TRIPLE_COUNT).
TRIPLE_SEED, TRIPLE_COUNT = 20261209, 1000
TRADER_TOKEN_GROUPS = ((0, 1, 2, 3, 4), (5, 6, 7), (8, 9))   # return 5 bins, trend 3 bins, volatility 2 bins (spec 3)
NO_DRIVE_STEPS = 1000


@dataclass(frozen=True)
class TrialResult:
    kc_active: np.ndarray          # ascending local indices of KCs with >= 1 spike in the window
    kc_fraction: float
    mbon_active: int
    apl_active: int
    total_spikes: int
    safety_status: str             # "completed" or the engine's safety status
    safety_reason: str | None

    @property
    def safe(self) -> bool:
        return self.safety_status == "completed"


class TrialRunner:
    """Runs one stimulus pattern through the shared engine seam with the service's safety policy."""

    def __init__(self, matrix: sp.csr_matrix, groups: np.ndarray, config: dict[str, Any]) -> None:
        self.matrix, self.groups, self.config = matrix, np.asarray(groups), config
        self.size = int(matrix.shape[0])
        self.kc = np.isin(self.groups, KC_GROUPS)
        self.kc_count = int(self.kc.sum())
        self.mbon = self.groups == "MBON"
        self.apl = self.groups == "APL"
        self.dt = float(config["lif"]["dt_ms"])

    def steps(self, milliseconds: float) -> int:
        return int(round(milliseconds / self.dt))

    def run(self, external: np.ndarray, drive_steps: int, settle_steps: int) -> TrialResult:
        return self.run_durations(external, [drive_steps], settle_steps)[0]

    def run_durations(self, external: np.ndarray, drive_steps: Sequence[int], settle_steps: int) -> list[TrialResult]:
        """One result per drive duration; shares the drive prefix (state copies give the same result as separate runs)."""
        order = sorted(set(int(d) for d in drive_steps))
        state = _Trial(self)
        results: dict[int, TrialResult] = {}
        for duration in order:
            state.advance(external, duration - state.drive_done, drive=True)
            branch = state.clone()
            branch.advance(np.zeros(self.size), settle_steps, drive=False)
            results[duration] = branch.result()
        return [results[int(d)] for d in drive_steps]

    def no_drive(self, steps: int = NO_DRIVE_STEPS) -> int:
        trial = _Trial(self)
        trial.advance(np.zeros(self.size), steps, drive=False)
        return trial.total_spikes


class _Trial:
    def __init__(self, runner: TrialRunner) -> None:
        self.runner = runner
        self.state = initialize_dynamic_state(runner.size, runner.config)
        self.ever = np.zeros(runner.size, dtype=bool)
        self.counts = np.zeros(runner.size, dtype=np.uint64)
        self.consecutive = 0
        self.total_spikes = 0
        self.status: str | None = None
        self.reason: str | None = None
        self.drive_done = 0

    def clone(self) -> "_Trial":
        """An independent copy of the dynamic state and counters (the runner and its matrix are shared)."""
        other = object.__new__(_Trial)
        other.runner = self.runner
        other.state = type(self.state)(self.state.membrane.copy(), self.state.current.copy(), self.state.refractory.copy(), self.state.previous_spikes.copy(), self.state.step)
        other.ever, other.counts = self.ever.copy(), self.counts.copy()
        other.consecutive, other.total_spikes, other.status, other.reason, other.drive_done = self.consecutive, self.total_spikes, self.status, self.reason, self.drive_done
        return other

    def advance(self, external: np.ndarray, steps: int, *, drive: bool) -> None:
        runner = self.runner
        for _ in range(steps):
            if self.status is not None:
                break
            spikes, peak = advance_dynamic_state(self.state, runner.matrix, external, runner.config)
            self.ever |= spikes; self.counts += spikes
            count = int(spikes.sum()); self.total_spikes += count
            self.status, self.reason, self.consecutive = evaluate_safety(
                membrane=self.state.membrane, current=self.state.current, candidate_peak=peak, spike_count=count,
                neuron_spike_counts=self.counts, consecutive_synchronous_steps=self.consecutive, config=runner.config)
        if drive:
            self.drive_done += steps

    def result(self) -> TrialResult:
        runner = self.runner
        active = np.flatnonzero(self.ever & runner.kc)
        return TrialResult(active.astype(np.int32), len(active) / runner.kc_count, int((self.ever & runner.mbon).sum()),
                           int((self.ever & runner.apl).sum()), self.total_spikes, self.status or "completed", self.reason)


def jaccard(a: np.ndarray, b: np.ndarray) -> float:
    union = np.union1d(a, b).size
    return 0.0 if union == 0 else np.intersect1d(a, b, assume_unique=True).size / union


def in_band(result: TrialResult) -> bool:
    return result.safe and KC_FRACTION_MIN <= result.kc_fraction <= KC_FRACTION_MAX


def select_odours(candidates: Sequence[int], kc_sets: dict[int, np.ndarray]) -> list[int]:
    """Greedy in candidate order: add an in-band odour while max Jaccard <= 0.40 and the mean stays <= 0.20."""
    chosen: list[int] = []
    pair_values: list[float] = []
    for index in candidates:
        overlaps = [jaccard(kc_sets[index], kc_sets[other]) for other in chosen]
        if overlaps and max(overlaps) > MAX_JACCARD_MAX:
            continue
        values = pair_values + overlaps
        if values and float(np.mean(values)) > MEAN_JACCARD_MAX:
            continue
        chosen.append(index); pair_values = values
        if len(chosen) == AIM_ODOURS:
            break
    return chosen


def generate_odours(glomerulus_count: int, seed: int = CANDIDATE_SEED, count: int = CANDIDATE_COUNT) -> list[tuple[int, ...]]:
    """Seeded candidate odours: k in [K_MIN, K_MAX] distinct glomerulus ranks (0-based), no duplicate combinations."""
    from math import comb
    possible = sum(comb(glomerulus_count, k) for k in {min(k, glomerulus_count) for k in range(K_MIN, K_MAX + 1)})
    if count > possible:
        raise ValueError(f"{count} distinct odours of {K_MIN}-{K_MAX} glomeruli are impossible with {glomerulus_count} glomeruli")
    rng = np.random.default_rng(seed)
    seen: set[tuple[int, ...]] = set(); result = []
    while len(result) < count:
        k = int(rng.integers(K_MIN, K_MAX + 1))
        combo = tuple(sorted(int(i) for i in rng.choice(glomerulus_count, size=min(k, glomerulus_count), replace=False)))
        if combo not in seen:
            seen.add(combo); result.append(combo)
    return result


def matrix_sha256(matrix: sp.csr_matrix) -> str:
    digest = hashlib.sha256()
    for array in (matrix.indptr.astype(np.int64), matrix.indices.astype(np.int64), matrix.data.astype(np.float64)):
        digest.update(np.ascontiguousarray(array).tobytes())
    return digest.hexdigest()


def domain_fingerprint(domain: MushroomBodyDomain, transmitter_mode: str = "transmitter") -> dict[str, str]:
    """Identity of the calibrated domain: source manifest, rule, roots, plastic pairs and the propagation matrix."""
    parts = {
        "source_manifest_sha256": str(domain.graph_metadata.get("source_manifest_sha256", "")),
        "rule_version": str(domain.summary["rule_version"]),
        "root_ids_sha256": str(domain.summary["root_ids_sha256"]),
        "kc_mbon_pairs_sha256": str(domain.summary["kc_mbon_pairs_sha256"]),
        "matrix_sha256": matrix_sha256(domain.matrix),
        "transmitter_mode": transmitter_mode,
    }
    parts["fingerprint"] = hashlib.sha256("|".join(parts[key] for key in sorted(parts)).encode("utf-8")).hexdigest()
    return parts


# ---- parallel evaluation -------------------------------------------------------------------------------------
_WORKER: TrialRunner | None = None


def _init_worker(matrix: sp.csr_matrix, groups: np.ndarray, config: dict[str, Any]) -> None:
    global _WORKER
    _WORKER = TrialRunner(matrix, groups, config)


def _task(args: tuple[np.ndarray, np.ndarray, list[int], int]) -> list[TrialResult]:
    roots, amplitudes, drive_steps, settle_steps = args
    assert _WORKER is not None
    external = np.zeros(_WORKER.size); external[roots] = amplitudes
    return _WORKER.run_durations(external, drive_steps, settle_steps)


class Evaluator:
    """Evaluates (stimulus roots, amplitudes, durations) tasks in order, in-process or in a process pool."""

    def __init__(self, runner: TrialRunner, workers: int) -> None:
        self.runner, self.workers = runner, max(1, workers)
        self._pool = ProcessPoolExecutor(self.workers, initializer=_init_worker, initargs=(runner.matrix, runner.groups, runner.config)) if self.workers > 1 else None

    def map(self, tasks: list[tuple[np.ndarray, np.ndarray, list[int], int]]) -> list[list[TrialResult]]:
        if self._pool is None:
            _init_worker(self.runner.matrix, self.runner.groups, self.runner.config)
            return [_task(task) for task in tasks]
        return list(self._pool.map(_task, tasks, chunksize=1))

    def close(self) -> None:
        if self._pool is not None:
            self._pool.shutdown()


# ---- calibration ---------------------------------------------------------------------------------------------
def _fraction(value: float) -> float:
    return round(float(value), 6)


def _set_sha(values: np.ndarray) -> str:
    return hashlib.sha256(np.ascontiguousarray(values, dtype=np.int32).tobytes()).hexdigest()


def calibrate(domain: MushroomBodyDomain, config: dict[str, Any], *, workers: int = 1, amplitudes: Sequence[float] = AMPLITUDES, durations_ms: Sequence[int] = DURATIONS_MS, settle_ms: int = SETTLE_MS, factors: Sequence[float] = FACTORS, candidate_count: int = CANDIDATE_COUNT, triple_count: int = TRIPLE_COUNT, progress=None, skip_part_a: bool = False, diagnostics: dict[str, Any] | None = None) -> tuple[dict[str, Any], dict[str, float]]:
    """Runs Parts A and B and returns (artifact, timings). Deterministic for the same domain, config and grids."""
    say = progress or (lambda message: None)
    timings: dict[str, float] = {}
    runner = TrialRunner(domain.matrix, domain.groups, config)
    drive_steps = [runner.steps(ms) for ms in durations_ms]
    settle_steps = runner.steps(settle_ms)
    local = {int(root): i for i, root in enumerate(domain.root_ids)}
    channel_locals = [np.array(sorted(local[int(root)] for root in channel["root_ids"]), dtype=np.int64) for channel in domain.channels]
    evaluator = Evaluator(runner, workers)
    try:
        started = time.perf_counter()
        no_drive_spikes = runner.no_drive()
        timings["no_drive_seconds"] = time.perf_counter() - started

        # Part A: single glomeruli (diagnostic).
        part_a_summary: dict[str, Any] = {"skipped": True}
        if not skip_part_a:
            started = time.perf_counter(); say(f"Part A: {len(channel_locals)} glomeruli x {len(amplitudes)} amplitudes x {len(drive_steps)} durations")
            tasks = [(roots, np.full(roots.size, amplitude), drive_steps, settle_steps) for roots in channel_locals for amplitude in amplitudes]
            flat = evaluator.map(tasks)
            part_a = {(g, a, d): flat[g * len(amplitudes) + a][d] for g in range(len(channel_locals)) for a in range(len(amplitudes)) for d in range(len(drive_steps))}
            timings["part_a_seconds"] = time.perf_counter() - started
            part_a_summary = _part_a_summary(domain, part_a, amplitudes, durations_ms)

        # Part B: seeded odour candidates.
        started = time.perf_counter()
        combos = generate_odours(len(channel_locals), count=candidate_count)
        odour_locals = [np.unique(np.concatenate([channel_locals[g] for g in combo])) for combo in combos]
        say(f"Part B: {len(combos)} odours x {len(amplitudes)} amplitudes x {len(drive_steps)} durations")
        flat = evaluator.map([(roots, np.full(roots.size, amplitude), drive_steps, settle_steps) for roots in odour_locals for amplitude in amplitudes])
        grid = {(o, a, d): flat[o * len(amplitudes) + a][d] for o in range(len(combos)) for a in range(len(amplitudes)) for d in range(len(drive_steps))}
        if diagnostics is not None:
            diagnostics["part_b_fractions"] = {f"{amplitudes[a]}|{durations_ms[d]}": [[_fraction(grid[(o, a, d)].kc_fraction), grid[(o, a, d)].safety_status] for o in range(len(combos))] for a in range(len(amplitudes)) for d in range(len(drive_steps))}
        settings = []
        for a in range(len(amplitudes)):
            for d in range(len(drive_steps)):
                results = {o: grid[(o, a, d)] for o in range(len(combos))}
                band = [o for o in range(len(combos)) if in_band(results[o])]
                chosen = select_odours(band, {o: results[o].kc_active for o in band})
                settings.append({"a": a, "d": d, "in_band": band, "selected": chosen, "results": results, "factors": {o: 1.0 for o in range(len(combos))}})
        timings["part_b_grid_seconds"] = time.perf_counter() - started

        def rank(setting):  # more selected, then more in band, then the gentlest drive
            return (-len(setting["selected"]), -len(setting["in_band"]), amplitudes[setting["a"]], drive_steps[setting["d"]])

        best = min(settings, key=rank)
        used_factors = False
        if len(best["selected"]) < MIN_ODOURS:
            # One amplitude factor per odour (decision: only when fewer than 10 odours are selected).
            started = time.perf_counter(); say("Part B: per-odour amplitude factors")
            factored = []
            top = sorted(settings, key=rank)[:3]
            for setting in top:
                amplitude = amplitudes[setting["a"]]
                usable = [f for f in factors if amplitude * f <= MAX_AMPLITUDE]
                flat = evaluator.map([(roots, np.full(roots.size, amplitude * f), [drive_steps[setting["d"]]], settle_steps) for roots in odour_locals for f in usable])
                results, chosen_factors = {}, {}
                for o in range(len(combos)):
                    options = [(f, flat[o * len(usable) + i][0]) for i, f in enumerate(usable)]
                    in_band_options = [(f, r) for f, r in options if in_band(r)]
                    pick = min(in_band_options, key=lambda item: (abs(np.log(item[0])), item[0])) if in_band_options else min(options, key=lambda item: (abs(np.log(item[0])), item[0]))
                    chosen_factors[o], results[o] = pick
                band = [o for o in range(len(combos)) if in_band(results[o])]
                chosen = select_odours(band, {o: results[o].kc_active for o in band})
                factored.append({"a": setting["a"], "d": setting["d"], "in_band": band, "selected": chosen, "results": results, "factors": chosen_factors})
            candidate = min(factored, key=rank)
            if rank(candidate) < rank(best):
                best, used_factors = candidate, True
            timings["part_b_factor_seconds"] = time.perf_counter() - started

        amplitude, drive = amplitudes[best["a"]], drive_steps[best["d"]]
        selected = best["selected"]

        # Triples: three selected odours driven together (a Trader trial).
        started = time.perf_counter()
        triples_report = _triples(evaluator, selected, odour_locals, best["factors"], amplitude, drive, settle_steps, triple_count)
        timings["triples_seconds"] = time.perf_counter() - started
    finally:
        evaluator.close()

    kc_sets = {o: best["results"][o].kc_active for o in selected}
    pairs = [jaccard(kc_sets[x], kc_sets[y]) for x, y in combinations(selected, 2)]
    odours = []
    for rank_index, o in enumerate(selected, start=1):
        result = best["results"][o]
        odours.append({
            "odour_id": f"odour-{o + 1:02d}",
            "rank": rank_index,
            "candidate_index": o + 1,
            "glomeruli": [domain.channels[g]["glomerulus"] for g in combos[o]],
            "channel_ids": [domain.channels[g]["channel_id"] for g in combos[o]],
            "pn_root_ids": [int(domain.root_ids[i]) for i in odour_locals[o]],
            "amplitude_factor": float(best["factors"][o]),
            "amplitude_mV_per_ms": round(amplitude * best["factors"][o], 6),
            "kc_active": int(result.kc_active.size),
            "kc_fraction": _fraction(result.kc_fraction),
            "kc_active_sha256": _set_sha(result.kc_active),
            "mbon_active": result.mbon_active,
            "apl_active": result.apl_active,
            "safety_status": result.safety_status,
        })
    reasons = ([f"only {len(selected)} odours meet the band and overlap limits (need {MIN_ODOURS})"] if len(selected) < MIN_ODOURS else []) + ([f"no-drive control produced {no_drive_spikes} spikes"] if no_drive_spikes else [])
    if len(selected) >= MIN_ODOURS:
        for name in ("trader", "sample"):
            part = triples_report[name]
            if part["count"] and (part["within_target"] < part["count"] or part["unsafe"]):
                reasons.append(f"{name} triples: {part['count'] - part['within_target']} of {part['count']} above {TRIPLE_FRACTION_TARGET:.0%} of KCs, {part['unsafe']} unsafe")
    met = not reasons
    artifact = {
        "format": FORMAT,
        "version": VERSION,
        "created_by": "scripts/mb_calibration.py",
        "spec": "docs/project/tasks/0011_VIEWER-AND-LEARNING/learning-spec.md (sections 3, 9.1, 9.4; owner decisions 12 and 13)",
        "note": "Calibration of a simplified model on structural connectivity. Odour channels are fixed glomerulus combinations, not real odours.",
        "result": "targets_met" if met else "targets_not_met",
        "reasons": reasons,
        "domain": {"name": "mushroom_body", **domain_fingerprint(domain, config["transmitter"]["mode"]), "neurons": int(domain.root_ids.size), "kenyon_cells": runner.kc_count},
        "targets": {"kc_fraction_min": KC_FRACTION_MIN, "kc_fraction_max": KC_FRACTION_MAX, "mean_jaccard_max": MEAN_JACCARD_MAX, "max_jaccard_max": MAX_JACCARD_MAX, "min_odours": MIN_ODOURS, "aim_odours": AIM_ODOURS, "triple_fraction_target": TRIPLE_FRACTION_TARGET},
        "measurement": {"window": "drive + settle", "active": "at least one spike in the window", "dt_ms": runner.dt, "safety": "engine evaluate_safety per step (service policy)", "no_drive_steps": NO_DRIVE_STEPS, "no_drive_spikes": int(no_drive_spikes)},
        "grids": {"amplitudes_mV_per_ms": list(amplitudes), "durations_ms": list(durations_ms), "settle_ms": settle_ms, "amplitude_factors": list(factors)},
        "candidates": {"seed": CANDIDATE_SEED, "count": len(combos), "k_min": K_MIN, "k_max": K_MAX, "glomeruli_by_rank": "0-based indices into the channel order of GET /api/v1/brain/domains/mushroom_body/channels",
                       "list": [{"candidate_index": o + 1, "glomeruli": [domain.channels[g]["glomerulus"] for g in combo], "pn_count": int(odour_locals[o].size),
                                 "amplitude_factor": float(best["factors"][o]), "kc_fraction": _fraction(best["results"][o].kc_fraction), "in_band": in_band(best["results"][o]), "selected": o in selected, "safety_status": best["results"][o].safety_status} for o, combo in enumerate(combos)]},
        "selected": {"amplitude_mV_per_ms": amplitude, "drive_ms": durations_ms[best["d"]], "drive_steps": drive, "settle_ms": settle_ms, "settle_steps": settle_steps, "amplitude_factors_used": used_factors,
                     "odour_count": len(selected), "mean_jaccard": _fraction(np.mean(pairs)) if pairs else 0.0, "max_jaccard": _fraction(np.max(pairs)) if pairs else 0.0},
        "odours": odours,
        "overlap": {"odour_ids": [o["odour_id"] for o in odours], "jaccard": [[_fraction(jaccard(kc_sets[x], kc_sets[y])) for y in selected] for x in selected]},
        "triples": triples_report,
        "part_b_grid": [{"amplitude_mV_per_ms": amplitudes[s["a"]], "drive_ms": durations_ms[s["d"]], "in_band": len(s["in_band"]), "selected": len(s["selected"]),
                         "unsafe": int(sum(not r.safe for r in s["results"].values())), "median_fraction": _fraction(np.median([r.kc_fraction for r in s["results"].values()]))} for s in settings],
        "part_a": part_a_summary,
    }
    return artifact, timings


def _triple_stimulus(members: Sequence[int], odour_locals: Sequence[np.ndarray], factors: dict[int, float], amplitude: float) -> tuple[np.ndarray, np.ndarray]:
    """PN roots and amplitudes of odours driven together; a PN shared by two odours gets the larger amplitude."""
    external: dict[int, float] = {}
    for o in members:
        for root in odour_locals[o]:
            external[int(root)] = max(external.get(int(root), 0.0), amplitude * factors[o])
    roots = np.array(sorted(external), dtype=np.int64)
    return roots, np.array([external[int(r)] for r in roots])


def trader_triples(odour_count: int) -> list[tuple[int, int, int]]:
    """Ranks (0-based) of the Trader token triples: one return, one trend and one volatility odour (spec 3, decision 7)."""
    if odour_count < MIN_ODOURS:
        return []
    return [(r, t, v) for r in TRADER_TOKEN_GROUPS[0] for t in TRADER_TOKEN_GROUPS[1] for v in TRADER_TOKEN_GROUPS[2]]


def sample_triples(odour_count: int, count: int, seed: int = TRIPLE_SEED) -> list[tuple[int, int, int]]:
    """A seeded sample of rank triples (all of them when there are at most ``count``), in ascending order."""
    everything = list(combinations(range(odour_count), 3))
    if not everything:
        return []
    picks = np.random.default_rng(seed).choice(len(everything), size=min(count, len(everything)), replace=False)
    return [everything[int(i)] for i in sorted(picks)]


def _triples(evaluator: "Evaluator", selected: Sequence[int], odour_locals: Sequence[np.ndarray], factors: dict[int, float], amplitude: float, drive: int, settle_steps: int, count: int) -> dict[str, Any]:
    trader, sample = trader_triples(len(selected)), sample_triples(len(selected), count)
    unique = sorted(set(trader) | set(sample))
    tasks = []
    for ranks in unique:
        roots, amplitudes = _triple_stimulus([selected[r] for r in ranks], odour_locals, factors, amplitude)
        tasks.append((roots, amplitudes, [drive], settle_steps))
    results = dict(zip(unique, (item[0] for item in evaluator.map(tasks)))) if tasks else {}

    def entry(ranks):
        result = results[ranks]
        return {"odours": [f"odour-{selected[r] + 1:02d}" for r in ranks], "ranks": [r + 1 for r in ranks], "kc_fraction": _fraction(result.kc_fraction), "kc_active": int(result.kc_active.size), "safety_status": result.safety_status}

    def stats(triples):
        fractions = [results[t].kc_fraction for t in triples]
        return {"count": len(triples), "within_target": int(sum(f <= TRIPLE_FRACTION_TARGET for f in fractions)), "unsafe": int(sum(not results[t].safe for t in triples)),
                "mean_fraction": _fraction(np.mean(fractions)) if fractions else 0.0, "median_fraction": _fraction(np.median(fractions)) if fractions else 0.0,
                "max_fraction": _fraction(np.max(fractions)) if fractions else 0.0, "min_fraction": _fraction(np.min(fractions)) if fractions else 0.0}

    worst = sorted(sample, key=lambda t: (-results[t].kc_fraction, t))[:10]
    digest = hashlib.sha256(json.dumps([[list(t), _fraction(results[t].kc_fraction), _set_sha(results[t].kc_active)] for t in sample]).encode("utf-8")).hexdigest()
    return {
        "seed": TRIPLE_SEED, "target_max_fraction": TRIPLE_FRACTION_TARGET,
        "stimulus": "the PN roots of the three odours driven together for the selected drive duration, then the settle period; a PN shared by two odours gets the larger amplitude",
        "trader": {"definition": "odours 1-5 (return bins) x 6-8 (trend bins) x 9-10 (volatility bins), learning spec section 3", **stats(trader), "triples": [entry(t) for t in trader]},
        "sample": {"definition": f"seeded sample of all triples of the selected odours (every triple when there are at most {count})", "of": len(list(combinations(range(len(selected)), 3))),
                   **stats(sample), "results_sha256": digest, "highest": [entry(t) for t in worst]},
    }


def _part_a_summary(domain: MushroomBodyDomain, results: dict, amplitudes: Sequence[float], durations_ms: Sequence[int]) -> dict[str, Any]:
    glomeruli = range(len(domain.channels))
    grid = []
    for a in range(len(amplitudes)):
        for d in range(len(durations_ms)):
            band = [g for g in glomeruli if in_band(results[(g, a, d)])]
            grid.append({"a": a, "d": d, "in_band": len(band), "silent": int(sum(results[(g, a, d)].kc_fraction == 0 for g in glomeruli)), "above": int(sum(results[(g, a, d)].kc_fraction > KC_FRACTION_MAX for g in glomeruli))})
    best = min(grid, key=lambda row: (-row["in_band"], amplitudes[row["a"]], durations_ms[row["d"]]))
    per_glomerulus = []
    for g in glomeruli:
        options = [amplitudes[a] for a in range(len(amplitudes)) if in_band(results[(g, a, best["d"])])]
        per_glomerulus.append({"glomerulus": domain.channels[g]["glomerulus"], "kc_fraction_at_best": _fraction(results[(g, best["a"], best["d"])].kc_fraction),
                               "amplitudes_in_band_at_best_duration": options, "fractions_at_best_duration": [_fraction(results[(g, a, best["d"])].kc_fraction) for a in range(len(amplitudes))]})
    return {
        "best_global": {"amplitude_mV_per_ms": amplitudes[best["a"]], "drive_ms": durations_ms[best["d"]], "in_band": best["in_band"], "of": len(domain.channels)},
        "in_band_with_per_glomerulus_amplitude": int(sum(bool(row["amplitudes_in_band_at_best_duration"]) for row in per_glomerulus)),
        "grid": [{"amplitude_mV_per_ms": amplitudes[row["a"]], "drive_ms": durations_ms[row["d"]], "in_band": row["in_band"], "silent": row["silent"], "above_band": row["above"]} for row in grid],
        "glomeruli": per_glomerulus,
    }


def dumps(artifact: dict[str, Any]) -> str:
    return json.dumps(artifact, indent=1, ensure_ascii=False) + "\n"


def load_domain(data_dir: Path | None = None) -> tuple[MushroomBodyDomain, dict[str, Any]]:
    config = load_config(sign_mode="transmitter")
    return select_mushroom_body(default_data_dir() if data_dir is None else data_dir, config, load_whole_config()), config


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="Calibrate sparse KC coding of the mushroom_body domain (task 0011 L2).")
    parser.add_argument("--write", action="store_true", help=f"write {ARTIFACT.as_posix()} when the targets are met, otherwise {DIAGNOSTIC_ARTIFACT.as_posix()}")
    parser.add_argument("--workers", type=int, default=max(1, min(12, (os.cpu_count() or 2) - 2)))
    parser.add_argument("--timings", type=Path, help="also write the timings as JSON to this file (not part of the artifact)")
    parser.add_argument("--diagnostics", type=Path, help="write the full Part B fraction grid and the artifact to this file (exploration; never the artifact)")
    parser.add_argument("--skip-part-a", action="store_true", help="exploration only: skip the single-glomerulus grid (not allowed with --write)")
    parser.add_argument("--amplitudes", type=float, nargs="+", help="exploration only: override the amplitude grid (not allowed with --write)")
    args = parser.parse_args(argv)
    if args.write and (args.skip_part_a or args.amplitudes):
        parser.error("--write uses the full, fixed grids")
    started = time.perf_counter()
    domain, config = load_domain()
    print(f"domain prepared in {time.perf_counter() - started:.1f} s", flush=True)
    diagnostics: dict[str, Any] = {}
    artifact, timings = calibrate(domain, config, workers=args.workers, progress=lambda message: print(message, flush=True), skip_part_a=args.skip_part_a,
                                  amplitudes=tuple(args.amplitudes) if args.amplitudes else AMPLITUDES, diagnostics=diagnostics)
    if args.diagnostics:
        args.diagnostics.write_text(json.dumps({"artifact": artifact, **diagnostics}, indent=1), encoding="utf-8")
    timings["total_seconds"] = time.perf_counter() - started
    selected = artifact["selected"]
    print(json.dumps({"result": artifact["result"], "reasons": artifact["reasons"], "selected": selected, "part_a_best": artifact["part_a"].get("best_global"),
                      "part_a_per_glomerulus": artifact["part_a"].get("in_band_with_per_glomerulus_amplitude"), "triples": {name: {k: v for k, v in artifact["triples"][name].items() if k not in ("triples", "highest")} for name in ("trader", "sample")}, "timings": timings}, indent=1))
    if args.write:
        path = repository_root() / (ARTIFACT if artifact["result"] == "targets_met" else DIAGNOSTIC_ARTIFACT)
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(dumps(artifact), encoding="utf-8", newline="\n")
        print(f"wrote {path}")
    if args.timings:
        args.timings.write_text(json.dumps(timings, indent=1), encoding="utf-8")
    return 0 if artifact["result"] == "targets_met" else 2


if __name__ == "__main__":
    raise SystemExit(main())
