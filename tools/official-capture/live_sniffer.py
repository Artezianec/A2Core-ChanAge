#!/usr/bin/env python3
"""Live passive sniffer for the official AION2 server (Windows + Npcap/scapy).

Writes tools/official-capture/output/official-capture-*/packets.jsonl as
structured packet lines (t, utc, channel, dir, opcode, length, hex, optional decoded).

Reuses framing/LZ4 decode from tools/capture_timeline.py and optional schema parsing
from tools/packet_schema.py when mappings are available locally.

Client→game (port 13328) stays RC4-opaque on passive capture — see README.
"""
from __future__ import annotations

import argparse
import json
import subprocess
import sys
import threading
import time
from datetime import datetime, timezone
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
PKG = Path(__file__).resolve().parent
sys.path.insert(0, str(PKG))
sys.path.insert(0, str(ROOT / "tools"))

from lib.decode import StreamDecoder, decode_pcap_to_jsonl, load_schema  # noqa: E402
from lib.discover import discover_peer  # noqa: E402
from lib.i18n import init_language, t  # noqa: E402
from lib.session import append_jsonl, local_output_root, new_session  # noqa: E402

import capture_timeline as timeline  # noqa: E402


def sni_from_client_hello(payload: bytes) -> str | None:
    if len(payload) < 5 or payload[0] != 0x16 or len(payload) < 43:
        return None
    session = payload[5:]
    if len(session) < 38:
        return None
    pos = 43
    if pos >= len(session) or session[pos] != 0x00:
        return None
    pos += 1
    if pos + 2 > len(session):
        return None
    host_len = int.from_bytes(session[pos : pos + 2], "big")
    pos += 2
    if pos + host_len > len(session):
        return None
    try:
        return session[pos : pos + host_len].decode("ascii")
    except UnicodeDecodeError:
        return None


class LiveFlow:
    def __init__(self, names: dict, schema, server_port: int):
        self.c2s = StreamDecoder("c2s", server_port, names, schema)
        self.s2c = StreamDecoder("s2c", server_port, names, schema)
        self.packets_log: Path | None = None
        self.https_log: Path | None = None
        self.pcap_packets: list = []
        self.lock = threading.Lock()

    def emit(self, records: list[dict]) -> None:
        if not self.packets_log:
            return
        for record in records:
            append_jsonl(self.packets_log, record)


