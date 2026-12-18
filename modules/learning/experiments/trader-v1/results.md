# L6 learning Trader result: NEGATIVE

Protocol `modules/learning/experiments/trader-v1/protocol.json` (sha256 `98bd4b6adec41afb4a57f341f8e57da79af750f16c61091298f3f3b4001ccf79`), analysis `scripts/analyze_trader_learning.py`. Raw runs stay local in `data/learning/trader/`. Test half: 4416 hours from 2024-07-01; train half: 3623 hours from 2024-02-01 01:00 UTC.

## Pass criteria (test-half net return)

| Criterion | Learning fly | Control | Met |
|---|---|---|---|
| test net return of the learning fly > that of the frozen fly | +48.55 % | +35.82 % | yes |
| test net return of the learning fly > that of the zero-reward fly | +48.55 % | +0.00 % | yes |
| test net return of the learning fly > that of every one of the 5 shuffled-reward flies | +48.55 % | +48.55 % (best of +48.55 %, +48.55 %, +48.55 %, +48.55 %, +48.55 %) | no |
| test net return of the learning fly > the median test net return of the 20 random strategies | +48.55 % | -0.03 % | yes |

## Strategies and controls

| Strategy | Test return | Test max DD | Test trades | Test hourly Sharpe | Train return | Train trades |
|---|---|---|---|---|---|---|
| Learning fly | +48.55 % | 28.65 % | 1 | +0.0187 | -14.56 % | 269 |
| Shuffled-reward fly (seed 1) | +48.55 % | 28.65 % | 1 | +0.0187 | -16.27 % | 321 |
| Shuffled-reward fly (seed 2) | +48.55 % | 28.65 % | 1 | +0.0187 | -18.22 % | 341 |
| Shuffled-reward fly (seed 3) | +48.55 % | 28.65 % | 1 | +0.0187 | -26.41 % | 351 |
| Shuffled-reward fly (seed 4) | +48.55 % | 28.65 % | 1 | +0.0187 | -11.53 % | 309 |
| Shuffled-reward fly (seed 5) | +48.55 % | 28.65 % | 1 | +0.0187 | -15.69 % | 307 |
| Zero-reward fly | +0.00 % | 0.00 % | 0 | +0.0000 | +0.00 % | 0 |
| Frozen fly (existing Trader) | +35.82 % | 27.70 % | 21 | +0.0152 | +40.97 % | 35 |
| Buy & hold | +48.55 % | 28.65 % | 1 | +0.0187 | +49.37 % | 1 |
| Momentum (24 h return) | -22.83 % | 33.37 % | 429 | -0.0130 | -19.59 % | 343 |
| Momentum (trend token, reported only) | +6.98 % | 20.11 % | 129 | +0.0060 | -14.29 % | 125 |
| Random, median of 20 | -0.03 % | 23.74 % | 219.5 | - | +4.25 % | 175 |

## Learned V and action per state (learning fly, frozen weights)

| State | Odour | Train trials | Mean train reward | V at w0 | V learned | Change | Action at w0 | Learned action | Test hours |
|---|---|---|---|---|---|---|---|---|---|
| R-- T- | odour-01 | 113 | +0.062 | -3.081 | +0.299 | +3.381 | SELL | BUY | 163 |
| R-- T0 | odour-03 | 79 | +0.112 | -2.136 | +0.234 | +2.370 | SELL | BUY | 96 |
| R-- T+ | odour-04 | 34 | +0.013 | -3.438 | +0.209 | +3.648 | SELL | BUY | 31 |
| R- T- | odour-07 | 297 | +0.065 | -4.353 | +0.369 | +4.722 | SELL | BUY | 376 |
| R- T0 | odour-08 | 440 | +0.028 | -1.736 | +0.263 | +1.999 | SELL | BUY | 512 |
| R- T+ | odour-09 | 372 | +0.028 | -4.347 | +0.345 | +4.692 | SELL | BUY | 403 |
| R0 T- | odour-11 | 238 | -0.006 | -2.760 | +0.215 | +2.975 | SELL | BUY | 284 |
| R0 T0 | odour-13 | 337 | +0.005 | -4.322 | +0.352 | +4.674 | SELL | BUY | 460 |
| R0 T+ | odour-14 | 315 | +0.030 | -3.666 | +0.278 | +3.944 | SELL | BUY | 362 |
| R+ T- | odour-15 | 289 | +0.023 | -2.869 | +0.282 | +3.151 | SELL | BUY | 358 |
| R+ T0 | odour-16 | 475 | +0.016 | -3.854 | +0.291 | +4.144 | SELL | BUY | 541 |
| R+ T+ | odour-17 | 390 | -0.032 | -4.938 | +0.369 | +5.307 | SELL | BUY | 550 |
| R++ T- | odour-18 | 29 | -0.088 | -2.195 | +0.103 | +2.298 | SELL | BUY | 44 |
| R++ T0 | odour-19 | 73 | +0.052 | -2.851 | +0.232 | +3.082 | SELL | BUY | 86 |
| R++ T+ | odour-22 | 142 | -0.167 | -4.869 | +0.167 | +5.036 | SELL | BUY | 150 |

