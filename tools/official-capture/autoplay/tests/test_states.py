from __future__ import annotations

import sys
import unittest
from pathlib import Path
from unittest.mock import MagicMock

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))

from states import ScreenState, StateContext, allowed_transition, detect_state  # noqa: E402
from vision import MatchResult  # noqa: E402


class StateTransitionTests(unittest.TestCase):
    def test_allowed_from_loading(self):
        self.assertTrue(allowed_transition(ScreenState.LOADING, ScreenState.QUESTING))
        self.assertFalse(allowed_transition(ScreenState.LOADING, ScreenState.COMBAT))

    def test_context_transition_dedup(self):
        ctx = StateContext(state=ScreenState.IDLE)
        self.assertFalse(ctx.transition(ScreenState.IDLE))
        self.assertTrue(ctx.transition(ScreenState.COMBAT, note="entered fight"))
        self.assertEqual(ctx.events[-1]["note"], "entered fight")

    def test_detect_state_death_by_hp(self):
        vision = MagicMock()
        vision.match_any.return_value = MatchResult("x", 0.0, False)
        vision.match_template.return_value = MatchResult("x", 0.0, False)
        from screen_detect import ScreenSignals

        cfg = {"quests": {"death_hp_low_sec": 3.0, "death_hp_fraction_max": 0.05}, "templates": {}, "combat": {}}
        sig = ScreenSignals(hp_fraction=0.0, hp_low_duration_sec=4.0, hud_present=True)
        state, _, _reason = detect_state(vision, cfg, Path("/none"), sig)
        self.assertEqual(state, ScreenState.DEATH)

    def test_allowed_unknown_to_questing(self):
        self.assertTrue(allowed_transition(ScreenState.UNKNOWN, ScreenState.QUESTING))

    def test_detect_questing_when_hud_present(self):
        vision = MagicMock()
        vision.match_any.return_value = MatchResult("x", 0.0, False)
        vision.match_template.return_value = MatchResult("x", 0.0, False)
        from screen_detect import ScreenSignals

        sig = ScreenSignals(hud_present=True)
        state, _, reason = detect_state(vision, {}, Path("/none"), sig)
        self.assertEqual(state, ScreenState.QUESTING)
        self.assertIn("HUD", reason)


if __name__ == "__main__":
    unittest.main()