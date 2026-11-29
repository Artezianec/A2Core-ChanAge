"""Quest session folders, manifests, and packet splitting by timestamp."""
from __future__ import annotations

import json
import logging
import re
import subprocess
from dataclasses import dataclass, field
from datetime import datetime, timezone
from pathlib import Path
from typing import Any

log = logging.getLogger(__name__)


def _slug(text: str) -> str:
    s = re.sub(r"[^a-zA-Z0-9._-]+", "-", text.strip())[:64]
    return s or "quest"


def _parse_packet_ts(line: str) -> float | None:
    try:
        obj = json.loads(line)
    except json.JSONDecodeError:
        return None
    for key in ("utc", "t", "time"):
        if key in obj:
            val = obj[key]
            if isinstance(val, (int, float)):
                return float(val)
            if isinstance(val, str):
                try:
                    dt = datetime.fromisoformat(val.replace("Z", "+00:00"))
                    return dt.timestamp()
                except ValueError:
                    pass
    return None


@dataclass
class QuestSegment:
    index: int
    quest_id: str
    path: Path
    started_at: datetime
    ended_at: datetime | None = None
    level: int = 1
    events: list[dict[str, Any]] = field(default_factory=list)

    def manifest(self) -> dict[str, Any]:
        return {
            "quest": self.quest_id,
            "level": self.level,
            "start": self.started_at.isoformat(timespec="seconds"),
            "end": self.ended_at.isoformat(timespec="seconds") if self.ended_at else None,
            "events": self.events,
        }

    def write_manifest(self) -> Path:
        out = self.path / "manifest.json"
        if out.exists():
            out = self.path / f"manifest_{int(self.started_at.timestamp())}.json"
        out.write_text(json.dumps(self.manifest(), indent=2), encoding="utf-8")
        return out

    def close(self, when: datetime | None = None) -> None:
        self.ended_at = when or datetime.now(timezone.utc)


class Segmenter:
    def __init__(self, session_root: Path, decoder_command: list[str]):
        self.session_root = session_root
        self.decoder_command = decoder_command
        self._segments: list[QuestSegment] = []
        self._active: QuestSegment | None = None
        self._next_index = 1

    def begin_quest(self, quest_name: str, level: int, events: list[dict[str, Any]] | None = None) -> QuestSegment:
        if self._active:
            self.close_active()
        ts = datetime.now(timezone.utc)
        folder = self.session_root / f"{self._next_index:03d}_quest-{_slug(quest_name)}"
        folder.mkdir(parents=True, exist_ok=True)
        seg = QuestSegment(
            index=self._next_index,
            quest_id=quest_name,
            path=folder,
            started_at=ts,
            level=level,
            events=list(events or []),
        )
        self._next_index += 1
        self._active = seg
        self._segments.append(seg)
        seg.write_manifest()
        return seg

    def close_active(self, when: datetime | None = None) -> None:
        if not self._active:
            return
        self._active.close(when)
        self._active.write_manifest()
        self._active = None

    def active_window(self) -> tuple[float, float] | None:
        if not self._active:
            return None
        start = self._active.started_at.timestamp()
        end = (self._active.ended_at or datetime.now(timezone.utc)).timestamp()
        return start, end

    def split_packets_jsonl(self, jsonl_path: Path, default_out: Path) -> list[Path]:
        """Split decoded packets.jsonl into segment folders by active time windows."""
        if not jsonl_path.is_file():
            return []
        windows: list[tuple[QuestSegment, float, float]] = []
        for seg in self._segments:
            end = (seg.ended_at or datetime.now(timezone.utc)).timestamp()
            windows.append((seg, seg.started_at.timestamp(), end))
        if not windows:
            out = default_out / "packets.jsonl"
            _append_unique(jsonl_path, out)
            return [out]
        outs: dict[Path, Any] = {}
        for line in jsonl_path.read_text(encoding="utf-8").splitlines():
            if not line.strip():
                continue
            ts = _parse_packet_ts(line)
            target: QuestSegment | None = None
            if ts is not None:
                for seg, start, end in windows:
                    if start <= ts <= end:
                        target = seg
                        break
            if target is None and self._active:
                target = self._active
            if target is None:
                continue
            path = target.path / "packets.jsonl"
            outs.setdefault(path, []).append(line)
        written: list[Path] = []
        for path, lines in outs.items():
            path.parent.mkdir(parents=True, exist_ok=True)
            with path.open("a", encoding="utf-8") as fh:
                for ln in lines:
                    fh.write(ln + "\n")
            written.append(path)
        return written

    def decode_ring_file(self, pcap: Path, session_dir: Path) -> Path | None:
        if not self.decoder_command:
            log.warning("decoder command not configured")
            return None
        tmp_jsonl = session_dir / "decode" / f"{pcap.stem}.packets.jsonl"
        tmp_jsonl.parent.mkdir(parents=True, exist_ok=True)
        cmd = [*self.decoder_command, str(pcap), "--out", str(session_dir / "decode")]
        log.info("decoder: %s", cmd)
        try:
            subprocess.run(cmd, check=True, capture_output=True, text=True)
        except subprocess.CalledProcessError as exc:
            log.error("decoder failed: %s", exc.stderr or exc)
            return None
        candidates = list((session_dir / "decode").glob("**/packets.jsonl"))
        if not candidates:
            return None
        latest = max(candidates, key=lambda p: p.stat().st_mtime)
        self.split_packets_jsonl(latest, session_dir)
        return latest


def _append_unique(src: Path, dest: Path) -> None:
    dest.parent.mkdir(parents=True, exist_ok=True)
    data = src.read_text(encoding="utf-8")
    if dest.exists():
        dest = dest.with_name(f"{dest.stem}_{int(datetime.now().timestamp())}{dest.suffix}")
    dest.write_text(data, encoding="utf-8")