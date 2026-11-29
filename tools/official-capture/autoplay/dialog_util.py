"""Dialog detection helpers (F-key interaction; templates optional)."""
from __future__ import annotations

from pathlib import Path
from typing import Any

DIALOG_TEMPLATE_KEYS = (
    "confirm_f",
    "confirm_modal",
    "dialog_window",
    "dialog_accept",
    "dialog_complete",
    "dialog_f_prompt",
    "dialog_advance",
)


def dialog_keys_on_disk(cfg: dict[str, Any], templates_dir: Path) -> list[str]:
    keys: list[str] = []
    for key in DIALOG_TEMPLATE_KEYS:
        spec = (cfg.get("templates") or {}).get(key)
        if not spec:
            continue
        fname = spec.get("file", "")
        if fname and (templates_dir / fname).is_file():
            keys.append(key)
    return keys


def dialog_key_from_config(cfg: dict[str, Any]) -> str:
    quests = cfg.get("quests") or {}
    return str(quests.get("dialog_key", quests.get("dialog_accept_key", "f")))


def dialog_repeat_sec(cfg: dict[str, Any]) -> float:
    return float((cfg.get("quests") or {}).get("dialog_repeat_sec", 0.35))


def dialog_fallback_stable_sec(cfg: dict[str, Any]) -> float:
    return float((cfg.get("quests") or {}).get("dialog_fallback_stable_sec", 0))


def should_dialog_fallback(questing: bool, stable_sec: float, cfg: dict[str, Any]) -> bool:
    if not questing:
        return False
    threshold = dialog_fallback_stable_sec(cfg)
    if threshold <= 0:
        return False
    return stable_sec >= threshold
