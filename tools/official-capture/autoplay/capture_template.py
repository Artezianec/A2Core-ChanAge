#!/usr/bin/env python3
"""Capture a template image from a screen region: capture_template.py name x y w h"""
from __future__ import annotations

import argparse
import sys
from pathlib import Path

import cv2
import yaml

ROOT = Path(__file__).resolve().parent
sys.path.insert(0, str(ROOT))

from vision import GameVision  # noqa: E402


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("name", help="Template base name (writes templates/<name>.png)")
    parser.add_argument("x", type=int)
    parser.add_argument("y", type=int)
    parser.add_argument("w", type=int)
    parser.add_argument("h", type=int)
    parser.add_argument("--config", type=Path, default=ROOT / "config.yaml")
    args = parser.parse_args(argv)

    cfg = yaml.safe_load(args.config.read_text(encoding="utf-8"))
    cfg.setdefault("regions", {})[f"_capture_{args.name}"] = [args.x, args.y, args.w, args.h]
    vision = GameVision(cfg, ROOT)
    img = vision.capture_client(f"_capture_{args.name}")
    out = ROOT / cfg["paths"]["templates"] / f"{args.name}.png"
    out.parent.mkdir(parents=True, exist_ok=True)
    if out.exists():
        out = out.with_name(f"{out.stem}_{args.x}_{args.y}{out.suffix}")
    cv2.imwrite(str(out), img)
    print(out)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())