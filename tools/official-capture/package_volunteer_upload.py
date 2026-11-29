#!/usr/bin/env python3
"""Build a sanitized zip of a capture session for Discord upload."""
from __future__ import annotations

import argparse
import json
import sys
from datetime import datetime, timezone
from pathlib import Path

PKG = Path(__file__).resolve().parent
sys.path.insert(0, str(PKG))

from lib.i18n import init_language, t  # noqa: E402
from lib.sanitize import build_volunteer_package  # noqa: E402
from lib.session import load_session  # noqa: E402


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--session", type=Path, help="Session directory (default: latest)")
    parser.add_argument(
        "--autoplay-session",
        type=Path,
        help="Autoplay sessions/YYYYMMDD-HHMM folder instead of official-capture session",
    )
    parser.add_argument("--out", type=Path, help="Output .zip path")
    parser.add_argument("--lang", choices=["en", "ru"], help="Console language")
    parser.add_argument("--include-pcap", action="store_true", help="Include raw PCAP (not recommended)")
    parser.add_argument("--include-screenshots", action="store_true", help="Include PNG event shots")
    parser.add_argument("--no-mask-names", action="store_true", help="Do not mask long hex tokens")
    parser.add_argument(
        "--character-name",
        action="append",
        default=[],
        help="Extra character/account name to mask (repeatable)",
    )
    args = parser.parse_args(argv)

    init_language(cli_lang=args.lang)
    if args.autoplay_session:
        session = Path(args.autoplay_session)
    elif args.session:
        session = load_session(args.session)
    else:
        session = load_session()

    stamp = datetime.now(timezone.utc).strftime("%Y%m%d-%H%M%S")
    out = args.out or (session.parent / f"volunteer-upload-{stamp}.zip")
    if out.suffix.lower() != ".zip":
        out = out.with_suffix(".zip")

    manifest = build_volunteer_package(
        session,
        out,
        include_pcap=args.include_pcap,
        include_screenshots=args.include_screenshots,
        mask_character_names=not args.no_mask_names,
        extra_character_names=args.character_name,
    )
    sidecar = out.with_suffix(".manifest.json")
    sidecar.write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8")
    print(t("package.done", path=str(out)))
    print(t("package.sanitized_note"))
    print(f"Manifest: {sidecar}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())