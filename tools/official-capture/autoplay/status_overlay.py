"""Always-on-top click-through status HUD over the game client (Windows)."""
from __future__ import annotations

import logging
import sys
import threading
import tkinter as tk
from typing import Any, Callable

from game_window import ClientRect

try:
    from lib.i18n import t
except ImportError:
    import sys
    from pathlib import Path

    sys.path.insert(0, str(Path(__file__).resolve().parents[2]))
    from lib.i18n import t

log = logging.getLogger(__name__)

OVERLAY_W = 260
OVERLAY_H = 72

GWL_EXSTYLE = -20
WS_EX_LAYERED = 0x00080000
WS_EX_TRANSPARENT = 0x00000020
WS_EX_TOPMOST = 0x00000008
WS_EX_NOACTIVATE = 0x08000000
LWA_ALPHA = 0x2


def _apply_clickthrough(root: tk.Tk) -> None:
    if sys.platform != "win32":
        return
    try:
        import ctypes

        hwnd = ctypes.windll.user32.GetParent(root.winfo_id())
        if hwnd == 0:
            hwnd = root.winfo_id()
        style = ctypes.windll.user32.GetWindowLongW(hwnd, GWL_EXSTYLE)
        style |= WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOPMOST | WS_EX_NOACTIVATE
        ctypes.windll.user32.SetWindowLongW(hwnd, GWL_EXSTYLE, style)
        ctypes.windll.user32.SetLayeredWindowAttributes(hwnd, 0, 200, LWA_ALPHA)
    except Exception as exc:
        log.warning("overlay click-through styles failed: %s", exc)


class StatusOverlay:
    def __init__(
        self,
        snapshot: Callable[[], dict[str, Any]],
        client_rect: Callable[[], ClientRect | None],
        hotkey_hint: str,
    ):
        self._snapshot = snapshot
        self._client_rect = client_rect
        self._hotkey_hint = hotkey_hint
        self._thread: threading.Thread | None = None
        self._stop = False

    def start(self) -> None:
        if sys.platform != "win32":
            log.info("status overlay disabled (non-Windows)")
            return
        if self._thread and self._thread.is_alive():
            return
        self._thread = threading.Thread(target=self._run, name="status-overlay", daemon=True)
        self._thread.start()

    def stop(self) -> None:
        self._stop = True

    def _run(self) -> None:
        try:
            root = tk.Tk()
            root.title("AION2 Bot Overlay")
            root.overrideredirect(True)
            root.attributes("-topmost", True)
            try:
                root.attributes("-alpha", 0.78)
            except tk.TclError:
                pass
            root.configure(bg="#0d1117")
            lbl = tk.Label(
                root,
                text=t("overlay.starting"),
                font=("Consolas", 9),
                fg="#e6edf3",
                bg="#0d1117",
                justify=tk.LEFT,
                anchor=tk.NW,
                padx=6,
                pady=4,
            )
            lbl.pack(fill=tk.BOTH, expand=True)
            root.update_idletasks()
            _apply_clickthrough(root)
            # Re-apply after map so the overlay never steals game focus.
            root.after(50, lambda: _apply_clickthrough(root))
            root.after(500, lambda: _apply_clickthrough(root))

            def reposition() -> None:
                client = self._client_rect()
                if client:
                    root.geometry(f"{OVERLAY_W}x{OVERLAY_H}+{client.left}+{client.top}")
                else:
                    root.geometry(f"{OVERLAY_W}x{OVERLAY_H}+8+8")

            def refresh() -> None:
                if self._stop:
                    root.destroy()
                    return
                snap = self._snapshot()
                mode = snap.get("run_mode", "—")
                paused = snap.get("paused", False)
                win = snap.get("window_status", "")
                if paused:
                    head = t("overlay.paused")
                elif "waiting" in win.lower() or "click the game" in win.lower():
                    head = t("overlay.waiting")
                elif win == "ready":
                    head = t("overlay.running")
                else:
                    head = t("overlay.running")
                state = snap.get("state", "—")
                last = snap.get("last_action", "—")
                rings = snap.get("ring_files", 0)
                packets = snap.get("packet_lines", 0)
                text = (
                    f"{head}\n"
                    f"{t('overlay.line_state', state=state, action=last)}\n"
                    f"{t('overlay.line_counts', rings=rings, packets=packets)}\n"
                    f"{self._hotkey_hint}"
                )
                lbl.configure(text=text)
                reposition()
                root.after(400, refresh)

            refresh()
            root.mainloop()
        except Exception:
            log.exception("status overlay thread failed")