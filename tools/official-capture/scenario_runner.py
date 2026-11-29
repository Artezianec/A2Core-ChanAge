#!/usr/bin/env python3
"""Run a UI checklist against the focused AION2 client; write scenario markers to the log."""
from __future__ import annotations

import argparse
import json
import random
import sys
import time
from datetime import datetime, timezone
from pathlib import Path

import keyboard
import pydirectinput
import pyautogui
import yaml

PKG = Path(__file__).resolve().parent
sys.path.insert(0, str(PKG))

from lib.i18n import init_language, t  # noqa: E402
from lib.session import append_jsonl, load_session  # noqa: E402

pyautogui.FAILSAFE = False
pydirectinput.PAUSE = 0


def marker(session: Path, kind: str, fields: dict) -> None:
    record = {
        "t": "marker",
        "utc": datetime.now(timezone.utc).isoformat(timespec="milliseconds"),
        "kind": kind,
        "fields": fields,
    }
    append_jsonl(session / "markers.jsonl", record)
    append_jsonl(session / "packets.jsonl", record)


def human_delay(spec: dict) -> None:
    low = float(spec.get("delay_min", 0.4))
    high = float(spec.get("delay_max", 1.2))
    time.sleep(random.uniform(low, high))


def run_step(step: dict) -> None:
    action = step.get("action", "click")
    if action == "key":
        keys = step.get("keys") or [step["key"]]
        for key in keys:
            pydirectinput.press(key)
            human_delay(step)
    elif action == "hotkey":
        pydirectinput.hotkey(*step["keys"])
        human_delay(step)
    elif action == "click":
        x, y = int(step["x"]), int(step["y"])
        button = step.get("button", "left")
        if step.get("move_first", True):
            pyautogui.moveTo(x, y, duration=random.uniform(0.15, 0.35))
        pydirectinput.click(x=x, y=y, button=button)
        human_delay(step)
    elif action == "type":
        pydirectinput.typewrite(step["text"], interval=random.uniform(0.05, 0.12))
        human_delay(step)
    elif action == "wait":
        time.sleep(float(step.get("seconds", 1.0)))
    else:
        raise ValueError(f"unknown action {action}")


def calibrate(scenario_path: Path) -> None:
    print(t("scenario.calibrate_intro"))
    points: dict[str, dict] = {}
    steps = yaml.safe_load(scenario_path.read_text(encoding="utf-8")).get("steps", [])
    for step in steps:
        name = step.get("id") or step.get("name")
        if step.get("action") not in ("click", None):
            continue
        print(f"\n{t('scenario.calibrate_target', name=name)}")
        while True:
            if keyboard.is_pressed("f12"):
                print(t("scenario.aborted"))
                return
            if keyboard.is_pressed("s"):
                print(t("scenario.skipped"))
                break
            if keyboard.is_pressed("enter"):
                x, y = pyautogui.position()
                points[name] = {"x": x, "y": y}
                print(t("scenario.saved_point", x=x, y=y))
                time.sleep(0.3)
                break
            time.sleep(0.05)
    out = scenario_path.with_name("scenario.calibrated.yaml")
    data = yaml.safe_load(scenario_path.read_text(encoding="utf-8"))
    for step in data.get("steps", []):
        key = step.get("id") or step.get("name")
        if key in points:
            step.update(points[key])
    out.write_text(yaml.dump(data, allow_unicode=True, sort_keys=False), encoding="utf-8")
    print(t("scenario.wrote", out=out))


def run_scenario(session: Path, scenario_path: Path) -> int:
    data = yaml.safe_load(scenario_path.read_text(encoding="utf-8"))
    steps = data.get("steps", [])
    marker(session, "scenario_start", {"scenario": scenario_path.name, "steps": len(steps)})
    for index, step in enumerate(steps):
        if keyboard.is_pressed("f12"):
            marker(session, "scenario_abort", {"at_index": index})
            print(t("scenario.step_abort"))
            return 1
        name = step.get("id") or step.get("name") or f"step-{index}"
        print(t("scenario.step_progress", index=index + 1, total=len(steps), name=name), flush=True)
        marker(session, "scenario_step", {"index": index, "id": name})
        run_step(step)
    marker(session, "scenario_complete", {})
    return 0


def wait_for_sniffer(session: Path, timeout: float) -> None:
    ready = session / ".ready"
    deadline = time.monotonic() + timeout
    while time.monotonic() < deadline:
        if ready.is_file():
            return
        time.sleep(0.25)
    print(t("scenario.no_ready"), flush=True)


def main(argv=None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--session", type=Path, help="Session directory (default: newest)")
    parser.add_argument(
        "--scenario",
        type=Path,
        default=PKG / "scenario.example.yaml",
        help="Scenario YAML",
    )
    parser.add_argument("--calibrate", action="store_true", help="Record click coordinates")
    parser.add_argument("--wait-ready", type=float, default=30.0, help="Seconds to wait for sniffer")
    parser.add_argument("--lang", choices=["en", "ru"], help="Console language")
    args = parser.parse_args(argv)
    init_language(cli_lang=args.lang)
    if args.calibrate:
        calibrate(args.scenario)
        return 0
    session = load_session(args.session)
    wait_for_sniffer(session, args.wait_ready)
    print(t("scenario.focus_game"), flush=True)
    time.sleep(5)
    return run_scenario(session, args.scenario)


if __name__ == "__main__":
    raise SystemExit(main())