States with fewer than 20 train trials: none. Train rewards: 3622 (1856 positive, 1765 negative, 1 zero, 296 clipped at ±1), mean +0.0129.

## Action tables (B = buy, S = sell, H = hold; states R-- T- ... R++ T+)

- `trader-v1-learning`: B B B B B B B B B B B B B B B
- `trader-v1-shuffled_reward-s1`: B B B B B B B B B B B B B B B
- `trader-v1-shuffled_reward-s2`: B B B B B B B B B B B B B B B
- `trader-v1-shuffled_reward-s3`: B B B B B B B B B B B B B B B
- `trader-v1-shuffled_reward-s4`: B B B B B B B B B B B B B B B
- `trader-v1-shuffled_reward-s5`: B B B B B B B B B B B B B B B
- `trader-v1-zero_reward`: S S S S S S S S S S S S S S S

Runtime: 15.6 h of run steps over 3 instance(s) (2026-12-13T23:02:41 to 2026-12-14T04:15:56 UTC).

This is one rule on one graph in one half-year of one asset. Whatever the verdict, it is not evidence of market skill.

## Diagnosis (post hoc, not part of the pre-registered result)

Owner decision 17 (2026-12-14). This is a read-only analysis of the local raw runs in `data/learning/trader/`: no new brain run, and no change to the protocol or the result above.
- **Script.** `scripts/diagnose_trader_learning.py`.
- **Weights.** w0 is the stored weights of the never-rewarded zero-reward fly. The pair-to-compartment map comes from the mushroom_body domain (spec section 5).
- **Group responses.** The responses at w0 are the zero-reward fly's test trials; the learned responses are the frozen test trials of each run.
- **CSV.** `diagnosis-valence-train.csv` gives V, approach and avoid at every training trial of 3 representative states for both runs:
  - R-- T0: highest mean train reward, +0.112;
  - R- T0: most train trials, 440;
  - R++ T+: lowest mean train reward, −0.167.

### Final w/w0 per compartment (pairs with w0 > 0)

| Run | Compartment | Pairs | Mean | Median | Share < 0.1 | Share unchanged | Changed pairs: share < 0.01 |
|---|---|---|---|---|---|---|---|
| Learning fly | PAM (avoid group) | 30543 | 0.774 | 1.000 | 19.1 % | 69.7 % | 60.9 % of 9251 |
| Learning fly | PPL1 (approach group) | 27678 | 0.792 | 1.000 | 17.8 % | 72.0 % | 60.0 % of 7748 |
| Shuffled-reward fly, seed 1 | PAM (avoid group) | 30543 | 0.776 | 1.000 | 18.9 % | 69.7 % | 60.3 % of 9269 |
| Shuffled-reward fly, seed 1 | PPL1 (approach group) | 27678 | 0.796 | 1.000 | 17.0 % | 72.2 % | 58.9 % of 7689 |

- About 70 % of the pairs in each compartment were never changed. Their KCs fire for none of the 15 state odours (eligibility stays 0).
- Of the pairs that were changed, the median is w/w0 = 0.000 in both compartments, and about 60 % are below 0.01.
- The 2 mixed compartments (4,040 pairs, not read out) look the same: 14.7 % of their pairs are below 0.1.

### Approach and avoid group responses per state (score units)

