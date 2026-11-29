#!/usr/bin/env python3
"""Tkinter control panel for the official-client autoplay bot (stdlib only)."""
from __future__ import annotations

import logging
import os
import sys
import threading
import traceback
import tkinter as tk
from pathlib import Path
from tkinter import messagebox, ttk

ROOT = Path(__file__).resolve().parent
sys.path.insert(0, str(ROOT))
sys.path.insert(0, str(ROOT.parent))

import cv2  # noqa: E402

from config_util import (  # noqa: E402
    COORDS_SPACE_KEY,
    count_packet_jsonl_lines,
    count_ring_files,
    load_config,
    normalize_hotkey,
    save_config,
    tail_lines,
    template_status,
    update_blacklist_rect,
    update_quest_click,
    update_template_region,
)
from coords_util import COORDS_WINDOW_RELATIVE, pixels_to_normalized, point_pixels_to_normalized  # noqa: E402
from game_window import (  # noqa: E402
    WindowEntry,
    auto_select_aion_entry,
    ensure_dpi_awareness,
    list_visible_top_level_windows,
)
from main import BotController, RunMode  # noqa: E402
from setup_logic import load_progress, needs_setup_wizard, progress_path  # noqa: E402
from setup_wizard import SetupWizard  # noqa: E402
from screen_grab import grab_picker_bgr  # noqa: E402
from ui_regions import RegionPicker  # noqa: E402
from lib.i18n import get_language, init_language, set_language, t  # noqa: E402


def mode_label(mode: str) -> str:
    return t(f"gui.mode.{mode}")


