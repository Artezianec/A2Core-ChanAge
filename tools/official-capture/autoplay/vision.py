"""Screen capture and template matching for the AION2 client window."""
from __future__ import annotations

import logging
from dataclasses import dataclass
from pathlib import Path
from typing import Any

import cv2
import mss
import numpy as np

from coords_util import (
    COORDS_ABSOLUTE,
    COORDS_WINDOW_RELATIVE,
    rect_to_screen_mss,
)
from game_window import ClientRect, GameWindowTracker

log = logging.getLogger(__name__)


@dataclass
class MatchResult:
    name: str
    score: float
    found: bool


def _heuristic_f_prompt(bgr: np.ndarray) -> bool:
    """Detect [F] + down-arrow advance prompt without an exact template."""
    if bgr is None or bgr.size == 0:
        return False
    gray = cv2.cvtColor(bgr, cv2.COLOR_BGR2GRAY)
    h, w = gray.shape
    # Prefer center-bottom third of the band.
    y0, y1 = int(h * 0.35), h
    x0, x1 = int(w * 0.30), int(w * 0.70)
    band = gray[y0:y1, x0:x1]
    if band.size == 0:
        return False
    bh, bw = band.shape
    hits = 0
    step = 4
    for y in range(0, max(1, bh - 22), step):
        for x in range(0, max(1, bw - 22), step):
            win = band[y : y + 24, x : x + 24]
            dark = float((win < 85).mean())
            bright = float((win > 165).mean())
            if dark < 0.22 or bright < 0.045 or dark > 0.88:
                continue
            # Down-arrow sits to the right of F: look for a bright triangle-ish blob.
            rx0 = min(bw, x + 20)
            rx1 = min(bw, x + 55)
            right = band[y : y + 24, rx0:rx1]
            if right.size == 0:
                continue
            if float((right > 180).mean()) > 0.04:
                hits += 1
                if hits >= 2:
                    return True
    return False


