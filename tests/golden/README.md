# Golden files

Frozen-behaviour fingerprints checked by real-brain tests (`FLYBRAIN_REAL=1`):

| File | Test | Pins |
|---|---|---|
| `topo-n35w54-v1.json` | `Topo.Training.Tests.FrozenBaselineFingerprintTests` | Topo decode of `N35 W54`: predicted tokens, confidences, simulation steps |
| `trader-states-v1.json` | `Trader.Tests.FrozenTraderFingerprintTests` | Trader input roots, pool sizes and the BUY/SELL/HOLD answer with pool scores for all 30 market states |
| `mushroom-body-domain-v1.json` | `tests/python/real/test_mushroom_body_real.py` (gate step `real-pytest`) | The `mushroom_body` domain (task 0011 L1): neurons per group, induced/propagated rows, synapses and pairs, excluded modulatory rows, KC->MBON pairs, root-id and pair checksums, the 54 glomerulus channels and the 35 compartments |
| `plastic-weights-v1.json` | `tests/python/test_plasticity.py` (fixture, every pytest run) and `tests/python/real/test_plasticity_real.py` (`real-pytest`) | Task 0011 L3: weights checksum after a fixed stimulus/reward sequence, on the fixture graph and on the real `mushroom_body` domain (A/B sanity check, 5 rewarded trials) |

Record them once with `scripts\gate.ps1 -Sprint G0 -RecordGolden` and commit
them. Re-record only for an intended, explained change of frozen behaviour.
