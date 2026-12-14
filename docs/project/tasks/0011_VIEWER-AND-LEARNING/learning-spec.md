# 0011 Track L — learning specification (sprint L0)

Status: **approved by the owner on 2026-12-08** (decisions 1-11 as recommended,
with a clarification to decision 8; see section 11, "Owner decisions").
Amended by owner decisions 12 and 13 (2026-12-08) and 14 (2026-12-10).
Written 2026-12-08. Decision record: [ADR 0003](../../adr/0003-plasticity-mode.md).

Every parameter below is labelled **literature** (with a citation from
section 12, all checked on 2026-12-08) or **modelling assumption** (with a
justification). Numbers marked **data** were computed from the local FlyWire
v783 files; section 2.6 says how.

---

## 1. Goal and non-goals

**Goal.** An opt-in plastic execution mode, `mushroom_body`, in which a
reward signal changes Kenyon cell (KC) → mushroom-body output neuron (MBON)
synapse weights through a simplified three-factor rule:

- presynaptic KC activity leaves an eligibility trace;
- a reward or punishment value, delivered to MB compartments, turns the trace
  into a weight change.

After training, the same odour channel can produce a different MBON answer.
That difference is what modules read as a learned choice.

**Non-goals.**

- **Not a model of fly memory.** It does not model:
  - dopamine receptor kinetics, cAMP signalling, or memory phases (short-term, long-term);
  - the order and timing of odour and dopamine, beyond "the odour comes before the reward";
  - octopamine, sleep, or internal state;
  - learning anywhere except at KC→MBON synapses.

  It is a simplified rule on real structural connectivity. Every result is a
  property of this rule on this graph.
- **No change to the frozen modes.**
  - `reference` and `whole`, in both transmitter modes, keep their equations, weights and results bit for bit.
  - The Topo and Trader golden fingerprints (`tests/golden/`) are invariants (ADR 0003).
- **No learning in Topo or Trader by default.** Learning variants are new, separately selectable strategies (L6, L7).
- **No claims of market skill or biological validity.** UI, reports and exports
  say "simplified model, structural connectivity, modelling assumptions" (the
  export provenance note added in V4 already does this).

## 2. Domain `mushroom_body`

### 2.1 Selection rule (deterministic, from the annotation TSV)

Source: `data/flywire/annotations/Supplemental_file1_neuron_annotations.tsv`
(FlyWire annotations, commit `8587524c…`, Schlegel et al. 2024), restricted
to the 139,255 canonical roots of `flytrader-sparse-v1`. A root is in the
domain when it matches one of these rules. Fields are matched exactly.

| Group | Rule | Count (data) |
|---|---|---:|
| KC | `cell_class == "Kenyon_Cell"` | 5,177 |
| MBON | `cell_class == "MBON"` | 96 |
| DAN, PAM | `cell_class == "DAN"` and `cell_type` starts with `PAM` | 307 |
| DAN, PPL1 | `cell_class == "DAN"` and `cell_type` starts with `PPL1` | 16 |
| DAN, PPL2 | `cell_class == "DAN"` and `cell_type` starts with `PPL2` | 8 |
| APL | `cell_class == "MBIN"` and `cell_type == "APL"` | 2 |
| DPM | `cell_class == "MBIN"` and `cell_type == "DPM"` | 2 |
| PN (input) | `cell_class == "ALPN"` and `cell_sub_class == "uniglomerular"` and `top_nt == "acetylcholine"`, with at least one synapse onto a KC in the canonical graph | 229 |
| **Total** | | **5,837** |

KC subtypes (by `cell_type` prefix):

| Subtype | Count |
|---|---:|
| KCγ (`KCg*`) | 2,489 |
| KCα/β (`KCab*`) | 1,771 |
| KCα′/β′ (`KCapbp*`, `KCa'b'*`) | 917 |

Every annotated MB root is present in the canonical graph (0 missing). Both
hemispheres are included.

**Why only these PNs.** Of the 685 ALPNs, the uniglomerular cholinergic ones
carry 314,285 of the 329,394 ALPN→KC synapses (95.4 %). The excluded ALPNs are:

| Excluded ALPNs | ALPN→KC synapses |
|---|---:|
| Multiglomerular cholinergic | 14,337 |
| GABAergic or glutamatergic | 772 in total |
| Uniglomerular cholinergic with no KC synapse (17 neurons: VP1l+, DL3, VM4 lvPN, VP2 l2PN, V l2PN) | 0 |

Multiglomerular PNs are left out because they do not belong to a single
glomerulus channel (decision 3).

**Order.** Roots ascending by root id. This is the same convention as
`/roots`, so the `positions_checksum` and layout cache from V4 apply unchanged.

**Hop labels for the viewer.**

| Hop | Neurons |
|---|---|
| 0 | PNs |
| 1 | KCs and APL |
| 2 | MBONs, DANs and DPM |

These are labels for the viewer only. They do not come from a breadth-first search.

### 2.2 Induced graph

The domain uses every canonical connection row whose pre- and post-synaptic
roots are both in the domain. Rows are weighted with the existing
`normalized_saturating` transform, with the 99th percentile taken over the
induced rows (p99 = 19 synapses; data), and then pair-aggregated. This is the
same code path as the `tier_*` domains in `scripts/whole_brain_scaling.py`.

| Quantity (data) | Value |
|---|---:|
| Connection rows | 685,884 |
| Synapses | 1,545,788 |
| Pair-aggregated CSR entries | 554,489 |
| **KC→MBON rows / pairs / synapses** | **89,315 / 62,261 / 256,719** |
| KC→MBON synapses per pair, median | 3 |
| KC→MBON pair weight (mV), min / median / max | 0.0046 / 0.0093 / 0.0576 |

Largest class-to-class blocks (rows / pairs / synapses):

| Pre → post | Rows | Pairs | Synapses |
|---|---:|---:|---:|
| KC → KC | 326,685 | 293,762 | 379,338 |
| PN → KC | 26,103 | 25,875 | 314,285 |
| KC → MBON | 89,315 | 62,261 | 256,719 |
| KC → APL | 26,773 | 5,215 | 116,878 |
| APL → KC | 24,693 | 5,194 | 98,654 |
| KC → DPM | 18,723 | 5,175 | 88,051 |
| KC → PAM | 65,682 | 62,337 | 85,527 |
| PAM → KC | 36,941 | 35,563 | 42,911 |
| PPL1 → KC | 11,550 | 10,720 | 16,366 |
| MBON → KC | 11,262 | 10,474 | 13,206 |
| MBON → MBON | 2,471 | 1,343 | 19,983 |

**Modulatory edges (decision 1, recommended).** Rows whose presynaptic root
is a DAN (PAM, PPL1, PPL2) or DPM are **excluded from propagation**: 63,071
rows. These neurons stay in the domain: they are drawn, they define
compartments (section 5), and their incoming input is simulated.

Two reasons:

- In this engine every synapse is a fast current. The transmitter policy
  gives dopamine rows the fallback sign +1, so dopamine would become fast
  excitation. That is the wrong role: in this rule dopamine is the third
  factor, not a fast current.
- The pilot (section 4) shows that these rows alone recruit almost every KC.

This is a **modelling assumption**. It is a domain-construction rule in the
L1 tier selection; the LIF, propagation and weight code is unchanged.

**APL rows without a confident transmitter (owner decision 13, 2026-12-08).**
APL output rows that have no confident transmitter prediction (the rows that
the sign policy would give the excitatory fallback sign +1) are also
**excluded from propagation**: 7,337 rows, 29,332 synapses (data). Of these,
6,702 go onto KCs (section 2.4); the other 635 go onto MBONs (179), DANs (383),
PNs (56) and DPM (17). Confident GABA (−1) and ACh (+1) APL rows are
propagated as before.

- Reason: the fallback-signed rows made a shared KC population that was
  active for every odour, so odours were not separable (section 9.4).
- This is a **calibration and domain-construction choice, not a biological
  claim**. It sits next to decision 1 in `scripts/mushroom_body_domain.py`.
  The domain summary records `excluded_apl_unconfident_rows`, the synapses,
  the rows per target group and the reason.
- The induced counts above are unchanged. Propagated (data, after decisions 1
  and 13): 615,476 rows, 1,417,850 synapses, 497,641 pairs.

### 2.3 Estimated memory and step time

Memory, using the existing preflight formula in
`whole_brain_scaling._estimate_counts`:

| Item | Estimate |
|---|---:|
| Matrix | 554,489 × 12 B + 5,838 × 4 B ≈ 6.7 MB |
| Build temporaries | 685,884 × 32 B ≈ 22 MB |
| Event buffer | 16 MB |
| **Preflight estimate** | **≈ 45 MB** |
| Per plastic session: own copy of the CSR values | 4.4 MB |
| Per plastic session: w₀ and w for 62,261 pairs | 1 MB |
| Per plastic session: eligibility (one float per KC) | 41 KB |

This is small next to `whole` (about 800 MB of service memory in V4).

Step time (dev machine, 20 logical CPUs, 32 GB):

| Source | Time per step |
|---|---|
| **Measured** (pilot below): engine `advance_dynamic_state` on this matrix | **1.8–3.5 ms** (Python loop, one session, no HTTP) |
| Extrapolated from `whole`: gates/V4.md "50 steps 2.2 s", i.e. 44 ms/step at 15.09 M pairs, scaled by pairs | ≈ 1.6 ms |
| Lower bound from `reference`: gates/V4.md strong preset, 100 steps in 0.1 s | ≈ 1 ms (overhead-dominated) |

**Planning figure: ≈ 3 ms per step**, so ≈ 1.5 s for a 500-step trial including
HTTP. Domain preparation reuses the graph that is already loaded, so seconds,
not minutes. L1's gate measures it.

### 2.4 Transmitter facts in the domain (data)

The engine signs rows by edge-level transmitter probabilities
(`edge_transmitter_avg`; confident means max ≥ 0.7 and unique):

| Rows | Result in transmitter mode |
|---|---|
| KC → MBON (89,315), KC → KC (326,685), KC → APL (26,773) | 100 % confident ACh, so +1 |
| PN → KC (26,103) | 25,685 ACh (+1), 85 GABA (−1), 333 fallback (+1) |
| APL → KC (24,693) | 17,848 GABA (−1), 143 ACh (+1), 6,702 fallback (+1) |
| DAN/DPM → domain (63,071) | 57,694 have dopamine as the most likely transmitter, so they fall back to +1 (hence decision 1) |

APL → KC at pair level: 4,322 pairs are net inhibitory, 854 net excitatory and 18
cancel to zero. The net APL→KC weight is −116.2 mV (+237.5 mV in unsigned mode).

Note: the neuron-level `top_nt` column says "dopamine" for 5,172 of 5,177 KCs.
The edge-level predictions used by the engine say acetylcholine. This agrees
with Barnstedt et al. 2016, who found that KC output synapses are cholinergic.
The engine uses only the edge-level values, so the neuron-level label has no
effect. L1 records the discrepancy in the domain metadata.

### 2.5 Pilot evidence (read-only, not a calibration)

Set-up:

- The candidate matrix is built with the engine's own `_row_weights` and
  `_transmitter_signs`, then stepped with `advance_dynamic_state`.
- One glomerulus channel is driven at 20 mV/ms for 20–50 ms, followed by 50 ms with no drive.
- Each figure is the fraction of KCs that spiked at least once.
- No-drive controls: 0 spikes in 1,000 steps in every variant.
- No run reached the safety stop (in the first sweep, at most 4.3 % of neurons spiked in one step).

| Variant | DA1 (20 ms) | DP1m (50 ms) | DL4 (50 ms) | VA2 (50 ms) |
|---|---:|---:|---:|---:|
| unsigned, all rows | 100 % | 100 % | 100 % | 100 % |
| transmitter, all rows | 99.96 % | 99.96 % | 96.2 % | 99.9 % |
| transmitter, no KC→KC | 66.8 % | 64.7 % | 43.1 % | — |
| **transmitter, no DAN/DPM output (recommended)** | **9.4 %** | 13.4 % | **0.15 %** | 12.8 % |
| unsigned, no DAN/DPM output | 100 % | 100 % | 100 % | 100 % |
| transmitter, no DAN/DPM output, no KC→KC, no MBON→KC | 1.8 % | 7.7 % | 0.15 % | 5.8 % |

Observations:

- KCs need sustained input. A 1–10 ms drive (the Topo/Trader stimulus style)
  makes no KC spike. The first KC spikes appear 10–50 ms after drive onset.
