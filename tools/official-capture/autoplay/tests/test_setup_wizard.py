from __future__ import annotations

import unittest
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))

from setup_logic import (  # noqa: E402
    WIZARD_STEPS,
    is_placeholder_rect,
    needs_setup_wizard,
)


class SetupWizardTests(unittest.TestCase):
    def test_placeholder(self):
        self.assertTrue(is_placeholder_rect([0, 0, 1, 1]))
        self.assertFalse(is_placeholder_rect([10, 10, 80, 24]))

    def test_needs_wizard_when_required_missing(self):
        cfg = {
            "templates": {"quest_tracker_row": {"file": "quest_row.png", "region": "quest_tracker"}},
            "regions": {},
            "blacklist_regions": [],
            "combat": {},
        }
        self.assertTrue(needs_setup_wizard(cfg, Path("/none"), {"done": []}))

    def test_done_step_skips(self):
        cfg = {"templates": {"dialog_accept": {"file": "x.png", "region": "d"}}, "regions": {}}
        self.assertFalse(needs_setup_wizard(cfg, Path("/none"), {"done": ["dialog_accept"] + [s["id"] for s in WIZARD_STEPS]}))


if __name__ == "__main__":
    unittest.main()