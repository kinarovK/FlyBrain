# 3D brain viewer (task 0011, sprint V2)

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
| C# → page | `pushFrames` | `startIndex`, `rootCount`, `frames[{index, step, deltaF32, spikes}]` (membrane change vs the recording baseline) |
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
