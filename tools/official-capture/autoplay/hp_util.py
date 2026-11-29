"""HP bar fill estimation from calibrated bar colors (pure numpy)."""
from __future__ import annotations

from typing import Any

import numpy as np

try:
    import cv2
except ImportError:
    cv2 = None  # type: ignore


def calibrate_fill_color(bgr_bar: np.ndarray) -> dict[str, Any]:
    """Sample fill color assuming the bar is at full HP when captured."""
    flat = bgr_bar.reshape(-1, 3).astype(np.float32)
    fill = np.median(flat, axis=0)
    dists = np.linalg.norm(flat - fill, axis=1)
    tol = float(np.percentile(dists, 90)) + 8.0
    tol = max(tol, 60.0)
    return {
        "fill_bgr": [int(fill[0]), int(fill[1]), int(fill[2])],
        "tolerance": tol,
    }


def estimate_hp_fraction(bgr_bar: np.ndarray, calibration: dict[str, Any] | None) -> float | None:
    if calibration is None:
        return None
    if bgr_bar.size == 0:
        return None
    fill = np.array(calibration.get("fill_bgr", []), dtype=np.float32)
    if fill.size != 3:
        return None
    tol = float(calibration.get("tolerance", 60.0))
    diff = bgr_bar.astype(np.float32) - fill.reshape(1, 1, 3)
    dist = np.linalg.norm(diff, axis=2)
    mask = dist <= tol
    h, w = mask.shape
    if w < 2:
        return None
    cols_filled = mask.any(axis=0)
    return float(np.count_nonzero(cols_filled)) / float(w)