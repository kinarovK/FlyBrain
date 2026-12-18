# L5 Conditioning result: PASS

Protocol `modules/learning/experiments/conditioning-v1/protocol.json` (sha256 `65d748d9cd96b3bbd7b4e50fac8232a538df2600d83b4d393ac4d6375fd0dfd4`), 12 seeds, analysis `scripts/analyze_conditioning.py` (scipy 1.18.1). Raw runs stay local in `data/learning/conditioning/`.

## Pass criteria

| Criterion | Value | Met |
|---|---|---|
| Holm-adjusted p < 0.01 for all four controls | Shuffled reward 0.000977, Zero reward 0.000977, Plasticity off 0.000977, Random perturbation 0.000977 | yes |
| median DI_learning > 0 | +1.642 | yes |
| at least 10 of 12 seeds have DI_learning > 0 | 12 | yes |
| zero_reward and plasticity_off leave the weights bit-identical and their DI is exactly 0 | 12 | yes |

## DI per condition (median over seeds)

| Condition | Median DI | Median normalised DI | Seeds DI > 0 | p raw | p Holm |
|---|---|---|---|---|---|
| Learning | +1.642 | +0.243 | 12 | - | - |
| Shuffled reward | -0.022 | -0.003 | 6 | 0.000244 | 0.000977 |
| Zero reward | +0.000 | +0.000 | 0 | 0.000244 | 0.000977 |
| Plasticity off | +0.000 | +0.000 | 0 | 0.000244 | 0.000977 |
| Random perturbation | +0.039 | +0.007 | 6 | 0.000244 | 0.000977 |

## Approach and avoid group changes (median post - pre)

Reported as measured, not corrected (decision 15).

| Condition | approach(A) | avoid(A) | approach(B) | avoid(B) |
|---|---|---|---|---|
| Learning | -1.605 | -3.463 | -0.175 | -0.328 |
| Shuffled reward | -0.951 | -1.767 | -0.901 | -2.005 |
| Zero reward | +0.000 | +0.000 | +0.000 | +0.000 |
| Plasticity off | +0.000 | +0.000 | +0.000 | +0.000 |
| Random perturbation | +0.012 | -0.004 | +0.021 | +0.015 |

## DI per seed

| Seed | A | B | Learning | Shuffled | Zero | Off | Perturbation |
|---|---|---|---|---|---|---|---|
| 1 | odour-13 | odour-14 | +1.684 | -0.261 | +0.000 | +0.000 | -0.018 |
| 2 | odour-08 | odour-18 | +1.298 | +0.137 | +0.000 | +0.000 | -0.083 |
| 3 | odour-03 | odour-18 | +1.744 | -0.469 | +0.000 | +0.000 | +0.405 |
| 4 | odour-16 | odour-23 | +2.385 | +0.324 | +0.000 | +0.000 | +0.439 |
| 5 | odour-18 | odour-16 | +1.407 | -0.610 | +0.000 | +0.000 | -0.381 |
| 6 | odour-11 | odour-14 | +1.626 | +1.114 | +0.000 | +0.000 | +0.489 |
| 7 | odour-22 | odour-16 | +1.657 | +0.292 | +0.000 | +0.000 | -0.353 |
| 8 | odour-09 | odour-16 | +1.282 | +0.075 | +0.000 | +0.000 | -0.278 |
| 9 | odour-11 | odour-19 | +1.687 | -0.189 | +0.000 | +0.000 | +0.096 |
| 10 | odour-23 | odour-17 | +1.523 | -0.119 | +0.000 | +0.000 | +0.337 |
| 11 | odour-04 | odour-23 | +1.861 | +0.517 | +0.000 | +0.000 | +0.377 |
| 12 | odour-15 | odour-08 | +0.678 | -0.483 | +0.000 | +0.000 | -0.061 |

Runtime: 66.6 min of run steps (2026-12-12T00:00:11.6673343+00:00 to 2026-12-12T01:07:18.8240639+00:00).

## Note on the perturbation pair count (added by hand)

- In `summary.json`, `runs[].perturbation.pairs_depressed` reads 62261 for
  seeds 6 and 10. This is a counting bug, since fixed in the runner.
- Near the end of the walk the remainder rounded to no change in float32, and
  the walk continued without changing anything.
- Comparing the perturbed weights with w0 shows that 789 (seed 6) and
  890 (seed 10) pairs changed.
- For every seed, Σ(w0 − w) matches the learning run's sum to within a
  relative 2e-10.
- The perturbed weights, and therefore DI, are not affected. Following the
  pre-registration, the run was not repeated.
