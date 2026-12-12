"""Task 0011 sprint L1: the deterministic ``mushroom_body`` domain.

Selection, induced graph, odour channels and compartment metadata as specified
in ``docs/project/tasks/0011_VIEWER-AND-LEARNING/learning-spec.md`` (sections
2-5, owner decisions of 2026-12-08). This module only *builds* a domain next to
the existing tiers of ``whole_brain_scaling``. It reuses the engine's own row
weight transform and transmitter sign policy and does not touch LIF equations,
propagation, safety or the ``reference``/``whole`` domains.

Domain-construction choice (spec decision 1): rows whose presynaptic neuron is
a dopaminergic neuron (PAM, PPL1, PPL2) or DPM are excluded from the fast
propagation matrix of this domain only. Those neurons stay in the domain, and
their rows stay in the metadata (compartment coverage) for the later learning
rule, where dopamine is the third factor rather than a fast current.

Domain-construction choice (owner decision 13): APL output rows without a
confident transmitter prediction (the rows the engine's sign policy would give
the excitatory fallback sign) are excluded from the fast propagation matrix of
this domain only. Confident GABA/ACh APL rows keep the existing policy. This is
a calibration choice, not a biological claim: the fallback-signed rows produced
a shared, non odour-specific KC population (learning spec 9.4).
"""
from __future__ import annotations

import hashlib
import json
import time
from collections import Counter, defaultdict
from dataclasses import dataclass, field
from pathlib import Path
from typing import Any

import numpy as np
import scipy.sparse as sp

try:  # Supports direct scripts and package imports by the service runtime.
    from .neural_dynamics import NeuralDynamicsError, PlasticLayout, build_plastic_layout, _annotation_rows, _load_graph, _row_weights, _transmitter_signs, validate_config
    from .whole_brain_scaling import ResourceEstimate, _estimate_counts
except ImportError:  # pragma: no cover - direct script execution compatibility
    from neural_dynamics import NeuralDynamicsError, PlasticLayout, build_plastic_layout, _annotation_rows, _load_graph, _row_weights, _transmitter_signs, validate_config
    from whole_brain_scaling import ResourceEstimate, _estimate_counts

DOMAIN_NAME = "mushroom_body"
RULE_VERSION = "mushroom-body-domain-v1"
REQUIRED_TRANSMITTER_MODE = "transmitter"
# Group labels per local root. KC subtypes are kept apart; "KC" means any of them.
KC_GROUPS = ("KCg", "KCab", "KCapbp")
DAN_GROUPS = ("PAM", "PPL1", "PPL2")
MODULATORY_GROUPS = (*DAN_GROUPS, "DPM")
# Owner decision 13: output rows of this group without a confident transmitter prediction are not propagated.
UNCONFIDENT_EXCLUDED_GROUPS = ("APL",)
GROUP_ORDER = ("PN", *KC_GROUPS, "MBON", *DAN_GROUPS, "APL", "DPM")
# Viewer hop labels (spec 2.1): PNs 0, KCs and APL 1, MBONs/DANs/DPM 2.
HOP_BY_GROUP = {"PN": 0, "KCg": 1, "KCab": 1, "KCapbp": 1, "APL": 1, "MBON": 2, "PAM": 2, "PPL1": 2, "PPL2": 2, "DPM": 2}
# A compartment is labelled with a DAN cluster when that cluster has at least this share of its DAN->MBON synapses (modelling assumption, spec 5).
CLUSTER_LABEL_SHARE = 0.75
MAIN_DAN_TYPE_SHARE = 0.10


@dataclass(frozen=True)
class MushroomBodyDomain:
    root_ids: np.ndarray            # ascending root ids (the domain order)
    full_indices: np.ndarray        # canonical graph indices of the domain roots
    groups: np.ndarray              # group label per local root (GROUP_ORDER)
    hop: np.ndarray                 # viewer hop label per local root
    input_local: np.ndarray         # local indices of the PN input roots
    matrix: sp.csr_matrix           # fast propagation matrix (modulatory rows excluded)
    row_edge_count: int             # propagated rows
    represented_synapses: int       # propagated synapses
    csr_pair_count: int
    p99_syn_count: float
    sign_counts: dict[str, int]
    graph_metadata: dict[str, Any]
    channels: list[dict[str, Any]]
    compartments: list[dict[str, Any]]
    kc_mbon_pre_local: np.ndarray   # plastic pair list for L3, ascending (pre root, post root)
    kc_mbon_post_local: np.ndarray
    summary: dict[str, Any]
    resource_estimate: ResourceEstimate
    timings: dict[str, float] = field(default_factory=dict)
    # Compartment (MBON cell type, spec 5) of each plastic pair, aligned with kc_mbon_pre_local (task 0011 L3).
    kc_mbon_compartment: np.ndarray = field(default_factory=lambda: np.empty(0, dtype=object))