| State | Approach w0 | Avoid w0 | V w0 | Approach learned | Avoid learned | V learned | V learned, shuffled s1 |
|---|---|---|---|---|---|---|---|
| R-- T- | +5.55 | +8.64 | -3.08 | -0.151 | -0.450 | +0.299 | +0.242 |
| R-- T0 | +3.15 | +5.29 | -2.14 | -0.069 | -0.302 | +0.234 | +0.159 |
| R-- T+ | +5.16 | +8.59 | -3.44 | -0.107 | -0.317 | +0.209 | +0.195 |
| R- T- | +8.80 | +13.16 | -4.35 | -0.201 | -0.571 | +0.369 | +0.357 |
| R- T0 | +2.13 | +3.87 | -1.74 | -0.155 | -0.418 | +0.263 | +0.262 |
| R- T+ | +7.97 | +12.32 | -4.35 | -0.200 | -0.545 | +0.345 | +0.343 |
| R0 T- | +4.12 | +6.88 | -2.76 | -0.130 | -0.345 | +0.215 | +0.237 |
| R0 T0 | +7.82 | +12.14 | -4.32 | -0.202 | -0.554 | +0.352 | +0.350 |
| R0 T+ | +6.41 | +10.08 | -3.67 | -0.154 | -0.432 | +0.278 | +0.285 |
| R+ T- | +4.53 | +7.40 | -2.87 | -0.155 | -0.437 | +0.282 | +0.279 |
| R+ T0 | +6.11 | +9.97 | -3.85 | -0.171 | -0.461 | +0.291 | +0.292 |
| R+ T+ | +9.02 | +13.96 | -4.94 | -0.215 | -0.583 | +0.369 | +0.370 |
| R++ T- | +3.04 | +5.24 | -2.19 | -0.034 | -0.137 | +0.103 | +0.125 |
| R++ T0 | +4.05 | +6.90 | -2.85 | -0.102 | -0.334 | +0.232 | +0.185 |
| R++ T+ | +8.98 | +13.85 | -4.87 | -0.180 | -0.347 | +0.167 | +0.358 |

### V over training (3 representative states)

| State | Run | First train trial with V > 0 | V at the first / last occurrence |
|---|---|---|---|
| R-- T0 | learning | 600 | −1.84 / +0.23 |
| R-- T0 | shuffled s1 | 757 | −1.54 / +0.16 |
| R- T0 | learning | 524 | −1.73 / +0.26 |
| R- T0 | shuffled s1 | 601 | −1.75 / +0.26 |
| R++ T+ | learning | 2,220 | −4.76 / +0.17 |
| R++ T+ | shuffled s1 | 1,237 | −4.44 / +0.33 |

After train trial 2,286 (learning fly; 2,177 for shuffled s1) of 3,623, no state has V ≤ 0 again.

### Reading

**What the data support.** Saturation of the depression-only weights explains the identical BUY tables, but the saturation hits **both** compartments, not only the reward side:
- In v1 every reward call depresses and nothing potentiates (spec 6.4):
  - positive rewards depress the PAM (avoid) pairs of the active KCs;
  - negative rewards depress the PPL1 (approach) pairs of the same KCs.
- The train half had both signs in almost equal measure: 1,856 positive rewards summing to 668, and 1,765 negative rewards summing to 621 in absolute value.
- So the pairs of every KC that a state odour activates were driven to the floor in both groups. The median changed pair ends at 0.
- With the KC→MBON drive gone, both group responses fall:
  - at w0 they were +2 to +14;
  - after training they are −0.03 to −0.58, consistent with what is left of the MBON response once the KC drive is gone;
  - the residual is more negative in the avoid group, which leaves a small positive V of +0.10 to +0.37 in every state.
- BUY is therefore the readout of two emptied groups, not a learned value.

**Why the shuffled flies match.** A permutation keeps the same rewards, and therefore the same totals per sign, so it saturates the same pairs. The order only changes when each state crosses V = 0.

**What does not explain it.**
- **The slightly positive mean reward (+0.013).** It does not decide the endpoint: the states with negative mean rewards (R++ T+, R++ T−, R+ T+) end positive as well.
- **The state coverage.** No state has fewer than 29 train trials.

**The contrast with L5.** L5 rewarded one odour with r = +1 only (20 trials), so only the avoid group of the rewarded odour was depressed. That is why the same rule passed L5 and fails in this two-sign, 3,622-reward setting.

This analysis is post hoc. It changes neither the protocol nor the result (decision 17).