- With all rows included, a few KC spikes ignite the whole KC population
  within about 5–30 ms, through excitatory loops.
- The fractions above are counted over the whole 100 ms, so they are an upper
  bound on what a shorter test window would show. L2 chooses the window.

This pilot is evidence for decisions 1 and 2 and for section 4. It is not the
L2 calibration: amplitude, duration and window are chosen in L2.

### 2.6 How the numbers were obtained

These were one-off Python scripts in a scratch folder, not committed. They:

- read the annotation TSV and `flytrader-sparse-v1` (`edge_pre_index`,
  `edge_post_index`, `edge_syn_count`, `edge_neuropil_code`,
  `edge_transmitter_avg`, `root_ids`) read-only;
- applied the rule in 2.1 and counted rows, pairs and synapses by class;
- built the pilot matrix by importing (never modifying)
  `scripts/neural_dynamics.py`.

L1 must reproduce every count in sections 2.1–2.4 exactly and store them in a
golden file. Any difference is a stop-and-report.

## 3. Input channels

- A **channel** is one glomerulus: all selected PNs whose `cell_type` begins
  with `<glomerulus>_`. Data: there are 54 such glomeruli, with 2–15 PNs each,
  in both hemispheres.
- A channel is stimulated by sending the same external current to all of its
  PN roots.
- Channels are labelled "odour channels" in the UI. They are not odours: a
  real odour activates several glomeruli.

**Channel order (deterministic):** total PN→KC synapses descending, then
glomerulus name. The top 16, with PNs / PN→KC synapses / KCs contacted:

| # | Glomerulus | PNs | PN→KC synapses | KCs contacted |
|---:|---|---:|---:|---:|
| 1 | DP1m | 2 | 16,636 | 1,154 |
| 2 | DM1 | 2 | 13,518 | 897 |
| 3 | DC1 | 2 | 11,162 | 942 |
| 4 | VM5d | 9 | 9,599 | 743 |
| 5 | DM2 | 4 | 9,571 | 823 |
| 6 | DA1 | 15 | 9,415 | 692 |
| 7 | DM4 | 2 | 9,368 | 744 |
| 8 | DP1l | 2 | 9,220 | 640 |
| 9 | DL1 | 4 | 9,076 | 665 |
| 10 | VA2 | 2 | 9,068 | 721 |
| 11 | VA3 | 4 | 9,001 | 591 |
| 12 | VC3 | 8 | 8,981 | 786 |
| 13 | DM6 | 6 | 8,376 | 586 |
| 14 | DL2v | 8 | 8,001 | 516 |
| 15 | VA6 | 2 | 7,690 | 579 |
| 16 | VA1d | 6 | 7,087 | 417 |

The remaining 38 glomeruli range down to DL4 (747 synapses, 111 KCs). L1 writes
all 54 to the channel file.

**Odour channels (owner decision 12, 2026-12-08).** The input of a module is an
**odour channel**: a fixed combination of k glomerulus channels, with k between
4 and 8. It is chosen deterministically from a recorded seed and driven
together, which is closer to a real odour than one glomerulus is.

- Single-glomerulus channels stay available for EXPLORE and diagnostics.
- The **calibrated odour set** comes out of L2: the odours that meet the
  section 9.1 targets.
