# Task 0011 closeout: 3D brain viewer and mushroom-body learning

Closed 2026-12-14 by owner decision 17 (learning-spec.md, section 11). The
results:
- Track V is done.
- L5 is a PASS.
- L6 is NEGATIVE, as pre-registered.
- L7 is skipped.

Any learning rule v2 is a separate future task with fresh out-of-sample data.

## What Track V delivered (G0, V0–V4, 2026-11-25 to 2026-12-07)

- **G0, the gate.** `scripts/gate.ps1 -Sprint <id>` runs these steps and
  writes a report to `gates/<id>.md`:
  - build with warnings as errors;
  - fake and real .NET tests, Python tests and JavaScript tests;
  - brain start and stop, with a check that no service process is left;
  - golden fingerprints.
- **V0, positions.** Real FlyWire positions for every root, in µm, from the
  annotations. About 7 roots have no annotation; they are flagged, not
  invented. A paged `layout` endpoint serves the positions.
- **V1, activity frames.** Opt-in step recording in the brain service:
  compact membrane and spike frames with bounded limits, deterministic, and
  with frozen results unchanged when recording is on.
- **V2, the viewer.** A WebView2 control with a bundled, pinned three.js
  page. Neurons are points at their real positions, coloured by role,
  lighting up with membrane and spikes; replay with play, pause and seek.
- **V3, BRAIN VIEW in the app.** The viewer follows the active module's
  session:
  - Topo records each token;
  - Trader records each market hour, with BUY/SELL pool colours.
- **V4, exploration.** Sandbox stimulus presets that are separate from the
  frozen contracts, the whole brain with level of detail (top-k changed
  neurons), neuropil context, and PNG and frame-sequence export.

## What Track L delivered (L0–L6, 2026-12-08 to 2026-12-14)

- **L0, specification.** `learning-spec.md` and ADR 0003: an opt-in plastic
  mode, with every assumption labelled.
- **L1, the `mushroom_body` domain.**
  - 5,177 Kenyon cells, 96 MBONs, DANs and APL.
  - 62,261 plastic KC→MBON pairs.
  - 35 compartments labelled PAM, PPL1 or mixed from measured DAN→MBON
    synapse shares.
- **L2, calibration.** 16 odours with sparse KC coding inside the target
  band (decisions 13 and 14), 15 of them used as Trader states.
- **L3, the plasticity engine.** The three-factor rule
  `kc-mbon-three-factor-v1` (depression only, scaled by w0, bounds [0, w0]).
  - Its place: KC eligibility traces inside the shared engine step; weights
    change only on a reward call.
  - Its checks: plasticity off and zero reward are bit-identical, and replay
    is deterministic.
- **L4, the .NET learning client.** `FlyBrain.Learning`: LearningSession, the
  run store (resumable checkpoints), the learning curve, and the LEARNING
  overlay in BRAIN VIEW.
- **L5, Conditioning: PASS (2026-12-12).** Pre-registered `conditioning-v1`,
  12 seeds.
  - Learning beat all four controls: Holm-adjusted p = 0.000977 each, with
    all 12 paired differences positive.
  - Median DI(learning) = +1.642; 12 of 12 seeds were positive, ranging from
    +0.678 to +2.385.
  - The rule can learn a one-sign, odour-specific association.
- **L6, Trader with learning: NEGATIVE (2026-12-14).** Pre-registered
  `trader-v1` (SHA-256 `98bd4b6a…`), walk-forward: train Feb–Jun 2024, then
  test Jul–Dec with frozen weights.
  - The learning fly returned +48.55 % on the test half. It beat the frozen
    fly (+35.82 %), the zero-reward fly (0 %) and the random median
    (−0.03 %).
  - It did **not** beat the 5 shuffled-reward flies: all ended with the same
    all-BUY table and the same +48.55 %, which is buy & hold.
  - Ran on 3 brain instances (decision 16) in 314 min.
  - The Trader module shows the result as **Learning fly**, next to the
    frozen **Fly brain**, which is unchanged. A two-week demo training shows
    learning live in BRAIN VIEW.
- **L7, Topo with learning: skipped** (decision 17).