class GameVision:
    def __init__(
        self,
        cfg: dict[str, Any],
        base_dir: Path,
        window_tracker: GameWindowTracker | None = None,
    ):
        self.cfg = cfg
        self.base_dir = base_dir
        self.templates_dir = base_dir / cfg["paths"]["templates"]
        self.regions = cfg.get("regions", {})
        self.template_specs = cfg.get("templates", {})
        self._cache: dict[str, np.ndarray] = {}
        self._ocr = None
        self.window = window_tracker or GameWindowTracker(cfg)
        self._coords_space = cfg.get("coords_space", COORDS_WINDOW_RELATIVE)
        ocr_cfg = cfg.get("vision", {}).get("ocr", {})
        if ocr_cfg.get("enabled"):
            self._init_ocr(ocr_cfg.get("engine", "easyocr"))

    def _init_ocr(self, engine: str) -> None:
        try:
            if engine == "tesseract":
                import pytesseract  # noqa: F401

                self._ocr = "tesseract"
            else:
                import easyocr  # noqa: F401

                self._ocr = easyocr.Reader(["en"], gpu=False)
        except ImportError:
            log.warning("OCR enabled but engine %s not installed; skipping OCR", engine)
            self._ocr = None

    def _client_rect(self) -> ClientRect | None:
        self.window.refresh_binding()
        return self.window.client

    def _region_to_mss(self, region_key: str | None) -> dict[str, int] | None:
        client = self._client_rect()
        if region_key and region_key in self.regions:
            rect = self.regions[region_key]
            if self._coords_space == COORDS_WINDOW_RELATIVE and client:
                return rect_to_screen_mss(rect, *client.as_tuple())
            if len(rect) >= 4:
                return {
                    "left": int(rect[0]),
                    "top": int(rect[1]),
                    "width": int(rect[2]),
                    "height": int(rect[3]),
                }
        if client:
            return {
                "left": client.left,
                "top": client.top,
                "width": client.width,
                "height": client.height,
            }
        return None

    def capture_client(self, region_key: str | None = None) -> np.ndarray:
        mon = self._region_to_mss(region_key)
        with mss.mss() as sct:
            if mon is None:
                mon = sct.monitors[1]
            raw = sct.grab(mon)
            img = np.array(raw)[:, :, :3]
            return cv2.cvtColor(img, cv2.COLOR_BGRA2BGR)

    def capture_full_client(self) -> np.ndarray | None:
        client = self._client_rect()
        if not client:
            return None
        return self.capture_client(None)

    def _load_template(self, filename: str) -> np.ndarray | None:
        if filename in self._cache:
            return self._cache[filename]
        path = self.templates_dir / filename
        if not path.is_file():
            return None
        img = cv2.imread(str(path), cv2.IMREAD_COLOR)
        if img is not None:
            self._cache[filename] = img
        return img

    def _scale_template(self, tmpl: np.ndarray) -> np.ndarray:
        cap = self.cfg.get("capture_client_size")
        client = self._client_rect()
        if not cap or not client or len(cap) < 2:
            return tmpl
        cw, ch = int(cap[0]), int(cap[1])
        if cw <= 0 or ch <= 0:
            return tmpl
        sx = client.width / cw
        sy = client.height / ch
        if abs(sx - 1.0) < 0.01 and abs(sy - 1.0) < 0.01:
            return tmpl
        new_w = max(1, int(round(tmpl.shape[1] * sx)))
        new_h = max(1, int(round(tmpl.shape[0] * sy)))
        return cv2.resize(tmpl, (new_w, new_h), interpolation=cv2.INTER_AREA)

    def match_template(self, name: str) -> MatchResult:
        spec = self.template_specs.get(name)
        if not spec:
            return MatchResult(name, 0.0, False)
        tmpl = self._load_template(spec["file"])
        if tmpl is None:
            return MatchResult(name, 0.0, False)
        tmpl = self._scale_template(tmpl)
        region_key = spec.get("region")
        hay = self.capture_client(region_key)
        if hay.shape[0] < tmpl.shape[0] or hay.shape[1] < tmpl.shape[1]:
            return MatchResult(name, 0.0, False)
        res = cv2.matchTemplate(hay, tmpl, cv2.TM_CCOEFF_NORMED)
        _, max_val, _, _ = cv2.minMaxLoc(res)
        threshold = float(spec.get("threshold", 0.75))
        return MatchResult(name, float(max_val), max_val >= threshold)

    def match_template_multiscale(self, name: str, hay: np.ndarray | None = None) -> MatchResult:
        """Match template across scales on an optional haystack (defaults to bottom band)."""
        spec = self.template_specs.get(name)
        if not spec:
            return MatchResult(name, 0.0, False)
        tmpl0 = self._load_template(spec["file"])
        if tmpl0 is None:
            return MatchResult(name, 0.0, False)
        if hay is None:
            full = self.capture_full_client()
            if full is None:
                return MatchResult(name, 0.0, False)
            h = full.shape[0]
            hay = full[int(h * 0.78) :, :]
        threshold = float(spec.get("threshold", 0.72))
        best = 0.0
        for scale in (0.8, 0.9, 1.0, 1.15, 1.3):
            tw = max(8, int(round(tmpl0.shape[1] * scale)))
            th = max(8, int(round(tmpl0.shape[0] * scale)))
            if th >= hay.shape[0] or tw >= hay.shape[1]:
                continue
            tmpl = cv2.resize(tmpl0, (tw, th), interpolation=cv2.INTER_AREA)
            res = cv2.matchTemplate(hay, tmpl, cv2.TM_CCOEFF_NORMED)
            _, max_val, _, _ = cv2.minMaxLoc(res)
            if max_val > best:
                best = float(max_val)
        return MatchResult(name, best, best >= threshold)

    def match_any(self, names: list[str]) -> MatchResult | None:
        best: MatchResult | None = None
        for name in names:
            m = self.match_template(name)
            if m.found and (best is None or m.score > best.score):
                best = m
        return best

    def match_any_dialog_f(self, names: list[str]) -> MatchResult | None:
        """Robust dialog F-prompt search on the bottom of the client (multi-scale)."""
        full = self.capture_full_client()
        if full is None:
            return self.match_any(names)
        h = full.shape[0]
        hay = full[int(h * 0.75) :, :]
        best: MatchResult | None = None
        for name in names:
            m = self.match_template_multiscale(name, hay=hay)
            if best is None or m.score > best.score:
                best = m
        # Heuristic alone caused false "dialog" on open-world HUD — template only.
        return best

    def save_screenshot(self, path: Path, region_key: str | None = None) -> None:
        path.parent.mkdir(parents=True, exist_ok=True)
        img = self.capture_client(region_key)
        if not path.exists():
            cv2.imwrite(str(path), img)

    def ocr_text(self, region_key: str) -> str:
        if self._ocr is None:
            return ""
        img = self.capture_client(region_key)
        if self._ocr == "tesseract":
            import pytesseract

            return pytesseract.image_to_string(img).strip()
        return " ".join(self._ocr.readtext(img, detail=0))