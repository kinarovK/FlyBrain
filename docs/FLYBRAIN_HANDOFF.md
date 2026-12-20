# FlyBrain engineering handoff

Start here. This merges the former FlyTrader brain handoff
([PROJECT_HANDOFF.md](PROJECT_HANDOFF.md)) and the Topo handoff
([topo/agent-handoff.md](topo/agent-handoff.md)); both remain valid for their
layer. Task record: [0010_FLYBRAIN-MERGE](project/tasks/0010_FLYBRAIN-MERGE/plan.md),
decision: [ADR 0002](project/adr/0002-flybrain-monorepo.md).

Task 0011 (viewer and learning): [plan](project/tasks/0011_VIEWER-AND-LEARNING/plan.md),
[3D brain viewer](brain-viewer.md), [learning specification](project/tasks/0011_VIEWER-AND-LEARNING/learning-spec.md)
(sprint L0, awaiting owner approval) and [ADR 0003 — plasticity only in an opt-in mode](project/adr/0003-plasticity-mode.md).

## Runtime picture

```text
FlyBrain.App (WPF shell)
 ├─ BrainHost ── starts ──> python -m brain_service.server  (127.0.0.1:8765, child process in a kill-on-close job)
 │                 └─ polls /health/ready, attaches if a service is already running
 ├─ BrainSetup ── creates .venv, pip install, FlyWire download + sparse graph build
 └─ active IBrainModule (one at a time)
      ├─ Topo.Module   ── own reference/unsigned session ─┐
      └─ Trader.Module ── own reference/unsigned session ─┴─ HTTP /api/v1 ──> brain_service
```

- The Python service is the only owner of graph loading and LIF equations.
  .NET code talks to it only through `FlyBrain.BrainClient` (public HTTP API).
- At startup the service prepares the `reference` domain (912 neurons). The
  `whole` domain (139,255 neurons, ~1.4 GB) is prepared at startup only with
  `eager_whole_domain` / `FLYBRAIN_EAGER_WHOLE=1` (the shell checkbox), and
  otherwise on the first whole-session request. The `mushroom_body` domain (task 0011
  L1: 5,837 neurons, transmitter mode only, DAN/DPM outputs not propagated) is
  also prepared on first use, in about 5–10 s and about +180 MiB.
- The shell tells the active module when the brain becomes ready or goes away
  (`OnBrainAvailabilityChangedAsync`) and deactivates the old module before
  showing another one. Modules must create their sessions on "ready" and delete
  them on "not ready" or deactivation. Service limits: 4 sessions, 1 whole.

## Adding a module

1. Create `src/<Name>.Module` (net9.0-windows, WPF) referencing
   `FlyBrain.Modules.Abstractions` and `FlyBrain.BrainClient`; keep domain
   logic in a plain net9.0 project with its own tests.
2. Implement `IBrainModule`: `View` (a UserControl), `ActivateAsync`,
   `DeactivateAsync` (cancel work, release sessions),
   `OnBrainAvailabilityChangedAsync`, `DisposeAsync`.
3. Put frozen artifacts/configuration under `modules/<name>/` and resolve them
   with `RepositoryLocator.ModuleDirectory(root, "<name>")`.
4. Reference the project from `FlyBrain.App` and add one line to
   `ModuleCatalog.Create`.
5. Choose input/readout roots deterministically and document it; never
   reuse another module's session.

## Trader design (task 0010, F4)

- **Tokens** (`Trader.Core.MarketFeatureExtractor`), past data only, per hour:
  last 1 h log return in units of 24 h hourly volatility (5 bins), 24 h trend
  (3 bins), volatility above/below its 30-day median (2 bins). Warm-up is 745 h.
- **Brain** (`Trader.Brain.TraderBrainSession`): one reference/unsigned session.
  Input roots: ascending root IDs from rank 15 (Topo uses ranks 0–14), each
  accepted only if one 100-amplitude pulse makes it spike. Readout: all other
  roots, even ranks = BUY pool, odd ranks = SELL pool. Every evaluation resets
  the session, stimulates the three tokens (1 step + 22 settle steps each, the
  Topo-calibrated values) and compares mean pool responses (membrane delta +
  spike delta) with a 10 % dead zone. Results are cached per token sequence —
  the 2024 replay has 30 distinct market states.
- **Trading** (`Trader.Core`): 10,000 USDT, all-in/all-out, 0.1 % fee,
  decision at the close of hour *t* executed at the open of hour *t + 1*.
