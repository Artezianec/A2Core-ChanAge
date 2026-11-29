"""Bind to the AION2 game window (Windows, ctypes/pywin32-free)."""
from __future__ import annotations

import logging
import sys
from dataclasses import dataclass
from typing import Any

log = logging.getLogger(__name__)

_AION_PROCESS_HINTS = ("aion2.exe", "aion2-win64-shipping.exe")

_dpi_done = False


@dataclass(frozen=True)
class ClientRect:
    left: int
    top: int
    width: int
    height: int

    def as_tuple(self) -> tuple[int, int, int, int]:
        return self.left, self.top, self.width, self.height


@dataclass
class WindowEntry:
    hwnd: int
    title: str
    process_exe: str

    def label(self) -> str:
        return f"{self.title} — {self.process_exe}"


def ensure_dpi_awareness() -> None:
    global _dpi_done
    if _dpi_done or sys.platform != "win32":
        return
    try:
        import ctypes

        ctypes.windll.shcore.SetProcessDpiAwareness(2)  # PROCESS_PER_MONITOR_DPI_AWARE
    except Exception:
        try:
            import ctypes

            ctypes.windll.user32.SetProcessDPIAware()
        except Exception as exc:
            log.debug("DPI awareness not set: %s", exc)
    _dpi_done = True


def _win32():
    if sys.platform != "win32":
        return None
    import ctypes
    from ctypes import wintypes

    user32 = ctypes.windll.user32
    kernel32 = ctypes.windll.kernel32
    psapi = ctypes.windll.psapi
    return user32, kernel32, psapi, wintypes, ctypes


def list_visible_top_level_windows() -> list[WindowEntry]:
    if sys.platform != "win32":
        return []
    w = _win32()
    if not w:
        return []
    user32, kernel32, psapi, wintypes, ctypes = w
    entries: list[WindowEntry] = []

    @ctypes.WINFUNCTYPE(ctypes.c_bool, wintypes.HWND, wintypes.LPARAM)
    def enum_cb(hwnd, _lparam):
        if not user32.IsWindowVisible(hwnd):
            return True
        length = user32.GetWindowTextLengthW(hwnd)
        if length <= 0:
            return True
        buf = ctypes.create_unicode_buffer(length + 1)
        user32.GetWindowTextW(hwnd, buf, length + 1)
        title = buf.value.strip()
        if not title:
            return True
        pid = wintypes.DWORD()
        user32.GetWindowThreadProcessId(hwnd, ctypes.byref(pid))
        exe = _process_exe_for_pid(kernel32, psapi, int(pid.value))
        entries.append(WindowEntry(int(hwnd), title, exe))
        return True

    user32.EnumWindows(enum_cb, 0)
    entries.sort(key=lambda e: e.title.lower())
    return entries


def _process_exe_for_pid(kernel32, psapi, pid: int) -> str:
    import ctypes

    PROCESS_QUERY_LIMITED_INFORMATION = 0x1000
    h = kernel32.OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, False, pid)
    if not h:
        return f"pid:{pid}"
    try:
        buf = ctypes.create_unicode_buffer(512)
        size = ctypes.c_uint(512)
        if hasattr(kernel32, "QueryFullProcessImageNameW"):
            ok = kernel32.QueryFullProcessImageNameW(h, 0, buf, ctypes.byref(size))
            if ok:
                return buf.value.rsplit("\\", 1)[-1].lower()
        if psapi.GetModuleFileNameExW(h, None, buf, 512):
            return buf.value.rsplit("\\", 1)[-1].lower()
    except Exception:
        pass
    finally:
        kernel32.CloseHandle(h)
    return f"pid:{pid}"


def auto_select_aion_entry(entries: list[WindowEntry]) -> WindowEntry | None:
    for hint in _AION_PROCESS_HINTS:
        for e in entries:
            if hint in e.process_exe.lower():
                return e
    for e in entries:
        if "aion" in e.title.lower() or "aion" in e.process_exe.lower():
            return e
    return None


def parse_game_window_cfg(cfg: dict[str, Any]) -> tuple[str | None, str | None]:
    gw = cfg.get("game_window") or {}
    proc = gw.get("process") or cfg.get("window", {}).get("process")
    title_contains = gw.get("title_contains") or cfg.get("window", {}).get("title")
    return (str(proc).lower() if proc else None, str(title_contains) if title_contains else None)


def find_hwnd_by_config(cfg: dict[str, Any], entries: list[WindowEntry] | None = None) -> int | None:
    if sys.platform != "win32":
        return None
    proc_need, title_need = parse_game_window_cfg(cfg)
    if not proc_need and not title_need:
        return None
    pool = entries if entries is not None else list_visible_top_level_windows()
    for e in pool:
        if proc_need and proc_need not in e.process_exe.lower():
            continue
        if title_need and title_need.lower() not in e.title.lower():
            continue
        return e.hwnd
    return None


def get_client_rect_screen(hwnd: int) -> ClientRect | None:
    if sys.platform != "win32" or not hwnd:
        return None
    w = _win32()
    if not w:
        return None
    user32, _, _, wintypes, ctypes = w
    if not user32.IsWindow(hwnd):
        return None
    rect = wintypes.RECT()
    if not user32.GetClientRect(hwnd, ctypes.byref(rect)):
        return None
    pt = wintypes.POINT(rect.left, rect.top)
    user32.ClientToScreen(hwnd, ctypes.byref(pt))
    w = int(rect.right - rect.left)
    h = int(rect.bottom - rect.top)
    if w <= 0 or h <= 0:
        return None
    return ClientRect(int(pt.x), int(pt.y), w, h)


