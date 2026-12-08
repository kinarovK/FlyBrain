# L2 calibration results

`mb-calibration-v1.diagnostic.json` is written by `scripts/mb_calibration.py --write`
when a calibration run does **not** meet the targets of learning-spec section 9.1.
It is the evidence for section 9.4. It has the same format as the calibration
artifact (`flybrain-mb-calibration` v1, `result: targets_not_met`) and the
same determinism: no timestamps, and a rerun reproduces it byte for byte
(`FLYBRAIN_RUN_MB_CALIBRATION=1`, see `tests/python/real/test_mb_calibration_real.py`).

Later sprints read only `modules/learning/config/mb-calibration-v1.json`. That
file is written only by a run that meets the targets.
