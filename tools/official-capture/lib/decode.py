"""Decode AION2 TCP streams into playtest-style JSONL packet records."""
from __future__ import annotations

import json
import sys
from datetime import datetime, timezone
from pathlib import Path

ROOT = Path(__file__).resolve().parents[3]
TOOLS = ROOT / "tools"
if str(TOOLS) not in sys.path:
    sys.path.insert(0, str(TOOLS))

import capture_timeline as timeline  # noqa: E402
from aion_protocol import Incomplete, varuint  # noqa: E402

GAME_PORT = 13328
LOGIN_PORTS = {13700, 3700}
CIPHERED_C2S_PORTS = {13328}

try:
    from packet_schema import DEFAULT_USMAP, PacketSchema, WireError  # noqa: E402
    from opcode_lookup import load_ledger, width_overrides  # noqa: E402
except ImportError:
    from tools.packet_schema import DEFAULT_USMAP, PacketSchema, WireError  # noqa: E402
    from tools.opcode_lookup import load_ledger, width_overrides  # noqa: E402


class StreamDecoder:
    """Incremental decode of one TCP direction."""

    def __init__(self, direction: str, server_port: int, names: dict, schema: PacketSchema | None):
        self.direction = direction
        self.server_port = server_port
        self.names = names
        self.schema = schema
        self.buffer = bytearray()
        self.ciphered_c2s = direction == "c2s" and server_port in CIPHERED_C2S_PORTS
        self.channel = "login" if server_port in LOGIN_PORTS else "game"
        self.ms_base: float | None = None

    def feed(self, data: bytes, timestamp: float) -> list[dict]:
        if not data:
            return []
        self.buffer.extend(data)
        if self.ms_base is None:
            self.ms_base = timestamp
        records: list[dict] = []
        if self.ciphered_c2s:
            records.extend(self._drain_opaque(timestamp))
        else:
            records.extend(self._drain_plain(timestamp))
        return records

    def _drain_opaque(self, timestamp: float) -> list[dict]:
        records: list[dict] = []
        offset = 0
        data = bytes(self.buffer)
        while offset < len(data):
            start = offset
            try:
                logical, body_start = varuint(data, offset)
            except Incomplete:
                break
            if logical < 6 or logical > 16 * 1024 * 1024:
                self.buffer.clear()
                raise ValueError(f"ciphered frame length {logical} at {offset}")
            end = body_start + logical - 4
            if end > len(data):
                break
            wire = data[start:end]
            records.append(self._packet_line(timestamp, wire, opaque=True))
            offset = end
        del self.buffer[:offset]
        return records

    def _drain_plain(self, timestamp: float) -> list[dict]:
        records: list[dict] = []
        offset = 0
        data = bytes(self.buffer)
        while offset < len(data):
            try:
                logical, body_start = varuint(data, offset)
            except Incomplete:
                break
            if logical < 6 or logical > 16 * 1024 * 1024:
                self.buffer.clear()
                raise ValueError(f"frame length {logical} at {offset}")
            end = body_start + logical - 4
            if end > len(data):
                break
            body = data[body_start:end]
            offset = end
            for message in timeline.expand(body):
                records.append(self._packet_line(timestamp, message, opaque=False))
        del self.buffer[:offset]
        return records

    def _packet_line(self, timestamp: float, body: bytes, opaque: bool) -> dict:
        ms = int((timestamp - (self.ms_base or timestamp)) * 1000)
        utc = datetime.fromtimestamp(timestamp, timezone.utc).isoformat(timespec="milliseconds")
        outbound = self.direction == "c2s"
        if opaque:
            return {
                "t": "packet",
                "utc": utc,
                "ms": ms,
                "channel": self.channel,
                "dir": "out" if outbound else "in",
                "opcode": "opaque-ciphered",
                "note": "Client→game RC4; passive capture cannot decrypt without session key (see README).",
                "length": len(body),
                "hex": body[:256].hex(),
                "hexTruncated": len(body) > 256,
                "ciphered": True,
            }
        opcode = int.from_bytes(body[:2], "little")
        name = self.names.get(opcode, "")
        label = f"0x{opcode:04x}" + (f" {name}" if name else "")
        line: dict = {
            "t": "packet",
            "utc": utc,
            "ms": ms,
            "channel": self.channel,
            "dir": "out" if outbound else "in",
            "opcode": label,
            "length": len(body),
            "hex": body[:256].hex(),
            "hexTruncated": len(body) > 256,
        }
        if self.schema is not None:
            struct = self.schema.struct_for_opcode(self.channel, opcode)
            if struct and len(body) > 2:
                try:
                    parsed, consumed = self.schema.parse_body(struct, body, 2)
                    if consumed == len(body):
                        line["decoded"] = _json_safe(parsed)
                    else:
                        line["decodeError"] = f"trailing {len(body) - consumed} bytes"
                except (WireError, ValueError) as exc:
                    line["decodeError"] = str(exc)
        return line


