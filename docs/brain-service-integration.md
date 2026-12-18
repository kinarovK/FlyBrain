# Brain Service API v1 — Integration Handoff

This document is the standalone contract for consumers of the local Brain
Service. Treat the generated [OpenAPI document](http://127.0.0.1:8765/openapi.json)
as the authoritative machine-readable schema.

## Start and connect

Install the service's declared Python dependencies, then start it locally:

```powershell
python -m brain_service.server
```

Default base URL: `http://127.0.0.1:8765`.

The service binds only to localhost by default and has no authentication. Do
not expose it on a public network without adding an appropriate security layer.

## Health and readiness

| Request | Meaning |
|---|---|
| `GET /health/live` | HTTP process is running; does not run a simulation. |
| `GET /health/ready` | Returns `200` when the required runtime is loaded and ready, otherwise `503`. |
| `GET /api/v1/brain/info` | Versioned capability, source-summary, and model-configuration information. |

Example readiness response:

```json
{
  "status": "ready",
  "dataset": "...",
  "graph_format": "...",
  "canonical_neuron_count": 139255,
  "startup_timings": {"startup_seconds": 6.7},
  "service_version": "0.1.0"
}
```

Do not create a session until readiness is `200`.

## Session lifecycle

Create a session with `POST /api/v1/brain/sessions`:

```json
{
  "execution_mode": "reference",
  "transmitter_mode": "unsigned"
}
```

`execution_mode` is `reference`, `whole` or `mushroom_body`; `transmitter_mode` is
either `unsigned` or `transmitter`. `mushroom_body` (task 0011 L1) requires
`transmitter`; `unsigned` is refused with `422 UNSUPPORTED_MODE`. Without signed
transmitters, APL feedback excites Kenyon cells and sparse coding is lost. The result is `201` and includes an opaque
`session_id`, selected mode, neuron count, and resolved configuration identity.
Never derive meaning from a session ID or use a filesystem path as one.

Use these lifecycle routes:

| Request | Result |
|---|---|
| `GET /api/v1/brain/sessions/{session_id}` | Session status and resolved configuration. |
| `POST /api/v1/brain/sessions/{session_id}/reset` | Resets dynamic state, counters, events, and clock; retains session configuration. |
| `GET /api/v1/brain/sessions/{session_id}/state` | Bounded current-state summary. |
| `GET /api/v1/brain/sessions/{session_id}/roots?offset=0&limit=64` | Bounded page of valid session-domain root IDs. |
| `GET /api/v1/brain/sessions/{session_id}/layout?offset=0&limit=1024` | Bounded page of neuron positions (µm) and classes, same order as `/roots`. |
| `POST /api/v1/brain/sessions/{session_id}/readout` | Bounded, read-only batch diagnostic snapshot for requested roots. |
| `GET /api/v1/brain/sessions/{session_id}/neurons/{root_id}` | Explicit single-neuron diagnostic. |
| `DELETE /api/v1/brain/sessions/{session_id}` | Releases the session; returns `204`. |

Session state is not persistent. Service restart or orderly shutdown disposes
all sessions.

## Session-domain root enumeration

`GET /api/v1/brain/sessions/{session_id}/roots` enumerates only the existing
session domain. It is read-only and does not advance simulation state. Results
are ordered by ascending numeric root ID, which is stable across reset and
equivalent sessions with the same resolved domain.

Use zero-based `offset` (default `0`) and `limit` (default `64`, minimum `1`,
maximum `256`). A page beyond the end returns an empty `root_ids` list with the
same `total_root_count`; it is not an error. This endpoint returns IDs only,
not neuron diagnostics, graph details, or annotations.

## Session-domain layout (neuron positions)

`GET /api/v1/brain/sessions/{session_id}/layout` returns, for the same roots and
in the same order as `/roots` (ascending numeric root ID), the neuron position
and annotation classes. It is read-only and never touches simulation state.

Query: zero-based `offset` (default `0`) and `limit` (default `1024`, minimum
`1`, maximum `max_layout_page` from the service configuration, default
`4096`). A page beyond the end returns an empty `entries` list.

```json
{
  "session_id": "...", "offset": 0, "limit": 1024, "returned_count": 912,
  "total_root_count": 912, "coordinate_unit": "um",
  "entries": [
    {"root_id": 720575940603231916, "x": 448.152, "y": 225.884, "z": 48.64,
     "has_position": true, "super_class": "central", "cell_class": "ALPN",
     "cell_type": "DA1_lPN", "side": "left"}
  ]
}
```

- Coordinates are the FlyWire annotation anchor point (`pos_x/y/z`, on the
  neuron backbone, not the soma) converted from 4 × 4 × 40 nm voxels to µm, in
  FAFB space (the axes of the FlyWire volume; z is the section axis).
- `has_position: false` marks a canonical root without an annotation row (14
  in v783). Its `x/y/z` is a placeholder — the mean of its annotated graph
  neighbours — and its classes are `null`. Never present it as a real position.
- Classes are `null` where the annotation is empty.
- Positions come from `data/flywire/derived/positions-v1/`, built by
  `scripts/export_positions.py`. The service loads and validates them once, on
  the first layout request. If they are missing or invalid, layout requests
  return `503 LAYOUT_NOT_READY`; brain readiness and all other routes are
  unaffected.

## Batch neural readout

`POST /api/v1/brain/sessions/{session_id}/readout` accepts a required
`root_ids` list of 1–256 unique, Int64-compatible roots from that active session
domain. It returns `simulation_step`, `simulated_ms`, `returned_count`, and
per-root model-state diagnostics (`membrane_mV`, `refractory_steps`,
`cumulative_spike_count`, and `first_spike_step`). `neurons` preserves the
request order exactly. A request containing any unknown root fails as a whole
with `404 UNKNOWN_ROOT_ID`; duplicates and invalid bounds return the standard
`422 INVALID_CONFIGURATION` envelope.

The readout obtains one read-only snapshot while holding the session lock, so
all returned diagnostics are from the stated simulation step. It does not
advance or otherwise mutate neural state. These are model-state diagnostics,
not measured biological activity.

## Stepping and sparse stimulus

Advance a session with `POST /api/v1/brain/sessions/{session_id}/step`:

```json
{
  "steps": 10,
  "stimulus": [
    {"root_id": 720575940605686886, "amplitude": 2.0}
  ],
  "max_returned_events": 100
}
```

`steps` is a positive integer. Each stimulus entry is a root ID and a finite
amplitude. Root IDs must be in the selected session domain and may appear only
once. Amplitude is an external model-current value; it is not a measured
biological or sensory signal.

The response includes start/end step, simulated time, exact spike aggregates,
active fraction, peak simultaneous activity, safety status, engine time, and
a bounded event list. If `events_truncated` is `true`, only returned event
details were capped: simulation and exact aggregate counters still ran to
completion.

Reset then replay the same step sequence to obtain deterministic results for
the same service/configuration/runtime.

### Optional activity recording

A step request may add `record` to receive activity frames for a viewer:

```json
{
  "steps": 22,
  "record": {"every_steps": 1, "roots": "session", "fields": ["membrane", "spikes"]}
}
```

- `every_steps` (≥ 1): the service advances the requested steps in chunks of
  this size through the same engine call as an unrecorded step and takes one
  frame after each chunk (a final shorter chunk also gives a frame), so a
  request yields `ceil(steps / every_steps)` frames. Recording only observes
  state: final state, aggregate counters, events and safety status are
  identical to the same request without `record`.
- `roots`: `"session"` records every session root in `GET .../roots` order
  (ascending root ID); a list records those unique roots in the given order.
  Unknown roots return `404 UNKNOWN_ROOT_ID`.
- `fields`: any of `membrane`, `spikes` (default both).

Without `record` the response is unchanged (no `recording` key). With it the
response adds:

```json
"recording": {
  "every_steps": 1,
  "root_ids_order": "session",
  "recorded_root_count": 912,
  "fields": ["membrane", "spikes"],
  "membrane_unit": "mV",
  "membrane_encoding": "float16-delta-le-base64",
  "membrane_baseline_encoding": "float32-le-base64",
  "baseline_step": 0,
  "baseline_membrane_f32_b64": "...",
  "frames": [{"step": 1, "membrane_delta_f16_b64": "...", "spike_indices": [400]}]
}
```

- `baseline_membrane_f32_b64`: membrane (mV) of the recorded roots before the
  first chunk of this request, little-endian IEEE float32, base64.
- `membrane_delta_f16_b64`: membrane minus that baseline (mV) after the chunk,
  little-endian IEEE float16, base64. The membrane of a frame is
  `baseline_f32 + delta_f16`. Sending differences keeps small sub-threshold
  changes: a 0.01 mV change is reproduced to about 1e-5 mV (absolute float16
  values near −52 mV would be quantised to 0.03 mV). The error grows with the
  size of the change (about 0.004 mV for a 7 mV change), so frames are for
  display; use `/readout` for exact values.
- `spike_indices`: ascending indices into the recorded roots that spiked at
  least once since the previous frame (or since the baseline for frame 0).
- `step`: session simulation step after the chunk.

Frames are model state, not measured biological activity. To record several
step requests (for example a Topo token: 1 stimulus step + 22 settle steps),
send `record` with each request and concatenate the frames; `step` is
continuous across requests. Each request has its own baseline, so reconstruct
absolute membrane per request before comparing frames of different requests.

#### Level of detail and spike counts (sprint V4)

`"roots": {"top_changed": k}` records only the `k` roots that changed most over
the request. While the request runs, the adapter keeps a float32 membrane and a
uint16 spike-count snapshot of the whole domain per frame (memory bound:
`frames × domain roots × 6 bytes ≤ max_record_snapshot_mb`, default 512 MiB);
afterwards it ranks roots by (spiked in the request, largest absolute membrane
change from the baseline at any frame, ascending root ID) and returns frames for
the first `k`, with `root_ids_order` = the selected IDs in ascending order and
`roots_selection = "top_changed"`. `k ≤ max_record_roots`; larger `k` than the
domain records every root. Results and final state are identical to an
unrecorded request (tested against a brute-force selection).

Each request selects its own roots. To view several requests with one fixed root
set (the EXPLORE sandbox does this for the whole brain), run them once with
`top_changed` and one frame per request, choose the roots, reset, and run them
again recording that explicit list; the dynamics are deterministic.

When `every_steps > 1`, every frame also has `spike_counts`: the spikes of each
root in `spike_indices` during that chunk (same order), since one frame may
cover several spikes of the same neuron.

`POST .../hops` (`{"source_root_ids": [...], "max_hops": 6}`) returns the
directed synaptic distance of every session root from the sources (int8 base64
in `/roots` order, -1 not reached) and the domain's own hop labels if it has
them (reference: distance from the 16 ORN_DA1 inputs that define the domain). It
is read-only and uses the session's domain matrix.

### Mushroom-body domain (task 0011 L1)

`mushroom_body` holds 5,837 neurons, selected deterministically from the FlyWire
annotations (learning spec section 2):

| Group | Neurons |
|---|---:|
| Uniglomerular cholinergic projection neurons with KC output | 229 |
| Kenyon cells | 5,177 |
| MBONs | 96 |
| DANs (PAM, PPL1, PPL2) | 331 |
| APL | 2 |
| DPM | 2 |

Graph:
- The induced graph uses the engine's weight transform and signs.
- In this domain only, DAN and DPM output rows (63,071) are excluded from fast
  propagation. These neurons are drawn and receive input, but do not drive others.
- Also in this domain only, APL output rows without a confident transmitter
  prediction (7,337) are excluded (owner decision 13).
- Propagation therefore uses 615,476 rows and 497,641 pairs.
- The domain is prepared on first use, in about 5–10 s.
- The counts are pinned by `tests/golden/mushroom-body-domain-v1.json`.

| Request | Result |
|---|---|
| `GET /api/v1/brain/domains/mushroom_body` | Counts (`summary`), the 35 compartments (MBON cell type, DAN→MBON synapse shares, label `PAM`/`PPL1`/`mixed`, and since task 0011 L4 `mbon_root_ids`: the compartment's MBONs, ascending), preparation seconds, preflight estimate and the service working set around preparation. |
| `GET /api/v1/brain/domains/mushroom_body/channels` | The 54 glomerulus channels, ordered by PN→KC synapses (descending) then glomerulus name: `channel_id` (`glom-<glomerulus>`), `rank`, `glomerulus`, `pn_cell_types`, `root_ids`, `pn_kc_synapses`, `kcs_contacted`. |
| `GET /api/v1/brain/domains/mushroom_body/odours` | The calibrated odour channels of sprint L2 (`modules/learning/config/mb-calibration-v1.json`, read-only): `domain_fingerprint`, `drive_steps`, `settle_steps`, mean/max Jaccard, and per odour `odour_id`, `rank`, `glomeruli`, `channel_ids`, `pn_root_ids`, `amplitude_mV_per_ms` (global amplitude × `amplitude_factor`), `kc_fraction`, `kc_active`. Served only when the artifact meets its targets and its domain fingerprint equals the prepared domain's: otherwise `409 CALIBRATION_MISMATCH`; without the file `503 CALIBRATION_NOT_READY`. |

Stimulate a channel by sending the same amplitude to all of its `root_ids`
through the usual `/step`; the step contract is unchanged.

### Plastic sessions (task 0011 L3)

Plasticity is opt-in per session and exists only in `mushroom_body`
(ADR 0003, learning spec section 6, rule `kc-mbon-three-factor-v1`):

- **KC→MBON weights:** each of the 62,261 KC→MBON pairs has a per-session
  weight `w`, starting at its structural value `w0`. Propagation uses the
  session's weights.
- **Eligibility traces:** each Kenyon cell's trace rises with its spikes,
  decays with τe = 50 ms and is capped at 5.
- **Weight changes happen only on a reward call:**
  - each compartment c gets the dopamine level
    `D_c = a_PAM(c)·max(r,0) + a_PPL1(c)·max(−r,0)`;
  - `Δw = −η·D_c·e_KC·w0` with η = 0.05, and `w` is clipped to `[0, w0]`.
- **No reward, no change:** a plastic session without a reward call is
  bit-identical to a frozen one.
- **Isolation:** the shared domain is never modified.

Parameters: `brain/configs/plasticity-v1.default.json`.

| Request | Result |
|---|---|
| `POST /api/v1/brain/sessions` with `"plasticity": true` | A plastic session (`"plasticity": true` in the response and in `GET .../sessions/{id}`). Other modes: `422 PLASTICITY_UNSUPPORTED_MODE`. At most `max_plastic_sessions` (2): otherwise `429 RESOURCE_LIMIT_EXCEEDED`. |
| `POST .../sessions/{id}/reward` `{"value": r, "compartments": {"MBON01": 0.5}?}` | `r` in [−1, 1] (positive = reward, PAM; negative = punishment, PPL1). Optional explicit `D_c` in [0, 1] per compartment. Returns `dopamine` per compartment, `pairs_changed`, `sum_abs_dw`, `weights` (`min_ratio`, `mean_ratio`, `max_ratio` of w/w0, `pairs_below_w0`), `weights_sha256`, `reward_count`, `trial_count`, `reward_wall_seconds`. The dynamic state is not touched. |
| `GET .../sessions/{id}/plastic-weights` | `format` `flybrain-plastic-weights` v1, `rule`, `parameters`, `plasticity_config_version`, `plasticity_config_sha256`, `domain_fingerprint`, `calibration_fingerprint` (sha256 of the L2 calibration file, or null), `pair_count`, `pairs_order`, `w0_sha256`, `weights_f32_b64` (little-endian float32), `weights_sha256`, `reward_count`, `trial_count`. |
| `PUT .../sessions/{id}/plastic-weights` | Imports such a body. Every identity field must match: `409 WEIGHTS_FINGERPRINT_MISMATCH` (details list the fields). Bad checksum: `422 WEIGHTS_CHECKSUM_MISMATCH`; a weight outside [0, w0]: `422 WEIGHTS_OUT_OF_BOUNDS`; bad base64 or length: `422 WEIGHTS_INVALID`. Export → import is exact. |
| `GET .../sessions/{id}/plastic-weights/compartments` | Read-only (task 0011 L4): per compartment `pairs`, `mean_ratio` and `min_ratio` of w/w0, `pairs_below_w0`, and the effective `share_pam` / `share_ppl1`; plus `weights_sha256`, `reward_count`, `trial_count`. Feeds the BRAIN VIEW LEARNING overlay. |
| `POST .../sessions/{id}/reset-weights` | `w = w0`, counters 0. The dynamic state and the traces are not touched. |
| `POST .../sessions/{id}/reset` with optional `{"reset_weights": true}` | Always clears the traces. It keeps the weights unless `reset_weights` is true. A reset after simulated steps counts one trial (`trial_count`). |

- Reward, export and reset-weights on a session without plasticity return
  `409 PLASTICITY_NOT_ENABLED`; so does a reset with `reset_weights`.
- A non-finite reward, or one outside [−1, 1], returns `422 INVALID_REWARD`.
- An unknown compartment name returns `422 UNKNOWN_COMPARTMENT`.
- Recording works the same in plastic sessions.
- Learned weights are model state, not biological memory. Store them only
  under `data/learning/` (git-ignored).

**.NET learning client (task 0011 L4).** `FlyBrain.BrainClient` covers every
call above (`CreateBrainSessionRequest.Plasticity`, `RewardAsync`,
`ExportPlasticWeightsAsync` / `ImportPlasticWeightsAsync`,
`ResetPlasticWeightsAsync`, `ResetSessionAsync(id, resetWeights)`,
`GetCompartmentWeightsAsync`) and maps every stable error code to its own
`BrainServiceException` subclass (for example `PlasticityNotEnabledException`,
`WeightsFingerprintMismatchException` with the differing `Fields`).
`FlyBrain.Learning` builds on it:

- `LearningCalibration` reads the L2 artifact.
- `LearningSession` owns one plastic session. A trial is a reset (weights
  kept), the calibrated drive and settle, and one MBON readout batch, scored
  as approach/avoid and V (learning spec section 7).
- `LearningRunStore` keeps `data/learning/<module>/<run-id>/` with
  `metadata.json`, `weights.json` and `trials.jsonl`. A resume is refused on
  any fingerprint mismatch.
- `LearningCurve` gives per-odour V over trials.

Encoding history: the first V1 version (task 0011, sprint V1) sent absolute
float16 membrane (`membrane_f16_b64`, `baseline_membrane_f16_b64`,
`membrane_encoding = "float16-le-base64"`). Sprint V2 replaced it with the
delta encoding above; check `membrane_encoding` before decoding.

## Limits

Default limits are:

| Limit | Default |
|---|---:|
| Active sessions | 4 |
| Whole-mode sessions | 1 |
| Simultaneous whole-mode operation | 1 |
| Steps per request | 1,000 |
| Stimulus entries per request | 256 |
| Returned events per request | 10,000 |
| Layout page size (`max_layout_page`) | 4,096 |
| Recording frames per request (`max_record_frames`) | 512 |
| Recorded roots per request (`max_record_roots`) | 20,000 |
| Top-changed snapshot memory per request (`max_record_snapshot_mb`) | 512 MiB |
| Plastic sessions (`max_plastic_sessions`, mushroom_body only; about 4 MiB each) | 2 |

Recording limits are checked before any state changes and return
`422 RECORDING_LIMIT_EXCEEDED` with the requested and maximum values in
`details`. A `"session"` recording of the whole domain (139,255 roots) exceeds
the default root limit; record an explicit root list or `{"top_changed": k}`
instead. `GET /api/v1/brain/info` reports all limits as `service_limits`.

Same-session mutations are never concurrent. A competing mutation returns a
conflict rather than racing. Consumers should keep step requests bounded and
delete sessions when finished.

## Error contract

Every service error uses:

```json
{
  "error": {
    "code": "UNKNOWN_ROOT_ID",
    "message": "Stimulus root is not in this session domain.",
    "details": {"root_id": 123}
  }
}
```

Important stable codes include:

| Code | Typical HTTP status |
|---|---:|
| `GRAPH_NOT_READY`, `LAYOUT_NOT_READY` | 503 |
| `SESSION_NOT_FOUND`, `UNKNOWN_ROOT_ID` | 404 |
| `SESSION_BUSY`, `RUNAWAY_ACTIVITY`, `NUMERICAL_FAILURE` | 409 |
| `PLASTICITY_NOT_ENABLED`, `WEIGHTS_FINGERPRINT_MISMATCH` | 409 |
| `INVALID_CONFIGURATION`, `INVALID_STEP_COUNT`, `RECORDING_LIMIT_EXCEEDED` | 422 |
| `PLASTICITY_UNSUPPORTED_MODE`, `INVALID_REWARD`, `UNKNOWN_COMPARTMENT`, `WEIGHTS_CHECKSUM_MISMATCH`, `WEIGHTS_OUT_OF_BOUNDS`, `WEIGHTS_INVALID` | 422 |
| `RESOURCE_LIMIT_EXCEEDED` | 429 |
| `INTERNAL_ERROR` | 500 |

Validation errors also use this envelope. Client code should branch on `code`,
not on prose in `message`.

## Minimal integration example

```powershell
$base = 'http://127.0.0.1:8765'
Invoke-RestMethod "$base/health/ready"
$session = Invoke-RestMethod "$base/api/v1/brain/sessions" -Method Post -ContentType 'application/json' -Body '{"execution_mode":"reference","transmitter_mode":"unsigned"}'
$body = '{"steps":1,"stimulus":[]}'
Invoke-RestMethod "$base/api/v1/brain/sessions/$($session.session_id)/step" -Method Post -ContentType 'application/json' -Body $body
Invoke-RestMethod "$base/api/v1/brain/sessions/$($session.session_id)/reset" -Method Post
Invoke-RestMethod "$base/api/v1/brain/sessions/$($session.session_id)" -Method Delete
```

Use the OpenAPI document to generate or handwrite clients. Do not rely on
implementation modules, local storage paths, internal process memory, or
undocumented fields.
