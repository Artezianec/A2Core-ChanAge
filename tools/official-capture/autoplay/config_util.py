"""Config load/save and template status (GUI + tests)."""
from __future__ import annotations

import logging
from pathlib import Path
from typing import Any

import yaml

from coords_util import COORDS_WINDOW_RELATIVE, migrate_absolute_config_to_window_relative

log = logging.getLogger(__name__)

COORDS_SPACE_KEY = "coords_space"
COORDS_ABSOLUTE = "absolute"


def _shift_rect(rect: list[int], ox: int, oy: int) -> list[int]:
    if len(rect) < 4:
        return rect
    x, y, w, h = rect[:4]
    return [int(x) + ox, int(y) + oy, int(w), int(h)]


def migrate_coords_to_absolute(cfg: dict[str, Any]) -> bool:
    """One-time shift of regions/clicks from virtual-screen-relative to desktop-absolute."""
    if cfg.get(COORDS_SPACE_KEY) in (COORDS_ABSOLUTE, COORDS_WINDOW_RELATIVE):
        return False
    try:
        from screen_grab import virtual_screen_origin

        ox, oy = virtual_screen_origin()
    except Exception as exc:
        log.warning("coords migration skipped (could not read monitor origin): %s", exc)
        cfg[COORDS_SPACE_KEY] = COORDS_ABSOLUTE
        return False
    if ox != 0 or oy != 0:
        for key, rect in (cfg.get("regions") or {}).items():
            if isinstance(rect, list) and len(rect) >= 4:
                cfg["regions"][key] = _shift_rect(rect, ox, oy)
        for entry in cfg.get("blacklist_regions") or []:
            rect = entry.get("rect")
            if isinstance(rect, list) and len(rect) >= 4:
                entry["rect"] = _shift_rect(rect, ox, oy)
        quests = cfg.setdefault("quests", {})
        click = quests.get("tracker_click")
        if isinstance(click, list) and len(click) >= 2:
            quests["tracker_click"] = [int(click[0]) + ox, int(click[1]) + oy]
        log.info(
            "migrated config coordinates virtual-relative -> absolute (offset +%s,+%s)",
            ox,
            oy,
        )
    else:
        log.info("coords_space missing; marked absolute (origin 0,0 — no shift applied)")
    cfg[COORDS_SPACE_KEY] = COORDS_ABSOLUTE
    return True


def _maybe_migrate_to_window_relative(cfg: dict[str, Any]) -> bool:
    if cfg.get(COORDS_SPACE_KEY) == COORDS_WINDOW_RELATIVE:
        return False
    if cfg.get(COORDS_SPACE_KEY) != COORDS_ABSOLUTE:
        return False
    try:
        from game_window import find_hwnd_by_config, get_client_rect_screen

        hwnd = find_hwnd_by_config(cfg)
        if hwnd is None:
            log.warning(
                "coords_space is absolute but game window not found; "
                "keeping absolute coordinates until window is bound"
            )
            return False
        client = get_client_rect_screen(hwnd)
        if client is None:
            log.warning("game window found but client rect unavailable; keeping absolute coords")
            return False
        return migrate_absolute_config_to_window_relative(cfg, *client.as_tuple())
    except Exception as exc:
        log.warning("window-relative migration skipped: %s", exc)
        return False


def load_config(path: Path, migrate_window_relative: bool = True) -> dict[str, Any]:
    cfg = yaml.safe_load(path.read_text(encoding="utf-8"))
    migrate_coords_to_absolute(cfg)
    if migrate_window_relative:
        _maybe_migrate_to_window_relative(cfg)
    return cfg


def save_config(path: Path, cfg: dict[str, Any]) -> None:
    if cfg.get(COORDS_SPACE_KEY) != COORDS_ABSOLUTE:
        cfg.setdefault(COORDS_SPACE_KEY, COORDS_WINDOW_RELATIVE)
    path.write_text(yaml.dump(cfg, allow_unicode=True, sort_keys=False), encoding="utf-8")


def normalize_hotkey(value: str | list | tuple) -> str:
    """keyboard.add_hotkey expects a string like 'ctrl+f12', not a YAML list."""
    if isinstance(value, (list, tuple)):
        return "+".join(str(k).strip() for k in value if str(k).strip())
    return str(value)


def parse_hotkey_keys(value: str | list | tuple | None) -> tuple[str, ...]:
    if not value:
        return ()
    if isinstance(value, (list, tuple)):
        return tuple(str(k).strip().lower() for k in value if str(k).strip())
    return tuple(str(k).strip().lower() for k in str(value).split("+") if str(k).strip())


def template_status(cfg: dict[str, Any], templates_dir: Path) -> list[dict[str, Any]]:
    rows: list[dict[str, Any]] = []
    for key, spec in (cfg.get("templates") or {}).items():
        fname = spec.get("file", "")
        present = bool(fname and (templates_dir / fname).is_file())
        rows.append(
            {
                "key": key,
                "file": fname,
                "region": spec.get("region"),
                "present": present,
            }
        )
    return rows


def update_template_region(cfg: dict[str, Any], template_key: str, rect: list[float]) -> bool:
    spec = (cfg.get("templates") or {}).get(template_key)
    if not spec:
        return False
    region_key = spec.get("region")
    if not region_key:
        return False
    cfg.setdefault("regions", {})[region_key] = [float(v) for v in rect[:4]]
    return True


def update_blacklist_rect(cfg: dict[str, Any], name: str, rect: list[float]) -> bool:
    for entry in cfg.get("blacklist_regions") or []:
        if entry.get("name") == name:
            entry["rect"] = [float(v) for v in rect[:4]]
            return True
    return False


def update_quest_click(cfg: dict[str, Any], x: float, y: float) -> None:
    cfg.setdefault("quests", {})["tracker_click"] = [float(x), float(y)]


def tail_lines(path: Path, limit: int = 12) -> list[str]:
    if not path.is_file():
        return []
    lines = path.read_text(encoding="utf-8", errors="replace").splitlines()
    return lines[-limit:]


def count_ring_files(raw_dir: Path) -> int:
    if not raw_dir.is_dir():
        return 0
    return len(list(raw_dir.glob("ring_*.pcapng")))


def count_packet_jsonl_lines(session_dir: Path | None) -> int:
    if session_dir is None or not session_dir.is_dir():
        return 0
    total = 0
    for path in session_dir.rglob("packets.jsonl"):
        try:
            total += sum(1 for ln in path.read_text(encoding="utf-8").splitlines() if ln.strip())
        except OSError:
            pass
    return total