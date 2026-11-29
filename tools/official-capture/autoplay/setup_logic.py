"""Setup wizard steps and completeness checks (no tkinter)."""
from __future__ import annotations

from pathlib import Path
from typing import Any

import cv2
import yaml

from config_util import (
    COORDS_SPACE_KEY,
    update_blacklist_rect,
    update_quest_click,
    update_template_region,
)
from coords_util import COORDS_WINDOW_RELATIVE, pixels_to_normalized, point_pixels_to_normalized
from hp_util import calibrate_fill_color
from screen_grab import grab_picker_bgr

WIZARD_STEPS: list[dict[str, Any]] = [
    {"id": "quest_tracker_row", "kind": "template", "template_key": "quest_tracker_row", "set_quest_click": True, "required": True},
    {"id": "hp_bar", "kind": "hp", "region_key": "hp_bar", "required": True},
    {"id": "combat_target", "kind": "template", "template_key": "combat_target", "required": True},
    {"id": "level_up", "kind": "template", "template_key": "level_up", "required": True},
    {"id": "bl_cash_shop", "kind": "blacklist", "blacklist_name": "cash_shop", "required": True},
    {"id": "bl_chat", "kind": "blacklist", "blacklist_name": "chat_input", "required": True},
    {"id": "bl_paid_res", "kind": "blacklist", "blacklist_name": "paid_resurrection", "required": True},
    {"id": "bl_settings", "kind": "blacklist", "blacklist_name": "settings_gear", "required": True},
    {"id": "dialog_accept", "kind": "template", "template_key": "dialog_accept", "optional": True},
    {"id": "dialog_complete", "kind": "template", "template_key": "dialog_complete", "optional": True},
    {"id": "cutscene_skip", "kind": "template", "template_key": "cutscene_skip", "optional": True},
    {"id": "loading", "kind": "template", "template_key": "loading", "optional": True},
    {"id": "death_free_res", "kind": "template", "template_key": "death_free_res", "optional": True},
]


def step_is_required(step: dict[str, Any]) -> bool:
    return bool(step.get("required")) and not step.get("optional")


def progress_path(base: Path) -> Path:
    return base / "logs" / "setup_wizard_progress.yaml"


def load_progress(path: Path) -> dict[str, Any]:
    if not path.is_file():
        return {"index": 0, "done": [], "skipped": []}
    return yaml.safe_load(path.read_text(encoding="utf-8")) or {"index": 0, "done": [], "skipped": []}


def save_progress(path: Path, data: dict[str, Any]) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(yaml.dump(data, allow_unicode=True, sort_keys=False), encoding="utf-8")


def is_placeholder_rect(rect: list | None) -> bool:
    if not rect or len(rect) < 4:
        return True
    _x, _y, w, h = rect[:4]
    # Normalized placeholders are tiny fractions
    if all(isinstance(v, float) or (isinstance(v, int) and v <= 1) for v in rect[:4]):
        if float(w) <= 0.01 and float(h) <= 0.01:
            return True
    return (float(w) if not isinstance(w, int) else w) <= 2 and (
        float(h) if not isinstance(h, int) else h
    ) <= 2


def step_satisfied(cfg: dict[str, Any], templates_dir: Path, step: dict[str, Any]) -> bool:
    kind = step["kind"]
    if kind == "template" and step.get("optional"):
        return True
    if kind == "template":
        spec = cfg.get("templates", {}).get(step["template_key"], {})
        fname = spec.get("file", "")
        return bool(fname and (templates_dir / fname).is_file())
    if kind == "blacklist":
        name = step["blacklist_name"]
        for entry in cfg.get("blacklist_regions", []):
            if entry.get("name") == name:
                return not is_placeholder_rect(entry.get("rect"))
        return False
    if kind == "hp":
        reg = cfg.get("regions", {}).get(step["region_key"], [])
        cal = cfg.get("combat", {}).get("hp_calibration")
        return not is_placeholder_rect(reg) and bool(cal and cal.get("fill_bgr"))
    return False


def needs_setup_wizard(cfg: dict[str, Any], templates_dir: Path, prog: dict[str, Any]) -> bool:
    done = set(prog.get("done") or [])
    for step in WIZARD_STEPS:
        if not step_is_required(step):
            continue
        sid = step["id"]
        if sid in done:
            continue
        if not step_satisfied(cfg, templates_dir, step):
            return True
    return False


def apply_capture(
    cfg: dict[str, Any],
    base: Path,
    step: dict[str, Any],
    x: int,
    y: int,
    w: int,
    h: int,
) -> Path | None:
    screen, (cw, ch) = grab_picker_bgr(cfg)
    crop = screen[y : y + h, x : x + w]
    nrect = pixels_to_normalized(x, y, w, h, cw, ch)
    cfg[COORDS_SPACE_KEY] = COORDS_WINDOW_RELATIVE
    cfg["capture_client_size"] = [int(cw), int(ch)]
    kind = step["kind"]
    if kind == "template":
        key = step["template_key"]
        spec = cfg["templates"][key]
        fname = spec["file"]
        out = base / cfg["paths"]["templates"] / fname
        out.parent.mkdir(parents=True, exist_ok=True)
        cv2.imwrite(str(out), crop)
        update_template_region(cfg, key, nrect)
        if step.get("set_quest_click"):
            cx, cy = x + w // 2, y + h // 2
            pt = point_pixels_to_normalized(cx, cy, cw, ch)
            update_quest_click(cfg, pt[0], pt[1])
        return out
    if kind == "blacklist":
        update_blacklist_rect(cfg, step["blacklist_name"], nrect)
        return None
    if kind == "hp":
        rk = step["region_key"]
        cfg.setdefault("regions", {})[rk] = nrect
        cfg.setdefault("combat", {})["hp_calibration"] = calibrate_fill_color(crop)
        return None
    return None