def is_minimized(hwnd: int) -> bool:
    if sys.platform != "win32":
        return False
    w = _win32()
    if not w:
        return False
    user32, _, _, _, _ = w
    return bool(user32.IsIconic(hwnd))


def is_foreground(hwnd: int) -> bool:
    if sys.platform != "win32":
        return True
    w = _win32()
    if not w:
        return True
    user32, _, _, _, _ = w
    return int(user32.GetForegroundWindow()) == int(hwnd)


def bring_to_front(hwnd: int) -> bool:
    """Try to focus the game window despite Windows foreground lock."""
    if sys.platform != "win32":
        return True
    w = _win32()
    if not w:
        return False
    user32, kernel32, _, wintypes, ctypes = w
    if is_foreground(hwnd):
        return True
    try:
        fg = user32.GetForegroundWindow()
        cur_tid = kernel32.GetCurrentThreadId()
        target_tid = user32.GetWindowThreadProcessId(hwnd, None)
        fg_tid = user32.GetWindowThreadProcessId(fg, None) if fg else 0
        attached = []
        if fg_tid and fg_tid != target_tid:
            user32.AttachThreadInput(cur_tid, target_tid, True)
            user32.AttachThreadInput(fg_tid, target_tid, True)
            attached = [cur_tid, fg_tid]
        user32.ShowWindow(hwnd, 9)  # SW_RESTORE
        user32.BringWindowToTop(hwnd)
        user32.SetForegroundWindow(hwnd)
        for tid in attached:
            user32.AttachThreadInput(tid, target_tid, False)
        if is_foreground(hwnd):
            return True
        # AllowSetForegroundWindow(ASFW_ANY) when available
        ASFW_ANY = ctypes.c_uint(-1)
        if hasattr(user32, "AllowSetForegroundWindow"):
            user32.AllowSetForegroundWindow(ASFW_ANY)
            user32.SetForegroundWindow(hwnd)
        if is_foreground(hwnd):
            return True
        # Simulate brief Alt tap (common workaround)
        VK_MENU = 0x12
        KEYEVENTF_KEYUP = 0x0002
        user32.keybd_event(VK_MENU, 0, 0, 0)
        user32.keybd_event(VK_MENU, 0, KEYEVENTF_KEYUP, 0)
        user32.SetForegroundWindow(hwnd)
        ok = is_foreground(hwnd)
        if not ok:
            log.info("SetForegroundWindow still blocked (focus game manually or run elevated)")
        return ok
    except Exception as exc:
        log.info("bring_to_front failed: %s", exc)
        return False


@dataclass
class GameWindowTracker:
    """Polls the configured game window each tick."""

    cfg: dict[str, Any]
    bring_to_front: bool = False
    hwnd: int | None = None
    client: ClientRect | None = None
    bound_title: str = ""
    bound_process: str = ""
    status: str = "unbound"
    _logged_input_block: bool = False
    just_became_ready: bool = False

    def log_input_blocked(self) -> None:
        if self._logged_input_block:
            return
        log.info("waiting: game not foreground (inputs skipped until you focus the game)")
        self._logged_input_block = True

    def refresh_binding(self) -> None:
        entries = list_visible_top_level_windows()
        hwnd = find_hwnd_by_config(self.cfg, entries)
        self.hwnd = hwnd
        if hwnd is None:
            self.client = None
            self.status = "waiting for game window"
            return
        for e in entries:
            if e.hwnd == hwnd:
                self.bound_title = e.title
                self.bound_process = e.process_exe
                break
        self.client = get_client_rect_screen(hwnd)
        if self.client is None:
            self.status = "waiting for game window"
        elif self.status not in ("ready", "bound"):
            self.status = "bound"
        elif self.status != "ready":
            self.status = "bound"

    def update(self) -> bool:
        """Refresh geometry; return True when input/vision against game is allowed."""
        was_ready = self.status == "ready"
        self.just_became_ready = False
        self.refresh_binding()
        if self.hwnd is None or self.client is None:
            return False
        if is_minimized(self.hwnd):
            self.status = "waiting for game window (minimized)"
            return False
        allow_bg = bool(self.cfg.get("bot", {}).get("allow_input_when_bound", True))
        if not is_foreground(self.hwnd):
            if self.bring_to_front:
                if bring_to_front(self.hwnd):
                    self.status = "ready"
                    if not was_ready:
                        self._logged_input_block = False
                    self.just_became_ready = not was_ready
                    return True
            if allow_bg:
                # Interception injects at driver level; overlay/IDE focus must not
                # freeze the bot while the game window is visible.
                self.status = "ready"
                if not was_ready:
                    self._logged_input_block = False
                self.just_became_ready = not was_ready
                return True
            self.status = (
                "waiting for game window (click the game)"
                if not self.bring_to_front
                else "waiting for game window (not foreground)"
            )
            return False
        self.status = "ready"
        if not was_ready:
            self._logged_input_block = False
        self.just_became_ready = not was_ready
        return True

    def input_allowed(self) -> bool:
        if self.hwnd and self.client and not is_minimized(self.hwnd):
            if is_foreground(self.hwnd) or bool(self.cfg.get("bot", {}).get("allow_input_when_bound", True)):
                self.status = "ready"
                self._logged_input_block = False
                return True
        if self.status == "ready":
            self._logged_input_block = False
            return True
        return False