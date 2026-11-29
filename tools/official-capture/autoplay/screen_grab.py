"""Screen capture (no tkinter)."""
from __future__ import annotations

from pathlib import Path
from typing import Any

import cv2
import mss
import numpy as np

ROOT = Path(__file__).resolve().parent


def virtual_screen_origin() -> tuple[int, int]:
    """Top-left of sct.monitors[0] in absolute desktop coordinates."""
    with mss.mss() as sct:
        mon = sct.monitors[0]
        return int(mon["left"]), int(mon["top"])


def to_absolute_rect(x: int, y: int, w: int, h: int) -> tuple[int, int, int, int]:
    ox, oy = virtual_screen_origin()
    return x + ox, y + oy, w, h


def to_absolute_point(x: int, y: int) -> tuple[int, int]:
    ox, oy = virtual_screen_origin()
    return x + ox, y + oy


def grab_fullscreen_bgr() -> np.ndarray:
    with mss.mss() as sct:
        raw = sct.grab(sct.monitors[0])
        img = np.array(raw)[:, :, :3]
        return cv2.cvtColor(img, cv2.COLOR_BGRA2BGR)


def grab_client_bgr(client_left: int, client_top: int, client_w: int, client_h: int) -> np.ndarray:
    mon = {
        "left": int(client_left),
        "top": int(client_top),
        "width": int(client_w),
        "height": int(client_h),
    }
    with mss.mss() as sct:
        raw = sct.grab(mon)
        img = np.array(raw)[:, :, :3]
        return cv2.cvtColor(img, cv2.COLOR_BGRA2BGR)


def grab_picker_bgr(cfg: dict[str, Any] | None = None) -> tuple[np.ndarray, tuple[int, int]]:
    """Return BGR image for region picker and (client_w, client_h) coordinate space."""
    if cfg:
        try:
            from game_window import find_hwnd_by_config, get_client_rect_screen

            hwnd = find_hwnd_by_config(cfg)
            if hwnd:
                client = get_client_rect_screen(hwnd)
                if client:
                    img = grab_client_bgr(*client.as_tuple())
                    return img, (client.width, client.height)
        except Exception:
            pass
    img = grab_fullscreen_bgr()
    h, w = img.shape[:2]
    return img, (w, h)


def bgr_to_ppm(path: Path, bgr: np.ndarray) -> None:
    rgb = cv2.cvtColor(bgr, cv2.COLOR_BGR2RGB)
    h, w = rgb.shape[:2]
    with path.open("wb") as fh:
        fh.write(f"P6\n{w} {h}\n255\n".encode())
        fh.write(rgb.tobytes())