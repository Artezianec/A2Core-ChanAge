"""Discover the official game/login TCP peer for AION2 on Windows."""
from __future__ import annotations

import json
import subprocess
from dataclasses import dataclass


@dataclass(frozen=True)
class GamePeer:
    local_address: str
    local_port: int
    remote_address: str
    remote_port: int


def _powershell(script: str) -> str:
    completed = subprocess.run(
        ["powershell.exe", "-NoProfile", "-Command", script],
        capture_output=True,
        text=True,
        timeout=30,
        check=False,
    )
    if completed.returncode != 0:
        raise RuntimeError(completed.stderr.strip() or f"PowerShell exit {completed.returncode}")
    return completed.stdout.strip()


def aion_process_ids() -> list[int]:
    raw = _powershell(
        r"$p = Get-Process -ErrorAction SilentlyContinue | Where-Object { $_.ProcessName -match 'Aion|AION|Game' }; "
        r"if ($p) { $p.Id }"
    )
    return [int(line) for line in raw.splitlines() if line.strip().isdigit()]


def discover_peer(remote_port: int) -> GamePeer:
    """Return the ESTABLISHED IPv4 connection for AION2 on remote_port (13328 in-world, 13700 at login)."""
    pids = aion_process_ids()
    pid_clause = ""
    if pids:
        pid_list = ",".join(str(p) for p in pids)
        pid_clause = f" | Where-Object {{ $_.OwningProcess -in @({pid_list}) }}"
    script = rf"""
$rows = @(Get-NetTCPConnection -State Established -RemotePort {remote_port} -ErrorAction SilentlyContinue{pid_clause})
if ($rows.Count -lt 1) {{
  $rows = @(Get-NetTCPConnection -State Established -RemotePort {remote_port} -ErrorAction SilentlyContinue)
}}
$rows = @($rows | Where-Object {{ $_.RemoteAddress -notmatch '^127\.' }})
if ($rows.Count -lt 1) {{ Write-Error 'No established IPv4 peer'; exit 2 }}
$row = $rows[0]
@{{ local=$row.LocalAddress; lport=$row.LocalPort; remote=$row.RemoteAddress; rport=$row.RemotePort }} |
  ConvertTo-Json -Compress
"""
    payload = json.loads(_powershell(script))
    return GamePeer(
        str(payload["local"]),
        int(payload["lport"]),
        str(payload["remote"]),
        int(payload["rport"]),
    )