- Configuration: `modules/trader/config/brain-trader.json` (versioned).
- The BUY/SELL pools are an arbitrary mapping. Any result is a property of
  this fixed mapping on this fixed graph, not evidence of market skill.

## Learning Trader (task 0011 L6)

**Task 0011 is closed (2026-12-14, owner decision 17).**
- L5 PASS; L6 NEGATIVE. In L6 the depression-only rule v1 saturates both
  valence groups, and every state ends at BUY.
- The diagnosis script is `scripts/diagnose_trader_learning.py`
  (read-only).
- L7 is skipped. A rule v2 is a separate task with fresh data; see
  [closeout](project/tasks/0011_VIEWER-AND-LEARNING/closeout.md).


- **Code.** `src/Trader.Learning` (net9.0, no WPF), built on `FlyBrain.Learning`
  and `Trader.Core`.
  - The 15-state schedule: return × trend tokens, one calibrated odour per
    state (decision 14).
  - The reward `clip(R_{t+1} / 2σ24_t, −1, 1)`, applied after trial t and
    before trial t+1, independent of the action.
  - The resumable plastic runs, the frozen-fly job, the multi-instance
    experiment and the backtests.
- **Pre-registered protocol.**
  `modules/learning/experiments/trader-v1/protocol.json`
  (learning-spec 9.3). Result: `summary.json` and `results.md` next to it.
- **Runner.** `dotnet run --project src/Learning.Experiments -- trader --protocol modules/learning/experiments/trader-v1/protocol.json [--instances 3]`.
  - Decision 16: it starts (or attaches to) brain services on ports
    8766–8768 and runs one job per instance at a time.
  - Raw runs go to `data/learning/trader/<run-id>/`, with a checkpoint every
    100 trials; rerun the same command to resume.
  - It stops the instances it started.
  - Then run `.venv\Scripts\python.exe scripts\analyze_trader_learning.py`.
- **Trader module.**
  - **LEARNING FLY** loads the official learning fly. With the brain running
    and the raw run on this machine, its weights are evaluated live (15
    states, no reward). Otherwise the module uses the stored or summary
    state actions.
  - **RUN BACKTEST** then adds its Jul–Dec row. Tick "Jul-Dec only" to
    compare every strategy on the test half.
  - **DEMO TRAINING (2 WEEKS)** trains a plastic fly on the first 336 train
    hours, with the LEARNING overlay in BRAIN VIEW. The demo is not the
    official result.
  - The frozen "Fly brain" strategy is unchanged.

## Files hashed by bytes

The pre-registered protocols (`modules/learning/experiments/*/protocol.json`)
record the SHA-256 of their input files' raw bytes.
- `mb-calibration-v1.json` and `brain/configs/plasticity-v1.default.json` are
  CRLF. `.gitattributes` stores them with `-text` (byte for byte); never
  normalise them.
- The calibration writer writes explicit bytes and keeps an existing file's
  line endings (`scripts/mb_calibration.py`, `write_artifact`).
- `.gitattributes` gives every byte-hashed file an exact `-text` rule:
  - the protocol inputs and both protocols;
  - the two Topo configs recorded by `blind-evaluation.json`;
  - the vendored viewer files.
- `tests/python/test_recorded_file_hashes.py` fails, with the line-ending
  counts, if any recorded hash no longer matches. It also fails if a
  byte-hashed file lacks `-text`.
- The gate step `checkout-sim` simulates the Windows CI checkout. It clones
  the committed HEAD with `core.autocrlf=true` and with LF, and reruns the
  hash tests and the Trader and learning .NET tests there. Skip it with
  `-NoCheckoutSim`.

## Build, test, run

```powershell
dotnet build FlyBrain.sln
dotnet test FlyBrain.sln
.\.venv\Scripts\python.exe -m pytest tests\python -q -p no:cacheprovider
dotnet run --project src\FlyBrain.App          # GUI; BRAIN VIEW = 3D replay of Topo/Trader runs, EXPLORE = stimulus sandbox (docs/brain-viewer.md)
dotnet run --project src\FlyBrain.App -- --viewer-demo   # 3D brain view of a recorded Topo token (docs/brain-viewer.md)
dotnet run --project src\Topo.Experiments      # long Topo Phase 9 benchmark (brain must be running)
dotnet run --project src\Learning.Experiments -- trader --protocol modules\learning\experiments\trader-v1\protocol.json   # L6 walk-forward (3 brain instances, hours)
```

