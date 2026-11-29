from __future__ import annotations

import unittest
import sys
from pathlib import Path
from unittest.mock import MagicMock

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))

from dialog_util import dialog_key_from_config, should_dialog_fallback  # noqa: E402
from screen_detect import ScreenSignals  # noqa: E402
from states import ScreenState, detect_state  # noqa: E402
from vision import MatchResult  # noqa: E402


class DialogUtilTests(unittest.TestCase):
    def test_dialog_key_f(self):
        self.assertEqual(dialog_key_from_config({"quests": {"dialog_key": "f"}}), "f")

    def test_dialog_fallback_disabled_by_default(self):
        self.assertFalse(should_dialog_fallback(True, 99.0, {"quests": {}}))

    def test_dialog_fallback_detect_when_enabled(self):
        vision = MagicMock()
        vision.match_any.return_value = MatchResult("x", 0.0, False)
        vision.match_template.return_value = MatchResult("q", 0.0, False)
        cfg = {"quests": {"dialog_fallback_stable_sec": 1.0}, "templates": {}, "combat": {}}
        sig = ScreenSignals(hud_present=True, stable_sec=2.0)
        state, _, _reason = detect_state(vision, cfg, Path("/none"), sig, stable_while_questing=2.5)
        self.assertEqual(state, ScreenState.DIALOG)

    def test_dialog_beats_quest_tracker(self):
        """Quest tracker stays on screen during NPC dialog; dialog must win."""
        vision = MagicMock()

        def match_any(names):
            if "dialog_accept" in names:
                return MatchResult("dialog_accept", 0.9, True)
            if "quest_tracker_row" in names:
                return MatchResult("quest_tracker_row", 0.9, True)
            return MatchResult("x", 0.0, False)

        def match_template(name):
            if name == "quest_tracker_row":
                return MatchResult(name, 0.9, True)
            return MatchResult(name, 0.0, False)

        vision.match_any.side_effect = match_any
        vision.match_any_dialog_f.side_effect = match_any
        vision.match_template.side_effect = match_template
        vision.capture_full_client.side_effect = RuntimeError("skip")
        tdir = Path(__file__).resolve().parents[1] / "templates"
        cfg = {
            "quests": {},
            "templates": {
                "dialog_accept": {"file": "dialog_accept.png"},
                "quest_tracker_row": {"file": "quest_row.png"},
            },
            "combat": {},
        }
        state, match, reason = detect_state(vision, cfg, tdir, ScreenSignals(hud_present=True))
        self.assertEqual(state, ScreenState.DIALOG)
        self.assertTrue(match and match.found)
        self.assertIn("dialog", reason)


if __name__ == "__main__":
    unittest.main()