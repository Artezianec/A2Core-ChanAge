#!/usr/bin/env python3
"""Convert capture.pcapng to playtest-style packets.jsonl (offline)."""
from __future__ import annotations

import argparse
import sys
from pathlib import Path

PKG = Path(__file__).resolve().parent
sys.path.insert(0, str(PKG))

from lib.decode import decode_pcap_to_jsonl  # noqa: E402
from lib.session import new_session  # noqa: E402


def main(argv=None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("pcap", type=Path)
    parser.add_argument("--port", type=int, default=13328)
    parser.add_argument("--out", type=Path, help="Session directory (default: new official-capture-*)")
    parser.add_argument("--markers", type=Path, help="markers.jsonl to append")
    args = parser.parse_args(argv)
    session = args.out or new_session()
    result = decode_pcap_to_jsonl(
        args.pcap,
        session / "packets.jsonl",
        port=args.port,
        markers=args.markers,
    )
    print(result)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())