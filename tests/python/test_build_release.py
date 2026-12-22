"""Dry run of scripts/build-release.ps1: the release plan ships the brain sources and READMEs only."""

from __future__ import annotations

import shutil
import subprocess
from pathlib import Path

import pytest

ROOT = Path(__file__).resolve().parents[2]
SCRIPT = ROOT / "scripts" / "build-release.ps1"
POWERSHELL = shutil.which("pwsh") or shutil.which("powershell")

pytestmark = pytest.mark.skipif(POWERSHELL is None, reason="PowerShell is not installed")


def _dry_run(*arguments: str) -> tuple[list[str], list[str]]:
    completed = subprocess.run(
        [POWERSHELL, "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", str(SCRIPT), "-DryRun", *arguments],
        cwd=ROOT,
        capture_output=True,
        text=True,
        timeout=180,
    )
    assert completed.returncode == 0, completed.stdout + completed.stderr
    lines = completed.stdout.splitlines()
    files = [line[4:].strip() for line in lines if line.startswith("  + ")]
    return lines, files


def test_dry_run_names_the_zip_and_writes_nothing() -> None:
    artifacts_before = (ROOT / "artifacts").exists() and sorted(p.name for p in (ROOT / "artifacts").iterdir())

    lines, _ = _dry_run("-Version", "v0.0.0-test")

    assert "version: 0.0.0-test" in lines
    assert any(line.startswith("zip: ") and line.endswith("FlyBrain-0.0.0-test-win-x64.zip") for line in lines)
    assert any("--self-contained true" in line and "PublishSingleFile=true" in line for line in lines if line.startswith("publish: "))
    artifacts_after = (ROOT / "artifacts").exists() and sorted(p.name for p in (ROOT / "artifacts").iterdir())
    assert artifacts_after == artifacts_before


def test_release_layout_holds_the_brain_sources_modules_and_notices() -> None:
    _, files = _dry_run("-Version", "0.0.0-test")

    for required in (
        "brain_service/server.py",
        "scripts/download_connectome.py",
        "scripts/preprocess_sparse_graph.py",
        "brain/configs/neural-v1.default.json",
        "brain/configs/brain-service-v1.default.json",
        "brain/requirements.txt",
        "modules/trader/config/brain-trader.json",
        "modules/learning/config/mb-calibration-v1.json",
        "modules/topo/config/brain-channels.json",
        "data/flywire/README.md",
        "data/market/README.md",
        "README.md",
        "LICENSE",
        "NOTICE.txt",
        "QUICKSTART.txt",
        "VERSION.txt",
        "licenses/three.js-LICENSE.txt",
        "licenses/dotnet-LICENSE.txt",
        "licenses/WebView2-LICENSE.txt",
    ):
        assert required in files, required
    assert len(files) == len(set(files))


def test_release_never_bundles_data_sources_tests_or_environments() -> None:
    _, files = _dry_run("-Version", "0.0.0-test")

    data_files = [path for path in files if path.startswith("data/")]
    assert data_files and all(Path(path).name in {"README.md", ".gitkeep"} for path in data_files)
    for forbidden in ("src/", "tests/", ".venv/", "artifacts/", "data/flywire/derived/", "data/market/binance/", "data/learning/"):
        assert not any(path.startswith(forbidden) for path in files), forbidden
    assert not any(path.endswith((".pyc", ".zip", ".parquet", ".npz")) for path in files)


def test_invalid_version_is_rejected() -> None:
    completed = subprocess.run(
        [POWERSHELL, "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", str(SCRIPT), "-DryRun", "-Version", "1.0 beta"],
        cwd=ROOT,
        capture_output=True,
        text=True,
        timeout=180,
    )
    assert completed.returncode != 0
    assert "Invalid version" in completed.stdout + completed.stderr
