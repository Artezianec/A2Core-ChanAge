from __future__ import annotations

import unittest
import sys
from pathlib import Path

import numpy as np

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))

from screen_detect import ScreenSignals, is_cutscene, is_death, is_loading, letterbox_detected  # noqa: E402


class ScreenDetectTests(unittest.TestCase):
    def test_letterbox(self):
        img = np.zeros((200, 400, 3), dtype=np.uint8)
        img[30:170, :, :] = 80
        self.assertTrue(letterbox_detected(img))

    def test_death_hp_duration(self):
        cfg = {"quests": {"death_hp_low_sec": 3.0, "death_hp_fraction_max": 0.05}}
        sig = ScreenSignals(hp_fraction=0.02, hp_low_duration_sec=3.5, hud_present=True)
        self.assertTrue(is_death(sig, cfg))

    def test_loading_no_hud(self):
        cfg = {"quests": {"loading_hud_absent_sec": 1.0}, "templates": {}, "combat": {}}
        sig = ScreenSignals(hud_present=False, stable_sec=2.0)
        from unittest.mock import MagicMock

        vision = MagicMock()
        vision.match_template.return_value = MagicMock(found=False)
        self.assertTrue(is_loading(vision, cfg, Path("/none"), sig))

    def test_cutscene_requires_letterbox_not_hud_alone(self):
        cfg = {"quests": {"cutscene_hud_absent_checks": 4}, "combat": {}, "templates": {}}
        sig = ScreenSignals(
            hud_present=False,
            stable_sec=3.0,
            hud_absent_streak=5,
            questing_flow=True,
        )
        from unittest.mock import MagicMock

        vision = MagicMock()
        vision.match_template.return_value = MagicMock(found=False)
        self.assertFalse(is_cutscene(vision, cfg, Path("/none"), sig, None))

    def test_cutscene_letterbox_with_hud_gone(self):
        cfg = {"quests": {"cutscene_hud_absent_checks": 4}, "combat": {}, "templates": {}}
        sig = ScreenSignals(hud_present=False, hud_absent_streak=5)
        img = np.zeros((200, 400, 3), dtype=np.uint8)
        img[30:170, :, :] = 80
        from unittest.mock import MagicMock

        vision = MagicMock()
        vision.match_template.return_value = MagicMock(found=False)
        self.assertTrue(is_cutscene(vision, cfg, Path("/none"), sig, img))

    def test_cutscene_blocked_when_hp_valid(self):
        cfg = {
            "quests": {"cutscene_hud_absent_checks": 4, "death_hp_fraction_max": 0.05},
            "combat": {},
            "templates": {},
        }
        sig = ScreenSignals(hud_present=False, hud_absent_streak=10, hp_fraction=0.9)
        img = np.zeros((200, 400, 3), dtype=np.uint8)
        img[30:170, :, :] = 80
        from unittest.mock import MagicMock

        vision = MagicMock()
        vision.match_template.return_value = MagicMock(found=False)
        self.assertFalse(is_cutscene(vision, cfg, Path("/none"), sig, img))


if __name__ == "__main__":
    unittest.main()