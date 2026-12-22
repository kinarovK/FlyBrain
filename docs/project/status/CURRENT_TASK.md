# Current task

None. **v0.1.0 released** (2026-12-22): https://github.com/kinarovK/FlyBrain/releases/tag/v0.1.0

- **Tag:** annotated tag `v0.1.0` on main `86ab631` (the PR #2 merge).
- **Workflow:** the release workflow run 51021814956 passed.
- **Assets:** `FlyBrain-0.1.0-win-x64.zip` (60,955,005 bytes) and its `.sha256`. The zip's SHA-256 is
  `044df3597813dcf911bfd7215e7064c6d8ab15e9adb0deae68fb2819aac5d895`. It was checked against the downloaded zip.
- **Contents:** the downloaded zip's layout was checked (exe, LICENSE, notices, brain sources, modules, docs, licenses/,
  data/ with READMEs only, VERSION.txt 0.1.0).

Previous: `0012_RELEASE` - installable FlyBrain, done 2026-12-22 (PR #2):
- self-contained `FlyBrain.exe` release zip (`scripts/build-release.ps1`, `.github/workflows/release.yml`);
- user-chosen data folder (junction), first-run setup in the shell, desktop shortcut;
- MIT `LICENSE` for the project's own code.

Plan: `docs/project/tasks/0012_RELEASE/plan.md`; gate reports `0012-release` and `0012-license` in `gates/`.

Before that: `0011_VIEWER-AND-LEARNING` (3D brain viewer and mushroom-body learning) was closed on 2026-12-14
(owner decision 17). See `docs/project/tasks/0011_VIEWER-AND-LEARNING/closeout.md` and `plan.md`.

Final sprint status of task 0011:

- G0 gate tooling: done 2026-11-25
- V0 positions and layout data: done 2026-11-26
- V1 activity frames: done 2026-12-03
- V2 3D viewer control: done 2026-12-05
- V3 viewer in the app: done 2026-12-06
- V4 visible propagation and whole brain: done 2026-12-07 (Track V complete)
- L0 learning specification and ADR 0003: approved 2026-12-08
- L1 mushroom-body domain: done 2026-12-08
- L2 calibration of sparse KC coding: done 2026-12-11 (16 odours; decisions 13 and 14)
- L3 plasticity engine: done 2026-12-11
- L4 .NET learning client and LEARNING overlay: done 2026-12-11
- L5 Conditioning: done 2026-12-12, **PASS** (12/12 seeds, Holm p 0.000977 against every control)
- L6 Trader with learning: done 2026-12-14, **NEGATIVE** (the learning fly ties the shuffled-reward flies as buy & hold);
  post-hoc diagnosis: the depression-only weights saturate in both valence groups (learning-spec.md 10.1)
- L7 Topo with learning: skipped (decision 17)

Next: none scheduled. A learning rule v2 would be a separate task with fresh out-of-sample data (closeout.md).