## Diagnosis of L6 (post hoc)

Details: `modules/learning/experiments/trader-v1/results.md` and
learning-spec section 10.1. Script: `scripts/diagnose_trader_learning.py`
(read-only).

- **The rule.** v1 can only depress:
  - a positive reward depresses the PAM (avoid) pairs of the active KCs;
  - a negative reward depresses the PPL1 (approach) pairs of the same KCs.
- **The reward stream.** The train half had both signs in almost equal
  measure: 1,856 positive rewards summing to 668, 1,765 negative summing to
  621.
- **What happened to the weights.** Every pair of a KC that some state odour
  activates was driven to the floor in both groups.
  - Changed pairs: median w/w0 = 0; about 60 % are below 0.01 in both PAM and
    PPL1.
  - About 70 % of the pairs, those of KCs no state odour activates, are
    unchanged.
- **What happened to the readout.**
  - The group responses fell from +2…+14 to −0.03…−0.58.
  - V turned from negative (all SELL) to a small positive residual of
    +0.10…+0.37 (all BUY) in every state. This includes states with a
    negative mean reward: R++ T+ had −0.167.
- **The shuffled controls.** A permutation keeps the same totals per sign,
  so they reach the same end state.
- **Conclusion.** The data support "saturation of depression-only weights",
  in both valence groups, as the cause of the identical BUY tables. A small
  per-state value signal, if there was one, could not survive it.

## Known limitations

- **One run.** The L6 result is one rule on one graph, one asset (BTCUSDT),
  one half-year test window, and one learning run with 5 shuffled controls.
  Whatever its sign, it is not evidence about market skill.
- **Rule v1 is minimal.** It has no potentiation, no recovery towards w0, no
  reward-prediction error and no postsynaptic factor. All PAM count as
  reward and all PPL1 as punishment, and the mixed compartments are not read
  out. Each of these is a labelled modelling assumption, not a biological
  claim.
- **Time is compressed.** A trial is 80 ms of drive plus 50 ms of settle;
  τe = 50 ms. The weights are model state, not biological memory.
- **Coverage.** The tokens need 745 hours of warm-up, so the train half
  starts on 2024-02-01 (3,623 trials). The state bins are those of the
  frozen Trader.
- **Data has now been seen.** The Jul–Dec 2024 test half has been seen. It
  can no longer serve as out-of-sample data for a new rule, and neither can
  the Feb–Jun train half for a pre-registered claim.
- **Analysis overwrite.** Rerunning `scripts/analyze_trader_learning.py`
  regenerates `results.md` without the diagnosis section. Rerun
  `scripts/diagnose_trader_learning.py` and restore the section from git.

## Ideas for a future rule v2 (separate task, fresh test data)

Each idea is a spec amendment with its own pre-registration. A new rule
must be tuned on data that will not be used to judge it, and tested on
fresh out-of-sample data. Examples: a later BTC period such as 2025, or
another asset, chosen and frozen before any v2 run.

1. **Recovery towards w0.** Let w relax towards w0 with a time constant in
   trials (`w ← w + (w0 − w)/τ_rec` per trial). Old depression then fades
   and an equilibrium exists instead of the floor at 0.
2. **Reward-prediction error.** Drive dopamine with `δ = r − V̂(state)`
   rather than r, where `V̂` is the current readout or a per-compartment
   prediction. Learning then stops once a state's value is predicted, and
   unbiased noise averages out instead of accumulating.
3. **Bidirectional plasticity.** Allow potentiation up to a bound above w0,
   for example when the compartment's dopamine is absent while the opposite
   cluster fires, or as a signed update with bounds `[0, w_max]`,
   `w_max > w0`. Rewards of opposite signs could then cancel instead of both
   depressing.
4. **A smaller, adaptive learning rate.** Use η per pair decaying with the
   number of updates, or scaled down by 1/(number of rewards). Together with
   a mean-centred reward (subtract a running mean), no group would empty
   within a few hundred trials.
5. **A diagnostic in the gate.** Report the share of pairs with w/w0 < 0.1
   per compartment during training, and stop a pre-registered run that
   crosses a fixed limit. Saturation is then seen before the evaluation, not
   after it.
