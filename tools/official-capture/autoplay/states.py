"""Screen-state detection and transition helpers."""
from __future__ import annotations

import enum
import logging
import time
from dataclasses import dataclass, field
from datetime import datetime, timezone
from pathlib import Path
from typing import Any

from dialog_util import (
    dialog_key_from_config,
    dialog_keys_on_disk,
    dialog_repeat_sec,
    should_dialog_fallback,
)
from hp_util import estimate_hp_fraction
from path_follow import PathCue, detect_path, looks_like_water
from screen_detect import (
    ScreenSignals,
    death_hp_fraction_max,
    is_cutscene,
    is_death,
    is_loading,
)
from vision import GameVision, MatchResult

log = logging.getLogger(__name__)

try:
    import cv2
except ImportError:
    cv2 = None  # type: ignore


class ScreenState(enum.Enum):
    LOADING = "loading"
    IDLE = "idle"
    QUESTING = "questing"
    DIALOG = "dialog"
    CUTSCENE = "cutscene"
    COMBAT = "combat"
    DEATH = "death"
    LEVEL_UP = "level_up"
    UNKNOWN = "unknown"


# esc_close = Flight/tip windows. game_menu is handled separately (Esc only, never K).
_ESC_TIP_TEMPLATES = ("esc_close",)

_TEMPLATE_STATES = [
    (ScreenState.LEVEL_UP, ["level_up", "level_up_auto", "skill_tip", "esc_close"]),
    (ScreenState.COMBAT, ["combat_target"]),
    (ScreenState.QUESTING, ["quest_tracker_row"]),
]


@dataclass
class StateContext:
    state: ScreenState = ScreenState.UNKNOWN
    last_state: ScreenState = ScreenState.UNKNOWN
    quest_name: str | None = None
    level: int = 1
    events: list[dict[str, Any]] = field(default_factory=list)

    def transition(self, new: ScreenState, note: str = "") -> bool:
        if new == self.state:
            return False
        reason = note or "detected"
        log.info("state %s -> %s (%s)", self.state.value, new.value, reason)
        self.last_state = self.state
        self.state = new
        if note:
            self.events.append({"kind": "state", "from": self.last_state.value, "to": new.value, "note": note})
        return True


def detect_state(
    vision: GameVision,
    cfg: dict[str, Any] | None = None,
    templates_dir: Path | None = None,
    signals: ScreenSignals | None = None,
    stable_while_questing: float | None = None,
) -> tuple[ScreenState, MatchResult | None, str]:
    sig = signals or ScreenSignals()
    # Dialog / tip / confirm BEFORE death: overlays hide HP bar → false death_hp.
    if cfg is not None and templates_dir is not None:
        for tip_name in _ESC_TIP_TEMPLATES:
            if tip_name not in (cfg.get("templates") or {}):
                continue
            tip = vision.match_template(tip_name)
            if tip.found:
                return ScreenState.LEVEL_UP, tip, f"tip {tip_name}"
        # Real main menu only — never route through level_up/K.
        if "game_menu" in (cfg.get("templates") or {}):
            gm = vision.match_template("game_menu")
            if gm.found:
                return ScreenState.QUESTING, gm, "game menu open"
        dialog_keys = dialog_keys_on_disk(cfg, templates_dir)
        if dialog_keys:
            dmatch = vision.match_any_dialog_f(dialog_keys)
            if dmatch and dmatch.found:
                return ScreenState.DIALOG, dmatch, f"dialog template {dmatch.name}"
            dmatch = vision.match_any(dialog_keys)
            if dmatch and dmatch.found:
                return ScreenState.DIALOG, dmatch, f"dialog template {dmatch.name}"
    if cfg and templates_dir:
        death_tpl = vision.match_template("death_free_res").found
        if death_tpl or is_death(sig, cfg):
            # HP-only death needs a real death UI or long low-HP; skip if tip/dialog.
            if death_tpl or (
                is_death(sig, cfg)
                and not vision.match_template("dialog_accept").found
                and not vision.match_template("dialog_f_prompt").found
                and not any(
                    vision.match_template(n).found
                    for n in _ESC_TIP_TEMPLATES
                    if n in (cfg.get("templates") or {})
                )
            ):
                reason = "death_free_res_template" if death_tpl else "death_hp"
                return ScreenState.DEATH, None, reason
        if is_loading(vision, cfg, templates_dir, sig):
            return ScreenState.LOADING, None, "loading screen / HUD absent"
        full = None
        try:
            full = vision.capture_full_client()
        except Exception:
            full = None
        if is_cutscene(vision, cfg, templates_dir, sig, full):
            return ScreenState.CUTSCENE, None, "cutscene (letterbox or skip UI)"
    for state, template_names in _TEMPLATE_STATES:
        match = vision.match_any(template_names)
        if match and match.found:
            return state, match, f"template {match.name}"
    if (
        cfg is not None
        and stable_while_questing is not None
        and should_dialog_fallback(True, stable_while_questing, cfg)
    ):
        return ScreenState.DIALOG, None, "dialog fallback (stable while questing)"
    if sig.hud_present or vision.match_template("quest_tracker_row").found:
        return ScreenState.QUESTING, None, "gameplay HUD visible"
    return ScreenState.UNKNOWN, None, "no HUD / no matching templates"


