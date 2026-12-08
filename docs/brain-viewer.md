# 3D brain viewer (task 0011, sprints V2-V4)

The viewer shows the neurons of a brain session as points at their FlyWire
positions, coloured by role and by membrane change, and replays recorded
activity frames. It is a WebView2 control (`FlyBrain.Visualization.Wpf`) that
hosts an offline page; all data comes from C# messages.

## Try it

```powershell
dotnet run --project src\FlyBrain.App -- --viewer-demo
# or, after a build: src\FlyBrain.App\bin\Debug\net9.0-windows\FlyBrain.exe --viewer-demo
```

The demo starts the brain (or attaches to a running one), creates a reference
session, loads its layout, resets, stimulates the Topo North input root
(`modules/topo/config/brain-channels.json`, amplitude 100, 1 step), records
23 steps (every step, all 912 roots), marks North as input and Topo's 128
readout roots (`readout-population.json`) as readout and loops the replay.
Closing the window deletes the session and stops the brain if the demo
started it. Needs `data/flywire/derived/positions-v1` (`scripts\export_positions.py`).

Controls: drag to rotate, wheel to zoom, right-drag to pan, click a neuron for
root id, cell type, side, membrane change and spike flag. The toolbar has
play/pause, previous/next frame, loop, speed, colour range and a frame slider.

## BRAIN VIEW in the app (sprint V3)

1. Start the app and the brain (`START BRAIN`).
2. Click **BRAIN VIEW** in the top bar. A panel opens on the right; drag the
   splitter to resize it. Recording is on only while the panel is open (it
   slows evaluations a little), and only for the visible module.
3. **Topo**: decode a coordinate (for example `N35 W54`). The panel replays the
   decode: one segment per token on the timeline (`N 3 5 | W 5 4`, 23 frames
   each: 1 stimulus step + 22 settle steps), channel roots as *input*, the
   128-root readout population as *readout*. In search mode every evaluation
   is recorded; the module keeps the latest 8 runs and the panel shows the newest.
4. **Trader**: replay or backtest. One market hour = 3 segments (`R+ T- Vlo`,
   69 frames). Input roots are green, the BUY pool cyan and the SELL pool pink;
   the line under the title shows the action and both pool scores with the dead
   zone, i.e. why BUY or SELL won. The replay shows every hour (cached states
   replay the recording of their first evaluation); the backtest only records
   states that are new to the cache.
5. Click a segment label to jump to its first frame; the slider, play/pause,
   speed, loop and colour range work as in the demo. While runs arrive faster
   than every 1.5 s (Trader replay) the panel shows the latest one and skips
   the rest.

Switching modules or stopping the brain clears the view. The layout of a
session is loaded once and cached until the module changes or the brain stops.

How it is wired:

- `FlyBrain.Visualization.Recording`: `IActivityRecorder` (gets one decoded
  `ActivitySegment` per labelled part), `ActivitySegmentCapture` (adds the step
  `record` option, every step, roots `"session"`, and decodes the answer),
  `RecordedRunBuilder` → `RecordedRun` (segments, frames, root order, baseline,
  session id and domain, `BrainRoleSets`, summary).
- Producers take an optional recorder: `CoordinateNeuralDecodePipeline` /
  `OwnedBrainSessionDecodeService.DecodeAsync(..., recorder)` and
  `TraderBrainSession.EvaluateAsync(tokens, recorder)`. Without a recorder the
  requests are exactly as before. With one, the only difference is the
  `record` field of the step requests; results are identical (real-brain tests
  compare against the golden fingerprints and against unrecorded runs).
- Modules implement `IBrainActivitySource` (`FlyBrain.Modules.Abstractions`):
  session id and domain, role sets, `IsRecordingEnabled` (set by the shell),
  `LatestRun`, `RecordedRunAvailable`.
- Shell: `BrainViewViewModel` follows the active module and drives the
  `BrainViewPanel` (`FlyBrain.Visualization.Wpf`), which the `--viewer-demo`
  window also uses.

Size: a Topo decode recording (161 frames × 912 roots) is about 0.56 MiB in
memory (float32 membrane + spike indices); one Trader hour (69 frames) about
0.24 MiB. On the wire each frame is 912 float16 deltas (~2.4 KB base64).

## Sprint V4: explore, whole brain, overlays, export

### EXPLORE (sandbox)

