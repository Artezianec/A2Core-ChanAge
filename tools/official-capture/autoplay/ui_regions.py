"""Fullscreen grab and drag-rectangle picker."""
from __future__ import annotations

import tkinter as tk
from pathlib import Path
from typing import Any, Callable

import cv2

from screen_grab import ROOT, bgr_to_ppm, grab_picker_bgr


class HintOverlay(tk.Toplevel):
    """Topmost semi-transparent band with Russian instruction text."""

    def __init__(self, master, text: str):
        super().__init__(master)
        self.overrideredirect(True)
        self.attributes("-topmost", True)
        try:
            self.attributes("-alpha", 0.82)
        except tk.TclError:
            pass
        sw = self.winfo_screenwidth()
        self.geometry(f"{sw}x220+0+0")
        self.configure(bg="#1a1a2e")
        lbl = tk.Label(
            self,
            text=text,
            font=("Segoe UI", 20, "bold"),
            fg="white",
            bg="#1a1a2e",
            wraplength=sw - 80,
            justify=tk.LEFT,
            padx=24,
            pady=20,
        )
        lbl.pack(fill=tk.BOTH, expand=True)

    def close(self) -> None:
        self.destroy()


class RegionPicker(tk.Toplevel):
    """Screenshot of the game client (or full screen); drag a rectangle in image coordinates."""

    def __init__(
        self,
        master,
        title: str,
        on_done: Callable,
        hint: str | None = None,
        cfg: dict[str, Any] | None = None,
    ):
        super().__init__(master)
        self.title(title)
        self.on_done = on_done
        self._client_size: tuple[int, int] = (1, 1)
        self._hint = HintOverlay(master, hint) if hint else None
        self.attributes("-fullscreen", True)
        self.attributes("-topmost", True)
        self.configure(cursor="cross")
        self._start: tuple[int, int] | None = None
        self._rect_id = None
        self._scale = 1.0
        self._bgr, self._client_size = grab_picker_bgr(cfg)
        self._photo: tk.PhotoImage | None = None
        self._show_image(ROOT)
        self.canvas = tk.Canvas(self, highlightthickness=0)
        self.canvas.pack(fill=tk.BOTH, expand=True)
        if self._photo:
            self.canvas.create_image(0, 0, anchor=tk.NW, image=self._photo)
        self.canvas.bind("<ButtonPress-1>", self._press)
        self.canvas.bind("<B1-Motion>", self._drag)
        self.canvas.bind("<ButtonRelease-1>", self._release)
        self.bind("<Escape>", self._cancel)

    def client_size(self) -> tuple[int, int]:
        return self._client_size

    def _cancel(self, _e=None) -> None:
        if self._hint:
            self._hint.close()
        self.destroy()

    def _show_image(self, root: Path) -> None:
        ppm = root / "logs" / "_picker_preview.ppm"
        ppm.parent.mkdir(parents=True, exist_ok=True)
        h, w = self._bgr.shape[:2]
        sw = self.winfo_screenwidth()
        sh = self.winfo_screenheight()
        self._scale = min(sw / w, sh / h, 1.0)
        view = self._bgr
        if self._scale < 1.0:
            view = cv2.resize(view, (int(w * self._scale), int(h * self._scale)))
        bgr_to_ppm(ppm, view)
        self._photo = tk.PhotoImage(file=str(ppm))

    def _screen_xy(self, event) -> tuple[int, int]:
        return int(event.x / self._scale), int(event.y / self._scale)

    def _press(self, event) -> None:
        self._start = self._screen_xy(event)

    def _drag(self, event) -> None:
        if not self._start:
            return
        x0, y0 = self._start
        x1, y1 = self._screen_xy(event)
        cx0, cy0 = int(x0 * self._scale), int(y0 * self._scale)
        cx1, cy1 = int(x1 * self._scale), int(y1 * self._scale)
        if self._rect_id:
            self.canvas.delete(self._rect_id)
        self._rect_id = self.canvas.create_rectangle(cx0, cy0, cx1, cy1, outline="lime", width=3)

    def _release(self, event) -> None:
        if not self._start:
            return
        x0, y0 = self._start
        x1, y1 = self._screen_xy(event)
        x, y = min(x0, x1), min(y0, y1)
        w, h = abs(x1 - x0), abs(y1 - y0)
        if self._hint:
            self._hint.close()
        self.destroy()
        point_only = w < 3 and h < 3
        if point_only:
            self.on_done(int(x), int(y), max(w, 1), max(h, 1), True)
        else:
            self.on_done(int(x), int(y), int(w), int(h), False)