def classify(row: dict[str, str]) -> str | None:
    """Group of an annotation row per spec 2.1, or None. PNs are only candidates here (they also need KC output)."""
    cell_class, cell_type = row.get("cell_class", ""), row.get("cell_type", "")
    if cell_class == "Kenyon_Cell":
        if cell_type.startswith("KCg"):
            return "KCg"
        if cell_type.startswith("KCab"):
            return "KCab"
        return "KCapbp"
    if cell_class == "MBON":
        return "MBON"
    if cell_class == "DAN":
        for prefix in ("PAM", "PPL1", "PPL2"):
            if cell_type.startswith(prefix):
                return prefix
        return None
    if cell_class == "MBIN" and cell_type in ("APL", "DPM"):
        return cell_type
    if cell_class == "ALPN" and row.get("cell_sub_class") == "uniglomerular" and row.get("top_nt") == "acetylcholine":
        return "PN"
    return None


def glomerulus_of(cell_type: str) -> str:
    return cell_type.split("_", 1)[0]


def _sha256(*arrays: np.ndarray) -> str:
    digest = hashlib.sha256()
    for array in arrays:
        digest.update(np.ascontiguousarray(array).tobytes())
    return digest.hexdigest()


def _neuropil_codes(data_dir: Path, mask: np.ndarray) -> tuple[np.ndarray, list[str]] | None:
    """Neuropil per selected row (optional metadata for compartment lobes)."""
    directory = data_dir / "derived" / "flytrader-sparse-v1"
    try:
        codes = np.load(directory / "edge_neuropil_code.npy", mmap_mode="r")
        names = json.loads((directory / "neuropils.json").read_text(encoding="utf-8"))
    except (OSError, ValueError):
        return None
    if codes.shape[0] != mask.shape[0]:
        return None
    return np.asarray(codes[mask]), [str(name) for name in names]