Open BRAIN VIEW and choose the **EXPLORE** tab. The view now follows the sandbox,
which has its own brain session (the module's recording is off); the session is
deleted when you leave the tab, close the panel, stop the brain or close the app.

1. Pick a preset (`modules/explore/config/exploration-presets-v1.json`, see
   `modules/explore/README.md`): *single root pulse* (type a root id, or click a
   neuron in the 3D view and press *Use clicked neuron*), *Topo token* (Topo's
   channel roots with your own amplitude/duration), *cell-type burst* (all roots of
   a cell type, e.g. `ORN_DA1`, with repetitions and gaps), *strong propagation*
   or *glomerulus channel (mushroom body)*.
2. Edit amplitude (mV/ms), pulse steps, repetitions, gap and settle steps, and
   choose the domain: `reference` (912 neurons, every step of every neuron) or
   `whole` (139,255 neurons; the first whole session prepares the whole domain;
   the 20,000 most changed neurons are recorded every 5 steps) or `mushroom_body`
   (5,837 neurons, transmitter mode; all neurons recorded every 5 steps).
3. The red line lists anything a request would violate (amplitude, stimulus
   entries, steps, frames, recorded roots, snapshot memory, whole-session limit)
   with the limit; such a preset is **not sent**. Unsafe dynamics
   (`RUNAWAY_ACTIVITY`, `NUMERICAL_FAILURE`) stop the run and are shown with the
   frames recorded until then.
4. **RUN**. The timeline shows `pulse 1 / gap 1 / ... / settle`; the table lists,
   per hop from the stimulus, domain roots, recorded roots, spiking roots, spikes,
   the first spike step and the largest |Δ membrane|. Hops are the domain's own
   labels when the stimulus is the domain's input set, otherwise the directed graph
   distance from the stimulated roots (`POST .../hops`).

Strong propagation (reference, ORN_DA1 at 100 mV/ms for 50 steps, 50 settle
steps): spiking neurons per domain hop 16/16, 116/128, 203/256, 11/512 — the
signal reaches hop 3. The 1-step Topo pulse only reaches hop 1.

Mushroom body (task 0011 L1): the *glomerulus channel* preset selects the
`mushroom_body` domain and drives all projection neurons of one glomerulus
(default DA1) at 20 mV/ms for 400 steps (40 ms), then settles for 500 steps.
- The sandbox creates the session in transmitter mode and loads the 54 channels
  from `GET /api/v1/brain/domains/mushroom_body/channels`.
- Domain hops are 0 for projection neurons, 1 for Kenyon cells and APL, and 2 for
  MBONs, DANs and DPM.
- Kenyon cells need sustained input. In the L1 gate a 40 ms drive activated
  between 0 % and about 28 % of the Kenyon cells, depending on the channel (see
  `gates/L1.md`). Sprint L2 calibrates amplitude and duration.
- Weights are fixed: there is no learning yet.

### Whole-brain viewing and level of detail

The layout of a session is cached under `data/viewer-cache/` (gzip JSON, not
committed), keyed by the service's `positions_checksum` and the root count; a
different checksum or an unreadable file reloads it. For 139,255 roots: 4.0 s
from the service, 0.7 s from the cache (dev machine). When a run covers only
some roots (`top_changed`), the page draws every neuron dimmed and the recorded
subset bright (`setSubset` message); the tooltip says when a neuron is outside the
subset. 60 fps with 139,255 real positions and a 20,000-root subset (dev machine,
vsync-capped).

### BRAIN VIEW options

- *New runs*: **Follow latest** (default; the newest run, at most one every
  1.5 s, intermediate runs dropped) or **Hold** (play the shown run to its last
  frame before the next).
- *Search* (Topo): record **only improvements** of the best result (default),
  **every evaluation**, or **off** (no record option is sent).
- Trader **pool overlay**: BUY and SELL pool neurons are tinted by their pool's
  mean response and the legend shows both means as bars. The mean per frame is
  the Trader decision score (Δ membrane + spike weight × spikes since the
  baseline), so the last frame shows the scores that decided BUY/SELL/HOLD.

### Export

*PNG SNAPSHOT* saves the 3D view (WebView2 capture); *EXPORT RUN (JSON)* saves the
shown run (`flybrain-recorded-run` v1: root ids as strings, roles, segment
labels, float32 baseline and frames, spikes, provenance including dataset,
domain, session and, for explorations, the preset and hop table). Folder:
*FOLDER...*, default `Documents\FlyBrain\exports`. `RecordedRunExport.Read`
restores a run exactly.

### Not included

Neuropil surface meshes: FlyWire publishes neuropil meshes, but fetching them
needs network access and their licence and provenance could not be confirmed
offline, so they were skipped; the viewer works without them.

## Coordinates

Positions arrive in µm (FlyWire/FAFB space, `GET .../layout`). The page (and
`LayoutNormaliser` in C#, same transform, shared test fixture) centres the
bounding box of real positions, scales the largest half-extent to 1 and maps

| Viewer | FlyWire | Meaning |
|---|---|---|
| +x | +x | towards the fly's right (left-side neurons: mean x 323 µm, right: 722 µm) |
| +y | −y | dorsal (FlyWire y grows ventrally) |
| +z | −z | flipped together with y: a 180° rotation about x, not a mirror |

The default camera on +z shows the brain like a FlyWire section image,
upright. Placeholder positions (`has_position = false`) are drawn but do not
affect the bounding box.

## Colours

- Roles: other (grey), input (green), readout (blue), BUY pool (cyan), SELL pool (pink).
- Membrane change against the recording baseline blends the role colour towards
  violet (hyperpolarised) or amber (depolarised); fully coloured at the colour
  range (default ±0.25 mV, adjustable). Active neurons grow slightly.
- A spike in a frame shows as a white flash and a larger point.

## Bridge protocol (version 1)

JSON messages with `"v": 1` and `"type"`; root ids travel as strings (they
exceed JavaScript's exact integer range). Builders and parser:
`FlyBrain.Visualization.Viewer.ViewerProtocol`; state: `BrainViewerViewModel`.

| Direction | Type | Content |
|---|---|---|
| C# → page | `setLayout` | `count`, `ids`, `positionsF32` (base64 float32 x,y,z µm), `hasPositionU8`, `cellTypes`, `sides`, `superClasses` |
| C# → page | `setRoles` | `roles`: one code per root (0 other, 1 input, 2 readout, 3 BUY, 4 SELL) |
| C# → page | `pushFrames` | `startIndex`, `rootCount`, `frames[{index, step, deltaF32, spikes, pool?}]` (membrane change vs the recording baseline; `pool` = [BUY mean, SELL mean] for the Trader overlay) |
| C# → page | `setSubset` | `count`, `indicesI32` (layout indices the following frames cover, or null for all roots); clears the frames |
| C# → page | `seek`, `play` (`fps`, `loop`), `pause`, `clear`, `setColourRange`, `benchmark` | playback and display |
| page → C# | `ready` (`webgl`), `layoutLoaded` (`count`), `frameShown` (`index`, `step`), `neuronClicked` (`rootId`), `error` (`message`), `benchmarkResult` (`fps`) | |

Messages sent before `ready` are queued by the view model. While playing, the
page owns the clock and reports each `frameShown`.

## Offline and security

- Assets are served from the local folder as `https://brainviewer.local`;
  navigation anywhere else is cancelled and new windows are blocked.
- `index.html` has a Content-Security-Policy with `connect-src 'none'` and only
  the import map's SHA-256 allowed inline. A test checks the hash and that the
  page contains no network references.
- three.js 0.187.0 is vendored unchanged under `vendor/three` with its MIT
  licence and per-file SHA-256 in `VERSION.md` (checked by a test).

## Tests

- .NET: protocol, roles, normalisation (+ shared fixture), view model,
  vendor checksums/CSP, assets in output; real brain: the demo pipeline.
- Node (`node --test "tests/js/**/*.test.mjs"`): `viewer-core.js`; gate step `js-test`.
- UI smoke (`FLYBRAIN_REAL=1`, `FLYBRAIN_UI=1`, interactive session): off-screen
  window, 1,000 points, 3 frames, waits for `ready` and `frameShown(2)`.
- Benchmark (`FLYBRAIN_UI_BENCH=1` with `FLYBRAIN_UI=1`): frame rate for 912 and
  139,255 synthetic points; result in `%TEMP%\flybrain-viewer-benchmark.txt`.
- V3 (.NET, fake brain): recorder plumbing in the Topo pipeline and Trader
  session (segments, labels, no `record` without a recorder, cache keeps
  recordings), `IBrainActivitySource` in both modules, `BrainViewViewModel`
  (closed panel → no recording, module switch / brain stop clear the view,
  layout cache, coalescing), timeline segments in `BrainViewerViewModel`.
- V3 real brain: Topo N35 W54 with recording = golden fingerprint, 7 × 23
  frames; all 30 Trader states with recording = golden actions and pool scores.
- V3 UI smoke: the shell with BRAIN VIEW open decodes N35 W54; the panel
  reports `ready`, gets the 7-segment run and shows its last frame.
