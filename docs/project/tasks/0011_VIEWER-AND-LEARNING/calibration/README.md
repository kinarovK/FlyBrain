# L2 calibration results

`scripts/mb_calibration.py --write` writes the calibration artifact
`modules/learning/config/mb-calibration-v1.json` only when a run meets every
target of learning-spec section 9.1 (and the 3-odour check). Later sprints read
only that file. A run that misses a target writes a diagnostic result here
instead. Diagnostic results have the same format (`flybrain-mb-calibration` v1,
`result: targets_not_met`), no timestamps, and the domain fingerprint they were
measured on.

| File | Domain | Result |
|---|---|---|
| `mb-calibration-v1.diagnostic.json` | before owner decision 13 (history; its fingerprint no longer matches the domain) | 2 odours meet band and overlap |
| `mb-calibration-v1.decision13.diagnostic.json` | after owner decision 13 (current domain, fingerprint `81cf4032…`), before decision 14 (history) | 16 odours meet band and overlap; every 3-odour combination is above 20 % of KCs, which was a stop condition then |
| `modules/learning/config/mb-calibration-v1.json` (the calibration) | after owner decisions 13 and 14 (current domain) | **targets met**: the same 16 odours, plus the learning Trader's 15-state table; no triple target (decision 14) |

The calibration file is reproduced byte for byte by `FLYBRAIN_RUN_MB_CALIBRATION=1`
(see `tests/python/real/test_mb_calibration_real.py`; about 25 min with 12 workers).
The diagnostic files are history and are no longer regenerated.
