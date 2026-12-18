# FlyTrader Brain Service API v1

## Boundary and startup

The local Python service exposes a simplified LIF simulation over the real
FlyWire FAFB v783 structural connectome. It is not a biologically complete
living fly brain and its external-current inputs are experimental model values,
not sensory measurements. It loads/validates the accepted Phase 3 graph and
neural configuration, binds to `127.0.0.1` by default, and has no
authentication; do not expose it publicly.

Start with `python -m brain_service.server`. Use `GET /health/live` for
process liveness, `GET /health/ready` for real-graph readiness, and
`GET /api/v1/brain/info` for source/model facts. OpenAPI is at `/openapi.json`.

## Sessions and step contract

Create with `POST /api/v1/brain/sessions`:

```json
{"execution_mode":"reference","transmitter_mode":"unsigned"}
```

The response supplies an opaque `session_id`. `reference` is the accepted
Phase 4 912-neuron domain; `whole` is exactly the 139,255-root Phase 3 domain;
`mushroom_body` (task 0011 L1, transmitter mode only) is the 5,837-neuron
mushroom-body domain of the learning spec. Its channels and compartments are
served read-only by `GET /api/v1/brain/domains/mushroom_body[/channels]`; see
`brain-service-integration.md`. With `"plasticity": true` (mushroom_body
only, task 0011 L3) a session gets its own plastic KC→MBON weights and
eligibility traces. Rewards, weight export/import and reset-weights are under
`/sessions/{id}/reward`, `/plastic-weights` and `/reset-weights`, plus the
read-only `/plastic-weights/compartments` summary (task 0011 L4); see
`brain-service-integration.md`.
The graph/CSR domain is immutable and process-shared; session state is private
and is lost on service restart.

Step with `POST /api/v1/brain/sessions/{session_id}/step`:

```json
{"steps":10,"stimulus":[{"root_id":720575940605686886,"amplitude":2.0}]}
```

Root IDs must be in the active domain and duplicate IDs are rejected. Results
are bounded aggregates plus an optional bounded event prefix. `events_truncated`
never means the actual neural dynamics or exact aggregate accounting stopped.
Use `/state` for a bounded summary and `/neurons/{root_id}` only for explicit
single-neuron diagnostics.

A step request may add `"record": {"every_steps": k, "roots": "session" | [ids],
"fields": ["membrane", "spikes"]}` to receive one activity frame per `k`
steps: a float32 baseline membrane (mV), per frame the float16 difference from
that baseline (base64, little-endian; membrane = baseline + delta) and the
indices of the recorded roots that spiked since the previous frame.
Recording only observes state (results equal an unrecorded step); without
`record` the response is unchanged. Limits `max_record_frames` (512) and
`max_record_roots` (20,000) return `422 RECORDING_LIMIT_EXCEEDED`. Details in
[brain-service-integration.md](brain-service-integration.md#optional-activity-recording).

Level of detail (sprint V4): `"roots": {"top_changed": k}` records only the `k`
roots that changed most over the request — every root that spiked first, then
the largest absolute membrane change from the baseline at any frame, ties by
ascending root ID — and returns them with an explicit `root_ids_order`
(ascending root ID) and `"roots_selection": "top_changed"`. The adapter keeps
float32 membrane and uint16 spike-count snapshots of the whole domain per frame
while the request runs; `frames × domain size × 6 bytes` must stay below
`max_record_snapshot_mb` (512) and `k <= max_record_roots`, otherwise `422
RECORDING_LIMIT_EXCEEDED` before any state changes. When `every_steps > 1`, frames
also carry `spike_counts` (spikes per root in `spike_indices` during the chunk).

`POST /api/v1/brain/sessions/{session_id}/hops` with `{"source_root_ids": [...],
"max_hops": 6}` is a read-only graph query: the directed synaptic distance of every
session root from the sources (`graph_hops_i8_b64`, int8 in `/roots` order, -1 =
not reached), counts per hop, and the domain's own hop labels when it has them
(`domain_hops_i8_b64`; reference: distance from the ORN_DA1 input roots that
define the domain). `GET /api/v1/brain/info` now includes `service_limits` so
clients can validate requests before sending them, and layout pages include
`positions_checksum` (a key for client-side layout caches).
`POST /reset` resets dynamic state/counters/clock
while retaining the immutable graph and resolved configuration.

For a fixed ordered set of up to 256 neuron diagnostics at one simulation step,
use `POST /api/v1/brain/sessions/{session_id}/readout` with
`{"root_ids":[...]}`. The response preserves request order, is read-only, and
returns only requested model-state diagnostics; it does not expose graph data
or measured biological activity.

Enumerate valid roots for a session with `GET
/api/v1/brain/sessions/{session_id}/roots?offset=0&limit=64`. Pages are
ascending numeric root IDs, stable across reset, with a default limit of 64
and maximum of 256. Root enumeration is read-only and exposes no graph or
neural-state details.

Neuron positions for a session's roots come from `GET
/api/v1/brain/sessions/{session_id}/layout?offset=0&limit=1024` (same order as
`/roots`, maximum page `max_layout_page`, default 4,096). Coordinates are µm
in FAFB space; `has_position=false` marks the unannotated placeholders. The
positions file is built by `python scripts\export_positions.py` and validated by
`python scripts\validate_positions.py`; without it, layout requests return
`503 LAYOUT_NOT_READY` while the brain stays ready.

## Limits, errors, and lifecycle

Defaults are max four sessions, one whole-brain session, 1,000 steps/request,
256 stimulus entries, and 10,000 returned events. A same-session concurrent
mutation returns `409 SESSION_BUSY`; resource limits return `429
RESOURCE_LIMIT_EXCEEDED`. Other stable error codes include `GRAPH_NOT_READY`, `LAYOUT_NOT_READY`,
`SESSION_NOT_FOUND`, `UNKNOWN_ROOT_ID`, `INVALID_CONFIGURATION`, `UNSUPPORTED_MODE`,
`INVALID_STEP_COUNT`, `RECORDING_LIMIT_EXCEEDED`, `NUMERICAL_FAILURE`, `RUNAWAY_ACTIVITY`,
`CALIBRATION_NOT_READY`, `CALIBRATION_MISMATCH` (mushroom-body odours, see
brain-service-integration.md), the plasticity codes `PLASTICITY_UNSUPPORTED_MODE`,
`PLASTICITY_NOT_ENABLED`, `INVALID_REWARD`, `UNKNOWN_COMPARTMENT`,
`WEIGHTS_FINGERPRINT_MISMATCH`, `WEIGHTS_CHECKSUM_MISMATCH`, `WEIGHTS_OUT_OF_BOUNDS`,
`WEIGHTS_INVALID`, and `INTERNAL_ERROR`. Errors use `{"error":{"code", "message", "details"}}`
and do not expose paths or tracebacks.

Delete with `DELETE /api/v1/brain/sessions/{session_id}`. Shutdown rejects new
work, releases sessions, and does not persist state. A future .NET client may
consume this versioned OpenAPI contract, but no .NET client is part of Phase 6.

## Verification commands

```powershell
python scripts\smoke_brain_service.py
python scripts\validate_brain_service_whole.py
python scripts\benchmark_brain_service.py
```
