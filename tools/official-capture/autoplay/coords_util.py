"""Window-client-relative normalized coordinates (0..1 fractions)."""
from __future__ import annotations

import logging
from typing import Any

log = logging.getLogger(__name__)

COORDS_WINDOW_RELATIVE = "window_relative"

# Legacy constant kept for migration/tests
COORDS_ABSOLUTE = "absolute"


def is_normalized_rect(rect: list | None) -> bool:
    if not rect or len(rect) < 4:
        return False
    return all(0 <= float(v) <= 1.5 for v in rect[:4])


def pixels_to_normalized(
    x: float, y: float, w: float, h: float, client_w: int, client_h: int
) -> list[float]:
    if client_w <= 0 or client_h <= 0:
        return [float(x), float(y), float(w), float(h)]
    return [
        round(x / client_w, 6),
        round(y / client_h, 6),
        round(w / client_w, 6),
        round(h / client_h, 6),
    ]


def point_pixels_to_normalized(x: float, y: float, client_w: int, client_h: int) -> list[float]:
    if client_w <= 0 or client_h <= 0:
        return [float(x), float(y)]
    return [round(x / client_w, 6), round(y / client_h, 6)]


def normalized_rect_to_pixels(
    rect: list[float], client_w: int, client_h: int
) -> tuple[int, int, int, int]:
    fx, fy, fw, fh = (float(rect[i]) for i in range(4))
    return (
        int(round(fx * client_w)),
        int(round(fy * client_h)),
        max(1, int(round(fw * client_w))),
        max(1, int(round(fh * client_h))),
    )


def normalized_point_to_pixels(
    pt: list[float], client_w: int, client_h: int
) -> tuple[int, int]:
    return (
        int(round(float(pt[0]) * client_w)),
        int(round(float(pt[1]) * client_h)),
    )


def absolute_rect_to_normalized(
    rect: list[int],
    client_left: int,
    client_top: int,
    client_w: int,
    client_h: int,
) -> list[float]:
    x, y, w, h = (int(rect[i]) for i in range(4))
    return pixels_to_normalized(x - client_left, y - client_top, w, h, client_w, client_h)


def absolute_point_to_normalized(
    pt: list[int], client_left: int, client_top: int, client_w: int, client_h: int
) -> list[float]:
    return point_pixels_to_normalized(
        int(pt[0]) - client_left, int(pt[1]) - client_top, client_w, client_h
    )


def rect_to_screen_mss(
    rect: list[float],
    client_left: int,
    client_top: int,
    client_w: int,
    client_h: int,
) -> dict[str, int]:
    """Normalized window-relative rect -> MSS monitor dict in desktop coords."""
    x, y, w, h = normalized_rect_to_pixels(rect, client_w, client_h)
    return {
        "left": client_left + x,
        "top": client_top + y,
        "width": w,
        "height": h,
    }


def point_to_screen_absolute(
    pt: list[float],
    client_left: int,
    client_top: int,
    client_w: int,
    client_h: int,
) -> tuple[int, int]:
    x, y = normalized_point_to_pixels(pt, client_w, client_h)
    return client_left + x, client_top + y


def migrate_absolute_config_to_window_relative(
    cfg: dict[str, Any],
    client_left: int,
    client_top: int,
    client_w: int,
    client_h: int,
) -> bool:
    """Shift pixel-absolute regions/clicks into normalized client-relative space."""
    from config_util import COORDS_SPACE_KEY

    if cfg.get(COORDS_SPACE_KEY) == COORDS_WINDOW_RELATIVE:
        return False
    if client_w <= 0 or client_h <= 0:
        log.warning("window-relative migration skipped: invalid client size")
        return False

    for key, rect in list((cfg.get("regions") or {}).items()):
        if isinstance(rect, list) and len(rect) >= 4:
            cfg["regions"][key] = absolute_rect_to_normalized(
                [int(v) for v in rect[:4]], client_left, client_top, client_w, client_h
            )
    for entry in cfg.get("blacklist_regions") or []:
        rect = entry.get("rect")
        if isinstance(rect, list) and len(rect) >= 4:
            entry["rect"] = absolute_rect_to_normalized(
                [int(v) for v in rect[:4]], client_left, client_top, client_w, client_h
            )
    quests = cfg.setdefault("quests", {})
    click = quests.get("tracker_click")
    if isinstance(click, list) and len(click) >= 2:
        quests["tracker_click"] = absolute_point_to_normalized(
            [int(click[0]), int(click[1])], client_left, client_top, client_w, client_h
        )
    cfg.setdefault("capture_client_size", [client_w, client_h])
    cfg[COORDS_SPACE_KEY] = COORDS_WINDOW_RELATIVE
    log.info(
        "migrated config coordinates absolute -> window_relative (client %sx%s)",
        client_w,
        client_h,
    )
    return True