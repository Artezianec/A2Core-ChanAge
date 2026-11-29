"""Reusable quest-path following: ground glow strips, minimap markers, swim/run.

Many quests show a glowing trail on the ground and/or a dashed line on the
minimap. This module estimates a left/right steer bias so the bot can keep
moving along that route until an interact prompt, kill marker, or boss fight.
"""
from __future__ import annotations

import logging
from dataclasses import dataclass
from typing import Any

import cv2
import numpy as np

log = logging.getLogger(__name__)


@dataclass
class PathCue:
    found: bool
    steer: float  # -1 left … +1 right (screen space)
    strength: float  # 0..1 how much path signal we saw
    source: str = ""


def _norm_rect(img: np.ndarray, rect: list[float]) -> np.ndarray:
    h, w = img.shape[:2]
    x, y, rw, rh = rect
    x0 = max(0, int(x * w))
    y0 = max(0, int(y * h))
    x1 = min(w, int((x + rw) * w))
    y1 = min(h, int((y + rh) * h))
    if x1 <= x0 or y1 <= y0:
        return img[0:1, 0:1]
    return img[y0:y1, x0:x1]


def _path_color_mask(bgr: np.ndarray, cfg: dict[str, Any]) -> np.ndarray:
    """Quest trails: gold strips, cyan guide lines, orange objective beams."""
    hsv = cv2.cvtColor(bgr, cv2.COLOR_BGR2HSV)
    # Warm gold / yellow-white strips.
    lo1 = tuple(int(v) for v in cfg.get("hsv_lo", [12, 60, 130]))
    hi1 = tuple(int(v) for v in cfg.get("hsv_hi", [45, 255, 255]))
    lo2 = tuple(int(v) for v in cfg.get("hsv_lo2", [8, 30, 190]))
    hi2 = tuple(int(v) for v in cfg.get("hsv_hi2", [50, 255, 255]))
    # Cyan / blue glowing path lines (common in caves).
    lo_c = tuple(int(v) for v in cfg.get("hsv_cyan_lo", [80, 40, 120]))
    hi_c = tuple(int(v) for v in cfg.get("hsv_cyan_hi", [115, 255, 255]))
    # Orange quest pillar / beam.
    lo_o = tuple(int(v) for v in cfg.get("hsv_orange_lo", [5, 90, 130]))
    hi_o = tuple(int(v) for v in cfg.get("hsv_orange_hi", [25, 255, 255]))
    m = cv2.inRange(hsv, lo1, hi1)
    m = cv2.bitwise_or(m, cv2.inRange(hsv, lo2, hi2))
    m = cv2.bitwise_or(m, cv2.inRange(hsv, lo_c, hi_c))
    m = cv2.bitwise_or(m, cv2.inRange(hsv, lo_o, hi_o))
    return m


def _centroid_steer(mask: np.ndarray, min_pixels: int = 80) -> PathCue | None:
    ys, xs = np.where(mask > 0)
    n = int(xs.size)
    if n < min_pixels:
        return None
    h, w = mask.shape[:2]
    cx = float(xs.mean()) / max(1, w)
    # Prefer nearer path (lower half of band) for steering weight.
    near = ys > (h * 0.35)
    if int(near.sum()) >= min_pixels // 2:
        cx = float(xs[near].mean()) / max(1, w)
    steer = (cx - 0.5) * 2.0  # map 0..1 → -1..1
    steer = float(max(-1.0, min(1.0, steer)))
    strength = float(min(1.0, n / max(200.0, w * h * 0.02)))
    return PathCue(True, steer, strength)


def detect_ground_path(full_bgr: np.ndarray, cfg: dict[str, Any]) -> PathCue:
    """Find glowing quest strip on the ground ahead of the character."""
    path_cfg = cfg.get("path_follow", {})
    rect = path_cfg.get("ground_band", [0.12, 0.42, 0.76, 0.40])
    band = _norm_rect(full_bgr, rect)
    if band.size < 100:
        return PathCue(False, 0.0, 0.0, "ground")
    mask = _path_color_mask(band, path_cfg)
    # Soft blur to connect dashed strips.
    mask = cv2.morphologyEx(mask, cv2.MORPH_CLOSE, np.ones((5, 5), np.uint8))
    cue = _centroid_steer(mask, min_pixels=int(path_cfg.get("ground_min_pixels", 60)))
    if cue is None:
        return PathCue(False, 0.0, 0.0, "ground")
    cue.source = "ground"
    return cue


def detect_minimap_path(full_bgr: np.ndarray, cfg: dict[str, Any]) -> PathCue:
    """Steer using gold quest marker / dashed route on the minimap."""
    path_cfg = cfg.get("path_follow", {})
    # Default: top-right circular minimap area.
    rect = path_cfg.get("minimap_band", [0.82, 0.02, 0.16, 0.22])
    mm = _norm_rect(full_bgr, rect)
    if mm.size < 100:
        return PathCue(False, 0.0, 0.0, "minimap")
    mask = _path_color_mask(mm, path_cfg)
    ys, xs = np.where(mask > 0)
    n = int(xs.size)
    if n < int(path_cfg.get("minimap_min_pixels", 25)):
        return PathCue(False, 0.0, 0.0, "minimap")
    h, w = mask.shape[:2]
    # Player is roughly at minimap center; marker offset = desired heading.
    cx = float(xs.mean()) / max(1, w)
    cy = float(ys.mean()) / max(1, h)
    # Screen steer: marker right of center → turn right.
    steer = (cx - 0.5) * 2.0
    # If marker is behind (upper half often = north depending on rotate), still use x.
    steer = float(max(-1.0, min(1.0, steer)))
    strength = float(min(1.0, n / 80.0))
    return PathCue(True, steer, strength, "minimap")


def detect_path(full_bgr: np.ndarray, cfg: dict[str, Any]) -> PathCue:
    """Combine ground + minimap cues (ground preferred when strong)."""
    ground = detect_ground_path(full_bgr, cfg)
    mini = detect_minimap_path(full_bgr, cfg)
    if ground.found and ground.strength >= 0.25:
        return ground
    if mini.found and mini.strength >= 0.2:
        if ground.found:
            # Blend slightly toward ground if both present.
            steer = 0.65 * mini.steer + 0.35 * ground.steer
            return PathCue(True, float(steer), max(mini.strength, ground.strength), "blend")
        return mini
    if ground.found:
        return ground
    return PathCue(False, 0.0, 0.0, "none")


def looks_like_water(full_bgr: np.ndarray, cfg: dict[str, Any]) -> bool:
    """Heuristic: lots of blue/cyan in the lower FOV → swimming / dive zone."""
    path_cfg = cfg.get("path_follow", {})
    rect = path_cfg.get("water_band", [0.20, 0.55, 0.60, 0.30])
    band = _norm_rect(full_bgr, rect)
    if band.size < 100:
        return False
    hsv = cv2.cvtColor(band, cv2.COLOR_BGR2HSV)
    lo = tuple(int(v) for v in path_cfg.get("water_hsv_lo", [85, 40, 60]))
    hi = tuple(int(v) for v in path_cfg.get("water_hsv_hi", [125, 255, 255]))
    mask = cv2.inRange(hsv, lo, hi)
    frac = float(mask.mean()) / 255.0
    return frac >= float(path_cfg.get("water_frac_min", 0.12))
