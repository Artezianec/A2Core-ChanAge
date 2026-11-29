"""Hardware input via Interception driver (Windows only)."""
from __future__ import annotations

import logging
import time
from dataclasses import dataclass
from typing import Callable, Sequence

log = logging.getLogger(__name__)

try:
    import interception as _interception
except ImportError:
    _interception = None  # type: ignore


@dataclass
class InputConfig:
    keyboard_device: int = 0
    mouse_device: int = 12
    switch_layout_hotkey: Sequence[str] = ("ctrl", "shift")
    dry_run: bool = False


class InterceptionInput:
    def __init__(
        self,
        cfg: InputConfig,
        click_guard: Callable[[int, int], bool] | None = None,
        input_allowed: Callable[[], bool] | None = None,
        on_input_blocked: Callable[[], None] | None = None,
        on_action: Callable[[str], None] | None = None,
    ):
        self.cfg = cfg
        self.click_guard = click_guard or (lambda _x, _y: True)
        self.input_allowed = input_allowed or (lambda: True)
        self.on_input_blocked = on_input_blocked or (lambda: None)
        self.on_action = on_action or (lambda _m: None)
        self._ready = False
        if cfg.dry_run:
            log.info("dry-run: interception disabled")
            return
        if _interception is None:
            raise RuntimeError("interception-python not installed")
        _interception.set_devices(keyboard=cfg.keyboard_device, mouse=cfg.mouse_device)
        self._ready = True
        log.info(
            "interception devices keyboard=%s mouse=%s",
            cfg.keyboard_device,
            cfg.mouse_device,
        )

    def _blocked(self) -> bool:
        if self.input_allowed():
            return False
        self.on_input_blocked()
        return True

    def ensure_english_layout(self) -> bool:
        if self.cfg.dry_run:
            log.info("dry-run: would switch keyboard layout (ctrl+shift)")
            return True
        return self.hotkey(*self.cfg.switch_layout_hotkey)

    def hotkey(self, *keys: str) -> bool:
        if self._blocked():
            return False
        label = "+".join(keys)
        if self.cfg.dry_run:
            log.info("dry-run hotkey %s", keys)
            self.on_action(f"hotkey {label}")
            return True
        log.info("hotkey %s", label)
        for key in keys:
            _interception.key_down(key)
        time.sleep(0.05)
        for key in reversed(keys):
            _interception.key_up(key)
        self.on_action(f"hotkey {label}")
        return True

    def press(self, key: str) -> bool:
        if self._blocked():
            return False
        if self.cfg.dry_run:
            log.info("dry-run press key %s", key)
            self.on_action(f"key {key}")
            return True
        log.info("press key %s", key)
        _interception.press(key)
        self.on_action(f"key {key}")
        return True

    def click(self, x: int, y: int, button: str = "left") -> bool:
        if self._blocked():
            return False
        if not self.click_guard(x, y):
            log.warning("click blocked by blacklist at (%s, %s)", x, y)
            return False
        if self.cfg.dry_run:
            log.info("dry-run click at (%s, %s) button=%s", x, y, button)
            self.on_action(f"click ({x},{y})")
            return True
        log.info("click at (%s, %s) button=%s", x, y, button)
        _interception.move_to(x, y)
        time.sleep(0.05)
        _interception.click(button=button)
        self.on_action(f"click ({x},{y})")
        return True

    def move(self, x: int, y: int) -> bool:
        if self._blocked():
            return False
        if self.cfg.dry_run:
            log.info("dry-run move (%s, %s)", x, y)
            return True
        _interception.move_to(x, y)
        return True

    def move_relative(self, dx: int, dy: int = 0) -> bool:
        if self._blocked():
            return False
        if self.cfg.dry_run:
            log.info("dry-run move_relative (%s, %s)", dx, dy)
            return True
        _interception.move_relative(int(dx), int(dy))
        return True

    def key_down(self, key: str) -> bool:
        if self._blocked():
            return False
        if self.cfg.dry_run:
            log.info("dry-run key_down %s", key)
            return True
        _interception.key_down(key)
        return True

    def key_up(self, key: str) -> bool:
        if self._blocked():
            return False
        if self.cfg.dry_run:
            log.info("dry-run key_up %s", key)
            return True
        _interception.key_up(key)
        return True

    def mouse_down(self, button: str = "right") -> bool:
        if self._blocked():
            return False
        if self.cfg.dry_run:
            log.info("dry-run mouse_down %s", button)
            return True
        _interception.mouse_down(button)  # type: ignore[arg-type]
        return True

    def mouse_up(self, button: str = "right") -> bool:
        if self._blocked():
            return False
        if self.cfg.dry_run:
            log.info("dry-run mouse_up %s", button)
            return True
        _interception.mouse_up(button)  # type: ignore[arg-type]
        return True

    def pulse(self, key: str, hold_sec: float = 0.08, gap_sec: float = 0.02) -> bool:
        """Micro-pulse key (down/hold/up) — better target re-acquire than a static hold."""
        if self._blocked():
            return False
        if self.cfg.dry_run:
            log.info("dry-run pulse key %s hold=%.3f", key, hold_sec)
            self.on_action(f"pulse {key}")
            return True
        _interception.key_down(key)
        time.sleep(max(0.01, hold_sec))
        _interception.key_up(key)
        if gap_sec > 0:
            time.sleep(gap_sec)
        self.on_action(f"pulse {key}")
        return True

    def force_release_all(self) -> None:
        """Clear stuck WASD/Shift/mouse — UE5 can latch synthetic holds."""
        if self.cfg.dry_run:
            log.info("dry-run force_release_all")
            return
        if not self._ready:
            return
        for key in ("w", "a", "s", "d", "shift", "space", "r", "t"):
            try:
                _interception.key_up(key)
            except Exception:
                pass
        for btn in ("left", "right"):
            try:
                _interception.mouse_up(btn)  # type: ignore[arg-type]
            except Exception:
                pass