def allowed_transition(prev: ScreenState, new: ScreenState) -> bool:
    if prev == new:
        return True
    if prev == ScreenState.LOADING and new not in (
        ScreenState.IDLE,
        ScreenState.QUESTING,
        ScreenState.UNKNOWN,
        ScreenState.LOADING,
    ):
        return False
    if new == ScreenState.DEATH and prev not in (
        ScreenState.COMBAT,
        ScreenState.QUESTING,
        ScreenState.IDLE,
        ScreenState.UNKNOWN,
        ScreenState.CUTSCENE,
    ):
        return False
    if new == ScreenState.QUESTING and prev in (
        ScreenState.UNKNOWN,
        ScreenState.IDLE,
        ScreenState.LOADING,
        ScreenState.COMBAT,
        ScreenState.DIALOG,
        ScreenState.CUTSCENE,
        ScreenState.LEVEL_UP,
    ):
        return True
    if prev == ScreenState.COMBAT and new == ScreenState.QUESTING:
        return True
    return True


class StateHandler:
    """Per-state actions invoked by the main loop."""

    def __init__(self, cfg: dict[str, Any], vision: GameVision, inp: Any, base: Path):
        self.cfg = cfg
        self.vision = vision
        self.inp = inp
        self.base = base
        self._skill_cd: dict[str, float] = {}
        self._last_dialog_press = 0.0
        self._cutscene_seen_at: float | None = None
        self._cutscene_esc_count = 0
        self._last_esc_at = 0.0
        self._death_shot_saved = False
        self._quest_click_pending = False
        self._autorun_traveling = False
        self._dialog_hold_until = 0.0
        self._combat_lock_until = 0.0
        self._no_target_streak = 0
        self._arrive_probe_until = 0.0
        self._arrive_f_count = 0
        self._last_attack_burst = 0.0
        self._path_following = False
        self._path_seen_at = 0.0
        self._last_path_tick = 0.0
        self._last_path_cue: PathCue | None = None
        self._holding_forward = False
        self._last_dive = 0.0
        self._last_path_log = 0.0

    def request_quest_click(self) -> None:
        if self.in_dialog_hold():
            return
        self._quest_click_pending = True

    def reset_cutscene_timer(self) -> None:
        self._cutscene_seen_at = None
        self._cutscene_esc_count = 0
        self._last_esc_at = 0.0

    def reset_death_capture(self) -> None:
        self._death_shot_saved = False

    def clear_autorun_travel(self, reason: str = "") -> None:
        if self._autorun_traveling:
            self._autorun_traveling = False
            log.info("questing: travel ended%s", f" ({reason})" if reason else "")
        if reason and reason not in ("allow combat",):
            self._release_forward()

    def _release_forward(self) -> None:
        if getattr(self, "_holding_forward", False):
            fwd = str(self.cfg.get("quests", {}).get("path_hold_forward", "w") or "w")
            try:
                self.inp.key_up(fwd)
            except Exception:
                pass
            self._holding_forward = False
        if getattr(self, "_holding_swim", False):
            swim = str(self.cfg.get("quests", {}).get("path_swim_key", "shift") or "shift")
            try:
                self.inp.key_up(swim)
            except Exception:
                pass
            self._holding_swim = False
            self._force_dive = False
        # Toggle NumLock off if we turned game autorun on.
        if getattr(self, "_game_autorun_on", False):
            key = str(self.cfg.get("quests", {}).get("path_game_autorun_key", "numlock") or "")
            if key:
                try:
                    self.inp.press(key)
                except Exception:
                    pass
            self._game_autorun_on = False

    def force_release_inputs(self, reason: str = "") -> None:
        """Hard clear stuck movement/attack inputs (from aion2 combat-bot UE5 unlatch idea)."""
        self._release_forward()
        try:
            self.inp.force_release_all()
        except Exception:
            pass
        if reason:
            log.info("input: force_release (%s)", reason)

    def _sense_path(self, now: float) -> tuple[PathCue | None, bool]:
        """Sample ground-glow + minimap path (rate-limited)."""
        tick = float(self.cfg.get("quests", {}).get("path_follow_tick_sec", 0.35))
        if now - float(getattr(self, "_last_path_tick", 0.0)) < tick and self._last_path_cue is not None:
            water = bool(getattr(self, "_last_path_water", False))
            return self._last_path_cue, water
        self._last_path_tick = now
        full = self.vision.capture_full_client()
        if full is None:
            return self._last_path_cue, bool(getattr(self, "_last_path_water", False))
        cue = detect_path(full, self.cfg)
        water = looks_like_water(full, self.cfg)
        self._last_path_water = water
        if cue.found:
            self._path_seen_at = now
            if not getattr(self, "_path_following", False):
                self._path_started_at = now
            self._path_following = True
            self._last_path_cue = cue
        return cue, water

    def _path_still_active(self, now: float, cue: PathCue | None) -> bool:
        if cue and cue.found:
            return True
        if not getattr(self, "_path_following", False):
            return False
        lost = float(self.cfg.get("quests", {}).get("path_lost_sec", 4))
        return now - float(getattr(self, "_path_seen_at", 0.0)) < lost

    def _ensure_game_autorun(self, now: float) -> None:
        """Optional game auto-run key. Disabled by default — NumLock was flipping OS lock."""
        quests = self.cfg.get("quests", {})
        key = str(quests.get("path_game_autorun_key", "") or "").strip()
        if not key:
            return
        if getattr(self, "_game_autorun_on", False):
            return
        if self.inp.press(key):
            self._game_autorun_on = True
            log.info("path: toggle game autorun (%s)", key)

    def _steer_along_path(self, cue: PathCue, water: bool, now: float) -> None:
        """Run along glow/minimap: NumLock/W forward, A/D + RMB-look, Space to dive."""
        quests = self.cfg.get("quests", {})
        self._ensure_game_autorun(now)
        fwd = str(quests.get("path_hold_forward", "w") or "w")
        if fwd:
            if not getattr(self, "_holding_forward", False):
                if self.inp.key_down(fwd):
                    self._holding_forward = True
                    self._last_w_pulse = now
            elif now - float(getattr(self, "_last_w_pulse", 0.0)) >= 2.0:
                self.inp.key_down(fwd)
                self._last_w_pulse = now
        # Dive/swim is opt-in — false water/breath heuristics were looping after leaving water.
        # Complex underwater routes will use recorded waypoints later.
        if not bool(quests.get("path_auto_dive", False)):
            if getattr(self, "_holding_swim", False) or getattr(self, "_force_dive", False):
                swim = str(quests.get("path_swim_key", "shift") or "shift")
                try:
                    self.inp.key_up(swim)
                except Exception:
                    pass
                self._holding_swim = False
                self._force_dive = False
                self._path_edge_ticks = 0
                log.info("path: auto-dive off — released swim keys")
        else:
            edge_steer = float(quests.get("path_dive_steer_max", 0.28))
            if cue.found and abs(cue.steer) <= edge_steer and cue.strength >= 0.4:
                self._path_edge_ticks = int(getattr(self, "_path_edge_ticks", 0)) + 1
            else:
                self._path_edge_ticks = max(0, int(getattr(self, "_path_edge_ticks", 0)) - 1)
            if self._path_edge_ticks >= int(quests.get("path_dive_edge_ticks", 5)):
                self._force_dive = True
            if water or bool(getattr(self, "_force_dive", False)):
                if now - float(getattr(self, "_last_dive", 0.0)) >= float(quests.get("path_dive_every_sec", 2.5)):
                    self._last_dive = now
                    self._force_dive = True
                    look = int(quests.get("path_dive_look_down_px", 160))
                    self.inp.move_relative(0, look)
                    time.sleep(0.05)
                    self.inp.move_relative(0, look // 2)
                    if bool(quests.get("path_use_rmb_look", True)):
                        self.inp.mouse_down("right")
                        time.sleep(0.02)
                        self.inp.move_relative(0, look // 2)
                        time.sleep(0.02)
                        self.inp.mouse_up("right")
                    dive = str(quests.get("path_dive_key", "space") or "")
                    if dive:
                        self.inp.press(dive)
                    if fwd:
                        self.inp.key_down(fwd)
                        self._holding_forward = True
                    swim = str(quests.get("path_swim_key", "shift") or "")
                    if swim:
                        self.inp.key_down(swim)
                        self._holding_swim = True
                    log.info("path: dive (look-down + %s + swim) water=%s", dive or "w", water)
            elif getattr(self, "_holding_swim", False) and not water:
                if now - float(getattr(self, "_last_dive", 0.0)) >= 6.0:
                    swim = str(quests.get("path_swim_key", "shift") or "shift")
                    try:
                        self.inp.key_up(swim)
                    except Exception:
                        pass
                    self._holding_swim = False
                    self._force_dive = False
                    self._path_edge_ticks = 0
        dead = float(quests.get("path_steer_deadzone", 0.08))
        px = int(quests.get("path_mouse_look_px", 70))
        if cue.found and abs(cue.steer) >= dead:
            # Single A/D tap only — double-tap is evade/dodge (рывок) in AION2.
            turn = "d" if cue.steer > 0 else "a"
            self.inp.press(turn)
            if bool(quests.get("path_double_tap_turn", False)) and abs(cue.steer) >= 0.45:
                self.inp.press(turn)
            dx = int(max(-140, min(140, cue.steer * px)))
            if dx and bool(quests.get("path_use_rmb_look", False)):
                self.inp.mouse_down("right")
                time.sleep(0.02)
                self.inp.move_relative(dx, 0)
                time.sleep(0.02)
                self.inp.mouse_up("right")
            elif dx and not bool(quests.get("path_use_rmb_look", False)):
                pass  # A/D only; avoid RMB look spam
        if not bool(quests.get("path_dungeon_no_autorun", True)):
            if now - float(getattr(self, "_last_autorun", -1e9)) >= float(quests.get("path_reautorun_sec", 10)):
                self._send_autorun()
        if now - float(getattr(self, "_last_path_log", 0.0)) >= 1.5:
            self._last_path_log = now
            log.info(
                "path: follow src=%s steer=%.2f str=%.2f water=%s autorun=%s",
                cue.source,
                cue.steer,
                cue.strength,
                water,
                bool(getattr(self, "_game_autorun_on", False)),
            )

    def begin_dialog_hold(self, reason: str = "") -> None:
        hold = float(self.cfg.get("quests", {}).get("dialog_hold_sec", 2.5))
        was = self.in_dialog_hold()
        self._dialog_hold_until = time.monotonic() + max(0.3, hold)
        self._quest_click_pending = False
        self._dialog_miss = 0
        self.clear_autorun_travel(reason or "dialog hold")
        if not was:
            log.info("dialog: hold %.1fs%s", hold, f" ({reason})" if reason else "")

    def clear_dialog_hold(self, reason: str = "") -> None:
        if self.in_dialog_hold() or float(getattr(self, "_dialog_hold_until", 0.0)) > 0:
            self._dialog_hold_until = 0.0
            self._dialog_miss = 0
            log.info("dialog: hold cleared%s", f" ({reason})" if reason else "")

    def in_dialog_hold(self) -> bool:
        return time.monotonic() < float(getattr(self, "_dialog_hold_until", 0.0))

    def refresh_dialog_hold(self) -> None:
        hold = float(self.cfg.get("quests", {}).get("dialog_hold_sec", 2.5))
        self._dialog_hold_until = time.monotonic() + max(0.3, hold)
        self._dialog_miss = 0

    def note_dialog_template(self, visible: bool) -> None:
        """Expire hold after several misses so cinematic subtitle flicker doesn't break dialog."""
        if visible:
            self._dialog_miss = 0
            return
        miss = int(getattr(self, "_dialog_miss", 0)) + 1
        self._dialog_miss = miss
        need = int(self.cfg.get("quests", {}).get("dialog_miss_clear", 5))
        if miss >= need:
            self.clear_dialog_hold("templates gone")

    def _dialog_template_visible(self) -> bool:
        tdir = self.base / self.cfg["paths"]["templates"]
        keys = dialog_keys_on_disk(self.cfg, tdir)
        if not keys:
            return False
        # Prefer bottom-band multi-scale match — tight ROI missed the F prompt.
        match = self.vision.match_any_dialog_f(keys)
        if match and match.found:
            return True
        match = self.vision.match_any(keys)
        if match and match.found:
            return True
        # World "F Talk" also advances quest NPC conversations.
        return bool(self.vision.match_template("talk_prompt").found)

    def handle_loading(self, ctx: StateContext) -> None:
        self.clear_autorun_travel("loading")

    def _try_quest_interact(self, quests: dict[str, Any], now: float) -> bool:
        if now - getattr(self, "_last_interact", -1e9) < float(quests.get("interact_every_sec", 4)):
            return False
        if not self._has_world_interact():
            return False
        key = quests.get("dialog_key", "f")
        if not self.inp.press(key):
            return False
        self._last_interact = now
        self.begin_dialog_hold("interact")
        log.info("questing: interact key %s", key)
        return True

    def _send_autorun(self) -> bool:
        from config_util import parse_hotkey_keys
        from coords_util import COORDS_WINDOW_RELATIVE, point_to_screen_absolute

        quests = self.cfg.get("quests", {})
        now = time.monotonic()
        if now - getattr(self, "_last_autorun", -1e9) < float(quests.get("autorun_cooldown_sec", 20)):
            self._quest_click_pending = False
            return False
        sent = False
        autorun = quests.get("autorun_hotkey")
        if autorun:
            keys = parse_hotkey_keys(autorun)
            if keys:
                sent = self.inp.hotkey(*keys)
        if not sent:
            click = quests.get("tracker_click") or [0, 0]
            if self.cfg.get("coords_space") == COORDS_WINDOW_RELATIVE:
                client = self.vision.window.client
                if not client:
                    return False
                x, y = point_to_screen_absolute(click, *client.as_tuple())
            else:
                x, y = int(click[0]), int(click[1])
            sent = self.inp.click(int(x), int(y))
        if sent:
            self._last_autorun = now
            self._quest_click_pending = False
            if bool(quests.get("autorun_skip_combat", True)):
                self._autorun_traveling = True
                log.info("questing: autorun started; combat suppressed until arrive")
        return sent

    def handle_questing(self, ctx: StateContext) -> None:
        quests = self.cfg.get("quests", {})
        now = time.monotonic()
        last_autorun = getattr(self, "_last_autorun", -1e9)
        skip_combat = bool(quests.get("autorun_skip_combat", True))
        travel_max = float(quests.get("autorun_travel_max_sec", 60))
        in_combat_lock = now < float(getattr(self, "_combat_lock_until", 0.0))

        traveling = skip_combat and self._autorun_traveling

        # Tip / Flight / feature windows: "Esc Close" — dismiss before path/combat.
        if self._try_dismiss_esc_close(now):
            # Keep long quest autorun going after closing a tip.
            if traveling:
                self._autorun_traveling = True
            return
        if self._try_dismiss_game_menu(now):
            if traveling:
                self._autorun_traveling = True
            return

        # Real dialog UI only — never Alt+1 while talking.
        dialog_ui = self._dialog_template_visible()
        self.note_dialog_template(dialog_ui)
        if dialog_ui:
            self._quest_click_pending = False
            self.begin_dialog_hold("dialog template")
            self.handle_dialog(ctx)
            return
        if self.in_dialog_hold():
            self._quest_click_pending = False
            return

        # Chest / Talk / Interact = arrived (ok to stop autorun).
        if self._has_world_interact():
            self._quest_click_pending = False
            self.clear_autorun_travel("world interact")
            self._path_following = False
            self._path_started_at = 0.0
            self._arrive_probe_until = 0.0
            self._combat_lock_until = 0.0
            self._release_forward()
            key = quests.get("dialog_key", "f")
            if now - getattr(self, "_last_interact", -1e9) >= float(quests.get("interact_every_sec", 1.0)):
                if self.inp.press(key):
                    self._last_interact = now
                    log.info("questing: world interact (F) — chest/NPC, skip combat")
            return

        # During long Alt+1 travel: ignore phantom kill diamonds; only stop for live HP.
        has_live = self._target_hp_red() >= self._target_red_min()
        if traveling and not has_live and not in_combat_lock:
            pass  # fall through to travel maintenance
        else:
            want_fight = (
                has_live
                or ((not traveling) and self._has_kill_marker())
                or ((not traveling) and self.vision.match_template("combat_target").found)
                or in_combat_lock
            )
            if want_fight:
                self._quest_click_pending = False
                self.clear_autorun_travel("kill/combat")
                self._path_following = False
                self._path_started_at = 0.0
                self._arrive_probe_until = 0.0
                self._release_forward()
                still = self._fight_tick(now)
                if not still:
                    return
                return

        # Follow glowing ground strips / minimap route (run + swim until F or boss).
        path_on = bool(quests.get("path_follow_enabled", True))
        path_cue: PathCue | None = None
        path_water = False
        path_suppressed = now < float(getattr(self, "_path_suppress_until", 0.0))
        if path_on and not path_suppressed:
            path_cue, path_water = self._sense_path(now)
            if self._path_still_active(now, path_cue):
                # Wedged into geometry: abort path, prefer Talk/quest click.
                path_started = float(getattr(self, "_path_started_at", 0.0) or 0.0)
                if path_started <= 0:
                    self._path_started_at = now
                    path_started = now
                max_path = float(quests.get("path_max_follow_sec", 18))
                if max_path > 0 and now - path_started >= max_path:
                    cool = float(quests.get("path_suppress_after_timeout_sec", 25))
                    log.info("path: follow timeout -> stop + arrive (talk/quest) suppress=%.0fs", cool)
                    self._path_following = False
                    self._path_started_at = 0.0
                    self._path_suppress_until = now + cool
                    self._last_path_cue = None
                    self._release_forward()
                    self._arrive_probe_until = now + float(quests.get("arrive_f_probe_sec", 12))
                    self._arrive_f_count = 0
                    self.request_quest_click()
                    # fall through to autorun / talk
                else:
                    self._quest_click_pending = False
                    self._arrive_probe_until = 0.0
                    active = path_cue if (path_cue and path_cue.found) else self._last_path_cue
                    if active is None:
                        active = PathCue(True, 0.0, 0.1, "hold")
                    self._steer_along_path(active, path_water, now)
                    return
            if getattr(self, "_path_following", False):
                self._path_following = False
                self._path_started_at = 0.0
                self._release_forward()
                log.info("path: lost -> arrive/autorun")
                self._arrive_probe_until = now + float(quests.get("arrive_f_probe_sec", 12))
                self._arrive_f_count = 0
        elif path_suppressed:
            path_cue, path_water = None, False

        # Long travel: do not timer-cancel into combat. Only hard cap / real arrival.
        travel_combat_after = float(quests.get("autorun_allow_combat_after_sec", 0))
        if self._autorun_traveling and travel_max > 0 and now - last_autorun >= travel_max:
            self.clear_autorun_travel("travel max")
            self._arrive_probe_until = now + float(quests.get("arrive_f_probe_sec", 12))
            self._arrive_f_count = 0
        elif (
            self._autorun_traveling
            and travel_combat_after > 0
            and now - last_autorun >= travel_combat_after
        ):
            if path_on and path_cue and path_cue.found and bool(quests.get("path_extend_travel", True)):
                self._steer_along_path(path_cue, path_water, now)
                return
            self.clear_autorun_travel("allow combat")
            self._arrive_probe_until = now + float(quests.get("arrive_f_probe_sec", 12))
            self._arrive_f_count = 0

        traveling = skip_combat and self._autorun_traveling
        if traveling:
            self._quest_click_pending = False
            # Refresh Alt+1 periodically — game may cancel long autorun mid-route.
            refresh = float(quests.get("autorun_refresh_sec", 55))
            if refresh > 0 and now - last_autorun >= refresh:
                log.info("questing: refresh long autorun (%.0fs)", refresh)
                self._send_autorun()
            if self._has_world_interact():
                self.clear_autorun_travel("travel interact")
                self._combat_lock_until = 0.0
                key = quests.get("dialog_key", "f")
                if self.inp.press(key):
                    self._last_interact = now
                    log.info("questing: interact during travel")
                return
            # Only break travel for a real HP bar — not quest diamonds on the road.
            if has_live:
                log.info("questing: live target during travel -> fight")
                self.clear_autorun_travel("travel fight")
                self._fight_tick(now)
                return
            if path_on and path_cue and path_cue.found:
                self._steer_along_path(path_cue, path_water, now)
                return
            if now - getattr(self, "_last_travel_f", -1e9) >= float(quests.get("dialog_repeat_sec", 0.35)):
                if self._dialog_template_visible():
                    self._last_travel_f = now
                    self.begin_dialog_hold("travel dialog")
                    self.handle_dialog(ctx)
            return

        if self._quest_click_pending:
            self._send_autorun()
            return

        # Arrived: F only if Talk/Interact is visible. Blind soft-probe F removed (hit mobs).
        if now < float(getattr(self, "_arrive_probe_until", 0.0)):
            if self._has_kill_marker() or self._has_combat_target():
                self._arrive_probe_until = 0.0
                self._fight_tick(now)
                return
            if path_on:
                path_cue, path_water = self._sense_path(now)
                if path_cue and path_cue.found:
                    self._arrive_probe_until = 0.0
                    self._steer_along_path(path_cue, path_water, now)
                    return
            every = float(quests.get("arrive_f_every_sec", 1.0))
            if self._has_world_interact():
                if now - getattr(self, "_last_interact", -1e9) >= every:
                    key = quests.get("dialog_key", "f")
                    if self.inp.press(key):
                        self._last_interact = now
                        log.info("questing: arrive F (talk/interact prompt)")
                return
            # No prompt and no mobs — wait out probe window, then re-autorun.
            return

        if self._try_quest_interact(quests, now):
            return

        # No kill diamonds left — push next quest objective (do not farm random Tab targets).
        if now - last_autorun >= float(quests.get("autorun_repeat_sec", 20)):
            self._quest_click_pending = True
            self._send_autorun()
        elif now - last_autorun >= float(quests.get("interact_after_sec", 6)):
            self._try_quest_interact(quests, now)

    def handle_dialog(self, ctx: StateContext) -> None:
        self._quest_click_pending = False
        self.clear_autorun_travel("dialog")
        visible = self._dialog_template_visible()
        self.note_dialog_template(visible)
        # Keep mashing F while hold is live — cinematic/Complete UI flickers templates.
        if not visible and not self.in_dialog_hold():
            return
        if visible:
            self.refresh_dialog_hold()
        now = time.monotonic()
        interval = dialog_repeat_sec(self.cfg)
        if now - self._last_dialog_press < interval:
            return
        self._last_dialog_press = now
        key = dialog_key_from_config(self.cfg)
        log.info("dialog: press key %s%s", key, "" if visible else " (hold)")
        self.inp.press(key)

    def handle_cutscene(self, ctx: StateContext, now: float) -> None:
        self.clear_autorun_travel("cutscene")
        quests = self.cfg.get("quests", {})
        if self._cutscene_seen_at is None:
            self._cutscene_seen_at = now
        watch = float(quests.get("cutscene_watch_sec", 0))
        if now - self._cutscene_seen_at < watch:
            return
        max_esc = int(quests.get("cutscene_max_esc", 3))
        esc_interval = float(quests.get("cutscene_esc_interval_sec", 3.0))
        if self._cutscene_esc_count >= max_esc:
            log.info("cutscene: ESC budget exhausted (%s); waiting", max_esc)
            return
        if now - self._last_esc_at < esc_interval:
            return
        key = str(quests.get("cutscene_skip_key", "esc"))
        self._last_esc_at = now
        self._cutscene_esc_count += 1
        log.info("cutscene: press %s (%s/%s)", key, self._cutscene_esc_count, max_esc)
        self.inp.press(key)

    def estimate_mana(self) -> float | None:
        cal = self.cfg.get("combat", {}).get("mana_calibration")
        if not cal:
            return None
        try:
            bar = self.vision.capture_client("mana_bar")
        except Exception:
            return None
        return estimate_hp_fraction(bar, cal)

    def _target_hp_red(self) -> float:
        try:
            bar = self.vision.capture_client("target_hp")
            return float(((bar[:, :, 2] > 150) & (bar[:, :, 1] < 90)).mean())
        except Exception:
            return 0.0

    def _has_world_interact(self) -> bool:
        """World F prompt: Interact (chest/gears) or Talk (NPC)."""
        if self.vision.match_template("talk_prompt").found:
            return True
        if self.vision.match_template("interact_prompt").found:
            return True
        # Fallback: prompt scale varies; search center band.
        try:
            full = self.vision.capture_full_client()
            if full is None:
                return False
            h = full.shape[0]
            hay = full[int(h * 0.25) : int(h * 0.75), :]
            m = self.vision.match_template_multiscale("interact_prompt", hay=hay)
            return bool(m and m.found)
        except Exception:
            return False

    def _has_kill_marker(self) -> bool:
        """Yellow quest diamond over a mob — never when F Talk/Interact is up (chest/NPC)."""
        if "quest_mob_marker" not in (self.cfg.get("templates") or {}):
            return False
        if self._has_world_interact():
            return False
        return bool(self.vision.match_template("quest_mob_marker").found)

    def _target_red_min(self) -> float:
        return float(self.cfg.get("combat", {}).get("target_red_min", 0.08))

    def _has_combat_target(self) -> bool:
        """Quest kill diamond or target-frame HUD — not raw red (too many false positives)."""
        if self._has_kill_marker():
            return True
        return bool(self.vision.match_template("combat_target").found)

    def _attack_target(self, now: float) -> None:
        """Micro-pulse R (and T) — short down/up re-triggers nearest-target better than hold."""
        combat = self.cfg.get("combat", {})
        mana_key = str(combat.get("mana_skill_key", "t") or "")
        atk = str(combat.get("attack_key", "r") or "")
        hold = float(combat.get("attack_pulse_hold_sec", 0.06))
        gap = float(combat.get("attack_pulse_gap_sec", 0.02))
        spam = max(1, int(combat.get("attack_spam", 8)))
        mana_thr = float(combat.get("mana_threshold", 0.05))
        mana = self.estimate_mana()
        use_t = bool(mana_key) and (mana is None or mana >= mana_thr)
        pulse = getattr(self.inp, "pulse", None)
        for i in range(spam):
            if use_t and i % 2 == 0:
                if callable(pulse):
                    pulse(mana_key, hold * 0.8, gap)
                else:
                    self.inp.press(mana_key)
                    time.sleep(gap)
            if atk:
                if callable(pulse):
                    pulse(atk, hold, gap)
                else:
                    self.inp.press(atk)
                    time.sleep(gap)
        # Heal while fighting if HP low.
        self._maybe_heal(now)

    def _maybe_heal(self, now: float) -> None:
        combat = self.cfg.get("combat", {})
        if not bool(combat.get("auto_heal", True)):
            return
        every = float(combat.get("heal_every_sec", 3.5))
        if now - float(getattr(self, "_last_heal", -1e9)) < every:
            return
        hp = self._estimate_hp()
        thr = float(combat.get("hp_threshold", 0.45))
        if hp is None or hp >= thr:
            return
        key = str(combat.get("potion_key", "0") or "")
        if not key:
            return
        if self.inp.press(key):
            self._last_heal = now
            log.info("combat: heal %s (hp~%.2f)", key, hp)

    def _loot_after_combat(self, now: float) -> None:
        combat = self.cfg.get("combat", {})
        if not bool(combat.get("auto_loot", True)):
            return
        key = str(combat.get("loot_key", "z") or "")
        if not key:
            return
        n = max(1, int(combat.get("loot_press_count", 2)))
        gap = float(combat.get("loot_gap_sec", 0.12))
        for _ in range(n):
            self.inp.press(key)
            time.sleep(gap)
        log.info("combat: loot %sx %s", n, key)

    def _resume_quest_after_combat(self, now: float) -> None:
        self.force_release_inputs("combat clear")
        self._loot_after_combat(now)
        self._combat_lock_until = 0.0
        self._no_target_streak = 0
        self.clear_autorun_travel("combat clear")
        log.info("questing: mobs cleared -> autorun next objective")
        self._quest_click_pending = True
        self._arrive_probe_until = now + float(self.cfg.get("quests", {}).get("arrive_f_probe_sec", 12))
        self._send_autorun()

    def _fight_tick(self, now: float) -> bool:
        """Burn current target to 0 HP; Tab only when no live target. Returns True if still fighting."""
        self._quest_click_pending = False
        self.clear_autorun_travel("fighting")
        quests = self.cfg.get("quests", {})
        combat = self.cfg.get("combat", {})
        red = self._target_hp_red()
        red_min = self._target_red_min()
        red_ok = red >= red_min
        # Any visible red = still on a mob (finish it); don't Tab/dash mid-kill.
        red_alive = red >= float(combat.get("target_red_dead", 0.02))
        hud_tgt = self.vision.match_template("combat_target").found
        kill_mark = self._has_kill_marker()
        recently_focused = now - float(getattr(self, "_last_focus_red_at", 0.0)) < float(
            quests.get("focus_stick_sec", 3.0)
        )

        # Stick / finish target — never Tab, never unstick-dash while HP still shows.
        if red_ok or hud_tgt or (red_alive and recently_focused) or (red_alive and now < float(getattr(self, "_combat_lock_until", 0.0))):
            if red_alive:
                self._last_focus_red_at = now
            self._no_target_streak = 0
            self._fight_no_red_streak = 0
            self._combat_lock_until = now + float(quests.get("combat_lock_sec", 14))
            atk_every = float(quests.get("attack_every_sec", 0.0))
            if atk_every <= 0 or now - getattr(self, "_last_attack_burst", -1e9) >= atk_every:
                self._last_attack_burst = now
                self._attack_target(now)
            if now - float(getattr(self, "_last_fight_log", 0.0)) >= 1.2:
                self._last_fight_log = now
                log.info("questing: focus target red=%.2f hud=%s (no tab)", red, hud_tgt)
            return True

        # Abort fight only for clear Talk.
        talk = self.vision.match_template("talk_prompt")
        if talk.found and not kill_mark:
            log.info("questing: fight aborted — Talk prompt visible")
            self._combat_lock_until = 0.0
            key = quests.get("dialog_key", "f")
            self.inp.press(key)
            self._last_interact = now
            return False

        # No live HP: prefer attack-pulse acquire (AION2 nearest-target on attack), then Tab.
        tab_every = float(quests.get("tab_every_sec", 5.0))
        if now - getattr(self, "_last_tab", -1e9) >= tab_every:
            self._last_tab = now
            # Attack key often locks nearest mob without Tab (less pack aggro).
            if bool(combat.get("acquire_with_attack", True)):
                self._attack_target(now)
                time.sleep(0.08)
                red = self._target_hp_red()
                red_ok = red >= red_min
                red_alive = red >= float(combat.get("target_red_dead", 0.02))
                hud_tgt = self.vision.match_template("combat_target").found
                if red_ok or hud_tgt or red_alive:
                    self._last_focus_red_at = now
                    self._no_target_streak = 0
                    self._fight_no_red_streak = 0
                    self._combat_lock_until = now + float(quests.get("combat_lock_sec", 14))
                    log.info("questing: acquire via attack red=%.2f", red)
                    return True
            tab_key = str(combat.get("tab_target_key", "tab"))
            if self.inp.press(tab_key):
                time.sleep(0.12)
            red = self._target_hp_red()
            red_ok = red >= red_min
            red_alive = red >= float(combat.get("target_red_dead", 0.02))
            hud_tgt = self.vision.match_template("combat_target").found
            log.info(
                "questing: acquire tab red=%.2f kill_mark=%s hud=%s",
                red,
                kill_mark,
                hud_tgt,
            )
            if red_ok or hud_tgt or red_alive:
                self._last_focus_red_at = now
                self._no_target_streak = 0
                self._fight_no_red_streak = 0
                self._combat_lock_until = now + float(quests.get("combat_lock_sec", 14))
                self._attack_target(now)
                self._last_attack_burst = now
                return True

        if kill_mark and not red_alive and not hud_tgt:
            stuck = int(getattr(self, "_fight_no_red_streak", 0)) + 1
            self._fight_no_red_streak = stuck
            if stuck == 1:
                key = quests.get("dialog_key", "f")
                log.info("questing: diamond w/o HP -> try F (chest?)")
                self.inp.press(key)
                self._last_interact = now
                return True
            if stuck == 2:
                # Single taps only — double A/D = dash/evade in AION2.
                log.info("questing: corner unstick (S + turn, no dash)")
                self.inp.press("s")
                time.sleep(0.12)
                self.inp.press("s")
                time.sleep(0.12)
                self.inp.press("a")
                time.sleep(0.2)
                self.inp.press("w")
                return True
            log.info("questing: phantom kill-mark / stuck corner -> leave + Alt+1")
            self._fight_no_red_streak = 0
            self._combat_lock_until = 0.0
            self._release_forward()
            self._resume_quest_after_combat(now)
            return False

        self._fight_no_red_streak = 0
        streak = int(getattr(self, "_no_target_streak", 0)) + 1
        self._no_target_streak = streak
        need = int(quests.get("combat_clear_ticks", 4))
        if streak >= need and now >= float(getattr(self, "_combat_lock_until", 0.0)):
            self._resume_quest_after_combat(now)
            return False
        # Still in lock with no red: keep pressing R (don't walk away).
        if now < float(getattr(self, "_combat_lock_until", 0.0)):
            self._attack_target(now)
            self._last_attack_burst = now
            return True
        return True

    def handle_combat(self, ctx: StateContext, now: float) -> None:
        """Legacy combat state — same stick-to-target rules."""
        self._fight_tick(now)
        combat = self.cfg["combat"]
        hp = self._estimate_hp()
        if hp is not None and hp < float(combat["hp_threshold"]):
            self.inp.press(combat["potion_key"])

    def handle_death(self, ctx: StateContext) -> None:
        self.clear_autorun_travel("death")
        now = time.monotonic()
        # Tip overlays (Flight etc.) often hide HP → false death.
        if self._try_dismiss_esc_close(now):
            return
        # Misclassified cinematic: if F-prompt is up, advance instead of idling.
        if self._dialog_template_visible():
            self.begin_dialog_hold("death->dialog")
            self.handle_dialog(ctx)
            return
        # Journal / book UI often hides HP → false death_hp. Esc closes it.
        if not self.vision.match_template("death_free_res").found:
            now = time.monotonic()
            if now - getattr(self, "_last_false_death_esc", -1e9) >= 0.8:
                self._last_false_death_esc = now
                log.info("death: no res UI -> Esc (likely journal/overlay)")
                self.inp.press("esc")
                time.sleep(0.15)
                self.inp.press("esc")
            return
        if not self._death_shot_saved and cv2 is not None:
            try:
                img = self.vision.capture_client("death_window")
                auto = self.base / self.cfg["paths"]["templates"] / "_auto"
                auto.mkdir(parents=True, exist_ok=True)
                ts = datetime.now(timezone.utc).strftime("%Y%m%d-%H%M%S")
                cv2.imwrite(str(auto / f"death_{ts}.png"), img)
                self._death_shot_saved = True
                log.info("auto-learn death screenshot %s", auto)
            except Exception as exc:
                log.debug("death auto-capture skipped: %s", exc)

    def skill_tip_suppressed(self) -> bool:
        return time.monotonic() < float(getattr(self, "_skill_tip_suppress_until", 0.0))

    def reset_level_up_attempts(self) -> None:
        self._level_up_attempts = 0

    def _try_dismiss_esc_close(self, now: float) -> bool:
        """Flight / tip windows with Esc Close (not the main Esc menu)."""
        templates = self.cfg.get("templates") or {}
        if "esc_close" not in templates:
            return False
        # Never Esc mid-fight — opens menu / cancels target.
        if now < float(getattr(self, "_combat_lock_until", 0.0)):
            return False
        m = self.vision.match_template("esc_close")
        found = bool(m.found)
        if not found:
            try:
                tip = self.vision.capture_client("tip_window")
                m2 = self.vision.match_template_multiscale("esc_close", hay=tip)
                found = bool(m2 and m2.found)
            except Exception:
                found = False
        if not found:
            return False
        if now - float(getattr(self, "_last_esc_close", -1e9)) < 0.7:
            return True
        self._last_esc_close = now
        self._quest_click_pending = False
        self.clear_autorun_travel("esc tip")
        self._release_forward()
        self._path_following = False
        log.info("tip: esc_close -> press esc")
        self.inp.press("esc")
        return True

    def _try_dismiss_game_menu(self, now: float) -> bool:
        """Close main Esc-menu with Esc only — never open skill book (K)."""
        if "game_menu" not in (self.cfg.get("templates") or {}):
            return False
        if now < float(getattr(self, "_combat_lock_until", 0.0)):
            return False
        m = self.vision.match_template("game_menu")
        if not m.found:
            return False
        if now - float(getattr(self, "_last_esc_close", -1e9)) < 0.9:
            return True
        self._last_esc_close = now
        self._quest_click_pending = False
        self.clear_autorun_travel("game menu")
        self._release_forward()
        log.info("menu: game_menu -> press esc (no K)")
        self.inp.press("esc")
        return True

    def handle_level_up(self, ctx: StateContext) -> None:
        skills = self.cfg.get("skills_ui", {})
        now = time.monotonic()
        # Flight / tip windows: Esc Close, do not open skill book.
        if self._try_dismiss_esc_close(now):
            return
        if now - getattr(self, "_last_level_up_action", 0.0) < float(skills.get("action_cooldown_sec", 1.2)):
            return
        self._last_level_up_action = now
        self._quest_click_pending = False
        self.clear_autorun_travel("level_up")

        # Confirm / guide-exit modals use [F] — never loop K here.
        if self._dialog_template_visible() or self.vision.match_template("confirm_f").found:
            self.begin_dialog_hold("confirm during level_up")
            key = dialog_key_from_config(self.cfg)
            log.info("level_up: confirm/dialog visible -> %s", key)
            self.inp.press(key)
            self._level_up_attempts = 0
            return

        attempts = int(getattr(self, "_level_up_attempts", 0))
        if attempts >= 2:
            # Esc on a guide often opens "exit guide? [F] Confirm" — press F.
            log.info("level_up: stuck after %s tries; press F then Esc", attempts)
            self.inp.press(dialog_key_from_config(self.cfg))
            time.sleep(0.35)
            self.inp.press(str(skills.get("close_key", "esc")))
            self._skill_tip_suppress_until = now + 60.0
            self._level_up_attempts = 0
            return

        self._level_up_attempts = attempts + 1
        open_key = str(skills.get("open_key", "k"))
        confirm = str(skills.get("learn_confirm_key", "enter"))
        close_key = str(skills.get("close_key", "esc"))
        log.info(
            "level_up/skill tip (%s/2): press %s -> %s -> %s",
            self._level_up_attempts,
            open_key,
            confirm,
            close_key,
        )
        self.inp.press(open_key)
        time.sleep(0.45)
        self.inp.press(confirm)
        time.sleep(0.35)
        self.inp.press(close_key)

    def estimate_hp(self) -> float | None:
        cal = self.cfg.get("combat", {}).get("hp_calibration")
        if not cal:
            return None
        try:
            bar = self.vision.capture_client("hp_bar")
        except Exception:
            return None
        return estimate_hp_fraction(bar, cal)

    def _estimate_hp(self) -> float | None:
        return self.estimate_hp()

    def handle_stuck(self, ctx: StateContext, fail_count: int) -> None:
        bot = self.cfg["bot"]
        log.info("stuck recovery attempt %s (re-click quest tracker)", fail_count)
        self.inp.press("space")
        self.inp.press("a")
        time.sleep(0.2)
        self.inp.press("d")
        if fail_count >= int(bot["stuck_max_retries"]):
            self.inp.press(bot["return_scroll_key"])
        self.request_quest_click()
        self.handle_questing(ctx)