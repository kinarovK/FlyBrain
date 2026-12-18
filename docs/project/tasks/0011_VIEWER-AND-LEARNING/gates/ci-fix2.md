# Gate report: ci-fix2

- Result: **PASS**
- Date: 2026-12-16 22:24
- Branch / commit: fix/ci-checkout-bytes / 10f7671
- Real-brain tests: run
- UI smoke tests: run (FLYBRAIN_UI=1)
- Logs: C:\Users\admin\AppData\Local\Temp\flybrain-gate-20261216-220738

| Step | Result | Seconds | Summary |
|---|---|---:|---|
| build | pass | 68.6 | 0 warnings |
| dotnet-test | pass | 41.6 | passed 449, failed 0, skipped 0 |
| pytest | pass | 54 | 158 passed, 17 skipped, 2 warnings in 51.74s |
| real-pytest | pass | 225.1 | 15 passed, 1 skipped, 2 warnings in 223.11s (0:03:43) |
| js-test | pass | 0.6 | passed 12, failed 0 (node v24.18.0) |
| checkout-sim | pass | 77.4 | autocrlf=true and LF clones: hash tests passed in 2 runs; CRLF clone dotnet passed 90, failed 0, skipped 0 |
| brain-start | pass | 15.1 | ready (reference domain) |
| real-tests | pass | 505.2 | passed 449, failed 0, skipped 0 |
| brain-stop | pass | 5.1 | no brain_service process, ports 8765 and 8766/8767/8768 free |

## Measurements (dev machine: 20 logical CPUs, 32 GB RAM)

| Measurement | Value |
|---|---|
| L3 A/B sanity check (odour-08 vs odour-11, KC Jaccard 0.009; 5 A trials + reward +1; spikes of PAM- / PPL1-compartment MBONs per trial) | A: PAM 133 -> 83 (-37.6%), PPL1 87 -> 52; B: PAM 240 -> 240 (+0.0%), PPL1 182 -> 182; active KCs A 108 -> 107, B 114 -> 113; pairs changed per reward 712, 716, 716, 716, 716; A-active PAM pairs 607: w/w0 mean 0.868, min 0.664; pairs below w0 716 of 62261 |
| L3 step time, mushroom_body, calibrated odour trial (best of 3, engine wall time per step) | plasticity off 2.153 ms, on 2.230 ms (+3.6%; target <= +25 %) |
| L3 memory per plastic session | owned arrays 3.84 MiB (CSR data copy 3.80 MiB + KC traces); shared pair layout 3.13 MiB once per domain; process working set at session creation +4.1 MiB |
| L3 reward call | engine 2.85 ms (712 pairs changed), HTTP round trip 16.7 ms; weight export 13.3 ms |
| L6 trader-learning smoke protocol (first 24 train hours + 15 test states, one instance; not the official result) | hours 2024-02-01 01:00-00:00 UTC, 10 states; rewards -0.44..+0.90 (15 positive, 9 negative, 0 zero); weights changed on 24/24 non-zero rewards, pairs changed per reward 544-3046; test half frozen: True; replay of 6 hours identical; learned actions B/S/H 0/15/0; V range -4.86..-1.45; 123 s for 39 trials + 6 replay trials (2.93 s/trial) |
| Viewer frame rate, whole brain | 60.0 fps (1280x800 off-screen window, 139,255 real positions dimmed + 20,000 LOD subset, 4 s camera orbit) |
| EXPLORE calibrated-odour preset (mushroom body) | odour-01: 1300 steps in 3.3 s, 260 frames, spikes at hops 0, 1, 2 |
| Mushroom-body domain preparation (5,837 neurons, 497,641 propagated pairs) | preparation 7.6 s in the service (first API call 0.1 s); preflight estimate 44.2 MiB; service working set 570 -> 727 MiB (+156 MiB, budget 512 MiB; peak so far 838 MiB) |
| Mushroom body, calibrated odours via the .NET client (16 odours, 80 ms drive + 50 ms settle, mean/max Jaccard 0.084/0.293) | odour-01 (DC3+VA7m+DL2d+DL5+VM4+VP1d, 30 PNs, 40 mV/ms): 3.42 % KCs, 2.9 s; odour-03 (DP1l+VC2+VL2p+DM3+DL3, 15 PNs, 40 mV/ms): 2.05 % KCs, 2.9 s; odour-04 (DA1+VA3+DM6+VM5v, 31 PNs, 40 mV/ms): 3.50 % KCs, 3.2 s |
| Mushroom body, KC active fraction (first look for L2; not asserted): channel at 20 mV/ms for 40 ms + 50 ms settle, any spike in 90 ms | DP1m (2 PNs): 0.08 % KCs (4/5177), MBONs 0/96, 1.5 ms/step; DM1 (2 PNs): 0.50 % KCs (26/5177), MBONs 4/96, 1.5 ms/step; DC1 (2 PNs): 0.00 % KCs (0/5177), MBONs 0/96, 1.4 ms/step; DA1 (15 PNs): 0.46 % KCs (24/5177), MBONs 0/96, 1.4 ms/step; VA2 (2 PNs): 0.00 % KCs (0/5177), MBONs 0/96, 1.4 ms/step; DL4 (2 PNs): 0.00 % KCs (0/5177), MBONs 0/96, 1.4 ms/step |
| Whole-domain strong propagation (top_changed 20,000) | session + whole domain + layout 3.6 s (layout Miss 3.6 s, cache hit 0.74 s); run 20.0 s for 100 steps (selection pass 6.4 s); 20 frames x 20,000 roots = 1.7 MiB; test process managed heap 71 MiB; spikes at hops 0, 1, 2, 3 |
| Strong propagation (reference), spiking neurons per graph hop | hop 0: 41/41, hop 1: 112/126, hop 2: 193/641, hop 3: 0/104 |
| Strong propagation (reference), spiking neurons per domain hop | hop 0: 16/16, hop 1: 116/128, hop 2: 203/256, hop 3: 11/512 |
| Whole-brain frame build and LOD selection | pushFrames for 139,255 roots: 19.6 ms per frame (0.94 MB JSON per frame); LOD top 20,000 of 139,255 over 20 frames: 263 ms; setLayout message for 139,255 roots: 240 ms, 8.8 MB |
| L4 learning-client smoke run (20 trials, mushroom_body) | A = odour-08, B = odour-11 (KC Jaccard 0.009); 10 x (A, r = +1) interleaved with 10 x (B, r = 0), then A and B. avoid(A) 3.87 -> 0.89 (-76.9%), avoid spikes 133 -> 36; approach(A) 2.13 -> 0.75; V(A) -1.74 -> -0.14; avoid(B) 6.88 -> 6.92 (+0.6%), V(B) -2.76 -> -2.77; pairs changed per A reward 686-716, B zero rewards 0; pairs below w0: PAM 623, PPL1 0; store round trip identical; 3.17 s per trial incl. reward and readout |
| L5 conditioning smoke protocol (2 pilot seeds, 6 training trials, learning vs zero reward) | seed 1001 (odour-19 vs odour-15, ABBAAB): DI learning +0.627 vs zero 0; V(A) -2.85 -> -2.23, V(B) -2.87 -> -2.87; avoid(A) 6.90 -> 5.94, approach(A) 4.05 -> 3.72; 64 s / seed 1002 (odour-15 vs odour-11, AAABBB): DI learning +0.377 vs zero 0; V(A) -2.87 -> -2.47, V(B) -2.76 -> -2.74; avoid(A) 7.40 -> 6.50, approach(A) 4.53 -> 4.03; 58 s (smoke test on pilot seeds, not the official result) |