def select_mushroom_body(data_dir: Path, phase4_config: dict[str, Any], whole_config: dict[str, Any], *, graph: tuple[dict[str, Any], dict[str, np.ndarray]] | None = None) -> MushroomBodyDomain:
    """Build the mushroom_body domain deterministically from the annotations and the canonical graph."""
    validate_config(phase4_config)
    if phase4_config["transmitter"]["mode"] != REQUIRED_TRANSMITTER_MODE:
        raise NeuralDynamicsError("The mushroom_body domain requires transmitter mode (spec section 4).")
    started = time.perf_counter()
    metadata, arrays = _load_graph(data_dir, phase4_config) if graph is None else graph
    roots = np.asarray(arrays["root_ids"])
    pre, post, syn = arrays["edge_pre_index"], arrays["edge_post_index"], arrays["edge_syn_count"]

    # 1. Candidate groups from the annotations (rows are sorted by root id).
    group_by_index: dict[int, str] = {}
    cell_type_by_index: dict[int, str] = {}
    for row in _annotation_rows(data_dir, {}):
        group = classify(row)
        if group is None:
            continue
        root = int(row["root_id"])
        index = int(np.searchsorted(roots, root))
        if index >= roots.size or int(roots[index]) != root:
            raise NeuralDynamicsError(f"Annotated mushroom-body root {root} is absent from the canonical graph.")
        group_by_index[index] = group
        cell_type_by_index[index] = row.get("cell_type", "")
    group_full = np.full(roots.size, "", dtype=object)
    for index, group in group_by_index.items():
        group_full[index] = group
    is_kc_full = np.isin(group_full, KC_GROUPS)

    # 2. PNs qualify only with at least one synapse onto a KC.
    pn_candidate = group_full == "PN"
    pn_kc_rows = pn_candidate[pre] & is_kc_full[post]
    pn_kc_synapses = np.bincount(np.asarray(pre[pn_kc_rows]), weights=np.asarray(syn[pn_kc_rows]), minlength=roots.size)
    dropped_pns = np.flatnonzero(pn_candidate & (pn_kc_synapses == 0))
    group_full[dropped_pns] = ""
    member = group_full != ""
    full_indices = np.flatnonzero(member).astype(np.uint32)  # ascending index == ascending root id
    selection_seconds = time.perf_counter() - started

    # 3. Induced rows, preflight, weights and signs with the engine's own helpers.
    local_by_full = np.full(roots.size, -1, dtype=np.int32)
    local_by_full[full_indices] = np.arange(full_indices.size, dtype=np.int32)
    row_mask = member[pre] & member[post]
    induced_rows = int(row_mask.sum())
    estimate = _estimate_counts(int(full_indices.size), induced_rows, induced_rows, whole_config)
    if not estimate.allowed:
        raise NeuralDynamicsError("mushroom_body resource preflight refused preparation")
    matrix_started = time.perf_counter()
    row_indices = np.flatnonzero(row_mask)
    local_pre = local_by_full[np.asarray(pre[row_indices])]
    local_post = local_by_full[np.asarray(post[row_indices])]
    local_syn = np.asarray(syn[row_indices])
    weights, p99 = _row_weights(local_syn, phase4_config)
    signs, sign_counts = _transmitter_signs(np.asarray(arrays["edge_transmitter_avg"][row_indices]), phase4_config)
    groups = group_full[full_indices].astype(str)
    modulatory_row = np.isin(groups[local_pre], MODULATORY_GROUPS)
    # Decision 13: the same sign policy with fallback 0 marks exactly the rows without a confident GABA/ACh prediction.
    probe = {**phase4_config, "transmitter": {**phase4_config["transmitter"], "fallback_sign": 0.0}}
    unconfident = _transmitter_signs(np.asarray(arrays["edge_transmitter_avg"][row_indices]), probe)[0] == 0.0
    apl_unconfident_row = np.isin(groups[local_pre], UNCONFIDENT_EXCLUDED_GROUPS) & unconfident
    keep = ~(modulatory_row | apl_unconfident_row)
    matrix = sp.coo_matrix(((weights * signs)[keep], (local_pre[keep], local_post[keep])), shape=(full_indices.size, full_indices.size), dtype=np.float64).tocsr()
    matrix.sum_duplicates()
    matrix_seconds = time.perf_counter() - matrix_started

    # 4. Metadata: channels, compartments, plastic pair list, summary.
    is_kc = np.isin(groups, KC_GROUPS)
    kc_mbon_row = is_kc[local_pre] & (groups[local_post] == "MBON")
    pair_keys = np.unique(local_pre[kc_mbon_row].astype(np.int64) * full_indices.size + local_post[kc_mbon_row])
    kc_mbon_pre_local = (pair_keys // full_indices.size).astype(np.int32)
    kc_mbon_post_local = (pair_keys % full_indices.size).astype(np.int32)
    cell_types = np.array([cell_type_by_index[int(index)] for index in full_indices], dtype=object)
    neuropils = _neuropil_codes(data_dir, row_mask)
    channels = _channels(groups, cell_types, local_pre, local_post, local_syn, is_kc, root_ids=np.asarray(roots[full_indices], dtype=np.int64))
    compartments = _compartments(groups, cell_types, local_pre, local_post, local_syn, is_kc, neuropils)
    hop = np.array([HOP_BY_GROUP[group] for group in groups], dtype=np.int16)
    root_ids = np.asarray(roots[full_indices], dtype=np.int64)
    summary = _summary(groups, cell_types, local_pre, local_post, local_syn, keep, modulatory_row, apl_unconfident_row, matrix, p99, sign_counts, kc_mbon_row, pair_keys, root_ids, dropped_pns.size, channels, compartments, kc_mbon_pre_local, kc_mbon_post_local)
    timings = {"selection_seconds": selection_seconds, "matrix_build_seconds": matrix_seconds, "total_seconds": time.perf_counter() - started}
    return MushroomBodyDomain(
        root_ids=root_ids, full_indices=full_indices, groups=groups, hop=hop,
        input_local=np.flatnonzero(groups == "PN").astype(np.uint32), matrix=matrix,
        row_edge_count=int(keep.sum()), represented_synapses=int(local_syn[keep].sum(dtype=np.int64)),
        csr_pair_count=int(matrix.nnz), p99_syn_count=p99, sign_counts=sign_counts, graph_metadata=metadata,
        channels=channels, compartments=compartments, kc_mbon_pre_local=kc_mbon_pre_local, kc_mbon_post_local=kc_mbon_post_local,
        summary=summary, resource_estimate=estimate, timings=timings,
        kc_mbon_compartment=np.array([str(cell_types[int(post)]) for post in kc_mbon_post_local], dtype=object),
    )


def _channels(groups: np.ndarray, cell_types: np.ndarray, local_pre: np.ndarray, local_post: np.ndarray, local_syn: np.ndarray, is_kc: np.ndarray, *, root_ids: np.ndarray) -> list[dict[str, Any]]:
    """Glomerulus channels in spec order: PN->KC synapses descending, then glomerulus name."""
    members: dict[str, list[int]] = defaultdict(list)
    for local in np.flatnonzero(groups == "PN"):
        members[glomerulus_of(str(cell_types[local]))].append(int(local))
    pn_kc = (groups[local_pre] == "PN") & is_kc[local_post]
    synapses_by_pn = np.bincount(local_pre[pn_kc], weights=local_syn[pn_kc], minlength=groups.size)
    kcs_by_pn: dict[int, set[int]] = defaultdict(set)
    for p, q in zip(local_pre[pn_kc].tolist(), local_post[pn_kc].tolist()):
        kcs_by_pn[p].add(q)
    rows = []
    for glomerulus, locals_ in members.items():
        kcs: set[int] = set()
        for local in locals_:
            kcs |= kcs_by_pn[local]
        rows.append({
            "glomerulus": glomerulus,
            "pn_cell_types": sorted({str(cell_types[local]) for local in locals_}),
            "root_ids": sorted(int(root_ids[local]) for local in locals_),
            "pn_kc_synapses": int(sum(synapses_by_pn[local] for local in locals_)),
            "kcs_contacted": len(kcs),
        })
    rows.sort(key=lambda row: (-row["pn_kc_synapses"], row["glomerulus"]))
    return [{"channel_id": f"glom-{row['glomerulus']}", "rank": rank, **row} for rank, row in enumerate(rows, start=1)]


def _compartments(groups: np.ndarray, cell_types: np.ndarray, local_pre: np.ndarray, local_post: np.ndarray, local_syn: np.ndarray, is_kc: np.ndarray, neuropils: tuple[np.ndarray, list[str]] | None) -> list[dict[str, Any]]:
    """Compartment = MBON cell type; DAN shares from all DAN->MBON synapses (spec 5)."""
    mbon_type = {int(local): str(cell_types[local]) for local in np.flatnonzero(groups == "MBON")}
    neurons = Counter(mbon_type.values())
    kc_rows = np.flatnonzero(is_kc[local_pre] & (groups[local_post] == "MBON"))
    kc_syn: Counter = Counter(); kc_by_subtype: dict[str, Counter] = defaultdict(Counter); lobes: dict[str, Counter] = defaultdict(Counter)
    for row in kc_rows.tolist():
        compartment = mbon_type[int(local_post[row])]; count = int(local_syn[row])
        kc_syn[compartment] += count; kc_by_subtype[compartment][str(groups[local_pre[row]])] += count
        if neuropils is not None:
            name = neuropils[1][int(neuropils[0][row])] if int(neuropils[0][row]) < len(neuropils[1]) else ""
            lobes[compartment][name.rsplit("_", 1)[0] if name.endswith(("_L", "_R")) else name] += count
    dan_rows = np.flatnonzero(np.isin(groups[local_pre], DAN_GROUPS) & (groups[local_post] == "MBON"))
    dan_cluster: dict[str, Counter] = defaultdict(Counter); dan_types: dict[str, Counter] = defaultdict(Counter)
    for row in dan_rows.tolist():
        compartment = mbon_type[int(local_post[row])]; count = int(local_syn[row])
        dan_cluster[compartment][str(groups[local_pre[row]])] += count
        dan_types[compartment][str(cell_types[local_pre[row]])] += count
    result = []
    for compartment in sorted(neurons):
        total = sum(dan_cluster[compartment].values())
        shares = {cluster: (dan_cluster[compartment][cluster] / total if total else 0.0) for cluster in DAN_GROUPS}
        label = next((cluster for cluster in ("PAM", "PPL1") if shares[cluster] >= CLUSTER_LABEL_SHARE), "mixed")
        main_types = [name for name, count in sorted(dan_types[compartment].items(), key=lambda item: (-item[1], item[0])) if total and count / total >= MAIN_DAN_TYPE_SHARE]
        result.append({
            "compartment": compartment,
            "mbon_count": neurons[compartment],
            "kc_mbon_synapses": int(kc_syn[compartment]),
            "kc_input_synapses": {group: int(kc_by_subtype[compartment][group]) for group in KC_GROUPS if kc_by_subtype[compartment][group]},
            "kc_input_neuropils": {name: int(count) for name, count in sorted(lobes[compartment].items(), key=lambda item: (-item[1], item[0]))},
            "dan_mbon_synapses": int(total),
            "dan_synapses": {cluster: int(dan_cluster[compartment][cluster]) for cluster in DAN_GROUPS},
            "share_pam": round(shares["PAM"], 6),
            "share_ppl1": round(shares["PPL1"], 6),
            "share_ppl2": round(shares["PPL2"], 6),
            "label": label,
            "main_dan_types": main_types,
        })
    return result


def _summary(groups, cell_types, local_pre, local_post, local_syn, keep, modulatory, apl_unconfident, matrix, p99, sign_counts, kc_mbon_row, pair_keys, root_ids, dropped_pns, channels, compartments, kc_mbon_pre_local, kc_mbon_post_local) -> dict[str, Any]:
    counts = Counter(groups.tolist())
    apl_post = Counter(groups[local_post[apl_unconfident]].tolist())
    labels = Counter(item["label"] for item in compartments)
    return {
        "domain": DOMAIN_NAME,
        "rule_version": RULE_VERSION,
        "neurons": int(groups.size),
        "neurons_by_group": {group: int(counts.get(group, 0)) for group in GROUP_ORDER},
        "kenyon_cells": int(sum(counts.get(group, 0) for group in KC_GROUPS)),
        "dans": int(sum(counts.get(group, 0) for group in DAN_GROUPS)),
        "uniglomerular_cholinergic_pns_without_kc_output": int(dropped_pns),
        "induced_rows": int(local_pre.size),
        "induced_synapses": int(local_syn.sum(dtype=np.int64)),
        "induced_pairs": int(np.unique(local_pre.astype(np.int64) * groups.size + local_post).size),
        "propagated_rows": int(keep.sum()),
        "propagated_synapses": int(local_syn[keep].sum(dtype=np.int64)),
        "propagated_pairs": int(matrix.nnz),
        "excluded_modulatory_rows": int(modulatory.sum()),
        "excluded_modulatory_synapses": int(local_syn[modulatory].sum(dtype=np.int64)),
        "excluded_apl_unconfident_rows": int(apl_unconfident.sum()),
        "excluded_apl_unconfident_synapses": int(local_syn[apl_unconfident].sum(dtype=np.int64)),
        "excluded_apl_unconfident_rows_by_post_group": {group: int(apl_post[group]) for group in GROUP_ORDER if apl_post.get(group)},
        "excluded_apl_unconfident_reason": "Owner decision 13: APL output rows without a confident transmitter prediction are excluded instead of getting the excitatory fallback sign (calibration/domain-construction choice, not a biological claim). Confident GABA/ACh APL rows keep the existing policy.",
        "p99_syn_count": float(p99),
        "sign_counts_induced_rows": {key: int(value) for key, value in sign_counts.items()},
        "kc_mbon_rows": int(kc_mbon_row.sum()),
        "kc_mbon_pairs": int(pair_keys.size),
        "kc_mbon_synapses": int(local_syn[kc_mbon_row].sum(dtype=np.int64)),
        "channels": len(channels),
        "compartments": len(compartments),
        "compartments_by_label": {label: int(labels.get(label, 0)) for label in ("PAM", "PPL1", "mixed")},
        "root_ids_sha256": _sha256(root_ids),
        "kc_mbon_pairs_sha256": _sha256(root_ids[kc_mbon_pre_local], root_ids[kc_mbon_post_local]),
        "matrix_note": "DAN (PAM, PPL1, PPL2) and DPM output rows are excluded from fast propagation in this domain (spec decision 1), and so are APL output rows without a confident transmitter prediction (owner decision 13).",
    }


def plastic_layout(domain: MushroomBodyDomain) -> PlasticLayout:
    """The domain's plastic KC->MBON pair layout for L3 (spec 6.1): pair positions in the matrix, w0, KC and compartment per pair."""
    return build_plastic_layout(domain.matrix, domain.kc_mbon_pre_local, domain.kc_mbon_post_local, np.flatnonzero(np.isin(domain.groups, KC_GROUPS)),
                                domain.kc_mbon_compartment, domain.compartments)


def golden_view(domain: MushroomBodyDomain) -> dict[str, Any]:
    """The stable, data-derived counts pinned by tests/golden/mushroom-body-domain-v1.json."""
    return {
        "format": "flybrain-mushroom-body-golden",
        "version": 1,
        "summary": domain.summary,
        "channels": [{key: channel[key] for key in ("channel_id", "rank", "glomerulus", "pn_cell_types", "pn_kc_synapses", "kcs_contacted")} | {"pn_count": len(channel["root_ids"])} for channel in domain.channels],
        "compartments": domain.compartments,
    }
