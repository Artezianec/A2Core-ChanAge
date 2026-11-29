"""Heuristic screen-state signals (HUD, letterbox, death, loading)."""
from __future__ import annotations

import logging
from dataclasses import dataclass
from pathlib import Path
from typing import Any

import numpy as np

from dialog_util import dialog_keys_on_disk
from hp_util import estimate_hp_fraction

log = logging.getLogger(__name__)


@dataclass
class ScreenSignals:
    hp_fraction: float | None = None
    hp_low_duration_sec: float = 0.0
    hud_present: bool = False
    stable_sec: float = 0.0
    questing_flow: bool = False
    hud_absent_streak: int = 0
    combat_hud_visible: bool = False
    quest_row_visible: bool = False


def _template_if_present(vision, cfg: dict, templates_dir: Path, key: str) -> bool:
    spec = (cfg.get("templates") or {}).get(key)
    if not spec:
        return False
    fname = spec.get("file", "")
    if not fname or not (templates_dir / fname).is_file():
        return False
    return vision.match_template(key).found


def hud_present(vision, cfg: dict[str, Any], templates_dir: Path) -> bool:
    if _template_if_present(vision, cfg, templates_dir, "quest_tracker_row"):
        return True
    cal = (cfg.get("combat") or {}).get("hp_calibration")
    if not cal:
        return False
    try:
        bar = vision.capture_client("hp_bar")
    except Exception:
        return False
    return estimate_hp_fraction(bar, cal) is not None


def letterbox_detected(bgr: np.ndarray, bar_frac: float = 0.1, dark_thresh: float = 28.0) -> bool:
    if bgr.size == 0:
        return False
    h, _w = bgr.shape[:2]
    band = max(4, int(h * bar_frac))
    top_mean = float(bgr[:band, :, :].mean())
    bot_mean = float(bgr[-band:, :, :].mean())
    mid_mean = float(bgr[band : h - band, :, :].mean())
    return top_mean < dark_thresh and bot_mean < dark_thresh and mid_mean > dark_thresh + 15


def death_hp_low_sec(cfg: dict[str, Any]) -> float:
    return float((cfg.get("quests") or {}).get("death_hp_low_sec", 3.0))


def death_hp_fraction_max(cfg: dict[str, Any]) -> float:
    return float((cfg.get("quests") or {}).get("death_hp_fraction_max", 0.05))


def is_death(signals: ScreenSignals, cfg: dict[str, Any]) -> bool:
    if signals.hp_fraction is None:
        return False
    return (
        signals.hp_fraction <= death_hp_fraction_max(cfg)
        and signals.hp_low_duration_sec >= death_hp_low_sec(cfg)
    )


def loading_hud_absent_sec(cfg: dict[str, Any]) -> float:
    return float((cfg.get("quests") or {}).get("loading_hud_absent_sec", 1.5))


def _gameplay_hud_blocks_loading(signals: ScreenSignals, cfg: dict[str, Any]) -> bool:
    if signals.hud_present:
        return True
    if signals.quest_row_visible or signals.combat_hud_visible:
        return True
    hp = signals.hp_fraction
    if hp is not None and hp > death_hp_fraction_max(cfg):
        return True
    return False


def is_loading(
    vision,
    cfg: dict[str, Any],
    templates_dir: Path,
    signals: ScreenSignals,
) -> bool:
    if _gameplay_hud_blocks_loading(signals, cfg):
        log.info("loading: no (gameplay HUD or valid HP)")
        return False
    if _template_if_present(vision, cfg, templates_dir, "loading"):
        log.info("loading: yes (loading template)")
        return True
    if is_death(signals, cfg):
        log.info("loading: no (death signals)")
        return False
    if signals.stable_sec >= loading_hud_absent_sec(cfg):
        log.info("loading: yes (HUD absent %.1fs)", signals.stable_sec)
        return True
    log.info("loading: no (HUD absent only %.1fs)", signals.stable_sec)
    return False


def cutscene_hud_absent_checks(cfg: dict[str, Any]) -> int:
    return int((cfg.get("quests") or {}).get("cutscene_hud_absent_checks", 4))


def is_cutscene(
    vision,
    cfg: dict[str, Any],
    templates_dir: Path,
    signals: ScreenSignals,
    fullscreen_bgr: np.ndarray | None,
) -> bool:
    if signals.hud_present or signals.quest_row_visible or signals.combat_hud_visible:
        log.info("cutscene: no (HUD templates visible)")
        return False
    hp = signals.hp_fraction
    if hp is not None and hp > death_hp_fraction_max(cfg):
        log.info("cutscene: no (HP fraction %.2f looks alive)", hp)
        return False
    min_streak = cutscene_hud_absent_checks(cfg)
    if signals.hud_absent_streak < min_streak:
        log.info(
            "cutscene: no (HUD absent streak %s < %s)",
            signals.hud_absent_streak,
            min_streak,
        )
        return False
    if _template_if_present(vision, cfg, templates_dir, "cutscene_skip"):
        log.info("cutscene: yes (skip control template)")
        return True
    if fullscreen_bgr is not None and letterbox_detected(fullscreen_bgr):
        log.info("cutscene: yes (letterbox)")
        return True
    log.info("cutscene: no (no letterbox/skip template despite HUD absent)")
    return False


def optional_template_keys(cfg: dict) -> set[str]:
    return {
        "loading",
        "cutscene_skip",
        "death_free_res",
        "dialog_accept",
        "dialog_complete",
        "dialog_window",
    }