Sprint gate (task 0011 onwards): `.\scripts\gate.ps1 -Sprint <id>` builds with
warnings as errors, runs all .NET and Python tests, runs the real-data Python
tests in `tests/python/real` (`real-pytest`, in-process), starts a fresh brain, runs
every real-brain test sequentially with `FLYBRAIN_REAL=1` (including the frozen
Topo/Trader fingerprints in `tests/golden/`), stops the brain, checks that no
process is left and writes `docs/project/tasks/<task>/gates/<id>.md`.
`-NoReal` runs only the fast part; `-DryRun` lists the steps; `-RecordGolden`
re-records the fingerprints. Linux/CI fast part: `scripts/gate.sh`.

Guarded real-brain tests: see `docs/topo/agent-handoff.md` (`TOPO_*` variables)
and the FlyTrader real-data scripts in `docs/PROJECT_HANDOFF.md`.

## Release (task 0012)

- `.\scripts\build-release.ps1` builds `artifacts/FlyBrain-<version>-win-x64.zip`
  (self-contained single-file `FlyBrain.exe` for win-x64, `brain_service/`, `scripts/`,
  `brain/configs/`, `brain/requirements.txt`, `modules/`, `docs/`, the data READMEs,
  `NOTICE.txt`, `QUICKSTART.txt`, `licenses/`, `VERSION.txt`) and prints its SHA-256.
  Sources come from `git ls-files`; data/ contributes only READMEs. `-DryRun` prints the
  plan and file list.
- Pushing a tag `v*` runs `.github/workflows/release.yml`: fast tests, the zip on
  windows-latest, a GitHub release with the zip and its `.sha256`.
- A release folder is recognised by `VERSION.txt` at the root and no `FlyBrain.sln`
  (`RepositoryLocator.IsReleaseLayout`); `brain_service/server.py` stays the root marker.
  The release creates its own `.venv` in the release folder.
- Data folder: `FLYBRAIN_DATA`, then `dataDirectory` in
  `%LOCALAPPDATA%\FlyBrain\settings.json` (DATA FOLDER... in the setup panel), then
  `<root>/data`. The Python engine always reads `<root>/data`, so a release links it to
  the chosen folder with a directory junction (`FlyBrain.Common.DataDirectory`). A
  repository checkout is never relinked, and a release data/ holding more than the READMEs
  (and the viewer cache) is reported instead of replaced.
- Single-file publish works with WPF and WebView2 (checked with `--viewer-demo` and the
  docked BRAIN VIEW); WebView2 keeps its profile in `FlyBrain.exe.WebView2` next to the exe.

## Environment variables

| Variable | Effect |
|---|---|
| `FLYBRAIN_ROOT` | Repository root (default: found by walking up to `brain_service/server.py`). `TOPO_REPOSITORY_ROOT` still works. |
| `FLYBRAIN_DATA` | Data folder of a release (default: the setting, then `<root>/data`); linked from `<root>/data` by a junction. Ignored by a repository checkout. |
| `FLYBRAIN_PYTHON` | Python interpreter for the brain (default `.venv\Scripts\python.exe`). |
| `FLYBRAIN_BRAIN_SERVICE_URL` | Brain service address (default `http://127.0.0.1:8765`). `TOPO_BRAIN_SERVICE_URL` still works. |
| `FLYBRAIN_EAGER_WHOLE` | `1` prepares the whole domain at service start. |
| `FLYBRAIN_REAL` | `1` enables every real-brain test (set by the gate). Long experiments keep their own `TOPO_RUN_*_EXPERIMENT` variables. |
| `FLYBRAIN_RECORD_GOLDEN` | `1` re-records `tests/golden/*` instead of comparing. |
| `FLYBRAIN_AUTOSTART` | `1` starts the brain when the app opens (same as `--start-brain`). |
| `FLYBRAIN_UI` | `1` enables the WebView2 UI smoke tests (set by the gate in an interactive session; also needs `FLYBRAIN_REAL=1`). |
| `FLYBRAIN_UI_BENCH` | `1` (with `FLYBRAIN_UI=1`) runs the 3D viewer frame-rate benchmark. |
| `FLYBRAIN_UI_VISIBLE` | `1` shows the window of the whole-brain fps UI test (off-screen by default). |
| `FLYBRAIN_GATE_MEASUREMENTS` | Set by the gate: file that performance tests append to; copied into the gate report's Measurements section. |

## Superseded rules

The earlier handoffs said "no C#/.NET client, UI or trading in FlyTrader" and
"Topo must not modify FlyTrader". Both were boundaries between two separate
repositories and are superseded by ADR 0002. Every scientific and numerical
invariant in those documents still applies.
