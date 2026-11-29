"""Strip or mask private data before volunteers upload captures."""
from __future__ import annotations

import json
import re
import shutil
from pathlib import Path
from typing import Any

_RE_EMAIL = re.compile(r"[a-zA-Z0-9._%+-]+@[a-zA-Z0-9.-]+\.[a-zA-Z]{2,}")
_RE_IPV4 = re.compile(r"\b(?:\d{1,3}\.){3}\d{1,3}\b")
_RE_WIN_USER = re.compile(r"(?i)[A-Z]:\\Users\\[^\\]+")
_RE_MACHINE = re.compile(r"(?i)\\Device\\NPF_\{[0-9A-F-]+\}")
_RE_UUID = re.compile(
    r"\b[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\b", re.I
)
_RE_HEX_TOKEN = re.compile(r"\b[A-Fa-f0-9]{32,}\b")
_VOLUNTEER_SKIP_NAMES = frozenset(
    {
        "research_timeline.jsonl",
        "research_summary.json",
        "bot.log",
    }
)
_MASK_IP = "0.0.0.0"
_MASK_PATH = "<redacted-path>"
_MASK_TOKEN = "<redacted>"
_MASK_NAME = "<character>"


def _mask_text(text: str, mask_names: bool, extra_names: list[str]) -> str:
    out = text
    out = _RE_EMAIL.sub("<redacted-email>", out)
    out = _RE_WIN_USER.sub(_MASK_PATH, out)
    out = _RE_MACHINE.sub("<redacted-nic>", out)
    out = _RE_UUID.sub("<redacted-id>", out)
    for name in extra_names:
        if name and len(name) >= 2:
            out = re.sub(re.escape(name), _MASK_NAME, out, flags=re.IGNORECASE)
    if mask_names:
        out = _RE_HEX_TOKEN.sub(_MASK_TOKEN, out)
    return _RE_IPV4.sub(_MASK_IP, out)


def _sanitize_json_value(value: Any, mask_names: bool, extra_names: list[str]) -> Any:
    if isinstance(value, str):
        return _mask_text(value, mask_names, extra_names)
    if isinstance(value, dict):
        drop_keys = {"workspace", "local", "machine", "hostname"}
        redact_keys = {"remote", "dst", "src", "account", "login", "ticket", "token", "session_key"}
        out: dict[str, Any] = {}
        for k, v in value.items():
            if k in drop_keys:
                continue
            if k in redact_keys and isinstance(v, str):
                out[k] = _MASK_TOKEN if v else v
            else:
                out[k] = _sanitize_json_value(v, mask_names, extra_names)
        return out
    if isinstance(value, list):
        return [_sanitize_json_value(v, mask_names, extra_names) for v in value]
    return value


def sanitize_jsonl(src: Path, dest: Path, mask_names: bool, extra_names: list[str]) -> int:
    count = 0
    with src.open(encoding="utf-8") as fin, dest.open("w", encoding="utf-8") as fout:
        for line in fin:
            line = line.strip()
            if not line:
                continue
            try:
                obj = json.loads(line)
            except json.JSONDecodeError:
                fout.write(_mask_text(line, mask_names, extra_names) + "\n")
                count += 1
                continue
            clean = _sanitize_json_value(obj, mask_names, extra_names)
            fout.write(json.dumps(clean, separators=(",", ":")) + "\n")
            count += 1
    return count


def sanitize_text_file(src: Path, dest: Path, mask_names: bool, extra_names: list[str]) -> None:
    text = src.read_text(encoding="utf-8", errors="replace")
    dest.write_text(_mask_text(text, mask_names, extra_names), encoding="utf-8")


def build_volunteer_package(
    session_dir: Path,
    out_zip: Path,
    *,
    include_pcap: bool = False,
    include_screenshots: bool = False,
    mask_character_names: bool = True,
    extra_character_names: list[str] | None = None,
) -> dict[str, Any]:
    """Copy session to a temp tree, sanitize, zip. Returns manifest summary."""
    if not session_dir.is_dir():
        raise FileNotFoundError(session_dir)
    extra = list(extra_character_names or [])
    staging = out_zip.with_suffix("")
    if staging.exists():
        shutil.rmtree(staging)
    staging.mkdir(parents=True)

    manifest: dict[str, Any] = {
        "source": session_dir.name,
        "sanitized": True,
        "included_pcap": include_pcap,
        "included_screenshots": include_screenshots,
        "mask_character_names": mask_character_names,
        "files": [],
        "warnings": [],
    }

    if not include_pcap:
        manifest["warnings"].append(
            "Raw PCAP files are omitted by default (they contain IPs and TLS payloads). "
            "Only sanitized JSONL is included."
        )
    if include_screenshots:
        manifest["warnings"].append(
            "Screenshots may still show your character name on screen; crop or exclude if needed."
        )
    else:
        manifest["warnings"].append(
            "Event screenshots excluded. Gameplay screen recordings are not collected by this tool."
        )

    manifest["warnings"].append(
        "Client→server game packets (port 13328) stay RC4-encrypted in PCAP; "
        "passive capture cannot recover session keys — hex may still identify your session timing."
    )
    manifest["warnings"].append(
        "Internal session timeline logs (research_timeline.jsonl) are excluded from volunteer uploads."
    )

    for path in sorted(session_dir.rglob("*")):
        if not path.is_file():
            continue
        rel = path.relative_to(session_dir)
        name = rel.as_posix()
        if path.name in _VOLUNTEER_SKIP_NAMES:
            continue
        if name.endswith(".pcapng") and not include_pcap:
            continue
        if name.endswith(".png") and not include_screenshots:
            continue
        if name.startswith("raw/") and not include_pcap:
            continue
        dest = staging / rel
        dest.parent.mkdir(parents=True, exist_ok=True)
        if path.suffix == ".jsonl":
            sanitize_jsonl(path, dest, mask_character_names, extra)
        elif path.suffix in (".json",):
            text = path.read_text(encoding="utf-8")
            try:
                obj = json.loads(text)
                clean = _sanitize_json_value(obj, mask_character_names, extra)
                dest.write_text(json.dumps(clean, indent=2) + "\n", encoding="utf-8")
            except json.JSONDecodeError:
                sanitize_text_file(path, dest, mask_character_names, extra)
        elif path.suffix in (".log", ".txt", ".yaml", ".yml"):
            sanitize_text_file(path, dest, mask_character_names, extra)
        else:
            shutil.copy2(path, dest)
        manifest["files"].append(name)

    (staging / "SANITIZE_README.txt").write_text(
        "\n".join(
            [
                "This archive was sanitized for volunteer upload.",
                "Masked: emails, Windows user paths, NIC GUIDs, IPv4 addresses, long hex tokens.",
                "Removed from session.json: workspace path, local host metadata.",
                "",
                "May still contain:",
                "- Server hostname in TLS SNI (public NCSoft endpoints)",
                "- Opcode names and server→client decoded fields (game protocol research)",
                "- Your quest step labels if typed into scenario markers",
                "",
                "Warnings:",
                *[f"- {w}" for w in manifest["warnings"]],
            ]
        ),
        encoding="utf-8",
    )
    manifest["files"].append("SANITIZE_README.txt")

    if out_zip.exists():
        out_zip.unlink()
    shutil.make_archive(str(out_zip.with_suffix("")), "zip", staging)
    shutil.rmtree(staging)
    return manifest