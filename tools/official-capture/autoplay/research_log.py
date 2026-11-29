"""Session research timeline for private-server parity work.

Writes a durable JSONL of UI states, actions, cutscenes, and packet markers
next to dumpcap rings so later analysis can align official S→C traffic with
what the client was showing.
"""
from __future__ import annotations

import json
import logging
import threading
from datetime import datetime, timezone
from pathlib import Path
from typing import Any

log = logging.getLogger(__name__)


def _utc_now() -> str:
    return datetime.now(timezone.utc).isoformat(timespec="milliseconds").replace("+00:00", "Z")


class ResearchLog:
    def __init__(self, session_dir: Path):
        self.session_dir = session_dir
        self.path = session_dir / "research_timeline.jsonl"
        self.summary_path = session_dir / "research_summary.json"
        self._lock = threading.Lock()
        self._counts: dict[str, int] = {}
        self._cutscene_open: dict[str, Any] | None = None
        self._state: str | None = None
        session_dir.mkdir(parents=True, exist_ok=True)
        self.emit(
            "session_start",
            {
                "session_dir": str(session_dir),
                "purpose": "official-client capture for private-server parity",
            },
        )

    def emit(self, kind: str, payload: dict[str, Any] | None = None) -> None:
        row = {
            "t": _utc_now(),
            "kind": kind,
            **(payload or {}),
        }
        line = json.dumps(row, ensure_ascii=False)
        with self._lock:
            self._counts[kind] = self._counts.get(kind, 0) + 1
            with self.path.open("a", encoding="utf-8") as fh:
                fh.write(line + "\n")

    def state_change(self, prev: str, new: str, note: str = "", screenshot: str | None = None) -> None:
        self._state = new
        payload: dict[str, Any] = {"from": prev, "to": new, "note": note}
        if screenshot:
            payload["screenshot"] = screenshot
        self.emit("state", payload)
        if new == "cutscene" and prev != "cutscene":
            self._cutscene_open = {"t": _utc_now(), "note": note, "screenshot": screenshot}
            self.emit("cutscene_start", {"note": note, "screenshot": screenshot})
        if prev == "cutscene" and new != "cutscene" and self._cutscene_open:
            self.emit(
                "cutscene_end",
                {
                    "started": self._cutscene_open.get("t"),
                    "note": note,
                    "to": new,
                },
            )
            self._cutscene_open = None

    def action(self, name: str, detail: str = "") -> None:
        self.emit("action", {"name": name, "detail": detail, "state": self._state})

    def quest(self, quest_id: str, level: int = 1, folder: str | None = None) -> None:
        self.emit("quest", {"quest_id": quest_id, "level": level, "folder": folder})

    def packet_ring(self, pcap: str, decoded: str | None = None) -> None:
        self.emit("packet_ring", {"pcap": pcap, "decoded": decoded})

    def flush_summary(self) -> None:
        summary = {
            "session_dir": str(self.session_dir),
            "updated": _utc_now(),
            "counts": dict(self._counts),
            "timeline": str(self.path),
            "notes": [
                "S→C on tcp/13328 is decodable; C→S is RC4 after handshake.",
                "Align research_timeline.jsonl timestamps with decode/packets.jsonl.",
            ],
        }
        self.summary_path.write_text(json.dumps(summary, indent=2), encoding="utf-8")
        log.info("research summary %s", self.summary_path)