def run_live(args) -> int:
    from scapy.all import IP, TCP, Raw, sniff, wrpcap

    session_dir = Path(args.session) if args.session else new_session()
    packets_log = session_dir / "packets.jsonl"
    https_log = session_dir / "https-endpoints.jsonl"
    pcap_path = session_dir / "capture.pcapng"
    peer = discover_peer(args.port)
    names = timeline.load_names()
    schema = load_schema()
    flow = LiveFlow(names, schema, args.port)
    flow.packets_log = packets_log
    flow.https_log = https_log

    bpf = f"host {peer.remote_address} and (tcp port {args.port} or tcp port 443)"
    meta = {
        "remote": f"{peer.remote_address}:{peer.remote_port}",
        "local": f"{peer.local_address}:{peer.local_port}",
        "bpf_filter": bpf,
        "port": args.port,
        "decrypt_note": "s2c plaintext; c2s game RC4 opaque without session key",
    }
    append_jsonl(
        session_dir / "markers.jsonl",
        {
            "t": "marker",
            "utc": datetime.now(timezone.utc).isoformat(timespec="milliseconds"),
            "kind": "sniffer_start",
            "fields": meta,
        },
    )
    (session_dir / ".ready").write_text(json.dumps(meta), encoding="utf-8")
    print(t("sniffer.sniffing", remote=meta["remote"], log=packets_log), flush=True)

    stop = threading.Event()

    def handle(pkt):
        with flow.lock:
            flow.pcap_packets.append(pkt)
        if IP not in pkt or TCP not in pkt:
            return
        if stop.is_set():
            return
        payload = bytes(pkt[Raw].load) if Raw in pkt else b""
        ts = float(pkt.time)
        sport = int(pkt[TCP].sport)
        dport = int(pkt[TCP].dport)
        if dport == args.port and sport == peer.local_port:
            flow.emit(flow.c2s.feed(payload, ts))
        elif sport == args.port and dport == peer.local_port:
            flow.emit(flow.s2c.feed(payload, ts))
        elif dport == 443 and payload and flow.https_log:
            host = sni_from_client_hello(payload)
            if host:
                append_jsonl(
                    flow.https_log,
                    {
                        "t": "https",
                        "utc": datetime.fromtimestamp(ts, timezone.utc).isoformat(
                            timespec="milliseconds"
                        ),
                        "sni": host,
                        "dst": pkt[IP].dst,
                    },
                )

    def save_pcap():
        with flow.lock:
            packets = list(flow.pcap_packets)
        if packets:
            wrpcap(str(pcap_path), packets)
            print(t("sniffer.wrote_pcap", path=pcap_path, count=len(packets)), flush=True)

    try:
        if args.duration:
            end = time.monotonic() + args.duration

            def stopper():
                while time.monotonic() < end and not stop.is_set():
                    time.sleep(0.2)
                stop.set()

            threading.Thread(target=stopper, daemon=True).start()
            sniff(filter=bpf, prn=handle, store=0, stop_filter=lambda _: stop.is_set())
        else:
            sniff(filter=bpf, prn=handle, store=0)
    except KeyboardInterrupt:
        pass
    finally:
        stop.set()
        save_pcap()
        append_jsonl(
            session_dir / "markers.jsonl",
            {
                "t": "marker",
                "utc": datetime.now(timezone.utc).isoformat(timespec="milliseconds"),
                "kind": "sniffer_stop",
            },
        )
    return 0


def run_netsh(args) -> int:
    """Fallback: delegate to tools/capture.ps1 then convert to packets.jsonl."""
    session_dir = Path(args.session) if args.session else new_session()
    script = ROOT / "tools" / "capture.ps1"
    duration = args.duration or 1800
    cmd = [
        "powershell.exe",
        "-NoProfile",
        "-ExecutionPolicy",
        "Bypass",
        "-File",
        str(script),
        "-InGame",
        "-DurationSeconds",
        str(duration),
    ]
    print(t("sniffer.netsh_start"), flush=True)
    subprocess.run(cmd, check=True, cwd=str(ROOT))
    capture_dirs = sorted(local_output_root().glob("capture-13328-*"), key=lambda p: p.name)
    if not capture_dirs:
        raise FileNotFoundError("No capture-13328-* directory after netsh run")
    pcap = capture_dirs[-1] / "capture.pcapng"
    markers = session_dir / "markers.jsonl"
    decode_pcap_to_jsonl(pcap, session_dir / "packets.jsonl", port=args.port, markers=markers)
    (session_dir / ".ready").write_text("netsh", encoding="utf-8")
    print(t("sniffer.converted", pcap=pcap, jsonl=session_dir / "packets.jsonl"), flush=True)
    return 0


def main(argv=None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--port", type=int, default=13328, help="Official game TCP port (13328 in-world)")
    parser.add_argument("--session", type=Path, help="Existing session directory")
    parser.add_argument("--duration", type=int, help="Stop after N seconds (default: until Ctrl+C)")
    parser.add_argument(
        "--netsh",
        action="store_true",
        help="Use tools/capture.ps1 netsh trace instead of scapy (no live jsonl)",
    )
    parser.add_argument("--lang", choices=["en", "ru"], help="Console language")
    args = parser.parse_args(argv)
    init_language(cli_lang=args.lang)
    if args.netsh:
        return run_netsh(args)
    try:
        from scapy.all import sniff  # noqa: F401
    except ImportError:
        print(t("sniffer.no_scapy"))
        print(t("sniffer.no_scapy_netsh"))
        return 2
    return run_live(args)


if __name__ == "__main__":
    raise SystemExit(main())