- The odour set is stored in `modules/learning/config/mb-calibration-v1.json`,
  together with the glomeruli of each odour, the drive amplitude, any per-odour
  amplitude factor, the duration and the measured values (see "Calibration
  results").

**Module mapping.** These are application choices, documented in each module's config:

| Module | Tokens | Mapping |
|---|---|---|
| Conditioning (L5) | "odour A" and "odour B" | Two distinct odours drawn per seed from the 16 calibrated odours (section 9.2, decision 14) |
| Trader (L6, learning mode) | State = (return token, trend token): 5 × 3 = **15 states** | One market hour = **one** calibrated odour (decision 14). State index = 3 × return index + trend index, in the order of `Trader.Core.MarketToken` (return: StrongDown, Down, Flat, Up, StrongUp; trend: Down, Flat, Up). State i uses the odour of rank i + 1, so 15 distinct odours; rank 16 is spare. The volatility token is not used in learning mode. The table is stored in the calibration file (`trader_learning_states`) and listed in section 9.4. |
| Trader (frozen) | 10 tokens, 30 states | Unchanged: the frozen Trader keeps its own channels, token order and golden fingerprint. Decision 7 (three tokens together) is superseded for learning mode by decision 14. |
| Topo (L7) | Tokens of the hot/cold variant | Mapped onto the next free calibrated odours; specified in L7 |

## 4. Transmitter mode

`mushroom_body` sessions **require `transmitter_mode = "transmitter"`**. A
request with `"unsigned"` is rejected with `422 UNSUPPORTED_MODE`.

Why:

- **Literature:** KC odour responses are sparse. About 5–10 % of KCs respond to a
  given odour (Lin et al. 2014).
- **Literature:** a negative feedback loop through the GABAergic APL neuron keeps
  them sparse and decorrelated. Breaking it makes responses denser, increases
  overlap between odours, and impairs discrimination of similar odours (Lin et al. 2014).
- **This engine:** a negative sign exists only in transmitter mode. In unsigned
  mode every row is +1, so APL→KC is net excitatory (+237.5 mV summed), and
  the KC→APL→KC loop amplifies instead of inhibits.
- **Pilot:** with DAN/DPM output removed, unsigned mode still recruits 100 % of
  KCs on every channel tested. Transmitter mode recruits 0.15–13.4 %.

Unsigned mode would therefore remove KC sparsening, and with it the basis for
odour-specific learning.

Known limitations (modelling assumptions):

- 27 % of APL→KC rows (6,702) have no confident transmitter prediction. The
  confidence policy is left unchanged. In the `mushroom_body` domain these
  rows, and the other unconfident APL output rows (7,337 in all), are left
  out of propagation instead of getting the fallback sign +1 (owner decision 13,
  section 2.2). APL inhibition then rests on the 17,848 confident GABA rows
  (and 143 confident ACh rows stay excitatory).
- Signing **all** APL rows −1, the variant closest to "APL is GABAergic", was
  too sparse at the tested drives: only 0–2 of the 32 odours reached the band
  (section 9.4). It was not adopted.

## 5. Compartments

Neuropil codes in the data are whole MB neuropils (`MB_CA`, `MB_PED`, `MB_VL`,
`MB_ML`), not the 15 lobe compartments of Aso et al. 2014a. Compartments are
therefore derived from connectivity (decision 5):

- **Compartment = MBON `cell_type`** (both hemispheres pooled). Every KC→MBON
  pair belongs to its MBON's compartment.
- **DAN coverage of a compartment** = the share of all DAN→MBON synapses onto that MBON type, per cluster.
- **Cluster label:**
  - **PAM** or **PPL1** when that cluster's share is ≥ 0.75 (modelling assumption);
  - **mixed** otherwise; mixed compartments use their measured shares (section 6.3).

Result (data). Lobe = main neuropils of the KC→MBON synapses. DAN types listed
are those with ≥ 10 % of the DAN→MBON synapses onto that type.

| Compartment (MBON type) | MBONs | KC→MBON syn | Main KC input | Lobe | DAN→MBON syn | PAM / PPL1 / PPL2 share | Main DAN types | Label |
|---|---:|---:|---|---|---:|---|---|---|
| MBON01 | 2 | 9,022 | γ | ML | 397 | 1.00 / 0 / 0 | PAM01, PAM02 | PAM |
| MBON02 | 2 | 9,931 | α/β | ML | 432 | 1.00 / 0 / 0 | PAM04 | PAM |
| MBON03 | 2 | 15,507 | α′/β′ | ML | 1,820 | 1.00 / 0 / 0 | PAM06, PAM05 | PAM |
| MBON04 | 2 | 6,232 | α′/β′, γ | ML, CRE | 1,118 | 0.88 / 0.11 / 0 | PAM05, PAM06, PAM08, PPL107 | PAM |
| MBON05 | 2 | 20,400 | γ | ML, CRE | 1,485 | 0.99 / 0.01 / 0 | PAM08, PAM07 | PAM |
| MBON06 | 2 | 12,216 | α/β | ML | 1,348 | 0.99 / 0.01 / 0 | PAM10 | PAM |
| MBON07 | 4 | 22,762 | α/β | ML, VL, PED | 1,564 | 0.99 / 0 / 0 | PAM11 | PAM |
| MBON09 | 4 | 32,119 | γ, α′/β′ | ML | 893 | 1.00 / 0 / 0 | PAM12, PAM14, PAM13 | PAM |
| MBON10 | 9 | 1,480 | α′/β′ | ML | 137 | 0.85 / 0.15 / 0.01 | PAM13, PAM05, PAM14, PPL107 | PAM |
| MBON21 | 2 | 3,143 | γ | ML | 353 | 0.99 / 0.01 / 0 | PAM08, PAM07 | PAM |
| MBON24 | 2 | 3,524 | α/β | ML | 289 | 1.00 / 0 / 0 | PAM04 | PAM |
| MBON26 | 2 | 3,276 | α′/β′ | ML, CRE | 762 | 0.96 / 0.04 / 0 | PAM05, PAM08 | PAM |
| MBON27 | 2 | 2,633 | γ | CRE, ML | 234 | 0.99 / 0.01 / 0 | PAM01, PAM08 | PAM |
| MBON29 | 2 | 1,839 | γ | ML | 254 | 0.99 / 0.01 / 0 | PAM08, PAM01 | PAM |
| MBON11 | 2 | 18,360 | γ, α/β | PED | 1,015 | 0.06 / 0.94 / 0 | PPL101 | PPL1 |
| MBON12 | 4 | 12,436 | α′/β′, γ | VL, ML | 482 | 0.02 / 0.98 / 0 | PPL103 | PPL1 |
| MBON13 | 2 | 6,236 | α′/β′ | VL | 294 | 0 / 1.00 / 0 | PPL105 | PPL1 |
| MBON14 | 4 | 20,412 | α/β | VL | 472 | 0 / 1.00 / 0 | PPL106 | PPL1 |
| MBON15 | 4 | 425 | α′/β′ | VL | 45 | 0.13 / 0.87 / 0 | PPL103 | PPL1 |
| MBON15-like | 5 | 1,221 | α′/β′ | VL | 98 | 0.01 / 0.98 / 0.01 | PPL103, PPL105 | PPL1 |
| MBON16 | 2 | 2,692 | α′/β′ | VL, SIP | 142 | 0 / 0.99 / 0.01 | PPL104 | PPL1 |
| MBON17 | 2 | 2,018 | α′/β′ | SIP, VL | 52 | 0 / 0.94 / 0.06 | PPL104 | PPL1 |
| MBON17-like | 2 | 1,278 | α′/β′ | SIP, VL | 21 | 0.05 / 0.76 / 0.19 | PPL104, PPL105, PPL202 | PPL1 (low count) |
| MBON18 | 2 | 9,904 | α/β | VL | 145 | 0 / 0.94 / 0.06 | PPL105 | PPL1 |
| MBON19 | 4 | 859 | α/β, α′/β′ | VL | 27 | 0 / 1.00 / 0 | PPL105 | PPL1 |
| MBON20 | 2 | 1,869 | γ | PED, ML | 32 | 0.19 / 0.78 / 0.03 | PPL101, PPL102, PPL103 | PPL1 |
| MBON23 | 2 | 3,113 | α/β | VL | 57 | 0.02 / 0.96 / 0.02 | PPL105 | PPL1 |
| MBON25,MBON34 | 6 | 714 | γ | ML, PED | 55 | 0.07 / 0.93 / 0 | PPL101, PPL103, PPL102 | PPL1 |
| MBON28 | 2 | 2,025 | α′/β′ | VL, SIP | 84 | 0 / 0.95 / 0.05 | PPL104 | PPL1 |
| MBON30 | 2 | 5,664 | γ | ML, PED | 118 | 0.23 / 0.77 / 0 | PPL103, PPL101 | PPL1 |
| MBON31 | 2 | 3,270 | α′/β′ | VL | 231 | 0.02 / 0.98 / 0 | PPL103 | PPL1 |
| MBON32 | 2 | 4,738 | γ | ML, VL | 290 | 0.03 / 0.97 / 0 | PPL103 | PPL1 |
| MBON35 | 2 | 1,875 | γ | ML | 307 | 0.04 / 0.96 / 0 | PPL103 | PPL1 |
| MBON22 | 2 | 12,938 | γ, α/β | CA, PED | 55 | 0.38 / 0 / 0.62 | PPL202, PAM08, PPL201, PAM05 | mixed |
| MBON33 | 2 | 588 | γ | ML | 176 | 0.43 / 0.57 / 0 | PPL103, PAM12, PAM08 | mixed |

Totals:

| Label | Compartments | MBONs | KC→MBON synapses |
|---|---:|---:|---:|
| PAM | 14 | 39 | 144,084 |
| PPL1 | 19 | 53 | 99,109 |
| mixed | 2 | 4 | 13,526 |
| **Total** | **35** | **96** | **256,719** |

Cross-checks (data):

- PAM→KC synapses fall mainly in `MB_ML` (with `CRE`).
- PPL101/102 fall in `MB_PED`; PPL103–106 in `MB_VL` (PPL103 also `MB_ML`).
- PPL2 falls in `MB_CA`.

The PAM part agrees with the literature: PAM cluster neurons that signal reward
have their output sites mainly in the medial lobes (Liu et al. 2012). The PPL1
localisation is reported from the data only.

The table is produced by L1's selection code and stored in the domain metadata
(golden file).

## 6. Plasticity rule (`kc-mbon-three-factor-v1`)

### 6.1 State per plastic session

| State | Meaning |
|---|---|
| `w0[p]` | Structural pair weight from the domain matrix, for each of the 62,261 KC→MBON pairs `p = (i, j)`. Immutable. |
| `w[p]` | Current weight, initialised to `w0`. Used in propagation, replacing the matrix value of that pair. |
| `e[i]` | Eligibility trace per KC (5,177 values). The rule has no postsynaptic factor, so `e_ij = e_i` for every MBON `j` that KC `i` contacts. Storing it per KC is exact and 12× smaller. |

### 6.2 Eligibility

After every simulated step, inside the shared engine step (L3; one
implementation, never in HTTP code):

```
e[i] ← e[i] · exp(−dt / τe) + s[i]        s[i] = 1 if KC i spiked in this step, else 0
e[i] ← min(e[i], e_max)
```

- Only presynaptic KC spikes count.
- The reward is applied after the trial, so only KC activity *before* the
  reward call can be paired. This keeps the forward order that plasticity
  induction depends on (Hige et al. 2015).
- `reset` clears `e`.

### 6.3 Reward → compartment dopamine

A reward call carries a value `r ∈ [−1, 1]`: positive is reward, negative is
punishment. Dopamine level per compartment `c`:

```
D_c = a_PAM(c) · max(r, 0) + a_PPL1(c) · max(−r, 0)        ∈ [0, 1]
```

- `a_PAM(c)` and `a_PPL1(c)` are the measured shares from section 5. Labelled
  compartments use the label (share 1, other 0); mixed compartments use their shares.
- PPL2 share contributes nothing (PPL2's valence is not used in v1).
- An optional `compartments` map in the call can set `D_c` explicitly (values in [0, 1]) for experiments.

Sign convention:

| Cluster | Signals | Literature |
|---|---|---|
| PAM | reward | A subset of PAM neurons signals sugar reward (Liu et al. 2012) |
| PPL1 | punishment | PPL1 is the source of aversive reinforcement (Claridge-Chang et al. 2009) |

Treating *all* PAM types as reward and *all* PPL1 types as punishment is a
simplification (modelling assumption).

### 6.4 Update (applied only on a reward call)

```
Δw[p] = −η · D_c(p) · e[i(p)] · w0[p]
w[p]  ← clip(w[p] + Δw[p], 0, w0[p])
```

- **Depression only.** Pairing odour with dopamine depresses KC→MBON
  synapses in the stimulated compartment, and the effect is odour-specific
  (Hige et al. 2015). This form replaces the plan's `Δw = −η·R_c·e` with a
  signed `R_c`. A signed `R_c` would *potentiate* synapses on punishment in
  PAM compartments, which v1 has no basis for (decision 4).
- **Scaled by `w0`.** This makes η a relative rate (fraction of the
  structural weight per spike-equivalent). Strong and weak pairs then change
  in proportion, without inventing a physiological weight scale.
- **Bounds `[0, w_max]` with `w_max = w0[p]`.** No pair is potentiated above
  its structural weight in v1.
- **Timing.** Updates happen only inside `POST …/reward`. Nothing changes
  while stepping, so a run with no reward call is bit-identical to the same
  domain with plasticity off.

### 6.5 Reset

- `reset` clears membrane, current, refractory and eligibility, and **keeps `w`**.
- `reset` with `reset_weights: true` also sets `w = w0`.
- `POST …/reset-weights` sets `w = w0` without touching the dynamic state.

### 6.6 Parameters (file `brain/configs/plasticity-v1.default.json`, created in L3)

| Parameter | Default | Source | Justification |
|---|---|---|---|
| plastic set | all 62,261 KC→MBON pairs | literature + data | KC→MBON is the site of dopamine-induced plasticity (Hige et al. 2015). |
| τe | 50 ms (500 steps) | modelling assumption | Must cover one trial up to the reward call. Biological pairing windows are on the scale of seconds; the simulation compresses time. (Written for a drive of ≤ 20 ms. The L2 calibration chose 80 ms drive + 50 ms settle, so a KC that fires early in the drive keeps e^(−130/50) ≈ 7 % of its last increment at the reward; see section 9.5.) |
| e_max | 5 | modelling assumption | Stops a few bursting KCs from dominating an update. |
| η | 0.05 per spike-equivalent | modelling assumption | With one reward and e ≈ 1–3, a pair loses 5–15 % of `w0`; ten paired trials can depress active pairs by more than half. Strong depression after pairing is reported (Hige et al. 2015) but not converted into this unit. |
| r range | [−1, 1] | modelling assumption | Normalised reward; modules scale their own signals into it. |
| cluster threshold | 0.75 share | modelling assumption | Separates the 33 clearly single-cluster compartments from the 2 mixed ones in section 5. |
| w bounds | [0, w0] | modelling assumption | Depression-only v1 (section 6.4). |
| LIF, weights, sign policy | unchanged from `neural-v1.default.json` | literature (Shiu et al. 2024) / existing labelled assumptions | Frozen engine; the learning rule only changes `w`. |

The defaults are fixed by this spec before any run. Changing one needs a
written spec amendment before the evaluation run that uses it (section 9).

## 7. Readout (application choices)

**MBON group response.** For a set of MBONs `G` over a test window,
`score(G)` = mean over `G` of `(Δmembrane + spike_weight × spike count)`.
This is the same definition as the Trader pool score (`PoolOverlay`, V4), with
`spike_weight` taken from the module config.

**Valence groups:**

| Group | Members |
|---|---|
| `avoid` | MBONs of the PAM-labelled compartments (39) |
| `approach` | MBONs of the PPL1-labelled compartments (53) |
| unused | Mixed compartments (4 MBONs) |

**Client setting (decision 15, 2026-12-11):**
- The default is the table above: mixed compartments are unused
  (`modules/learning/config/learning-client-v1.json`,
  `mixed_compartments: unused`). L5 and later use this default.
- L4 had used measured shares by default, following an L4 instruction that
  decision 15 calls a mistake. The L4 numbers in section 9.6 were measured
  that way.
- `measured_shares` stays as a documented, non-default option:
  - a mixed compartment's MBONs count towards `avoid` with weight `share_pam`
    and towards `approach` with weight `share_ppl1`;
  - MBON22 counts 0.38 avoid and 0 approach; MBON33 counts 0.43 avoid and
    0.57 approach;
  - a group score is then the weighted mean.

**Approach value:** `V = score(approach) − score(avoid)`.

Why this mapping: MBONs signal whether to approach or avoid, and the combined
MBON activity biases the choice. Local dopamine changes the balance for one
stimulus (Aso et al. 2014b). In this model, reward depresses the avoid-group
response to the paired odour channel, so V for that odour rises. Calling the
PAM-compartment MBONs "avoid" follows this logic. It is a labelled
application choice, not a claim about each individual MBON type (decision 6).

**Per module:**

| Module | Readout |
|---|---|
| Conditioning | "approach" if V > 0, else "avoid"; V is also reported as a number. |
| Trader | One trial per hour on the odour of the hour's (return, trend) state (section 3, decision 14). BUY if V > +δ, SELL if V < −δ, otherwise HOLD. δ = 10 % of `score(approach) + score(avoid)` (absolute values), the same dead-zone idea as the frozen Trader. Because each state has its own odour, learning acts per state: a reward depresses the KC→MBON pairs of that state's KC pattern only (overlaps ≤ 0.40). |
| Topo hot/cold (L7) | "warmer" if V > 0 for the proposed move. Details in L7. |

## 8. API sketch for L1/L3 (versioned `/api/v1`, additive only)

All additions are optional fields or new routes. Existing requests and
responses are unchanged, and OpenAPI tests cover the new schemas.

**L1:**

- `POST /api/v1/brain/sessions` accepts
  `{"execution_mode": "mushroom_body", "transmitter_mode": "transmitter"}`.
  - `"unsigned"` → `422 UNSUPPORTED_MODE`.
  - Domain prepared lazily, with preflight (`503 GRAPH_NOT_READY` as today).
- `/brain/info` lists the domain with its counts, the domain fingerprint, and
  the channel list (glomerulus, root ids).
- `GET /api/v1/brain/sessions/{id}/channels` returns the ordered channels and
  their roots. Stimuli are still sent as root entries through `/step`, so the
  step contract does not change.
- Limits: the existing `max_sessions` (4) applies.

**L3 (implemented 2026-12-11; the contract in `docs/brain-service-integration.md`):**

| Route | Body → result | Errors |
|---|---|---|
| `POST /sessions` with `"plasticity": true` | Only valid for `mushroom_body`; the response and `GET /sessions/{id}` carry `"plasticity"` | `422 PLASTICITY_UNSUPPORTED_MODE` for other modes; `429 RESOURCE_LIMIT_EXCEEDED` above `max_plastic_sessions` |
| `POST /sessions/{id}/reward` | `{"value": r, "compartments": {"MBON01": 0.5, …}?}` → `{dopamine (per compartment), pairs_changed, sum_abs_dw, weights {min_ratio, mean_ratio, max_ratio, pairs_below_w0}, weights_sha256, reward_count, trial_count, reward_wall_seconds}` | `422 INVALID_REWARD` (r outside [−1, 1], non-finite, D outside [0, 1]), `422 UNKNOWN_COMPARTMENT`, `409 PLASTICITY_NOT_ENABLED`, `409 SESSION_BUSY` |
| `GET /sessions/{id}/plastic-weights` | `{format: "flybrain-plastic-weights", version: 1, rule, parameters, plasticity_config_version, plasticity_config_sha256, domain_fingerprint, calibration_fingerprint, pair_count, pairs_order, w0_sha256, weights_f32_b64, weights_sha256, reward_count, trial_count}` | `409 PLASTICITY_NOT_ENABLED` |
| `PUT /sessions/{id}/plastic-weights` | Same body | `409 WEIGHTS_FINGERPRINT_MISMATCH` (any identity field: domain or calibration fingerprint, rule, parameters, config sha, pair list), `422 WEIGHTS_CHECKSUM_MISMATCH`, `422 WEIGHTS_OUT_OF_BOUNDS` (any w outside [0, w0]), `422 WEIGHTS_INVALID` |
| `POST /sessions/{id}/reset-weights` | `w = w0`, counters 0; dynamic state and traces untouched | `409 PLASTICITY_NOT_ENABLED` |
| `POST /sessions/{id}/reset` | `{"reset_weights": false}` (default keeps weights; traces always cleared) | `409 PLASTICITY_NOT_ENABLED` for `reset_weights` on a frozen session |

Not implemented in v1: switching plasticity on or off for an existing session
(`POST /sessions/{id}/plasticity`). A session is created plastic or frozen.
A plastic session without reward calls is bit-identical to a frozen one.

**New service limits** (in `brain-service-v1.default.json`, never raised to make a test pass):

| Limit | Default | Notes |
|---|---:|---|
| `max_plastic_sessions` | 2 | — |

**Domain fingerprint:** sha256 over

- the source manifest sha256,
- the domain rule version,
- the ascending root ids,
- the plastic pair list,
- `w0` as float32.

As implemented (L2/L3), the fingerprint is the one in the calibration file
(`scripts/mb_calibration.py::domain_fingerprint`). It covers the source
manifest, rule version, root ids, plastic pair list, transmitter mode and the
sha256 of the whole propagation matrix, so `w0` is included. Exported weights
also carry `w0_sha256` (float32) and the sha256 of the calibration file.

**Learned state** (local only, `data/learning/`, git-ignored):

- Path: `data/learning/<module>/<run-id>/`, holding `weights.json` (the
  export body above) and `metadata.json`.
- `metadata.json` provenance:
  - dataset "FlyWire FAFB v783" and domain fingerprint;
  - rule and parameters;
  - seed, trial count and reward count;
  - module and protocol;
  - git commit, app version and UTC time;
  - the note "simplified model; learned weights are model state, not biological memory".
- Import refuses a fingerprint, rule or checksum mismatch.

## 9. Experiments and acceptance metrics (fixed before any run)

### 9.1 L2 calibration targets

| Target | Value | Source |
|---|---|---|
| KC active fraction per odour channel (≥ 1 spike in the test window) | **2 %–10 %** | Literature: "~5–10 %" of KCs respond to a given odour (Lin et al. 2014). The lower bound of 2 % is a modelling assumption. |
| Overlap: Jaccard index of the active KC sets of every pair of selected odours | **mean ≤ 0.20, max ≤ 0.40** | Modelling assumption, based on: different odours activate distinct KC patterns (Honegger et al. 2011), and KCs sample glomeruli in apparently random combinations (Caron et al. 2013). |
| Safety | No `RUNAWAY_ACTIVITY` or safety stop. No-drive control silent (0 spikes in 1,000 steps). | Existing invariants |
| Determinism | Replay gives identical active sets | Existing invariant |

- **Odour candidates (decision 12):** N = 32 odours of k = 4–8 glomeruli each,
  drawn with a recorded seed, with no duplicate combinations.
- **Knobs:**
  - drive amplitude (≤ 100 mV/ms, the service limit), searched over one global grid;
  - drive duration (20–80 ms), on the same grid;
  - a fixed settle period, so the test window is drive plus settle.
  - Only if fewer than 10 odours reach the band: one amplitude factor per
    odour (0.5–2.0), recorded in the calibration file.
- **Calibrated odour set:** odours in the band, selected greedily in candidate
  order while the overlap limits hold. Aim for 16.
- **Go:** at least 15 calibrated odours (the learning Trader needs 15
  distinct odours, one per state; decision 14). Before decision 14 the
  minimum was 10.
- **Also reported, not a gate criterion:** single glomeruli (Part A, diagnostic).
- **No longer a target (decision 14):** three odours driven together. One
  market hour is now one odour, so the combined fraction of three odours is
  not used. The measurements stay in section 9.4 as history: KC recruitment is
  strongly supra-linear (3–4 % per odour, 33–86 % for triples).
- **No graph changes:** the spec fallbacks (removing KC→KC or MBON→KC rows, an
  APL gain, any change to the domain graph) are not approved (decision 12). If
  the targets cannot be met, L2 stops and reports.

### 9.2 L5 Conditioning

**Seeds.** 12 seeds (≥ 10; decision 9), seeds 1–12. Pilot or tuning runs, if
any, use seeds 1001+ and are reported separately.

A seed `s` deterministically picks:

- an ordered pair (A, B) of distinct calibrated odours, drawn without
  replacement with `numpy.random.default_rng(s)` from the 16 odours of the
  calibration file (all 16, including the Trader's spare; decision 14);
- the training order (a random interleaving of 10 A and 10 B trials).

**Trial.**

1. `reset` (weights kept).
2. Drive the odour (all PN roots of its glomeruli, at its calibrated amplitude) for the calibrated duration, then settle for the calibrated settle period.
3. Read V over the calibrated test window.
4. Reward call if the protocol says so.

**Protocol per seed and condition:**

| Phase | Trials | Reward |
|---|---|---|
| Pre-test | A, B | None |
| Training | 20 (10 A, 10 B) | Only A rewarded: r = +1 after each A trial, none after B |
| Post-test | A, B | None |

**Discrimination index** (score units, i.e. mV-equivalent):

```
DI = [V_post(A) − V_pre(A)] − [V_post(B) − V_pre(B)]
```

Positive means the trained channel moved towards "approach" more than the
control channel. The normalised version `DI / (|V_pre(A)| + |V_pre(B)| + 1e-9)`
is also reported.

**Conditions:** trained, plus four controls on the same seeds:

| Control | What changes |
|---|---|
| Shuffled reward | The same 10 rewards, assigned to 10 trials chosen at random from the 20 (seeded) |
| Zero reward | Reward calls with r = 0 |
| Plasticity off | Same protocol, rewards not applied |
| Random weight perturbation | After pre-test, depress random KC→MBON pairs (seeded) until the total `Σ|Δw|` equals the trained run's total for that seed, then post-test |

**Statistics:**

- For each control, a one-sided Wilcoxon signed-rank test on the per-seed
  paired differences `DI_trained − DI_control`, with Holm correction across the 4 controls.
- With 12 seeds the smallest exact one-sided p is 1/4096, so α = 0.01 is reachable.

**Pass (all required):**

1. Holm-corrected p < 0.01 for all four controls.
2. Median `DI_trained` > 0, and at least 10 of 12 seeds have `DI_trained` > 0.
3. Zero-reward and plasticity-off runs leave the weights bit-identical (sanity check; their DI must then be exactly 0).

Anything else is a **fail**, reported as a negative result.

**Pre-registration (2026-12-12).**
- File: `modules/learning/experiments/conditioning-v1/protocol.json`,
  written by `scripts/conditioning_protocol.py`.
- Committed in `d5d8774e60eece83012cc64ce3a7773af9a17cd9`, before any real L5 run.
- SHA-256 of the file: `65d748d9cd96b3bbd7b4e50fac8232a538df2600d83b4d393ac4d6375fd0dfd4`.
- From this commit on, the protocol, the metric and the pass criteria do not
  change. Every run stores the SHA-256, and the analysis refuses runs made
  with another protocol.

The file makes these points of this section concrete:
- **Seeded draws.** Each seed's draws are written into the file: the pair
  (A, B), the training order, the 10 shuffled-reward trials and the
  perturbation seed. They come from one `numpy.random.default_rng(seed)`, in a
  fixed call order. The .NET runner reads them from the file, and a test
  regenerates them.
- **Odour pairs.** There is no overlap filter beyond the calibration: every
  pair of the 16 odours already meets max Jaccard ≤ 0.40. Each seed's Jaccard
  is recorded (0.022–0.182).
- **Learning condition.** After each B trial there is a reward call with
  r = 0. L3 proves this is the same as no call: weights, traces and state stay
  bit-identical.
- **Plasticity off.** A frozen session (plasticity not enabled), so no reward
  call is possible.
- **Random perturbation.**
  - Generator: SplitMix64(perturbation seed), with a Fisher–Yates order over
    all pairs with w0 > 0, and another over the learning run's per-pair
    depression fractions.
  - Pairs are depressed in that order until Σ(w0 − w) equals the learning
    run's total.
  - It is applied by weight import after the pre-test. This condition has no
    training trials.
- **Readout.** Mixed compartments are unused (decision 15).
- **Smoke test.** The gate smoke test uses pilot seeds 1001–1002 with 6
  training trials, learning and zero reward only. It is not part of the
  result.

**Outcome (official run, 2026-12-12): PASS.**

The full pre-registered protocol ran once:
- 12 seeds × 5 conditions, 60 runs, one session at a time;
- 66.6 min of run steps, about 3.3 s per trial.
- This machine was about 3× slower than in L4, so the run took longer than
  the 30–40 min estimate.

The files are `modules/learning/experiments/conditioning-v1/summary.json`
and `results.md`. Raw runs stay local in `data/learning/conditioning/`.

| Criterion | Value | Met |
|---|---|---|
| Holm-adjusted p < 0.01 for all four controls | 0.000977 for each control (raw exact p 1/4096: all 12 paired differences positive) | yes |
| Median DI_learning > 0 | +1.642 | yes |
| ≥ 10 of 12 seeds with DI_learning > 0 | 12 of 12 (range +0.678 to +2.385) | yes |
| Zero reward and plasticity off: weights bit-identical, DI exactly 0 | all 12 seeds | yes |

**Other conditions (median DI):**
- shuffled reward −0.022 (6 of 12 seeds > 0);
- random perturbation +0.039 (6 of 12 seeds > 0);
- zero reward and plasticity off 0.

**Approach and avoid group changes** (median post − pre, learning
condition). Decision 15: these are reported, not corrected.
- A: avoid −3.463, approach −1.605. The approach group falls as well,
  through the network, because PPL1 weights do not change. V(A) rises
  because the avoid group falls about twice as much.
- B: approach −0.175, avoid −0.328.
- Shuffled reward lowers both groups for both odours, because rewards fall on
  A and B trials alike.

**Reporting note.** For seeds 6 and 10, `pairs_depressed` in the
perturbation records reads 62,261, a counting bug since fixed. The true
counts are 789 and 890 changed pairs. Σ|Δw| matches the learning run on every
seed, and the weights and DI are unaffected (`results.md`).

**What this means.** In this simplified model, the three-factor rule with the
pre-registered readout passes the pre-registered criteria for this paired
reward-learning task. It is not a claim about the behaviour of real flies.
The calibrated odours are glomerulus combinations, and the approach/avoid
mapping is an application choice (decision 6).

### 9.3 L6 Trader walk-forward

**Data and split.** The Trader module's 2024 hourly series, the same data as the frozen Trader:

| Phase | Period | Weights |
|---|---|---|
| Train | Jan–Jun 2024 | Plasticity on |
| Test | Jul–Dec 2024 | Weights exported at the end of June and imported with plasticity **off**. No tuning on the test half. |

**Token encoding (decision 14).** The same token computation as the frozen
Trader (past data only, 745-hour warm-up). Learning mode uses the return and
trend tokens only: the hour's state (one of 15) selects **one** calibrated
odour (section 3), driven at its calibrated amplitude for the calibrated drive
and settle (section 9.4). The volatility token is not used. The frozen Trader
(30 states) is unchanged.

**Decision.** At the close of hour t, on V (section 7). Executed at the open
of t+1, with the same trading rules: 10,000 USDT, all-in/all-out, 0.1 % fee.

**Reward without look-ahead.**

(Amended by the owner decision of 2026-12-08, see section 11.)

- `R_{t+1}` = log return of hour t+1: from the open of t+1 (where decision t
  is executed) to the open of t+2, which is the close of hour t+1.
- `r_t = clip(R_{t+1} / (2 · σ24_t), −1, 1)`, where σ24_t is the 24 h hourly
  volatility known at t.
- **The reward does not depend on the action taken.** It is the market outcome
  of the state (the token combination) shown in trial t. Positive outcomes
  depress the avoid group (PAM compartments) for that state's KC pattern, and
  negative outcomes depress the approach group (PPL1 compartments).
- **Order of operations, one trial per hour:**
  1. reset (weights kept);
  2. run trial t;
  3. read V and log decision t;
  4. once hour t+1 has closed, apply the reward `r_t` to the session;
  5. only then reset and run trial t+1.
- The eligibility traces therefore still belong to trial t when its reward
  arrives, and are cleared by the reset before trial t+1.
- No look-ahead: decision t uses only data up to the close of hour t. `R_{t+1}`
  is known at the close of hour t+1, which is exactly when decision t+1 is
  made. So the reward is applied no earlier than its data exists, and every
  decision is logged before any later return is used.
- A test on synthetic data checks this ordering (gate addition already in the plan).

**Baselines and controls** (same test half and costs):

- buy & hold;
- 24 h momentum (long if the 24 h return > 0);
- random (20 seeds, report the median);
- frozen fly (the existing strategy);
- zero-reward fly;
- shuffled-reward fly (5 runs, train-half rewards permuted across hours, seeds 1–5).

**Reported:** net return, max drawdown, number of trades and hourly Sharpe
ratio, for the test half (the train half is shown separately and not used for
the verdict).

**Positive result:** the learning fly's test net return is higher than **every** one of

- frozen fly,
- zero-reward fly,
- all 5 shuffled-reward flies,
- the random median.

Anything else is **negative**. Even a positive result is one asset over one
half-year. It is reported as "this rule on this graph beat its controls in
this period", never as evidence of market skill. Beating buy & hold is reported
but not required.

**Compute estimate (measured 2026-12-11 on the dev machine: 20 logical CPUs, 32 GB).**

- **One trial** is reset, 800 drive steps and 500 settle steps (1,300 steps of
  0.1 ms). Two measurements:
  - **1.1–1.5 s** in the running brain service, from the .NET client in the
    L2 gate (3 odours, spikes recorded every 100 steps);
  - 2.6 s in the engine and 3.3 s through an in-process test client
    (`TrialRunner` / FastAPI `TestClient`, 6 odours). This is slower, so it
    is used as the upper bound.
- **Trials per run.**
  - Train half: Jan–Jun 2024 = 4,368 hourly trials.
  - Test half: Jul–Dec 2024 = 4,416 hours. With weights frozen and a reset
    before every trial, each trial depends only on the state, so the test half
    needs **15 trials** (one per state, cached).
- **Runs on the learning domain.**
  - The learning fly and the 5 shuffled-reward flies each run the full train
    half.
  - The zero-reward fly leaves the weights bit-identical (an L3 invariant),
    so its 15 state trials cover both halves. The L3 test that proves the
    invariant guards this shortcut.
  - The frozen fly, buy & hold, momentum and the random baselines do not use
    the learning domain.
  - In total 6 × 4,368 + 7 × 15 ≈ **26,300 trials**.
- **Total.**
  - Sequential through the service: 26,300 × 1.4 s ≈ **10 h** (upper bound
    26,300 × 3.3 s ≈ 24 h).
  - The 6 runs are independent. As 6 parallel processes (about 1 GB each),
    one run takes 4,383 × 1.4 s ≈ **1.7 h** of wall time (upper bound 4 h),
    which fits one night.

**Keeping the gate fast.**
- **Gate (L6 sprint):**
  - fake-client tests of the protocol: no look-ahead, reward before trial t+1,
    15-state mapping, test-half caching;
  - one **reduced real-brain run**: the first 24 train hours of the learning
    fly plus the 15 cached test states, about 39 trials ≈ **1 min** (upper bound 2–3 min). It
    asserts that it completes, that weights change only on rewarded trials,
    and that a replay is identical.
- **Overnight, outside the gate:**
  - the full walk-forward with all controls, as a separate script
    (`scripts/l6_walk_forward.py`, one process per run, resumable from
    per-run checkpoints under `data/learning/trader/<run-id>/`);
  - it writes `modules/learning/experiments/trader-v1/summary.json`;
  - the gate only checks that this summary, if present, matches the
    calibration fingerprint.
- If the overnight budget is too tight, the first lever is a shorter settle
  window (section 10). It needs a re-measurement of the 16 odours, because
  the active-KC window would change.

**Pre-registration (2026-12-13).**
- File: `modules/learning/experiments/trader-v1/protocol.json`, written by
  `Learning.Experiments trader-protocol` (`Trader.Learning.TraderLearningProtocolWriter`).
- Committed in `955f2993d2ac2b0881cf123569575878d01412d2`, before any real L6 run.
- SHA-256 of the file: `98bd4b6adec41afb4a57f341f8e57da79af750f16c61091298f3f3b4001ccf79`.
- From this commit on, the protocol, the metrics and the pass criteria do not
  change. Every run stores the SHA-256. The runner refuses other market files,
  another calibration or readout, another frozen-Trader config, or a schedule
  whose hash differs. A test regenerates the file byte for byte.

The file makes these points of this section concrete:
- **Train half.** The data start on 2024-01-01 and the tokens need 745 hours
  of warm-up. The first train hour is therefore 2024-02-01 01:00 UTC, the
  last is 2024-06-30 23:00. That gives 3,623 train trials, not the 4,368
  hours of the compute estimate. The test half has 4,416 hours.
- **Reward.** `R_{t+1} = ln(close/open)` of hour t+1. `σ24_t` is the frozen
  Trader's 24 h volatility at the close of t; `r = 0` if `σ24_t ≤ 0`.
- **Last train hour.** Its hour t+1 closes in the test half, so it gets no
  reward call: no test-half price enters training. That leaves 3,622
  rewarded trials.
- **Train decisions.** A plastic fly's decision for hour t comes from trial
  t's V, read before reward r_t.
- **Frozen test half.** After the train half the weights are checkpointed.
  They stay in the same session, which gets no further reward call. Weights
  change only on a reward call (L3), and the run checks that the final
  weights checksum equals the trained one.
- **Shuffled reward.** The learning rewards are permuted across the 3,622
  rewarded hours with SplitMix64(seed) and Fisher–Yates, as in L5. Seeds 1–5;
  the hash of each permutation is in the file.
- **Frozen fly.** The existing frozen Trader strategy, as this section says.
  A mushroom-body fly with plasticity off keeps w0, so it equals the
  zero-reward fly.
- **Momentum.** BUY if the 24 h log return is > 0, SELL if it is < 0. The
  module's trend-token momentum is reported only.
- **Random.** `Trader.Core.RandomStrategy(seed, 0.1)`, seeds 1–20, median of
  the test returns.
- **Hourly Sharpe.** Mean / population std of the hourly equity returns, not
  annualised.
- **Train trials per state.** Fixed by the data. The smallest count is 29
  (state R++ T−), so no state has fewer than 20 train trials.
- **Execution.** Decision 16: 3 instances on ports 8766–8768, one job per
  instance at a time, a checkpoint every 100 train trials.
- **Smoke test.** The gate runs the first 24 train hours of the learning fly
  and the 15 test states on one instance. It is not part of the result.

#### Result (2026-12-14): NEGATIVE

- **Run.** The official run used 3 instances (ports 8766–8768, decision 16)
  and took 314 min wall clock, 15.6 h of run steps.
  - The learning fly needed 2.75 s per trial.
  - Every run checked: protocol SHA `98bd4b6a…`, 3,622 reward calls,
    weights frozen in the test half, no weight change on a zero reward.
- **Analysis.** `scripts/analyze_trader_learning.py`, output in
  `modules/learning/experiments/trader-v1/summary.json` and `results.md`.
  Raw runs stay in `data/learning/trader/`.

| Strategy | Test return (Jul–Dec) | Max DD | Trades | Train return (Feb–Jun) |
|---|---|---|---|---|
| Learning fly | +48.55 % | 28.65 % | 1 | −14.56 % |
| Shuffled-reward flies (seeds 1–5) | +48.55 % each | 28.65 % | 1 | −11.53 … −26.41 % |
| Zero-reward fly | +0.00 % | 0 % | 0 | +0.00 % |
| Frozen fly (existing Trader) | +35.82 % | 27.70 % | 21 | +40.97 % |
| Buy & hold | +48.55 % | 28.65 % | 1 | +49.37 % |
| Momentum (24 h return) | −22.83 % | 33.37 % | 429 | −19.59 % |
| Random, median of 20 | −0.03 % | 23.74 % | 219.5 | +4.25 % |

Criteria (strict `>`):
- Learning fly > frozen fly: yes.
- Learning fly > zero-reward fly: yes.
- Learning fly > every shuffled fly: **no** (all six are equal).
- Learning fly > random median: yes.

The verdict is **NEGATIVE**.

**Reading.**
- At w0, V is negative in all 15 states, so every state's action is SELL.
- Training raises V in every state by +2.0 to +5.3, so every state's action
  becomes BUY. This includes states whose mean train reward was negative:
  - R++ T+ (mean −0.167) changed by +5.04;
  - R++ T− (mean −0.088) changed by +2.30.
- The 5 shuffled-reward flies end with the same all-BUY table. So the change
  depends on the reward distribution as a whole (3,622 rewards with a mean of
  +0.013, the same values for every shuffle), not on which state was
  rewarded with what.
- In the test half the learning fly is therefore buy & hold: one trade and
  the same equity curve. It beats the frozen fly, the zero-reward fly and
  the random median only because BTC rose in Jul–Dec 2024.
- This rule, with these odours and this reward, learned no state-specific
  value of market states in Feb–Jun 2024.
- This is one rule on one graph, one half-year and one asset. The result is
  not evidence for or against market skill.

### 9.4 Calibration results (final, 2026-12-11): targets met

**Status: L2 passed.** The section 9.1 targets (after decision 14) are met on
the `mushroom_body` domain after decision 13 (fingerprint `81cf4032…`, 5,837
neurons, 5,177 KCs). The calibration file
`modules/learning/config/mb-calibration-v1.json` is written by
`scripts/mb_calibration.py --write`. It is deterministic: the guarded test
`FLYBRAIN_RUN_MB_CALIBRATION=1` reproduces it byte for byte (25 min with 12
workers on the dev machine).

**Method.** The same runner, seeds and grids as in the history below:
- candidate seed 20261208, 32 candidates of 4–8 glomeruli;
- A ∈ {2, 3, 5, 10, 20, 40, 100} mV/ms and D ∈ {20, 30, 40, 50, 60, 80} ms;
- settle S = 50 ms;
- a KC is active if it spikes at least once in D + S.

The setting is chosen by most selected odours, then most odours in the band,
then the gentlest drive. Per-odour factors were not needed.

**Result.**
- Selected setting: **A = 40 mV/ms, D = 80 ms (800 steps), S = 50 ms (500
  steps)**. No per-odour amplitude factor (all 1.0).
- 25 of the 32 candidates are in the band. The greedy selection under the
  overlap limits stops at the aim of 16.
- Overlap of the 16: mean Jaccard **0.084**, max **0.293** (limits 0.20 / 0.40).
- No-drive control: 0 spikes in 1,000 steps. No unsafe status in any run of
  the grid.
- Part A (single glomeruli, diagnostic): best global setting 20 mV/ms for
  50 ms, with 6 of 54 glomeruli in the band.
- The 16 odours are the same odours, with the same KC sets, as in the
  decision-13 diagnostic run. Only the triple target has gone.

| Rank | Odour | Glomeruli | PNs | Active KCs | KC fraction | Max Jaccard to another odour |
|---:|---|---|---:|---:|---:|---:|
| 1 | odour-01 | DC3, VA7m, DL2d, DL5, VM4, VP1d | 30 | 177 | 3.42 % | 0.143 |
| 2 | odour-03 | DP1l, VC2, VL2p, DM3, DL3 | 15 | 106 | 2.05 % | 0.095 |
| 3 | odour-04 | DA1, VA3, DM6, VM5v | 31 | 181 | 3.50 % | 0.266 |
| 4 | odour-07 | VC3, DL2v, VA4, VA7m, VA5, VM1, VM7v, VL1 | 40 | 367 | 7.09 % | 0.183 |
| 5 | odour-08 | DM2, VA6, VM3, VM7v | 14 | 108 | 2.09 % | 0.124 |
| 6 | odour-09 | VM5d, DA1, VM6, VA5, VC1, VM4, DA2 | 50 | 371 | 7.17 % | 0.183 |
| 7 | odour-11 | DL1, VM6, VL2p, VA1v | 17 | 114 | 2.20 % | 0.104 |
| 8 | odour-13 | VA3, VA1d, DC2, D, VA1v, VM7v, DA4l, DL4 | 37 | 351 | 6.78 % | 0.252 |
| 9 | odour-14 | DP1l, VA3, VL2a, VC4, VA7l, DA4l | 17 | 213 | 4.11 % | 0.182 |
| 10 | odour-15 | DA1, VA4, DC2, VM5v, VM4, DL4 | 34 | 166 | 3.21 % | 0.266 |
| 11 | odour-16 | DA1, D, VA1v, VM7v, DM3, DA4l | 38 | 205 | 3.96 % | 0.252 |
| 12 | odour-17 | DC1, DL1, VA6, VA1d, D, VM3, VM1 | 28 | 448 | 8.65 % | 0.293 |
| 13 | odour-18 | DM2, VC3, VM7d, VC4 | 22 | 127 | 2.45 % | 0.124 |
| 14 | odour-19 | VA4, VM3, DM5, V, VC1, DA2 | 26 | 142 | 2.74 % | 0.114 |
| 15 | odour-22 | DP1m, DC1, D, VM7d, VM3, VA5, DA4m, VL1 | 29 | 404 | 7.80 % | 0.293 |
| 16 | odour-23 | VM5d, VA4, DL2d, VM5v | 27 | 130 | 2.51 % | 0.133 |

**Learning Trader states (decision 14),** stored as `trader_learning_states`
in the calibration file. State index = 3 × return index + trend index, in the
order of `Trader.Core.MarketToken`. Odour = rank state index + 1. The spare
odour is odour-23 (rank 16).

| State | Return token | Trend token | Odour |
|---:|---|---|---|
| 0 | ReturnStrongDown | TrendDown | odour-01 (rank 1) |
| 1 | ReturnStrongDown | TrendFlat | odour-03 (rank 2) |
| 2 | ReturnStrongDown | TrendUp | odour-04 (rank 3) |
| 3 | ReturnDown | TrendDown | odour-07 (rank 4) |
| 4 | ReturnDown | TrendFlat | odour-08 (rank 5) |
| 5 | ReturnDown | TrendUp | odour-09 (rank 6) |
| 6 | ReturnFlat | TrendDown | odour-11 (rank 7) |
| 7 | ReturnFlat | TrendFlat | odour-13 (rank 8) |
| 8 | ReturnFlat | TrendUp | odour-14 (rank 9) |
| 9 | ReturnUp | TrendDown | odour-15 (rank 10) |
| 10 | ReturnUp | TrendFlat | odour-16 (rank 11) |
| 11 | ReturnUp | TrendUp | odour-17 (rank 12) |
| 12 | ReturnStrongUp | TrendDown | odour-18 (rank 13) |
| 13 | ReturnStrongUp | TrendFlat | odour-19 (rank 14) |
| 14 | ReturnStrongUp | TrendUp | odour-22 (rank 15) |

**Checks in the gate.**
- `tests/python/test_mb_calibration.py`: schema and internal consistency of
  the file, 15 distinct state odours, and token names equal to the C# enum.
- `tests/python/real/test_mb_calibration_real.py`: re-measures all 16 odours
  through the service. It checks the same KC sets, the band, the overlaps,
  no unsafe status, identical replay, a silent no-drive control and the
  15-state table.
- .NET real-brain tests: the odour endpoint serves the file and the EXPLORE
  "Calibrated odour" preset runs with the calibrated drive.

#### History: after decision 13, before decision 14 (2026-12-09): triple target not met

Kept because decision 14 asks for it. Three odours driven together (the
Trader-hour encoding of decision 7) were a stop condition then. KC recruitment
is strongly supra-linear: each odour activates 3–4 % of KCs, three together
activate 33–86 %. Decision 14 resolved this: one odour per hour.

**Status then: L2 blocked.** On the decision-13 domain, 16 odours meet the band and
both overlap limits, so the go criterion (≥ 10 odours) is met. But the owner's L2
instruction also requires three odours driven together (one Trader hour,
decision 7) to activate ≤ 20 % of KCs, and **no measured triple meets it** at
the selected setting. `modules/learning/config/mb-calibration-v1.json` is
therefore not written, the calibrated-odour endpoint answers
`503 CALIBRATION_NOT_READY`, and the EXPLORE preset entry is not added. No
target was loosened.

**Method.** Same runner, seeds and grids as before (section "History" below):
candidate seed 20261208, triple seed 20261209, A ∈ {2, 3, 5, 10, 20, 40, 100}
mV/ms, D ∈ {20, 30, 40, 50, 60, 80} ms, settle 50 ms. Domain fingerprint
`81cf4032…` (5,837 neurons, 5,177 KCs). Triples are driven by the union of the
three odours' PNs for the selected drive duration, then the settle period. Two
sets are measured: all 30 Trader token triples (odours 1–5 × 6–8 × 9–10,
section 3) and all 560 triples of the 16 selected odours. Result file:
`calibration/mb-calibration-v1.decision13.diagnostic.json` (reproduced byte for
byte by `FLYBRAIN_RUN_MB_CALIBRATION=1`, about 35 min with 12 workers).

**Results.**
- No-drive control: 0 spikes. No run hit a safety stop, triples included.
- Part A (single glomeruli, diagnostic): best global setting 20 mV/ms for 50 ms,
  6 of 54 glomeruli in the band (6 with a per-glomerulus amplitude).
- Part B: 16 odours selected without per-odour factors. Selected setting:
  40 mV/ms, 80 ms, which has the most odours in the band (25). Mean / max
  Jaccard of the selected odours: **0.084 / 0.293** (limits 0.20 / 0.40).
- Triples at the selected setting:

  | Set | Count | Within 20 % | Min | Median | Max |
  |---|---:|---:|---:|---:|---:|
  | Trader token triples | 30 | 0 | 55.5 % | 73.1 % | 82.7 % |
  | All triples of the 16 odours | 560 | 0 | 33.3 % | 79.6 % | 86.5 % |

**Check over the whole grid (exploration, not committed).** Choosing the
setting differently does not fix the triples. A scratch script measured the
30 Trader triples at every grid setting that selects ≥ 10 odours (same
candidates, same selection rule):

| Setting | Selected | Single odour median / max | Trader triples within 20 % | Triple min / median / max |
|---|---:|---|---:|---|
| 20 mV/ms, 40 ms | 13 | 3.5 % / 7.8 % | 0 | 23.9 / 66.9 / 78.5 % |
| 20 mV/ms, 50 ms | 16 | 2.9 % / 9.7 % | 0 | 59.1 / 76.2 / 79.5 % |
| 20 mV/ms, 60 ms | 16 | 3.0 % / 6.0 % | 0 | 66.0 / 78.6 / 80.3 % |
| 20 mV/ms, 80 ms | 16 | 3.3 % / 6.4 % | 0 | 59.1 / 79.1 / 82.2 % |
| 40 mV/ms, 30 ms | 14 | 3.0 % / 7.9 % | 0 | 30.7 / 62.4 / 77.6 % |
| 40 mV/ms, 40 ms | 16 | 3.3 % / 6.4 % | 0 | 28.8 / 63.2 / 79.1 % |
| 40 mV/ms, 50 ms | 16 | 3.7 % / 7.1 % | 0 | 43.6 / 71.8 / 80.2 % |
| 40 mV/ms, 60 ms | 16 | 4.0 % / 7.9 % | 0 | 55.3 / 78.3 / 81.8 % |
| 40 mV/ms, 80 ms (selected) | 16 | 3.5 % / 8.7 % | 0 | 55.5 / 73.1 / 82.7 % |
| 100 mV/ms, 30 ms | 16 | 3.2 % / 9.6 % | 2 | 15.4 / 64.9 / 74.3 % |
| 100 mV/ms, 40 ms | 16 | 3.8 % / 7.1 % | 0 | 37.3 / 68.8 / 79.7 % |
| 100 mV/ms, 50 ms | 16 | 3.6 % / 8.4 % | 0 | 33.5 / 65.7 / 78.6 % |
| 100 mV/ms, 60 ms | 16 | 3.7 % / 9.4 % | 0 | 49.2 / 69.6 / 81.5 % |
| 100 mV/ms, 80 ms | 16 | 3.8 % / 9.9 % | 0 | 61.1 / 79.3 / 83.6 % |

Settings with A ≤ 10 mV/ms select at most 9 odours. All 14 settings stayed
safe.

**Cause.** KC recruitment is strongly supralinear. Three odours that each
activate about 3–4 % of KCs together activate 60–80 %. Their summed PN input
pushes many KCs over threshold, and recurrent excitation within the domain
spreads it further. Decision 13 removed the shared population of a single
odour. It does not give the domain enough inhibition to keep a mixture sparse:
only confident APL rows stay, and these inhibit too little at mixture drive.

**Options for the owner (each needs a decision; none is applied).**
1. **Drive the three tokens at a reduced amplitude** (for example A/3 per
   odour, or a mixture amplitude calibrated to the 20 % target). This is an
   encoding choice; the domain is unchanged. It needs a measurement before it
   is adopted.
2. **Present the three tokens one after another** instead of together, so each
   trial stays in the single-odour band. This reverses decision 7 (three
   times the trial cost).
3. **Accept a weaker triple target** or drop it as a gate criterion (section
   9.1 lists it as "reported, not a gate criterion"; the L2 instruction made it
   a stop condition).
4. Graph changes (an APL gain, removing KC→KC rows) remain unapproved.

Recommendation: option 1 first. It touches neither the domain nor the
targets, and it can be measured with the existing runner.

#### History: calibration before decision 13 (2026-12-08)

The domain at the time still signed the unconfident APL rows +1. Kept as history
(owner decision 13: keep the full variant table).


**Status: L2 blocked.** No odour set meets the section 9.1 targets with the
approved knobs. The fallbacks that would change the domain graph are not
approved (decision 12), so this section reports the numbers and a
recommendation. No result was loosened.

**Method.**
- Runner: `scripts/mb_calibration.py`. It drives stimuli through the shared
  engine seam (`advance_dynamic_state`), applies the service's safety policy
  (`evaluate_safety`) every step, and uses the unchanged `mushroom_body` domain.
- Measurement: a KC is active if it spikes at least once in the drive + settle
  window. Settle S = 50 ms.
- Grid:
  - amplitude A ∈ {2, 3, 5, 10, 20, 40, 100} mV/ms;
  - drive duration D ∈ {20, 30, 40, 50, 60, 80} ms;
  - per-odour amplitude factors {0.5 … 2.0}, tried at the three best settings
    because fewer than 10 odours qualified.
- Candidates: 32 odours with k = 4–8 glomeruli each, candidate seed 20261208.
- The run is deterministic. The guarded test `FLYBRAIN_RUN_MB_CALIBRATION=1`
  reproduces the result file byte for byte.
- Result file:
  `docs/project/tasks/0011_VIEWER-AND-LEARNING/calibration/mb-calibration-v1.diagnostic.json`.
  It contains the domain fingerprint, grids, seeds, all 32 candidates, the
  Part A table and the Part B grid. A run that misses the targets never writes
  `modules/learning/config/mb-calibration-v1.json`.
- Run time on the dev machine: 6–21 min with 12 worker processes.
- No-drive control: 0 spikes. No run in the grid hit a safety stop.

**Part A: single glomeruli (diagnostic).**
- Best global setting: 100 mV/ms for 30 ms. 21 of 54 glomeruli land in the
  2–10 % band.
- With a per-glomerulus amplitude (diagnostic only), 28 of 54 do.
- Their active KC sets overlap strongly: among the 21, the median pairwise
  Jaccard is 0.53 and the maximum 0.91. Only 2 can be selected under the
  overlap limits.

**Part B: odour channels (decision 12).**
- KC recruitment is close to all-or-none. An odour stays near 0 % until a
  threshold and then jumps to about 8–12 %, rising quickly with more drive.
- The best fixed-grid settings put 11–13 of the 32 odours in the band:

  | Setting | Odours in band |
  |---|---:|
  | 5 mV/ms, 20 ms | 13 |
  | 2 mV/ms, 30 ms | 12 |
  | 3 mV/ms, 20 ms | 11 |

- With per-odour factors, 18 are in the band, at 2 mV/ms for 60 ms.
- The binding constraint is **overlap**. The in-band odours activate nearly
  the same KCs:
  - median pairwise Jaccard 0.78–0.88 and maximum 0.92–0.97 (limits: mean ≤ 0.20, max ≤ 0.40);
  - between 20 and 219 KCs are active for every in-band odour;
  - the union of all active KCs is only 523–667 KCs, about 75 % of them KCγ.
- Greedy selection under the overlap limits keeps **2 odours** (odour-02:
  VA6, VM3, V, DC4, 2.2 %; odour-21: VA7m, VL2p, V, VP1d, 5.5 %; Jaccard 0.17).
  The minimum is 10, so the 3-odour combinations were not measured.

**Cause.** The activity is a shared KC population, not an odour-specific code.
Read-only checks on in-memory copies of the matrix were made in a scratch
folder and not committed; the domain was unchanged. They point at the APL→KC
rows that the transmitter policy signs +1 by fallback:
- 6,702 of 24,693 APL→KC rows (27 %) are not confidently GABA or ACh, so
  they get the fallback sign +1.
- This leaves 854 APL→KC pairs net **excitatory** (section 2.4).
- APL fires for every odour, so it excites the same KCs every time.

| Variant (the 32 odours, best settings tried) | Odours in band | Selected | Mean / max Jaccard of the selected | Median KC fraction |
|---|---:|---:|---|---:|
| Domain as approved | 11–13 (18 with factors) | 2 | 0.17 / 0.17 | 7–10 % |
| Without KC→KC rows | 5–30 | 1 | — (median of in-band 0.62–0.79) | 5–12 % |
| Without KC→KC and MBON→KC rows | 18–31 | 1 | — (median of in-band 0.40–0.76) | 3–8 % |
| All APL rows signed −1 | 0–2 | 2 | 0.02 / 0.02 | 0.1–0.7 % |
| Net-excitatory APL→KC pairs removed | 16–22 | **16** | median / max of the in-band odours: 0.07–0.13 / 0.28–0.37 | 3–8 % |
| **APL rows without a confident transmitter excluded (7,337 rows)** | 19–22 | **16** | **0.085 / 0.234** (20 mV/ms, 50 ms); 0.081 / 0.268 (100 mV/ms, 40 ms) | 2–3 % |

Without APL excitation, every variant kept the no-drive control silent and
had no unsafe status. Removing KC→KC or MBON→KC rows (the fallbacks named in
section 10) does **not** fix the overlap.

**Recommendation (needs an owner decision).** In the `mushroom_body` domain
only, **exclude APL output rows that have no confident transmitter
prediction**, instead of giving them the excitatory fallback sign.

Why:
- APL is GABAergic and inhibits KCs (Lin et al. 2014).
- The existing policy already signs only confident GABA/ACh rows. Leaving out
  the unconfident rows of a neuron known to be inhibitory is the narrowest
  change that removes the artefact.
- It is a domain-construction choice, like decision 1. It leaves LIF,
  propagation, safety and the other domains alone.
- It changes the mushroom-body golden counts (7,337 fewer propagated rows) and
  the domain fingerprint.

With it, 16 odours meet the band and both overlap limits. L2 would then rerun
the full calibration, including the 3-odour check. An alternative is to remove
only the net-excitatory APL→KC pairs (also 16 odours); it is less principled,
because it acts on pairs rather than on the transmitter evidence of rows.

### 9.5 L3 plasticity engine check (2026-12-11)

**Wiring.**
- The rule lives in `scripts/neural_dynamics.py`, the shared engine. The
  service only calls these functions.
- `advance_dynamic_state(..., plasticity=None)` updates the KC traces after a
  step only when it is given a plastic state. The frozen path runs the same
  instructions as before.
- A plastic session propagates with its own copy of the domain's CSR `data`
  array (indices and indptr shared), initialised to the exact float64 `w0`.
- The immutable pair layout is built once per domain and shared by all
  plastic sessions: the positions of the 62,261 pairs in the CSR data, `w0`,
  KC and compartment per pair, and the effective PAM/PPL1 shares.
- `apply_reward` writes only pairs with Δw ≠ 0, as float32-representable
  values, so an exported float32 weight file imports back exactly.

**Bit-identity.**
- A plastic session without a reward call equals a frozen session bit for
  bit: steps, recordings, state, spikes. This is tested on the fixture
  (engine and API) and on real data with the calibrated odours.
- Reward 0 leaves weights, traces and the dynamic state bit-identical.
- The golden files are unchanged: Topo, Trader, mushroom-body counts and the
  pre-V1 step responses.
- New golden file: `tests/golden/plastic-weights-v1.json`. It pins the
  weights after a fixed stimulus/reward sequence, on the fixture and on the
  real domain.

**A/B sanity check (a preview of L5, not its metric).**
- Odours: A = odour-08, B = odour-11, the lowest-overlap pair (KC Jaccard
  0.009).
- Protocol: pre-test, then 5 × (A trial, reward +1), then post-test.
- Spikes of the MBONs in PAM compartments per trial:
  - A: 133 → 83 (**−37.6 %**);
  - B: 240 → 240 (**0 %**).
- MBONs in PPL1 compartments: A 87 → 52, B unchanged. Their weights did not
  change; their input from other MBONs fell.
- Weights: 716 of 62,261 pairs fell below w0 (712–716 changed per reward).
  The 607 PAM pairs of A-active KCs ended at a mean w/w0 of 0.868 (minimum
  0.664).
- Pairs in PPL1 compartments, and pairs of KCs that were never active, are
  unchanged.

**Performance (dev machine, calibrated odour trial, best of 3).**
- Step time: plasticity off 0.729 ms/step, on 0.760 ms/step (**+4.2 %**;
  target ≤ 25 %).
- Memory per plastic session: **3.84 MiB** (CSR data copy 3.80 MiB plus
  traces; working set +4.0 MiB at creation). The shared layout takes 3.1 MiB
  once per domain.
- Reward call: about 1 ms in the engine and about 4 ms over HTTP. Weight
  export: about 4 ms.

**Note on τe.**
- With the calibrated 80 ms drive and 50 ms settle, the trace at the reward
  call is about 1.3 for the most active KCs, so one reward changes a pair by
  at most 6.7 %.
- Section 6.6 expected 5–15 % with e ≈ 1–3. The default is kept as approved;
  L5 will show whether it is enough. Changing it needs a spec amendment
  (section 10).

### 9.6 L4 learning client check (2026-12-11)

*All L4 numbers in this section were measured with measured_shares (before decision 15)*
*(owner note 2026-12-13). L5 and later use `unused`.*

**Client.**
- `FlyBrain.BrainClient` covers all plasticity calls and maps every stable
  error code to a typed exception.
- The service gained two read-only additions; the engine, rule and domain are
  unchanged:
  - `mbon_root_ids` per compartment in `GET /domains/mushroom_body`;
  - `GET /sessions/{id}/plastic-weights/compartments`.
- `FlyBrain.Learning` (net9.0, no WPF): `LearningCalibration`,
  `ValenceReadout` (section 7), `LearningSession` (a trial = reset keeping
  weights → calibrated drive (800 steps at 40 mV/ms) → settle (500 steps) →
  one readout batch of all 96 MBONs), `LearningRunStore` and `LearningCurve`.
- An MBON's response = its membrane change since the trial start + 1 mV × its
  spikes.

**Learned state on disk (git-ignored):** `data/learning/<module>/<run-id>/`
- `metadata.json`: format `flybrain-learning-run` v1, module, run id,
  protocol, seed; fingerprints of the domain, the calibration and the
  plasticity config; rule and parameters; readout settings; trial, reward and
  service-trial counters; weights checksum; created and updated timestamps.
- `weights.json`: the service's export body.
- `trials.jsonl`: one line per trial with odour, phase, approach, avoid, V,
  group spikes, per-compartment responses, the reward and the weights checksum
  after it.
- A checkpoint writes the weights and the metadata atomically.
- A resume restores the checkpoint, drops trial lines written after it, and is
  refused on any fingerprint, readout-setting, protocol or seed mismatch.

**Real-brain smoke run (gate, 20 trials). Measured with measured_shares (before decision 15).**
- Setup: A = odour-08, B = odour-11; 10 × (A, r = +1) interleaved with
  10 × (B, r = 0); then one test trial each of A and B.
- Weights changed after every A reward (686–716 pairs per reward). B trials
  and their zero rewards left the weights bit-identical.
- PAM pairs below w0: 623. PPL1 pairs below w0: 0.
- A:
  - avoid score 3.81 → 0.98 (−74 %);
  - avoid spikes 143 → 48;
  - approach 2.09 → 0.73;
  - V −1.72 → −0.25.
- B: avoid 6.61 → 6.65 (+0.6 %); V −2.52 → −2.53.
- The store round trip (checkpoint → new session → resume) gave the identical
  trial result.
- About 1.3 s per trial, including the reward and the readout.
- These numbers use the L4 default, measured shares for mixed compartments.
  Decision 15 makes `unused` the default from L5 on.

**Note for L5.**
- A's approach score fell too (2.09 → 0.73). PPL1 weights do not change, so
  this drop comes through the network.
- V(A) still rose by 1.47, because the avoid score fell more.
- This is the same effect as the PPL1 drop in section 9.5.

## 10. Risks and go/no-go points

| Point | Failure | What we do |
|---|---|---|
| L1 domain | Counts differ from section 2, preflight fails, or frozen fingerprints change | Stop and report. Frozen-fingerprint changes are never accepted. |
| **L2 calibration (go/no-go 1)** | Fewer than 15 odour channels meet the band and overlap limits (10 before decision 14). **Passed 2026-12-10: 16 odours** (section 9.4). | Stop and report with the measured fractions; the fallbacks below are **not approved** (decision 12). Options to put to the owner (each a new modelling assumption needing a spec amendment): (a) remove KC→KC and MBON→KC rows (the pilot gives 0.15–7.7 %); (b) an APL→KC gain factor; (c) raise the confidence policy for APL rows only; (d) accept fewer channels and drop L6. Never adjust silently. |
| L3 engine | Plasticity-off or zero-reward state not bit-identical; replay not deterministic | Stop; fix before L4. |
| **L5 learning (go/no-go 2)** | Pass criteria in 9.2 not met | Report the negative result in the module and the status file. L6/L7 do not start. At most one amendment round: new τe/η chosen **only** on pilot seeds 1001+, written into this spec, then a fresh evaluation on seeds 1–12. A second failure ends Track L with a written negative result. |
| L6 | Negative result | Reported as such; no parameter search on the test half. **Happened 2026-12-14** (9.3); post-hoc diagnosis in 10.1; Track L ends with L6 (decision 17). |
| Performance | Trials slower than ≈ 3 s | Shorter settle window; L6 test half cached by state (weights frozen; 15 trials per run). L6 budget and the gate/overnight split: section 9.3, "Compute estimate". |
| L6 state coverage | Some of the 15 states are rare in the train half (for example strong moves against the trend), so their odours get few rewards | Report trials per state for the train half; a state with fewer than 20 train trials is listed in the L6 result. No re-binning on test data. |
| Triple encoding (history) | Three odours together activate 33–86 % of KCs (section 9.4) | Not used: one odour per hour (decision 14). Re-opening it needs a new owner decision. |


### 10.1 L6 diagnosis (post hoc, 2026-12-14; not part of the pre-registered result)

Decision 17: this is a read-only analysis of the local raw runs, by
`scripts/diagnose_trader_learning.py`. The full tables are in
`modules/learning/experiments/trader-v1/results.md`.

- **Weights.** For the learning fly and shuffled fly s1, about 70 % of the
  KC→MBON pairs are unchanged; their KCs fire for none of the 15 state
  odours. The changed pairs are driven to the floor in **both** groups:

  | Run | Group | Pairs changed | Median w/w0 | Share below 0.01 |
  |---|---|---|---|---|
  | Learning fly | PAM (avoid) | 9,251 | 0 | 61 % |
  | Learning fly | PPL1 (approach) | 7,748 | 0 | 60 % |

  - Share of all pairs below 0.1·w0: 19.1 % (PAM) and 17.8 % (PPL1).
  - Shuffled fly s1 gives the same picture: 18.9 % and 17.0 %.
- **Group responses.** Per state they fall from +2…+14 at w0 to
  −0.03…−0.58. V goes from −1.7…−4.9 to +0.10…+0.37 in every state.
- **Cause.** The v1 rule only depresses, so it saturates both groups:
  - a positive reward depresses the PAM (avoid) pairs of the active KCs;
  - a negative reward depresses the PPL1 (approach) pairs of the same KCs;
  - the train half has both signs in almost equal measure (1,856 positive
    rewards summing to 668, 1,765 negative summing to 621).

  Once both groups lose their KC drive, V is a small residual that is
  positive in every state. That gives all-BUY whatever the reward order,
  hence the shuffled flies match. States with a negative mean reward
  (R++ T+, −0.167) end at BUY as well.
- **Why L5 passed.** L5 used one sign (r = +1 on one odour, 20 trials) and
  did not reach this regime.
- **Risk for any rule v2.** A depression-only rule with bounds [0, w0], no
  recovery and no prediction error cannot hold a signed per-state value
  under long two-sign reward streams. See [closeout.md](closeout.md); a
  rule v2 is a separate task with fresh out-of-sample data (decision 17).

## 11. Decisions needed from the owner

1. **Exclude DAN and DPM outgoing rows from propagation** in `mushroom_body`
   (section 2.2). *Recommended: yes.* Dopamine is the third factor here, and
   the pilot shows these rows cause dense KC activity.
2. **Keep KC→KC and MBON→KC rows.** *Recommended: keep* (structural honesty).
   Removing them is the first L2 fallback (section 10).
3. **PN inputs:** the 229 uniglomerular cholinergic PNs only.
   *Recommended: yes.* Multiglomerular PNs carry 4.4 % of PN→KC synapses and
   have no single channel.
4. **Depression-only rule with bounds [0, w0]** instead of a signed `R_c` that
   could also potentiate. *Recommended: depression-only for v1.*
5. **Compartment = MBON cell type, with DAN shares from DAN→MBON synapses**
   (section 5), instead of a hand-entered table of literature compartment names.
   *Recommended: data-derived.* Literature names can be added later as display labels.
6. **Valence mapping:** PAM-compartment MBONs = "avoid", PPL1-compartment
   MBONs = "approach", mixed unused. *Recommended: yes.*
7. **Trader hour = three channels driven together** (one trial per hour)
   instead of three sequential tokens. *Recommended: together.* It is one
   trial per decision, three times cheaper, and closer to an odour mixture.
   *(Superseded for learning mode by decision 14, 2026-12-10: one odour per
   hour, 15 states.)*
8. **Trader reward:** `clip(pos · R_{t+1} / (2σ24), −1, 1)` every hour, with
   eligibility kept until the next-hour reward. *Recommended: yes.*
   Alternative: reward only on trade hours. (Clarified by the owner below:
   the reward is action-independent and applied before trial t+1.)
9. **Seeds and threshold:** 12 seeds, Holm-corrected one-sided Wilcoxon,
   α = 0.01, ≥ 10/12 positive. *Recommended: yes.*
10. **Default parameters:** τe = 50 ms, η = 0.05, e_max = 5, calibration band
    2–10 %, overlap mean ≤ 0.20 / max ≤ 0.40. *Recommended: approve as defaults.*
11. **Both hemispheres in one domain.** *Recommended: yes.* Channels already
    pair left and right PNs of one glomerulus.

### Owner decisions, 2026-12-08

Recorded verbatim:

- Decisions 1-11 are approved as recommended.
- Clarification to decision 8 (L6): the reward for trial t (next-hour return) must be applied to the session BEFORE trial
  t+1 is run, so the eligibility traces still belong to trial t. The reward does not depend on the action taken (it is the
  state's market outcome). Write this into the L6 protocol section.
- Pre-approval for L3: the eligibility trace and plastic KC->MBON weights may be added to the shared engine in
  scripts/neural_dynamics.py on the condition that with plasticity off (and in every existing mode) the engine produces
  bit-identical results, proven by equality tests and the unchanged golden fingerprints. Record this in ADR 0003.

Consequences recorded in this document:

- Section 9.3 (L6 reward) is amended: `r_t = clip(R_{t+1} / (2σ24_t), −1, 1)`,
  with no position factor, applied before trial t+1.
- The L3 engine pre-approval is in ADR 0003.

### Owner decision 12, 2026-12-08

Recorded verbatim:

- An "odour" input channel is a fixed combination of several glomerulus groups (k glomeruli, chosen deterministically with a
  recorded seed, k in 4-8), not a single glomerulus. Single-glomerulus channels stay available (EXPLORE, diagnostics).
- Trader tokens (L6) and Conditioning odours A/B (L5) map to these odour channels. Update the spec sections 3, 7 and 9 accordingly.
- The spec fallbacks (removing KC->KC or MBON->KC edges, APL gain, any change to the domain graph) are NOT approved yet:
  if calibration cannot reach the targets, stop and report the numbers with a recommendation.

Consequences: sections 3 (odour channels, module mapping), 7 (readout wording)
and 9 (9.1 targets and knobs, 9.2 trial, 9.3 token encoding) are updated.
Section 10's L2 fallbacks need a new owner decision.

### Owner decision 13, 2026-12-08

Recorded verbatim:

- In the mushroom_body domain only, APL output rows without a confident transmitter prediction are excluded from fast
  propagation (not given the excitatory fallback sign). Confident GABA/ACh APL rows keep the existing policy.
- This is a calibration/domain-construction choice made because the fallback-signed rows produced a shared, non odour-specific
  KC population. It is not a biological claim. Keep the full variant table from section 9.4 in the spec, and state as a known
  limitation that signing all APL rows -1 (closest to "APL is GABAergic") was too sparse at the tested drives (0-2 odours in band).
- The net-excitatory-pair variant and the KC->KC / MBON->KC removals are not adopted.

Consequences:

- Section 2.2: the `mushroom_body` matrix also leaves out the 7,337 APL output
  rows without a confident prediction (6,702 onto KCs, 635 onto other domain
  neurons). The rule sits next to decision 1 in `scripts/mushroom_body_domain.py`;
  the domain summary records the count and the reason. The mushroom-body golden
  file and the domain fingerprint change; the Topo/Trader goldens and the
  `reference`/`whole` domains do not.
- Section 4: the known limitation is updated.
- Section 9.4: the calibration is rerun on the new domain ("Calibration results
  (after decision 13)"); the earlier diagnostic results stay as history.

### Owner decision 14, 2026-12-10

Recorded verbatim:

- In the learning Trader (L6), one market hour is presented as ONE calibrated odour, not as three odours together.
  The learning state is (return token, trend token) = 5 x 3 = 15 states, each mapped deterministically to one of the 16
  calibrated odours (documented order; the 16th odour is spare). The volatility token is not used in learning mode.
  This supersedes decision 7 for learning mode. The frozen Trader (30 states, golden fingerprint) is unchanged.
- Consequently the 3-odour combined-fraction target is no longer an L2 stop condition. Keep the triple measurements in
  section 9.4 as history with the reason (KC recruitment is strongly supra-linear: 3-4 % per odour, 33-86 % for triples).
- Conditioning (L5) uses odours from the same calibrated set; A and B per seed are drawn from the 16 odours.

Consequences:

- Section 3: the learning Trader's 15 states and their order; the frozen
  Trader is unchanged.
- Section 7: one trial per hour on the state's odour.
- Section 9.1: the triple target is removed; the go minimum is 15 odours (one
  per state).
- Section 9.2: A and B are drawn from the 16 odours.
- Section 9.3: token encoding, compute estimate and gate split.
- Section 9.4: final results with the 15-state table; the triple measurements
  are history.
- Section 10: L2 passed; new state-coverage risk.

### Owner notes, 2026-12-11

Recorded verbatim:

- L2 open point 1 confirmed: the minimum calibrated odour count is 15.
- L2 open point 2 accepted: the L6 zero-reward control may use the 15 cached test trials, provided L3 proves that reward 0
  leaves all plastic weights and the engine state bit-identical.

Consequences:
- Section 9.1 already uses 15.
- L3 proves the zero-reward condition (section 9.5). It is tested on the
  fixture and through the API: weights, traces and the dynamic state are
  bit-identical after a reward of 0. Only `reward_count` advances.

### Owner decision 15, 2026-12-11

Recorded verbatim:

- Mixed compartments follow the approved decision 6 / spec section 7: they are NOT used in the valence readout.
  Make "unused" the default in modules/learning/config/learning-client-v1.json (keep "measured shares" only as a documented
  non-default option). The L4 prompt asked for measured shares by mistake.
- The finding that the approach group also decreases after reward (network effect) is reported as part of L5, not corrected.
- L5 runs sequentially; no service limit is raised.

Consequences:
- Section 7: `unused` is the client default; `measured_shares` is a
  documented, non-default option.
- Section 9.2: the L5 protocol uses the default readout. It reports the
  approach and avoid group changes as they are, without correcting them.
- L5 runs one session at a time; `max_plastic_sessions` stays 2.

### Owner notes and decision 16, 2026-12-13

Recorded verbatim:

- L5 is accepted as PASS. The summary.json pair-count bug (seeds 6 and 10) stays documented by the existing note in results.md;
  no rerun. Mark the L4 numbers in spec section 9.6 as "measured with measured_shares (before decision 15)".
- Decision 16: L6 may run in parallel by starting several independent brain-service instances on different localhost ports
  (default 3 instances, ports 8766-8768, each with the unchanged default limits). No service limit is raised.

Consequences:
- Section 9.6: the L4 numbers are marked as measured with `measured_shares`.
- Section 9.3: the official L6 run uses 3 service instances on ports
  8766–8768, one learning run per instance at a time. Each instance keeps
  the default limits (4 sessions, `max_plastic_sessions` 2).

### Owner decision 17, 2026-12-14

Recorded verbatim:

- The L6 result stays NEGATIVE as pre-registered; no rerun, no parameter change.
- L7 (Topo with learning) is skipped. Track L ends with L6.
- Task 0011 is closed after the diagnosis below; a possible rule v2 is a separate future task with fresh out-of-sample data.

Consequences:
- The diagnosis is in section 10 and in
  `modules/learning/experiments/trader-v1/results.md`. It is post hoc and
  read-only, and it is not part of the pre-registered result.
- The closeout is in [closeout.md](closeout.md).

## 12. Sources (checked 2026-12-08)

- Aso Y., Hattori D., Yu Y., … Rubin G. M. (2014a). The neuronal architecture of the mushroom body provides a logic for associative learning. *eLife* 3:e04577. https://doi.org/10.7554/eLife.04577
- Aso Y., Sitaraman D., … Rubin G. M. (2014b). Mushroom body output neurons encode valence and guide memory-based action selection in *Drosophila*. *eLife* 3:e04580. https://doi.org/10.7554/eLife.04580
- Barnstedt O., Owald D., Felsenberg J., Brain R., Moszynski J.-P., Talbot C. B., Perrat P. N., Waddell S. (2016). Memory-relevant mushroom body output synapses are cholinergic. *Neuron* 89(6):1237–1247. https://doi.org/10.1016/j.neuron.2016.02.015
- Caron S. J. C., Ruta V., Abbott L. F., Axel R. (2013). Random convergence of olfactory inputs in the *Drosophila* mushroom body. *Nature* 497:113–117. https://doi.org/10.1038/nature12063
- Claridge-Chang A., Roorda R. D., Vrontou E., Sjulson L., Li H., Hirsh J., Miesenböck G. (2009). Writing memories with light-addressable reinforcement circuitry. *Cell* 139(2):405–415. https://doi.org/10.1016/j.cell.2009.08.034
- Dorkenwald S., … (2024). Neuronal wiring diagram of an adult brain. *Nature* 634:124–138. https://doi.org/10.1038/s41586-024-07558-y
- Eckstein N., … (2024). Neurotransmitter classification from electron microscopy images at synaptic sites in *Drosophila melanogaster*. *Cell* 187(10):2574–2594. https://doi.org/10.1016/j.cell.2024.03.016
- Hige T., Aso Y., Modi M. N., Rubin G. M., Turner G. C. (2015). Heterosynaptic plasticity underlies aversive olfactory learning in *Drosophila*. *Neuron* 88(5):985–998. https://doi.org/10.1016/j.neuron.2015.11.003
- Honegger K. S., Campbell R. A. A., Turner G. C. (2011). Cellular-resolution population imaging reveals robust sparse coding in the *Drosophila* mushroom body. *J. Neurosci.* 31(33):11772–11785. https://doi.org/10.1523/JNEUROSCI.1099-11.2011
- Izhikevich E. M. (2007). Solving the distal reward problem through linkage of STDP and dopamine signaling. *Cerebral Cortex*. https://doi.org/10.1093/cercor/bhl152 (the eligibility-trace idea behind section 6.2)
- Li F., … (2020). The connectome of the adult *Drosophila* mushroom body provides insights into function. *eLife* 9:e62576. https://doi.org/10.7554/eLife.62576 (background on MB connectivity; no number in this spec depends on it)
- Lin A. C., Bygrave A. M., de Calignon A., Lee T., Miesenböck G. (2014). Sparse, decorrelated odor coding in the mushroom body enhances learned odor discrimination. *Nat. Neurosci.* 17(4):559–568. https://doi.org/10.1038/nn.3660
- Liu C., … Tanimoto H. (2012). A subset of dopamine neurons signals reward for odour memory in *Drosophila*. *Nature* 488:512–516. https://doi.org/10.1038/nature11304
- Schlegel P., Yin Y., Bates A. S., Dorkenwald S., Eichler K., … (2024). Whole-brain annotation and multi-connectome cell typing of *Drosophila*. *Nature* 634:139–152. https://doi.org/10.1038/s41586-024-07686-5
- Shiu P. K., Sterne G. R., … Scott K. (2024). A *Drosophila* computational brain model reveals sensorimotor processing. *Nature* 634:210–219. https://doi.org/10.1038/s41586-024-07763-9 (source of the LIF parameters already in `neural-v1.default.json`)
- Tully T., Quinn W. G. (1985). Classical conditioning and retention in normal and mutant *Drosophila melanogaster*. *J. Comp. Physiol. A* 157:263–277. https://doi.org/10.1007/BF01350033 (the classic two-odour, one-reinforced paradigm that L5's protocol follows in spirit; its performance index is not reused, because DI is defined in 9.2)