class AutoplayGui(tk.Tk):
    def __init__(self, config_path: Path):
        ensure_dpi_awareness()
        super().__init__()
        self.geometry("820x780")
        self.config_path = config_path
        self.cfg = load_config(config_path, migrate_window_relative=False)
        init_language(self.cfg)
        self.title(t("gui.title"))
        self.base = ROOT
        self.bot: BotController | None = None
        self._thread: threading.Thread | None = None
        self._bot_error: str | None = None
        self._window_entries: list[WindowEntry] = []
        self._mode_var = tk.StringVar(value="bot")
        self._build()
        self._bind_control_hotkeys()
        self.after(500, self._refresh_status)
        self.after(400, self._maybe_auto_wizard)
        self._refresh_window_list(auto_select=True)

    def _bind_control_hotkeys(self) -> None:
        hk = self.cfg.get("hotkeys", {})
        pause = normalize_hotkey(hk.get("pause", "f12")).lower()
        stop = normalize_hotkey(hk.get("stop", "ctrl+f12")).lower()

        def to_tk(combo: str) -> str:
            parts = [p.strip() for p in combo.split("+") if p.strip()]
            mods, key = [], ""
            for p in parts:
                if p in ("ctrl", "control"):
                    mods.append("Control")
                elif p == "alt":
                    mods.append("Alt")
                elif p == "shift":
                    mods.append("Shift")
                else:
                    key = p.capitalize() if p.startswith("f") and p[1:].isdigit() else p
            return "<" + "-".join(mods + ([key] if key else [])) + ">"

        try:
            self.bind_all(to_tk(pause), lambda _e: self._pause_bot())
            self.bind_all(to_tk(stop), lambda _e: self._stop_bot())
        except Exception:
            pass

    def _on_language_change(self) -> None:
        lang = self._lang_var.get()
        if lang not in ("en", "ru"):
            return
        set_language(lang)
        self.cfg["language"] = lang
        save_config(self.config_path, self.cfg)
        self.title(t("gui.title"))

    def _open_setup_wizard(self) -> None:
        SetupWizard(self, self.config_path, self.base, on_updated=self._on_wizard_updated)

    def _on_wizard_updated(self) -> None:
        self.cfg = load_config(self.config_path, migrate_window_relative=False)
        self._reload_templates()

    def _maybe_auto_wizard(self) -> None:
        tdir = self.base / self.cfg["paths"]["templates"]
        prog = load_progress(progress_path(self.base))
        if needs_setup_wizard(self.cfg, tdir, prog):
            self._open_setup_wizard()

    def _build(self) -> None:
        top = ttk.Frame(self, padding=8)
        top.pack(fill=tk.X)
        lang_row = ttk.Frame(top)
        lang_row.pack(side=tk.RIGHT)
        self._lang_var = tk.StringVar(value=get_language())
        ttk.Label(lang_row, text=t("wizard.lang_label")).pack(side=tk.LEFT)
        ttk.Combobox(
            lang_row,
            textvariable=self._lang_var,
            values=["en", "ru"],
            state="readonly",
            width=5,
        ).pack(side=tk.LEFT, padx=4)
        self._lang_var.trace_add("write", lambda *_: self._on_language_change())
        ttk.Button(top, text=t("gui.setup_wizard"), command=self._open_setup_wizard).pack(side=tk.RIGHT, padx=4)
        ttk.Label(top, text=f"{t('gui.mode_label')}:").pack(side=tk.LEFT)
        ttk.Combobox(
            top,
            textvariable=self._mode_var,
            values=["capture_only", "bot", "dry_run"],
            state="readonly",
            width=22,
        ).pack(side=tk.LEFT, padx=6)
        ttk.Button(top, text=t("gui.start"), command=self._start_bot).pack(side=tk.LEFT, padx=2)
        ttk.Button(top, text=t("gui.pause"), command=self._pause_bot).pack(side=tk.LEFT, padx=2)
        ttk.Button(top, text=t("gui.stop"), command=self._stop_bot).pack(side=tk.LEFT, padx=2)

        winf = ttk.LabelFrame(self, text=t("gui.game_window"), padding=8)
        winf.pack(fill=tk.X, padx=8, pady=4)
        row = ttk.Frame(winf)
        row.pack(fill=tk.X)
        self._window_var = tk.StringVar()
        self._window_combo = ttk.Combobox(row, textvariable=self._window_var, width=72, state="readonly")
        self._window_combo.pack(side=tk.LEFT, fill=tk.X, expand=True, padx=(0, 4))
        self._window_combo.bind("<<ComboboxSelected>>", lambda _e: self._save_window_binding())
        ttk.Button(row, text=t("gui.refresh"), command=lambda: self._refresh_window_list(auto_select=False)).pack(
            side=tk.LEFT
        )
        self.lbl_window_rect = ttk.Label(winf, text="client rect: —")
        self.lbl_window_rect.pack(anchor=tk.W)

        status = ttk.LabelFrame(self, text=t("gui.status"), padding=8)
        status.pack(fill=tk.X, padx=8, pady=4)
        self.lbl_state = ttk.Label(status, text="state: —")
        self.lbl_state.pack(anchor=tk.W)
        self.lbl_quest = ttk.Label(status, text="quest: —")
        self.lbl_quest.pack(anchor=tk.W)
        self.lbl_counts = ttk.Label(status, text="rings: 0 | packets: 0")
        self.lbl_counts.pack(anchor=tk.W)
        self.lbl_window_status = ttk.Label(status, text="window: —")
        self.lbl_window_status.pack(anchor=tk.W)
        self.txt_log = tk.Text(status, height=6, wrap=tk.WORD)
        self.txt_log.pack(fill=tk.X, pady=4)
        self.txt_log.configure(state=tk.DISABLED)

        wiz = ttk.LabelFrame(self, text=t("gui.templates"), padding=8)
        wiz.pack(fill=tk.BOTH, expand=True, padx=8, pady=4)
        cols = ("key", "file", "status")
        self.tree = ttk.Treeview(wiz, columns=cols, show="headings", height=8)
        col_labels = (t("gui.col.key"), t("gui.col.file"), t("gui.col.status"))
        for c, label, w in zip(cols, col_labels, (140, 180, 80)):
            self.tree.heading(c, text=label)
            self.tree.column(c, width=w)
        self.tree.pack(side=tk.LEFT, fill=tk.BOTH, expand=True)
        sb = ttk.Scrollbar(wiz, orient=tk.VERTICAL, command=self.tree.yview)
        sb.pack(side=tk.RIGHT, fill=tk.Y)
        self.tree.configure(yscrollcommand=sb.set)
        ttk.Button(wiz, text=t("gui.capture_selected"), command=self._capture_template).pack(pady=4)

        cal = ttk.LabelFrame(self, text=t("gui.calibration"), padding=8)
        cal.pack(fill=tk.X, padx=8, pady=4)
        bl = ttk.Combobox(cal, values=[b.get("name", "") for b in self.cfg.get("blacklist_regions", [])], width=24)
        bl.pack(side=tk.LEFT, padx=2)
        self._bl_var = bl
        ttk.Button(cal, text=t("gui.drag_blacklist"), command=lambda: self._pick_blacklist(bl.get())).pack(
            side=tk.LEFT, padx=2
        )
        ttk.Button(cal, text=t("gui.drag_quest_click"), command=self._pick_quest_click).pack(side=tk.LEFT, padx=2)

        actions = ttk.Frame(self, padding=8)
        actions.pack(fill=tk.X)
        ttk.Button(actions, text=t("gui.open_session"), command=self._open_session).pack(side=tk.LEFT, padx=2)
        ttk.Button(actions, text=t("gui.open_logs"), command=self._open_logs).pack(side=tk.LEFT, padx=2)
        ttk.Button(actions, text=t("gui.run_decoder"), command=self._run_decoder).pack(side=tk.LEFT, padx=2)

        combat = ttk.LabelFrame(self, text=t("gui.combat"), padding=8)
        combat.pack(fill=tk.X, padx=8, pady=4)
        c = self.cfg.get("combat", {})
        self._potion = tk.StringVar(value=str(c.get("potion_key", "0")))
        self._hp = tk.StringVar(value=str(c.get("hp_threshold", 0.45)))
        self._skills = tk.Text(combat, height=4, width=60)
        self._skills.insert("1.0", self._skills_text(c))
        ttk.Label(combat, text=t("gui.potion_key")).grid(row=0, column=0, sticky=tk.W)
        ttk.Entry(combat, textvariable=self._potion, width=6).grid(row=0, column=1)
        ttk.Label(combat, text=t("gui.hp_threshold")).grid(row=0, column=2, sticky=tk.W, padx=(8, 0))
        ttk.Entry(combat, textvariable=self._hp, width=8).grid(row=0, column=3)
        ttk.Label(combat, text=t("gui.skills_label")).grid(row=1, column=0, columnspan=4, sticky=tk.W)
        self._skills.grid(row=2, column=0, columnspan=4, sticky=tk.W)
        ttk.Button(combat, text=t("gui.save_combat"), command=self._save_combat).grid(row=3, column=0, pady=4)

        self._reload_templates()

    def _skills_text(self, combat: dict) -> str:
        lines = []
        for spec in combat.get("skills", []):
            lines.append(f"{spec.get('key','')},{spec.get('cooldown_sec', 3)}")
        return "\n".join(lines)

    def _refresh_window_list(self, auto_select: bool) -> None:
        self._window_entries = list_visible_top_level_windows()
        labels = [e.label() for e in self._window_entries]
        self._window_combo["values"] = labels
        pick: WindowEntry | None = None
        gw = self.cfg.get("game_window") or {}
        proc = (gw.get("process") or "").lower()
        title = gw.get("title_contains") or ""
        if proc or title:
            for e in self._window_entries:
                if proc and proc not in e.process_exe.lower():
                    continue
                if title and title.lower() not in e.title.lower():
                    continue
                pick = e
                break
        if pick is None and auto_select:
            pick = auto_select_aion_entry(self._window_entries)
        if pick:
            self._window_var.set(pick.label())
            if auto_select and not gw:
                self._apply_window_entry(pick, save=True)
        elif labels:
            self._window_var.set(labels[0])
        self._update_local_window_rect_label()

    def _window_entry_from_label(self, label: str) -> WindowEntry | None:
        for e in self._window_entries:
            if e.label() == label:
                return e
        return None

    def _apply_window_entry(self, entry: WindowEntry, save: bool) -> None:
        self.cfg.setdefault("game_window", {})
        self.cfg["game_window"]["process"] = entry.process_exe
        self.cfg["game_window"]["title_contains"] = entry.title
        if save:
            save_config(self.config_path, self.cfg)

    def _save_window_binding(self) -> None:
        entry = self._window_entry_from_label(self._window_var.get())
        if not entry:
            return
        self._apply_window_entry(entry, save=True)
        self._update_local_window_rect_label()
        migrated = load_config(self.config_path, migrate_window_relative=True)
        if migrated.get(COORDS_SPACE_KEY) == COORDS_WINDOW_RELATIVE:
            save_config(self.config_path, migrated)
            self.cfg = migrated
        messagebox.showinfo(t("gui.game_window"), t("gui.msg.window_bound", process=entry.process_exe))

    def _update_local_window_rect_label(self) -> None:
        entry = self._window_entry_from_label(self._window_var.get())
        if not entry:
            self.lbl_window_rect.configure(text="client rect: —")
            return
        try:
            from game_window import get_client_rect_screen

            client = get_client_rect_screen(entry.hwnd)
            if client:
                self.lbl_window_rect.configure(text=f"client rect: {list(client.as_tuple())}")
                return
        except Exception:
            pass
        self.lbl_window_rect.configure(text="client rect: (not found)")

    def _picker_done_rect(self, x: int, y: int, w: int, h: int) -> tuple[list[float], tuple[int, int], object]:
        screen, (cw, ch) = grab_picker_bgr(self.cfg)
        crop = screen[y : y + h, x : x + w]
        nrect = pixels_to_normalized(x, y, w, h, cw, ch)
        self.cfg[COORDS_SPACE_KEY] = COORDS_WINDOW_RELATIVE
        self.cfg["capture_client_size"] = [int(cw), int(ch)]
        return nrect, (cw, ch), crop

    def _reload_templates(self) -> None:
        for iid in self.tree.get_children():
            self.tree.delete(iid)
        tdir = self.base / self.cfg["paths"]["templates"]
        for row in template_status(self.cfg, tdir):
            st = "OK" if row["present"] else "MISSING"
            self.tree.insert("", tk.END, iid=row["key"], values=(row["key"], row["file"], st))

    def _selected_template_key(self) -> str | None:
        sel = self.tree.selection()
        return str(sel[0]) if sel else None

    def _capture_template(self) -> None:
        key = self._selected_template_key()
        if not key:
            messagebox.showinfo(t("gui.templates"), t("gui.msg.select_template"))
            return
        spec = self.cfg["templates"][key]
        fname = spec["file"]

        def done(x, y, w, h, point_only=False):
            nrect, _cs, crop = self._picker_done_rect(x, y, w, h)
            out = self.base / self.cfg["paths"]["templates"] / fname
            out.parent.mkdir(parents=True, exist_ok=True)
            if out.exists():
                out = out.with_name(f"{Path(fname).stem}_{int(nrect[0]*1000)}{Path(fname).suffix}")
            cv2.imwrite(str(out), crop)
            update_template_region(self.cfg, key, nrect)
            if point_only:
                cx, cy = x + w // 2, y + h // 2
                pt = point_pixels_to_normalized(cx, cy, self.cfg["capture_client_size"][0], self.cfg["capture_client_size"][1])
                update_quest_click(self.cfg, pt[0], pt[1])
            save_config(self.config_path, self.cfg)
            self._reload_templates()
            messagebox.showinfo(t("gui.msg.saved"), str(out))

        RegionPicker(self, f"Capture: {key}", done, cfg=self.cfg)

    def _pick_blacklist(self, name: str) -> None:
        if not name:
            return

        def done(x, y, w, h, point_only=False):
            nrect, _, _ = self._picker_done_rect(x, y, w, h)
            update_blacklist_rect(self.cfg, name, nrect)
            save_config(self.config_path, self.cfg)
            messagebox.showinfo(t("gui.msg.blacklist"), f"{name} -> {nrect}")

        RegionPicker(self, f"Blacklist: {name}", done, cfg=self.cfg)

    def _pick_quest_click(self) -> None:
        def done(x, y, w, h, point_only=False):
            if not point_only:
                lx, ly = x + w // 2, y + h // 2
            else:
                lx, ly = x, y
            _, (cw, ch), _ = self._picker_done_rect(x, y, w, h)
            pt = point_pixels_to_normalized(lx, ly, cw, ch)
            update_quest_click(self.cfg, pt[0], pt[1])
            save_config(self.config_path, self.cfg)
            messagebox.showinfo(t("gui.msg.quest_click"), f"tracker_click = {pt}")

        RegionPicker(self, "Quest tracker click", done, cfg=self.cfg)

    def _mode_value(self) -> str:
        return self._mode_var.get() or RunMode.BOT

    def _run_bot_thread(self) -> None:
        log = logging.getLogger("gui.bot_thread")
        try:
            if self.bot:
                self.bot.run()
        except Exception:
            tb = traceback.format_exc()
            log_path = self.base / self.cfg["paths"]["logs"] / "bot.log"
            log_path.parent.mkdir(parents=True, exist_ok=True)
            logging.basicConfig(
                level=logging.INFO,
                format="%(asctime)s %(levelname)s %(name)s: %(message)s",
                handlers=[logging.FileHandler(log_path, encoding="utf-8")],
                force=True,
            )
            log.exception("bot thread crashed")
            self._bot_error = tb

    def _start_bot(self) -> None:
        if self._thread and self._thread.is_alive():
            messagebox.showwarning(t("gui.start"), t("gui.msg.running"))
            return
        self._bot_error = None
        self.cfg = load_config(self.config_path, migrate_window_relative=False)
        mode = self._mode_value()
        if mode == RunMode.DRY_RUN:
            self.cfg.setdefault("bot", {})["dry_run"] = True
        try:
            self.bot = BotController(self.cfg, self.base, mode=mode)
        except RuntimeError as exc:
            messagebox.showerror(t("gui.msg.start_failed"), str(exc))
            return
        if self.bot._dumpcap_error:
            messagebox.showerror("dumpcap", self.bot._dumpcap_error)
            return
        self._thread = threading.Thread(target=self._run_bot_thread, daemon=True)
        self._thread.start()

    def _pause_bot(self) -> None:
        if self.bot:
            self.bot.toggle_pause()

    def _stop_bot(self) -> None:
        if self.bot:
            self.bot.request_stop()

    def _session_path(self) -> Path | None:
        if self.bot:
            return self.bot.session_dir
        sessions = self.base / self.cfg["paths"]["sessions"]
        if not sessions.is_dir():
            return None
        dirs = sorted([p for p in sessions.iterdir() if p.is_dir()], reverse=True)
        return dirs[0] if dirs else None

    def _open_session(self) -> None:
        path = self._session_path()
        if not path:
            messagebox.showinfo(t("gui.open_session"), t("gui.msg.no_session"))
            return
        os.startfile(path)  # type: ignore[attr-defined]

    def _open_logs(self) -> None:
        path = self.base / self.cfg["paths"]["logs"]
        path.mkdir(parents=True, exist_ok=True)
        os.startfile(path)  # type: ignore[attr-defined]

    def _run_decoder(self) -> None:
        if not self.bot:
            messagebox.showinfo(t("gui.run_decoder"), t("gui.msg.decoder_need_bot"))
            return
        n = self.bot.run_decoder_on_closed_rings()
        messagebox.showinfo(t("gui.run_decoder"), t("gui.msg.decoder_done", n=n))

    def _save_combat(self) -> None:
        skills = []
        for line in self._skills.get("1.0", tk.END).splitlines():
            line = line.strip()
            if not line:
                continue
            key, _, cd = line.partition(",")
            skills.append({"key": key.strip(), "cooldown_sec": float(cd.strip() or 3)})
        self.cfg.setdefault("combat", {})
        self.cfg["combat"]["potion_key"] = self._potion.get()
        self.cfg["combat"]["hp_threshold"] = float(self._hp.get())
        self.cfg["combat"]["skills"] = skills
        save_config(self.config_path, self.cfg)
        messagebox.showinfo(t("gui.msg.saved"), t("gui.msg.combat_saved"))

    def _refresh_status(self) -> None:
        log_path = self.base / self.cfg["paths"]["logs"] / "bot.log"
        sess = self._session_path()
        rings = count_ring_files(sess / "raw") if sess else 0
        packets = count_packet_jsonl_lines(sess)
        if self.bot:
            snap = self.bot.status_snapshot()
            self.lbl_state.configure(
                text=f"state: {snap['state']} | paused: {snap['paused']} | mode: {snap['mode']}"
            )
            self.lbl_quest.configure(text=f"quest: {snap['quest']}")
            rings = snap.get("ring_files", rings)
            wline = snap.get("window_status", "—")
            if (
                wline == "waiting for game window (click the game)"
                and not self.cfg.get("bot", {}).get("bring_game_to_front", False)
            ):
                wline = "⚠ waiting for game window (click the game)"
            if snap.get("window_title"):
                wline = f"{wline} | {snap.get('window_process')} / {snap.get('window_title')}"
            if snap.get("window_rect"):
                wline += f" | rect {snap['window_rect']}"
            self.lbl_window_status.configure(text=f"window: {wline}")
            if snap.get("window_rect"):
                self.lbl_window_rect.configure(text=f"client rect: {snap['window_rect']}")
        else:
            self.lbl_state.configure(text="state: idle | paused: —")
            self.lbl_quest.configure(text="quest: —")
            if self._bot_error:
                self.lbl_window_status.configure(text="window: bot thread error (see log)")
            else:
                self.lbl_window_status.configure(text="window: —")
        self.lbl_counts.configure(text=f"rings: {rings} | packets: {packets}")
        self.txt_log.configure(state=tk.NORMAL)
        self.txt_log.delete("1.0", tk.END)
        if self._bot_error:
            self.txt_log.insert(tk.END, "=== bot thread traceback ===\n" + self._bot_error + "\n")
        for ln in tail_lines(log_path, 10):
            self.txt_log.insert(tk.END, ln + "\n")
        self.txt_log.configure(state=tk.DISABLED)
        self.after(800, self._refresh_status)


def main() -> int:
    if sys.platform != "win32":
        print("gui.py is intended for Windows.", file=sys.stderr)
    import argparse

    parser = argparse.ArgumentParser()
    parser.add_argument("config", nargs="?", type=Path, default=ROOT / "config.yaml")
    parser.add_argument("--lang", choices=["en", "ru"])
    args = parser.parse_args()
    cfg_path = args.config
    pre_cfg = load_config(cfg_path, migrate_window_relative=False) if cfg_path.is_file() else {}
    init_language(pre_cfg, args.lang)
    app = AutoplayGui(cfg_path)
    app.mainloop()
    return 0


if __name__ == "__main__":
    raise SystemExit(main())