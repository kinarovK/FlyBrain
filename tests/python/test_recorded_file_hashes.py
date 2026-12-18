"""Every file whose SHA-256 a pre-registered protocol records must hash to that value as checked out.

The hashes are over the raw bytes, so a line-ending conversion by git (core.autocrlf, a .gitattributes eol rule)
breaks them silently. The two CRLF files (mb-calibration-v1.json, plasticity-v1.default.json) are stored with -text in
.gitattributes for this reason. Market data are local and never committed: they are checked only when present.
"""

import hashlib
import json
import shutil
import subprocess
from pathlib import Path

import pytest

ROOT = Path(__file__).resolve().parents[2]
PROTOCOLS = sorted((ROOT / "modules" / "learning" / "experiments").glob("*/protocol.json"))
TOPO_BLIND = ROOT / "modules" / "topo" / "experiments" / "coordinate-decoding-v1" / "blind-evaluation.json"
TOPO_HASHED = {"channels_sha256": "modules/topo/config/brain-channels.json",
               "readout_population_sha256": "modules/topo/config/readout-population.json"}
VENDOR = "src/FlyBrain.Visualization.Wpf/Assets/BrainViewer/vendor"


def _sha256(path: Path) -> str:
    return hashlib.sha256(path.read_bytes()).hexdigest()


def _recorded_files(protocol_path: Path) -> list[tuple[str, Path, str, bool]]:
    """(label, path, recorded sha256, required) for every file input of a protocol."""
    protocol = json.loads(protocol_path.read_text(encoding="utf-8"))
    rows = []
    for name, entry in protocol["inputs"].items():
        if isinstance(entry, dict) and "path" in entry and "sha256" in entry:
            rows.append((f"inputs.{name}", ROOT / entry["path"], entry["sha256"], True))
    market = protocol["inputs"].get("market_data")
    if isinstance(market, dict):
        for item in market.get("files", []):
            rows.append((f"inputs.market_data/{item['name']}", ROOT / market["directory"] / item["name"], item["sha256"], False))
    return rows


def _line_endings(path: Path) -> str:
    data = path.read_bytes()
    crlf = data.count(b"\r\n")
    return f"{crlf} CRLF, {data.count(b'\n') - crlf} LF"


def test_both_protocols_are_found():
    assert {p.parent.name for p in PROTOCOLS} >= {"conditioning-v1", "trader-v1"}


@pytest.mark.parametrize("protocol_path", PROTOCOLS, ids=lambda p: p.parent.name)
def test_every_recorded_input_hashes_to_its_recorded_value(protocol_path: Path):
    problems = []
    for label, path, recorded, required in _recorded_files(protocol_path):
        if not path.is_file():
            if required:
                problems.append(f"{label}: {path.relative_to(ROOT).as_posix()} is missing")
            continue
        actual = _sha256(path)
        if actual != recorded:
            problems.append(
                f"{label}: {path.relative_to(ROOT).as_posix()} hashes to {actual}, the protocol records {recorded} "
                f"(file has {_line_endings(path)}). A line-ending conversion is the usual cause: the file must be stored "
                "byte for byte (-text in .gitattributes); never edit the protocol or the file to make them agree.")
    assert not problems, f"{protocol_path.parent.name}:\n" + "\n".join(problems)


@pytest.mark.parametrize("protocol_path", PROTOCOLS, ids=lambda p: p.parent.name)
def test_the_summary_records_the_protocol_bytes(protocol_path: Path):
    summary_path = protocol_path.parent / "summary.json"
    if not summary_path.is_file():
        pytest.skip("no summary yet")
    recorded = json.loads(summary_path.read_text(encoding="utf-8"))["protocol"]["sha256"]
    assert _sha256(protocol_path) == recorded, f"{protocol_path.relative_to(ROOT).as_posix()} no longer hashes to the SHA-256 its summary.json records"


def _topo_recorded() -> list[tuple[str, Path, str]]:
    configuration = json.loads(TOPO_BLIND.read_text(encoding="utf-8"))["configuration"]
    return [(key, ROOT / path, configuration[key].lower()) for key, path in TOPO_HASHED.items()]


def test_topo_blind_evaluation_config_hashes_match():
    problems = [f"{path.relative_to(ROOT).as_posix()} hashes to {_sha256(path)}, blind-evaluation.json records {recorded} "
                f"(file has {_line_endings(path)})" for _, path, recorded in _topo_recorded() if _sha256(path) != recorded]
    assert not problems, "\n".join(problems)


def _byte_hashed_files() -> list[str]:
    files = {path.relative_to(ROOT).as_posix() for protocol in PROTOCOLS for _, path, _, required in _recorded_files(protocol) if required}
    files |= {protocol.relative_to(ROOT).as_posix() for protocol in PROTOCOLS}
    files |= set(TOPO_HASHED.values())
    files |= {path.relative_to(ROOT).as_posix() for path in (ROOT / VENDOR).rglob("*") if path.is_file()}
    return sorted(files)


def test_every_byte_hashed_file_is_stored_without_line_ending_conversion():
    """A '-text' rule in .gitattributes keeps every checkout byte-identical, whatever core.autocrlf is (Windows CI)."""
    if shutil.which("git") is None or not (ROOT / ".git").exists():
        pytest.skip("not a git checkout")
    files = _byte_hashed_files()
    output = subprocess.run(["git", "check-attr", "text", "--", *files], cwd=ROOT, capture_output=True, text=True, check=True).stdout
    converted = [line.split(": text: ")[0] for line in output.splitlines() if not line.endswith(": text: unset")]
    assert not converted, "add an exact '<path> -text' rule to .gitattributes for: " + ", ".join(converted)
