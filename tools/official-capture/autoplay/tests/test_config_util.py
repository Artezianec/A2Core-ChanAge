from __future__ import annotations

import tempfile
import unittest
from pathlib import Path
import sys

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))

from config_util import (  # noqa: E402
    COORDS_ABSOLUTE,
    migrate_coords_to_absolute,
    normalize_hotkey,
    parse_hotkey_keys,
    template_status,
    update_blacklist_rect,
    update_quest_click,
    update_template_region,
)


class ConfigUtilTests(unittest.TestCase):
    def test_template_status_missing(self):
        cfg = {"templates": {"a": {"file": "nope.png", "region": "r"}}, "regions": {}}
        rows = template_status(cfg, Path("/nonexistent"))
        self.assertEqual(len(rows), 1)
        self.assertFalse(rows[0]["present"])

    def test_update_template_region(self):
        cfg = {"templates": {"d": {"file": "d.png", "region": "dialog"}}, "regions": {}}
        self.assertTrue(update_template_region(cfg, "d", [1, 2, 3, 4]))
        self.assertEqual(cfg["regions"]["dialog"], [1, 2, 3, 4])

    def test_normalize_hotkey_list(self):
        self.assertEqual(normalize_hotkey(["ctrl", "f12"]), "ctrl+f12")
        self.assertEqual(normalize_hotkey("f12"), "f12")

    def test_parse_hotkey_keys(self):
        self.assertEqual(parse_hotkey_keys("alt+1"), ("alt", "1"))
        self.assertEqual(parse_hotkey_keys(["ctrl", "alt", "p"]), ("ctrl", "alt", "p"))

    def test_migrate_skips_when_already_absolute(self):
        cfg = {"coords_space": COORDS_ABSOLUTE, "regions": {"r": [1, 2, 3, 4]}}
        self.assertFalse(migrate_coords_to_absolute(cfg))
        self.assertEqual(cfg["regions"]["r"], [1, 2, 3, 4])

    def test_blacklist_and_quest(self):
        cfg = {"blacklist_regions": [{"name": "chat", "rect": [0, 0, 1, 1]}], "quests": {}}
        self.assertTrue(update_blacklist_rect(cfg, "chat", [10, 20, 30, 40]))
        update_quest_click(cfg, 100, 200)
        self.assertEqual(cfg["quests"]["tracker_click"], [100, 200])


if __name__ == "__main__":
    unittest.main()