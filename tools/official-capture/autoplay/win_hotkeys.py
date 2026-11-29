"""Global Win32 RegisterHotKey pump (works when game has focus / Interception)."""
from __future__ import annotations

import ctypes
import logging
import threading
from ctypes import wintypes
from typing import Callable

log = logging.getLogger(__name__)

user32 = ctypes.windll.user32
kernel32 = ctypes.windll.kernel32

WM_HOTKEY = 0x0312
WM_QUIT = 0x0012
VK_MAP = {
    "f1": 0x70,
    "f2": 0x71,
    "f3": 0x72,
    "f4": 0x73,
    "f5": 0x74,
    "f6": 0x75,
    "f7": 0x76,
    "f8": 0x77,
    "f9": 0x78,
    "f10": 0x79,
    "f11": 0x7A,
    "f12": 0x7B,
}


class WinHotkeyPump:
    def __init__(self) -> None:
        self._thread: threading.Thread | None = None
        self._tid: int | None = None
        self._stop = threading.Event()
        self._bindings: list[tuple[int, str, Callable[[], None]]] = []

    def add(self, combo: str, callback: Callable[[], None]) -> None:
        key = combo.strip().lower().replace(" ", "")
        if "+" in key:
            # modifiers not needed for plain F9/F10; ignore for now
            key = key.split("+")[-1]
        vk = VK_MAP.get(key)
        if vk is None:
            log.warning("win hotkey unsupported combo %s", combo)
            return
        hid = len(self._bindings) + 1
        self._bindings.append((hid, combo, callback))

    def start(self) -> None:
        if self._thread and self._thread.is_alive():
            return
        if not self._bindings:
            return
        self._stop.clear()
        self._thread = threading.Thread(target=self._run, name="win-hotkeys", daemon=True)
        self._thread.start()

    def stop(self) -> None:
        self._stop.set()
        tid = self._tid
        if tid:
            user32.PostThreadMessageW(tid, WM_QUIT, 0, 0)
        if self._thread and self._thread.is_alive():
            self._thread.join(timeout=2.0)

    def _run(self) -> None:
        self._tid = kernel32.GetCurrentThreadId()
        registered: list[int] = []
        try:
            for hid, combo, _cb in self._bindings:
                key = combo.strip().lower().split("+")[-1]
                vk = VK_MAP[key]
                if not user32.RegisterHotKey(None, hid, 0, vk):
                    log.warning("RegisterHotKey failed for %s (err=%s)", combo, ctypes.GetLastError())
                else:
                    registered.append(hid)
                    log.info("RegisterHotKey ok: %s", combo)
            msg = wintypes.MSG()
            while not self._stop.is_set() and user32.GetMessageW(ctypes.byref(msg), None, 0, 0) != 0:
                if msg.message == WM_HOTKEY:
                    hid = int(msg.wParam)
                    for bid, combo, cb in self._bindings:
                        if bid == hid:
                            try:
                                cb()
                            except Exception:
                                log.exception("hotkey callback %s failed", combo)
                            break
                user32.TranslateMessage(ctypes.byref(msg))
                user32.DispatchMessageW(ctypes.byref(msg))
        finally:
            for hid in registered:
                user32.UnregisterHotKey(None, hid)
            self._tid = None
