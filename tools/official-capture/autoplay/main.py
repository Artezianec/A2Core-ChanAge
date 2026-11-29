#!/usr/bin/env python3
"""Unattended official-client autoplay + passive packet capture (Windows, no LLM)."""
from __future__ import annotations

import argparse
import ctypes
import logging
import sys
import time
from datetime import datetime, timezone
from pathlib import Path

import keyboard
import yaml

ROOT = Path(__file__).resolve().parent
sys.path.insert(0, str(ROOT))

from capture import (  # noqa: E402
    DumpcapConfig,
    PacketCapture,
    default_session_raw,
    resolve_dumpcap_executable,
)
from coords_util import COORDS_WINDOW_RELATIVE, normalized_rect_to_pixels  # noqa: E402
from game_window import GameWindowTracker, ensure_dpi_awareness  # noqa: E402
from input import InputConfig, InterceptionInput  # noqa: E402
from segmenter import Segmenter  # noqa: E402
from screen_detect import ScreenSignals, death_hp_fraction_max, hud_present  # noqa: E402
from states import (  # noqa: E402
    ScreenState,
    StateContext,
    StateHandler,
    allowed_transition,
    detect_state,
)
from vision import GameVision  # noqa: E402


def setup_logging(log_dir: Path) -> None:
    log_dir.mkdir(parents=True, exist_ok=True)
    path = log_dir / "bot.log"
    logging.basicConfig(
        level=logging.INFO,
        format="%(asctime)s %(levelname)s %(name)s: %(message)s",
        handlers=[logging.FileHandler(path, encoding="utf-8"), logging.StreamHandler()],
    )


from config_util import count_packet_jsonl_lines, load_config, normalize_hotkey  # noqa: E402
from session_timeline import ResearchLog  # noqa: E402
from win_hotkeys import WinHotkeyPump  # noqa: E402


def _vk_token(tok: str) -> int | None:
    t = tok.strip().lower()
    if t in ("ctrl", "control"):
        return 0x11
    if t in ("alt", "menu"):
        return 0x12
    if t == "shift":
        return 0x10
    if len(t) == 1 and t.isalnum():
        return ord(t.upper())
    if t.startswith("f") and t[1:].isdigit():
        n = int(t[1:])
        if 1 <= n <= 24:
            return 0x70 + n - 1
    return None


def hotkey_physically_down(combo: str) -> bool:
    """True while the physical combo is held (works under Interception / game focus)."""
    parts = [p for p in normalize_hotkey(combo).lower().split("+") if p]
    if not parts:
        return False
    vks = [_vk_token(p) for p in parts]
    if any(v is None for v in vks):
        return False
    user32 = ctypes.windll.user32
    return all(bool(user32.GetAsyncKeyState(int(v)) & 0x8000) for v in vks)


class RunMode:
    BOT = "bot"
    CAPTURE_ONLY = "capture_only"
    DRY_RUN = "dry_run"


def resolve_decoder_command(cfg: dict, base: Path) -> list[str]:
    cmd = list(cfg.get("decoder", {}).get("command", []))
    if not cmd:
        script = (base.parent / "packet_log_from_pcap.py").resolve()
        return [sys.executable, str(script)]
    if cmd[0] in ("python", "python3", "py"):
        cmd[0] = sys.executable
    if len(cmd) >= 2:
        script = Path(cmd[1])
        if not script.is_absolute():
            cmd[1] = str((base / script).resolve())
    return cmd


def point_in_rect(x: int, y: int, rect: list[int]) -> bool:
    if len(rect) < 4 or (rect[2] <= 2 and rect[3] <= 2):
        return False
    rx, ry, rw, rh = rect[:4]
    return rx <= x <= rx + rw and ry <= y <= ry + rh


def make_click_guard(cfg: dict, tracker: GameWindowTracker):
    regions = cfg.get("blacklist_regions", [])
    window_relative = cfg.get("coords_space") == COORDS_WINDOW_RELATIVE

    def guard(x: int, y: int) -> bool:
        client = tracker.client
        for entry in regions:
            rect = entry.get("rect", [])
            if window_relative and client and len(rect) >= 4:
                rx, ry, rw, rh = normalized_rect_to_pixels(rect, client.width, client.height)
                abs_rect = [client.left + rx, client.top + ry, rw, rh]
            else:
                abs_rect = rect
            if point_in_rect(x, y, abs_rect):
                logging.getLogger(__name__).warning(
                    "blacklist region %s blocks (%s,%s)", entry.get("name"), x, y
                )
                return False
        return True

    return guard