def _json_safe(value):
    if isinstance(value, dict):
        return {k: _json_safe(v) for k, v in value.items()}
    if isinstance(value, (list, tuple)):
        return [_json_safe(v) for v in value]
    if isinstance(value, bytes):
        return value.hex()
    return value


def load_schema() -> PacketSchema | None:
    if not DEFAULT_USMAP.exists():
        return None
    ledger = load_ledger()
    return PacketSchema(DEFAULT_USMAP, width_overrides(ledger))


def timeline_record_to_packet(record: dict, port: int, names: dict, schema: PacketSchema | None, ms: int) -> dict:
    direction = record["dir"]
    outbound = direction == "c2s"
    channel = "login" if port in LOGIN_PORTS else "game"
    utc = record["t"]
    if record.get("opaque"):
        body_hex = record.get("body", "")
        body = bytes.fromhex(body_hex) if body_hex else b""
        return {
            "t": "packet",
            "utc": utc,
            "ms": ms,
            "channel": channel,
            "dir": "out" if outbound else "in",
            "opcode": "opaque-ciphered",
            "note": "Client→game RC4; passive capture cannot decrypt without session key (see README).",
            "length": record.get("len", len(body)),
            "hex": body[:256].hex(),
            "hexTruncated": len(body) > 256,
            "ciphered": True,
        }
    body_hex = record.get("body")
    if not body_hex and record.get("file"):
        raise ValueError("large body offline conversion must use timeline directory")
    body = bytes.fromhex(body_hex)
    opcode = int.from_bytes(body[:2], "little")
    name = names.get(opcode, "") or record.get("name", "")
    label = f"0x{opcode:04x}" + (f" {name}" if name else "")
    line: dict = {
        "t": "packet",
        "utc": utc,
        "ms": ms,
        "channel": channel,
        "dir": "out" if outbound else "in",
        "opcode": label,
        "length": len(body),
        "hex": body[:256].hex(),
        "hexTruncated": len(body) > 256,
    }
    if schema is not None:
        struct = schema.struct_for_opcode(channel, opcode)
        if struct and len(body) > 2:
            try:
                parsed, consumed = schema.parse_body(struct, body, 2)
                if consumed == len(body):
                    line["decoded"] = _json_safe(parsed)
                else:
                    line["decodeError"] = f"trailing {len(body) - consumed} bytes"
            except (WireError, ValueError) as exc:
                line["decodeError"] = str(exc)
    return line


def decode_pcap_to_jsonl(
    pcap: Path,
    out_packets: Path,
    port: int = GAME_PORT,
    markers: Path | None = None,
) -> dict:
    """Offline: reuse tools/capture_timeline.py then emit playtest-style packets.jsonl."""
    names = timeline.load_names()
    schema = load_schema()
    summary, timeline_dir = timeline.decode(pcap, port=port, body_hex=4096)
    count = 0
    first_ms = 0
    with out_packets.open("w", encoding="utf-8") as sink:
        for line in (timeline_dir / "timeline.jsonl").open(encoding="utf-8"):
            record = json.loads(line)
            if count == 0:
                first_ms = record.get("ms", 0)
            rel_ms = record.get("ms", 0) - first_ms
            if record.get("opaque") and "body" not in record and record.get("file"):
                body = (timeline_dir / record["file"]).read_bytes()
                record = {**record, "body": body.hex()}
            try:
                pkt = timeline_record_to_packet(record, port, names, schema, rel_ms)
            except ValueError:
                continue
            sink.write(json.dumps(pkt, separators=(",", ":")) + "\n")
            count += 1
    if markers and markers.is_file():
        with markers.open(encoding="utf-8") as src, out_packets.open("a", encoding="utf-8") as sink:
            for line in src:
                sink.write(line if line.endswith("\n") else line + "\n")
    return {"messages": count, "timeline_dir": str(timeline_dir), "summary": summary}