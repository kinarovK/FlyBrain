# ADR 0003 — Plasticity only in an opt-in mode

Status: accepted (2026-12-08; proposed in task 0011 sprint L0, approved by the owner
together with the [learning specification](../tasks/0011_VIEWER-AND-LEARNING/learning-spec.md)).

Not to be confused with the "ADR-0003" cited in `brain/configs/neural-v1.default.json`,
which is a record from the former FlyTrader repository (bounded validation subgraph).

## Context

Track L of task 0011 adds learning: a reward signal changes Kenyon cell →
MBON weights in a new `mushroom_body` domain.

Everything built so far relies on a frozen engine:

- Topo decoding and the Trader decision table are pinned by golden
  fingerprints (`tests/golden/`).
- The brain service promises deterministic reset and replay.
- Direct-engine and API results must be equal.

Weights that change at run time would break all three if they leaked into the
existing modes.

## Decision

- **Plasticity exists only in the new opt-in mode.**
  - Only sessions created with `execution_mode: "mushroom_body"` and
    `plasticity.enabled: true` can change weights.
  - Only the KC→MBON pairs listed in the spec can change.
  - Only a `reward` call changes them.
  - `reference` and `whole`, in both transmitter modes, have no plastic
    state, and their code paths do not consult it.
- **The frozen modes and their equality tests are invariants.** Each of these
  must pass unchanged in every Track L sprint:
  - the golden Topo/Trader fingerprints;
  - the direct-engine/API equality tests;
  - the recording-on/off identity;
  - the no-drive silence controls.

  A change that would alter them is stopped and reported, never re-recorded.
- **A plastic session with plasticity off, or with zero reward, is frozen.**
  Its state is bit-identical to the frozen engine on the same domain. L3 tests
  this.
- **One implementation.**
  - The eligibility trace is updated inside the shared engine step
    (`scripts/neural_dynamics.py`).
  - The weight update is one engine function called by the service.
  - HTTP code stays an adapter.
  - This is an approved extension of the engine for the new mode only. LIF
    ordering, propagation, the weight transform and the sign policy stay as
    they are.
  - **Owner pre-approval for L3 (2026-12-08):** "the eligibility trace and
    plastic KC->MBON weights may be added to the shared engine in
    scripts/neural_dynamics.py on the condition that with plasticity off (and
    in every existing mode) the engine produces bit-identical results, proven
    by equality tests and the unchanged golden fingerprints." Any L3 change
    that cannot meet this condition is stopped and reported.
- **Owner decision 13 (2026-12-08): APL fallback rows in `mushroom_body`.**
  Recorded verbatim:

  - In the mushroom_body domain only, APL output rows without a confident transmitter prediction are excluded from fast
    propagation (not given the excitatory fallback sign). Confident GABA/ACh APL rows keep the existing policy.
  - This is a calibration/domain-construction choice made because the fallback-signed rows produced a shared, non odour-specific
    KC population. It is not a biological claim. Keep the full variant table from section 9.4 in the spec, and state as a known
    limitation that signing all APL rows -1 (closest to "APL is GABAergic") was too sparse at the tested drives (0-2 odours in band).
  - The net-excitatory-pair variant and the KC->KC / MBON->KC removals are not adopted.

  Like decision 1 (DAN/DPM output excluded), this is a construction rule of
  the `mushroom_body` domain only (7,337 rows). It changes neither the
  sign policy nor LIF, propagation or safety, and it leaves `reference`,
  `whole` and the Topo/Trader golden fingerprints unchanged. The mushroom-body
  golden counts were re-recorded once for it, in a separate commit.
- **Implemented in L3 (2026-12-11)** under the pre-approval above:
  - Traces and plastic weights are in `scripts/neural_dynamics.py`; the
    service only calls them.
  - A plastic session owns a copy of the domain's CSR data, about 4 MiB.
  - Plasticity is opt-in per session (`"plasticity": true`, `mushroom_body`
    only).
  - Plasticity off, and plasticity on without a reward, are bit-identical to
    the frozen engine. Equality tests on the fixture and on real data prove
    this, and the golden fingerprints are unchanged (learning spec 9.5).
- **Learned weights are local state with provenance.**
  - They live under `data/learning/<module>/<run-id>/`, which is git-ignored.
  - Each run stores the weights, the domain fingerprint, rule and parameters,
    seed, trial and reward counts, git commit and time.
  - Import refuses a domain fingerprint, rule or checksum mismatch.
  - Learned weights are never committed and never shipped as defaults.
- **Every result is labelled as a simplified model.** UI, reports and exports
  say: "simplified three-factor rule on structural connectivity; model state,
  not biological memory".

## Consequences

- Topo and Trader keep their exact current behaviour. Learning variants are
  separate strategies or modules (Conditioning, "Learning fly"), not changes to
  the frozen ones.
- Each plastic session holds its own copy of the domain's CSR values (about
  4.4 MB) plus its weight state. The service gains a `max_plastic_sessions`
  limit.
- Learned results are reproducible from the stored provenance and seed, but
  they are not part of the repository.
- If learning does not work (L5 fails), the frozen product is unaffected and
  the negative result is reported.