class BotController:
    def __init__(self, cfg: dict, base: Path, mode: str = RunMode.BOT):
        ensure_dpi_awareness()
        self.cfg = cfg
        self.base = base
        self.mode = mode
        self.paused = False
        self.stop = False
        self.last_action = "—"
        self._overlay = None
        self._human_anchor: tuple[int, int] | None = None
        self.ctx = StateContext()
        sessions = base / cfg["paths"]["sessions"]
        raw = default_session_raw(sessions)
        self.session_dir = raw.parent
        self.research = ResearchLog(self.session_dir)
        bring_front = bool(cfg.get("bot", {}).get("bring_game_to_front", False))
        self.window_tracker = GameWindowTracker(cfg, bring_to_front=bring_front)
        self.vision = GameVision(cfg, base, window_tracker=self.window_tracker)
        dry = mode == RunMode.DRY_RUN or bool(cfg.get("bot", {}).get("dry_run"))
        skip_input = mode == RunMode.CAPTURE_ONLY

        def _note_action(msg: str) -> None:
            self.last_action = msg
            self.research.action(msg)

        self.inp = InterceptionInput(
            InputConfig(
                keyboard_device=int(cfg["interception"]["keyboard_device"]),
                mouse_device=int(cfg["interception"]["mouse_device"]),
                switch_layout_hotkey=tuple(cfg["interception"]["switch_layout_hotkey"]),
                dry_run=dry or skip_input,
            ),
            click_guard=make_click_guard(cfg, self.window_tracker),
            input_allowed=self.window_tracker.input_allowed,
            on_input_blocked=self.window_tracker.log_input_blocked,
            on_action=_note_action,
        )
        self._dumpcap_error: str | None = None
        try:
            resolved = resolve_dumpcap_executable(cfg.get("dumpcap", {}).get("executable", "dumpcap"))
            cfg.setdefault("dumpcap", {})["executable"] = resolved
        except FileNotFoundError as exc:
            self._dumpcap_error = str(exc)
        self.handler = StateHandler(cfg, self.vision, self.inp, base)
        self._hp_low_since: float | None = None
        self.segmenter = Segmenter(self.session_dir, resolve_decoder_command(cfg, ROOT))
        dcap = cfg["dumpcap"]
        self.capture = PacketCapture(
            DumpcapConfig(
                executable=dcap.get("executable", "dumpcap"),
                ports=list(dcap.get("ports", [13328, 13700])),
                ring_duration_sec=int(dcap.get("ring_duration_sec", 600)),
                interface=dcap.get("interface"),
                raw_dir=raw,
            )
        )
        self._last_screen_change = time.monotonic()
        self._last_hash = ""
        self._stuck_fails = 0
        self._hud_absent_streak = 0

    def toggle_pause(self) -> None:
        now = time.monotonic()
        if now - getattr(self, "_last_pause_toggle", 0.0) < 0.35:
            return
        self._last_pause_toggle = now
        self.paused = not self.paused
        self._human_anchor = None
        self._resume_grace_until = now + 8.0
        if self.paused and getattr(self, "handler", None) is not None:
            try:
                self.handler.force_release_inputs("pause")
            except Exception:
                pass
        logging.getLogger(__name__).info("paused=%s (F9/GUI)", self.paused)

    def request_stop(self) -> None:
        now = time.monotonic()
        if now - getattr(self, "_last_stop_toggle", 0.0) < 0.45:
            return
        self._last_stop_toggle = now
        self.stop = True
        if getattr(self, "handler", None) is not None:
            try:
                self.handler.force_release_inputs("stop")
            except Exception:
                pass
        logging.getLogger(__name__).info("stop requested")

    def register_hotkeys(self) -> None:
        hk = self.cfg["hotkeys"]
        pause = normalize_hotkey(hk["pause"])
        stop = normalize_hotkey(hk["stop"])
        self._pause_combo = pause
        self._stop_combo = stop
        self._pause_was_down = False
        self._stop_was_down = False
        try:
            keyboard.add_hotkey(pause, self.toggle_pause, suppress=False)
            keyboard.add_hotkey(stop, self.request_stop, suppress=False)
            logging.getLogger(__name__).info("keyboard hooks: pause=%s stop=%s", pause, stop)
        except Exception as exc:
            logging.getLogger(__name__).warning(
                "keyboard hooks failed (%s); using GetAsyncKeyState + RegisterHotKey",
                exc,
            )
        # Most reliable under exclusive game focus / Interception.
        pump = WinHotkeyPump()
        pump.add(pause, self.toggle_pause)
        pump.add(stop, self.request_stop)
        pump.start()
        self._win_hotkeys = pump

    def poll_control_hotkeys(self) -> None:
        """Edge-detect pause/stop via GetAsyncKeyState (reliable with Interception)."""
        pause = getattr(self, "_pause_combo", None) or normalize_hotkey(
            self.cfg.get("hotkeys", {}).get("pause", "f12")
        )
        stop = getattr(self, "_stop_combo", None) or normalize_hotkey(
            self.cfg.get("hotkeys", {}).get("stop", "ctrl+f12")
        )
        pause_down = hotkey_physically_down(pause)
        stop_down = hotkey_physically_down(stop)
        if pause_down and not getattr(self, "_pause_was_down", False):
            self.toggle_pause()
        if stop_down and not getattr(self, "_stop_was_down", False):
            self.request_stop()
        self._pause_was_down = pause_down
        self._stop_was_down = stop_down

    def status_snapshot(self) -> dict:
        active = self.segmenter._active
        quest = active.quest_id if active else "—"
        raw_dir = self.capture.cfg.raw_dir
        wt = self.window_tracker
        rect = None
        if wt.client:
            rect = list(wt.client.as_tuple())
        return {
            "state": self.ctx.state.value,
            "paused": self.paused,
            "mode": self.mode,
            "run_mode": self.mode,
            "quest": quest,
            "session_dir": str(self.session_dir),
            "ring_files": len(list(raw_dir.glob("ring_*.pcapng"))) if raw_dir.is_dir() else 0,
            "packet_lines": count_packet_jsonl_lines(self.session_dir),
            "window_status": wt.status,
            "window_title": wt.bound_title,
            "window_process": wt.bound_process,
            "window_rect": rect,
            "dumpcap_error": self._dumpcap_error,
            "last_action": self.last_action,
        }

    def maybe_pause_for_human_mouse(self) -> None:
        # Off by default: it kept trapping the bot in PAUSED after autorun / F9.
        if not bool(self.cfg.get("bot", {}).get("pause_on_human_mouse", False)):
            return
        if self.paused:
            return
        if time.monotonic() < float(getattr(self, "_resume_grace_until", 0.0)):
            return
        try:
            import pyautogui

            pos = pyautogui.position()
        except Exception:
            return
        if self._human_anchor is None:
            self._human_anchor = (pos.x, pos.y)
            return
        ax, ay = self._human_anchor
        if abs(pos.x - ax) + abs(pos.y - ay) > 40:
            logging.info("human mouse movement detected; auto-pause")
            self.paused = True
            self._human_anchor = (pos.x, pos.y)

    def _screen_fingerprint(self) -> str:
        img = self.vision.capture_client("quest_tracker")
        return str(int(img.mean()))

    def _record_event_screenshot(self, label: str) -> str | None:
        if not self.cfg.get("bot", {}).get("screenshot_on_event", True):
            return None
        seg = self.segmenter._active
        research_shots = self.session_dir / "events"
        research_shots.mkdir(parents=True, exist_ok=True)
        ts = datetime.now(timezone.utc).strftime("%H%M%S")
        name = f"{ts}_{label}.png"
        path = (seg.path if seg else research_shots) / name
        try:
            self.vision.save_screenshot(path)
            # Always keep a copy under session/events for research browsing.
            if seg:
                dup = research_shots / name
                try:
                    import shutil

                    shutil.copy2(path, dup)
                except Exception:
                    pass
            return str(path)
        except Exception as exc:
            logging.getLogger(__name__).debug("event screenshot failed: %s", exc)
            return None

    def tick(self) -> None:
        if self.mode == RunMode.CAPTURE_ONLY:
            return
        if self.paused or self.stop:
            return
        self.window_tracker.update()
        if self.window_tracker.just_became_ready and self.ctx.state == ScreenState.QUESTING:
            self.handler.request_quest_click()
        self.maybe_pause_for_human_mouse()
        if self.paused or self.stop:
            return
        now = time.monotonic()
        fp = self._screen_fingerprint()
        if fp != self._last_hash:
            self._last_hash = fp
            self._last_screen_change = now
            self._stuck_fails = 0
        elif now - self._last_screen_change > float(self.cfg["bot"]["stuck_timeout_sec"]):
            self._stuck_fails += 1
            self.handler.handle_stuck(self.ctx, self._stuck_fails)
            self._last_screen_change = now

        stable = now - self._last_screen_change
        hp = self.handler.estimate_hp()
        hp_max = death_hp_fraction_max(self.cfg)
        if hp is not None and hp <= hp_max:
            if self._hp_low_since is None:
                self._hp_low_since = now
        else:
            self._hp_low_since = None
        hp_low_dur = (now - self._hp_low_since) if self._hp_low_since else 0.0
        tdir = self.base / self.cfg["paths"]["templates"]
        quest_flow = self.ctx.state in (
            ScreenState.QUESTING,
            ScreenState.DIALOG,
            ScreenState.CUTSCENE,
        )
        hud = hud_present(self.vision, self.cfg, tdir)
        if hud:
            self._hud_absent_streak = 0
        else:
            self._hud_absent_streak += 1
        quest_row = self.vision.match_template("quest_tracker_row").found
        combat_hud = self.vision.match_template("combat_target").found
        signals = ScreenSignals(
            hp_fraction=hp,
            hp_low_duration_sec=hp_low_dur,
            hud_present=hud,
            stable_sec=stable,
            questing_flow=quest_flow,
            hud_absent_streak=self._hud_absent_streak,
            combat_hud_visible=combat_hud,
            quest_row_visible=quest_row,
        )
        quest_stable = (
            stable if self.ctx.state in (ScreenState.QUESTING, ScreenState.DIALOG) else None
        )
        new_state, _match, detect_reason = detect_state(
            self.vision,
            self.cfg,
            tdir,
            signals,
            stable_while_questing=quest_stable,
        )
        if (
            new_state == ScreenState.COMBAT
            and getattr(self.handler, "_autorun_traveling", False)
            and bool(self.cfg.get("quests", {}).get("autorun_skip_combat", True))
        ):
            new_state = ScreenState.QUESTING
            detect_reason = "combat suppressed (autorun travel)"
        if (
            new_state == ScreenState.LEVEL_UP
            and self.handler.skill_tip_suppressed()
            and "skill_tip" in detect_reason
        ):
            new_state = ScreenState.QUESTING
            detect_reason = "skill tip suppressed"
        # Hold only blocks autorun; do NOT force dialog when UI is gone.
        dialog_ui = self.handler._dialog_template_visible()
        self.handler.note_dialog_template(dialog_ui)
        if (
            dialog_ui
            and new_state
            in (
                ScreenState.QUESTING,
                ScreenState.COMBAT,
                ScreenState.IDLE,
                ScreenState.UNKNOWN,
                ScreenState.LEVEL_UP,
            )
        ):
            new_state = ScreenState.DIALOG
            detect_reason = "dialog UI visible"
        if allowed_transition(self.ctx.state, new_state):
            prev = self.ctx.state
            changed = self.ctx.transition(new_state, note=detect_reason)
            if changed and new_state == ScreenState.CUTSCENE:
                self.handler.reset_cutscene_timer()
            if changed and new_state != ScreenState.DEATH:
                self.handler.reset_death_capture()
            if changed and new_state != ScreenState.CUTSCENE:
                self.handler.reset_cutscene_timer()
            if changed and new_state == ScreenState.DIALOG:
                self.handler.begin_dialog_hold("state dialog")
            if changed and new_state == ScreenState.LEVEL_UP:
                pass
            elif changed and prev == ScreenState.LEVEL_UP:
                self.handler.reset_level_up_attempts()
            if changed and new_state == ScreenState.QUESTING:
                # Don't Alt+1 immediately after dialog — cinematic F may still be up.
                if not self.handler.in_dialog_hold() and prev != ScreenState.DIALOG:
                    self.handler.request_quest_click()
                elif prev == ScreenState.DIALOG:
                    self.handler._arrive_probe_until = time.monotonic() + float(
                        self.cfg.get("quests", {}).get("arrive_f_probe_sec", 12)
                    )
                    self.handler._arrive_f_count = 0
                qname = self.ctx.quest_name or f"quest-{datetime.now().strftime('%H%M%S')}"
                seg = self.segmenter.begin_quest(qname, self.ctx.level, self.ctx.events)
                self.research.quest(qname, self.ctx.level, str(seg.path))
            shot = None
            if changed:
                shot = self._record_event_screenshot(new_state.value)
                self.research.state_change(prev.value, new_state.value, detect_reason, shot)

        if self.ctx.state == ScreenState.LOADING:
            self.handler.handle_loading(self.ctx)
        elif self.ctx.state == ScreenState.QUESTING:
            self.handler.handle_questing(self.ctx)
        elif self.ctx.state == ScreenState.DIALOG:
            self.handler.handle_dialog(self.ctx)
        elif self.ctx.state == ScreenState.CUTSCENE:
            self.handler.handle_cutscene(self.ctx, now)
        elif self.ctx.state == ScreenState.COMBAT:
            self.handler.handle_combat(self.ctx, now)
        elif self.ctx.state == ScreenState.DEATH:
            self.handler.handle_death(self.ctx)
        elif self.ctx.state == ScreenState.LEVEL_UP:
            self.handler.handle_level_up(self.ctx)
        elif self.ctx.state in (ScreenState.UNKNOWN, ScreenState.IDLE):
            # Legacy states: treat open-world HUD as questing once detect_state catches up
            if hud and allowed_transition(self.ctx.state, ScreenState.QUESTING):
                if self.ctx.transition(ScreenState.QUESTING, note="HUD visible (idle/unknown catch-up)"):
                    self.handler.request_quest_click()
                    self.handler.handle_questing(self.ctx)

    def process_capture(self) -> None:
        for pcap in self.capture.poll_closed_ring_files():
            decoded = self.segmenter.decode_ring_file(pcap, self.session_dir)
            self.research.packet_ring(str(pcap), str(decoded) if decoded else None)

    def run_decoder_on_closed_rings(self) -> int:
        n = 0
        for pcap in self.capture.poll_closed_ring_files():
            decoded = self.segmenter.decode_ring_file(pcap, self.session_dir)
            self.research.packet_ring(str(pcap), str(decoded) if decoded else None)
            if decoded:
                n += 1
        return n

    def run(self) -> int:
        setup_logging(self.base / self.cfg["paths"]["logs"])
        log = logging.getLogger(__name__)
        if self.mode != RunMode.CAPTURE_ONLY:
            self.inp.ensure_english_layout()
        self.register_hotkeys()
        if self._dumpcap_error:
            raise RuntimeError(self._dumpcap_error)
        if self.mode not in (RunMode.DRY_RUN,):
            self.capture.start()
        else:
            log.warning("dry-run: dumpcap not started")
        log.info("session %s", self.session_dir)
        self.research.emit("bot_run", {"mode": self.mode})
        if self.cfg.get("overlay", {}).get("enabled", True) and self.mode != RunMode.CAPTURE_ONLY:
            from status_overlay import StatusOverlay

            hk = self.cfg.get("hotkeys", {})
            hint = f"pause {normalize_hotkey(hk.get('pause', 'f9'))} | stop {normalize_hotkey(hk.get('stop', 'f10'))}"
            self._overlay = StatusOverlay(
                self.status_snapshot,
                lambda: self.window_tracker.client,
                hint,
            )
            self._overlay.start()
        try:
            while not self.stop:
                self.poll_control_hotkeys()
                self.tick()
                self.process_capture()
                time.sleep(0.25)
        finally:
            pump = getattr(self, "_win_hotkeys", None)
            if pump is not None:
                pump.stop()
            if self._overlay:
                self._overlay.stop()
            self.segmenter.close_active()
            self.capture.stop()
            self.research.emit("session_end", {"mode": self.mode})
            self.research.flush_summary()
        return 0


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--config", type=Path, default=ROOT / "config.yaml")
    parser.add_argument("--lang", choices=["en", "ru"], help="UI/log language (overrides config)")
    parser.add_argument("--dry-run", action="store_true", help="Log actions only; no interception/dumpcap")
    parser.add_argument(
        "--mode",
        choices=[RunMode.BOT, RunMode.CAPTURE_ONLY, RunMode.DRY_RUN],
        default=RunMode.BOT,
    )
    args = parser.parse_args(argv)
    cfg = load_config(args.config)
    sys.path.insert(0, str(ROOT.parent))
    from lib.i18n import init_language  # noqa: E402

    init_language(cfg, args.lang)
    mode = RunMode.DRY_RUN if args.dry_run else args.mode
    if mode == RunMode.DRY_RUN:
        cfg.setdefault("bot", {})["dry_run"] = True
    if cfg.get("bot", {}).get("dry_run"):
        logging.basicConfig(level=logging.INFO)
    bot = BotController(cfg, ROOT, mode=mode)
    return bot.run()


if __name__ == "__main__":
    raise SystemExit(main())