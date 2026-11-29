"""First-run setup wizard UI (tkinter)."""
from __future__ import annotations

import sys
import tkinter as tk
from pathlib import Path
from tkinter import ttk
from typing import Callable

import cv2

ROOT = Path(__file__).resolve().parent
sys.path.insert(0, str(ROOT.parent))

from lib.i18n import get_language, init_language, set_language, t, wizard_hint  # noqa: E402

from config_util import load_config, save_config
from setup_logic import (
    WIZARD_STEPS,
    apply_capture,
    load_progress,
    progress_path,
    save_progress,
    step_is_required,
)
from screen_grab import bgr_to_ppm, grab_picker_bgr
from ui_regions import RegionPicker


class SetupWizard(tk.Toplevel):
    def __init__(
        self,
        master,
        config_path: Path,
        base: Path,
        on_updated: Callable[[], None] | None = None,
    ):
        super().__init__(master)
        self.config_path = config_path
        self.base = base
        self.on_updated = on_updated
        self.cfg = load_config(config_path)
        init_language(self.cfg)
        self.title(t("wizard.title"))
        self.geometry("640x520")
        self._prog_path = progress_path(base)
        self.progress = load_progress(self._prog_path)
        self.index = int(self.progress.get("index", 0))
        if self.index >= len(WIZARD_STEPS):
            self.index = 0
        self._preview_img: tk.PhotoImage | None = None
        self._build_ui()
        self._render_step()

    def _build_ui(self) -> None:
        lang_row = ttk.Frame(self)
        lang_row.pack(fill=tk.X, padx=16, pady=(8, 0))
        ttk.Label(lang_row, text=t("wizard.lang_label")).pack(side=tk.LEFT)
        self._lang_var = tk.StringVar(value=get_language())
        lang_box = ttk.Combobox(
            lang_row, textvariable=self._lang_var, values=["en", "ru"], state="readonly", width=6
        )
        lang_box.pack(side=tk.LEFT, padx=6)
        lang_box.bind("<<ComboboxSelected>>", lambda _e: self._on_language_change())

        self.lbl_progress = ttk.Label(self, text="", font=("Segoe UI", 11, "bold"))
        self.lbl_progress.pack(pady=8)
        self.lbl_hint = tk.Label(
            self,
            text="",
            font=("Segoe UI", 14),
            wraplength=580,
            justify=tk.LEFT,
            fg="#222",
        )
        self.lbl_hint.pack(padx=16, pady=8, anchor=tk.W)
        self.preview = tk.Label(self, text=t("wizard.preview_placeholder"))
        self.preview.pack(pady=8)
        bar = ttk.Frame(self)
        bar.pack(pady=16)
        ttk.Button(bar, text=t("btn.capture"), command=self._capture).pack(side=tk.LEFT, padx=6)
        ttk.Button(bar, text=t("btn.skip"), command=self._skip).pack(side=tk.LEFT, padx=6)
        ttk.Button(bar, text=t("btn.back"), command=self._back).pack(side=tk.LEFT, padx=6)
        ttk.Button(bar, text=t("btn.next"), command=self._next).pack(side=tk.LEFT, padx=6)
        ttk.Button(bar, text=t("btn.close"), command=self.destroy).pack(side=tk.LEFT, padx=6)

    def _on_language_change(self) -> None:
        lang = self._lang_var.get()
        set_language(lang)
        self.cfg["language"] = lang
        save_config(self.config_path, self.cfg)
        self.title(t("wizard.title"))
        self.preview.configure(text=t("wizard.preview_placeholder"))
        self._render_step()
        for child in self.winfo_children():
            if isinstance(child, ttk.Frame):
                for w in child.winfo_children():
                    if isinstance(w, ttk.Button):
                        txt = str(w.cget("text"))
                        for key in ("btn.capture", "btn.skip", "btn.back", "btn.next", "btn.close"):
                            if txt in (t(key),):
                                pass
        self._relabel_buttons()

    def _relabel_buttons(self) -> None:
        for child in self.winfo_children():
            if isinstance(child, ttk.Frame):
                for w in child.winfo_children():
                    if isinstance(w, ttk.Button):
                        cmd = str(w.cget("command"))
                        if "capture" in cmd:
                            w.configure(text=t("btn.capture"))
                        elif "skip" in cmd:
                            w.configure(text=t("btn.skip"))
                        elif "back" in cmd:
                            w.configure(text=t("btn.back"))
                        elif "next" in cmd and "destroy" not in cmd:
                            w.configure(text=t("btn.next"))
                        elif "destroy" in cmd:
                            w.configure(text=t("btn.close"))

    def _step(self) -> dict:
        return WIZARD_STEPS[self.index]

    def _render_step(self) -> None:
        step = self._step()
        m = len(WIZARD_STEPS)
        req = t("wizard.required_suffix") if step_is_required(step) else (
            t("wizard.optional_suffix") if step.get("optional") else ""
        )
        self.lbl_progress.configure(text=t("wizard.progress", current=self.index + 1, total=m) + req)
        self.lbl_hint.configure(text=wizard_hint(step["id"]))
        sid = step["id"]
        mark = "✓" if sid in (self.progress.get("done") or []) else "—"
        if sid in (self.progress.get("skipped") or []):
            mark = "skip"
        self.title(f"{t('wizard.title')} — {sid} [{mark}]")

    def _capture(self) -> None:
        step = self._step()
        hint = wizard_hint(step["id"]).replace("\n", " ")

        def done(x, y, w, h, point_only=False):
            if point_only and w < 5:
                return
            out = apply_capture(self.cfg, self.base, step, x, y, w, h)
            save_config(self.config_path, self.cfg)
            crop = grab_picker_bgr(self.cfg)[0][y : y + h, x : x + w]
            ppm = self.base / "logs" / "_wizard_preview.ppm"
            ppm.parent.mkdir(parents=True, exist_ok=True)
            show = crop if crop.shape[0] <= 200 else cv2.resize(crop, (min(320, crop.shape[1]), 120))
            bgr_to_ppm(ppm, show)
            self._preview_img = tk.PhotoImage(file=str(ppm))
            self.preview.configure(image=self._preview_img, text="")
            done_list = list(self.progress.setdefault("done", []))
            if step["id"] not in done_list:
                done_list.append(step["id"])
            skipped = list(self.progress.get("skipped") or [])
            if step["id"] in skipped:
                skipped.remove(step["id"])
            self.progress["skipped"] = skipped
            self.progress["index"] = self.index
            save_progress(self._prog_path, self.progress)
            if self.on_updated:
                self.on_updated()
            if out:
                self.preview.configure(text=t("wizard.saved_template", name=out.name))

        RegionPicker(self, step["id"], done, hint=hint, cfg=self.cfg)

    def _skip(self) -> None:
        sid = self._step()["id"]
        skipped = list(self.progress.setdefault("skipped", []))
        if sid not in skipped:
            skipped.append(sid)
        self.progress["skipped"] = skipped
        self.progress["index"] = min(self.index + 1, len(WIZARD_STEPS) - 1)
        save_progress(self._prog_path, self.progress)
        self._next()

    def _back(self) -> None:
        if self.index > 0:
            self.index -= 1
            self.progress["index"] = self.index
            save_progress(self._prog_path, self.progress)
            self._render_step()

    def _next(self) -> None:
        if self.index < len(WIZARD_STEPS) - 1:
            self.index += 1
            self.progress["index"] = self.index
            save_progress(self._prog_path, self.progress)
            self._render_step()
        else:
            save_progress(self._prog_path, self.progress)
            self.destroy()