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
