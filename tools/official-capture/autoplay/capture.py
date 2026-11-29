"""Wireshark dumpcap ring-buffer capture for game server ports."""
from __future__ import annotations

import logging
import shutil
import subprocess
import time
from dataclasses import dataclass, field
from datetime import datetime
from pathlib import Path
from typing import Callable

log = logging.getLogger(__name__)

DEFAULT_DUMPCAP_FALLBACK = Path(r"C:\Program Files\Wireshark\dumpcap.exe")


def resolve_dumpcap_executable(name: str = "dumpcap") -> str:
    """Resolve dumpcap on PATH or the default Wireshark install path."""
    found = shutil.which(name)
    if found:
        return found
    if DEFAULT_DUMPCAP_FALLBACK.is_file():
        return str(DEFAULT_DUMPCAP_FALLBACK)
    raise FileNotFoundError(
        f"'{name}' not found on PATH and not at {DEFAULT_DUMPCAP_FALLBACK} (install Wireshark)"
    )


@dataclass
class DumpcapConfig:
    executable: str = "dumpcap"
    ports: list[int] = field(default_factory=lambda: [13328, 13700])
    ring_duration_sec: int = 600
    interface: str | None = None
    raw_dir: Path = Path("raw")


class PacketCapture:
    def __init__(self, cfg: DumpcapConfig):
        self.cfg = cfg
        self._proc: subprocess.Popen | None = None
        self._watch: subprocess.Popen | None = None
        self._closed_files: list[Path] = []

    def _filter(self) -> str:
        parts = [f"tcp port {p}" for p in self.cfg.ports]
        return " or ".join(parts)

    def start(self) -> None:
        resolved = resolve_dumpcap_executable(self.cfg.executable)
        self.cfg.executable = resolved
        self.cfg.raw_dir.mkdir(parents=True, exist_ok=True)
        out_pattern = str(self.cfg.raw_dir / "ring.pcapng")
        cmd = [
            self.cfg.executable,
            "-q",
            "-b",
            f"duration:{self.cfg.ring_duration_sec}",
            "-w",
            out_pattern,
            "-f",
            self._filter(),
        ]
        if self.cfg.interface:
            cmd.extend(["-i", self.cfg.interface])
        log.info("starting dumpcap: %s", " ".join(cmd))
        self._proc = subprocess.Popen(cmd, stdout=subprocess.DEVNULL, stderr=subprocess.PIPE)

    def stop(self) -> None:
        if self._proc and self._proc.poll() is None:
            self._proc.terminate()
            try:
                self._proc.wait(timeout=10)
            except subprocess.TimeoutExpired:
                self._proc.kill()
        self._proc = None

    def poll_closed_ring_files(self) -> list[Path]:
        """Return ring files that are no longer being written (mtime stable)."""
        raw = self.cfg.raw_dir
        if not raw.is_dir():
            return []
        newly_closed: list[Path] = []
        for path in sorted(raw.glob("ring_*.pcapng")):
            if path in self._closed_files:
                continue
            age = time.time() - path.stat().st_mtime
            if age < 2.0:
                continue
            newly_closed.append(path)
            self._closed_files.append(path)
        return newly_closed


def default_session_raw(session_root: Path) -> Path:
    ts = datetime.now().strftime("%Y%m%d-%H%M")
    root = session_root / ts
    raw = root / "raw"
    raw.mkdir(parents=True, exist_ok=True)
    return raw