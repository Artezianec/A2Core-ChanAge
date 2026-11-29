"""Session directory layout (default: tools/official-capture/output)."""
from __future__ import annotations

import json
import os
from datetime import datetime, timezone
from pathlib import Path

ROOT = Path(__file__).resolve().parents[3]


def local_output_root() -> Path:
    override = os.environ.get("OFFICIAL_CAPTURE_OUTPUT", "").strip()
    if override:
        return Path(override).expanduser()
    pkg = Path(__file__).resolve().parents[1]
    out = pkg / "output"
    out.mkdir(parents=True, exist_ok=True)
    return out


def new_session(tag: str = "official-capture") -> Path:
    local = local_output_root()
    stamp = datetime.now(timezone.utc).strftime("%Y%m%d-%H%M%S")
    directory = local / f"{tag}-{stamp}"
    directory.mkdir(parents=True, exist_ok=True)
    (directory / "large").mkdir(exist_ok=True)
    meta = {
        "schema_version": 1,
        "kind": tag,
        "started_utc": datetime.now(timezone.utc).isoformat(timespec="milliseconds"),
        "packets_log": "packets.jsonl",
        "markers_log": "markers.jsonl",
        "pcapng": "capture.pcapng",
    }
    (directory / "session.json").write_text(json.dumps(meta, indent=2) + "\n", encoding="utf-8")
    return directory


def load_session(path: Path | None = None) -> Path:
    if path is not None:
        path = Path(path)
        if not (path / "session.json").is_file():
            raise FileNotFoundError(path)
        return path
    candidates = sorted(local_output_root().glob("official-capture-*"), key=lambda p: p.name, reverse=True)
    for candidate in candidates:
        if (candidate / "session.json").is_file():
            return candidate
    raise FileNotFoundError("No official-capture session under output directory")


def append_jsonl(path: Path, record: dict) -> None:
    with path.open("a", encoding="utf-8") as sink:
        sink.write(json.dumps(record, separators=(",", ":")) + "\n")