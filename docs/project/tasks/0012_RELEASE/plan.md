# 0012 — Installable FlyBrain: plan

Status: in progress (one sprint, branch `feature/0012-release` from `main`).

Goal: a user downloads `FlyBrain-<version>-win-x64.zip`, unzips it, double-clicks
`FlyBrain.exe` and reaches a running brain through the existing setup buttons,
without the .NET SDK or a git checkout.

## Constraints

- No changes to the engine, `brain_service` behaviour, `modules/*` or the golden
  fingerprints. Never commit `data/`. FlyWire data and market data are never bundled.
- The repository dev workflow (`dotnet run --project src\FlyBrain.App`) keeps working
  unchanged.

## Release layout

```text
FlyBrain/
  FlyBrain.exe (+ .NET runtime files, self-contained win-x64; viewer assets)
  brain_service/  scripts/  brain/configs/  brain/requirements.txt
  modules/        (frozen artifacts and configuration)
  data/           (only the READMEs; filled by "Download brain data")
  docs/  README.md  VERSION.txt  NOTICE.txt  licenses/
```

`brain_service/server.py` stays the root marker, so `RepositoryLocator` finds the
release folder by walking up from `FlyBrain.exe` exactly as it finds the repository.
`VERSION.txt` at the root marks the release layout.

## Data folder

The Python engine resolves `<root>/data` itself and must not change. A user-chosen
data folder (setting in `%LOCALAPPDATA%\FlyBrain\settings.json` or `FLYBRAIN_DATA`)
is therefore made visible to Python through an NTFS directory junction
`<root>/data -> <chosen folder>` (no admin rights needed). The junction is created only
when a different folder is chosen and `<root>/data` holds nothing but the READMEs;
otherwise the app reports instead of moving data. Default: `<root>/data`, i.e. no
change for the repository.

## Work

1. Plan (this file).
2. Self-contained publish of `src/FlyBrain.App` for win-x64; test single-file against a
   folder layout with WPF and WebView2, keep what works.
3. `FlyBrain.Common`: release-layout detection and data-folder resolution;
   `BrainSetup` checks and setup steps use it.
4. Shell first run: clear "Python missing" message with a python.org link, setup buttons
   working from the release folder, Trader market data hint, data-folder choice.
5. "Create desktop shortcut" in the setup panel.
6. `scripts/build-release.ps1`: publish, copy, `VERSION.txt` from `git describe`,
   zip to `artifacts/FlyBrain-<version>-win-x64.zip`, print SHA-256; `-DryRun`.
7. `.github/workflows/release.yml` on `v*` tags: fast tests, build, attach to a GitHub
   release. `ci.yml` unchanged.
8. Tests: locator and data-folder resolution in both layouts, junction handling,
   build-release dry run. Gate `0012-release`.
