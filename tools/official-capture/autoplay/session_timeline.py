"""No-op session timeline for volunteer captures (packets.jsonl is the upload artifact)."""
from __future__ import annotations

from pathlib import Path
from typing import Any


class ResearchLog:
    __slots__ = ("session_dir",)

    def __init__(self, session_dir: Path):
        self.session_dir = session_dir

    def emit(self, kind: str, payload: dict[str, Any] | None = None) -> None:
        pass

    def state_change(self, prev: str, new: str, note: str = "", screenshot: str | None = None) -> None:
        pass

    def action(self, name: str, detail: str = "") -> None:
        pass

    def quest(self, quest_id: str, level: int = 1, folder: str | None = None) -> None:
        pass

    def packet_ring(self, pcap: str, decoded: str | None = None) -> None:
        pass

    def flush_summary(self) -> None:
        pass