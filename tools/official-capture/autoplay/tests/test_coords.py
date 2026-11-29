from __future__ import annotations

import sys
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))

from config_util import COORDS_ABSOLUTE, COORDS_SPACE_KEY, migrate_coords_to_absolute  # noqa: E402
from coords_util import (  # noqa: E402
    COORDS_WINDOW_RELATIVE,
    absolute_point_to_normalized,
    absolute_rect_to_normalized,
    migrate_absolute_config_to_window_relative,
    normalized_point_to_pixels,
    normalized_rect_to_pixels,
    pixels_to_normalized,
    point_to_screen_absolute,
    rect_to_screen_mss,
)


class CoordsUtilTests(unittest.TestCase):
    def test_pixels_to_normalized_and_back(self):
        client_w, client_h = 1920, 1080
        nrect = pixels_to_normalized(192, 108, 96, 54, client_w, client_h)
        self.assertAlmostEqual(nrect[0], 0.1, places=4)
        self.assertAlmostEqual(nrect[1], 0.1, places=4)
        px = normalized_rect_to_pixels(nrect, client_w, client_h)
        self.assertEqual(px, (192, 108, 96, 54))

    def test_point_screen_conversion(self):
        pt = [0.25, 0.5]
        x, y = point_to_screen_absolute(pt, 100, 50, 800, 600)
        self.assertEqual((x, y), (100 + 200, 50 + 300))
        back = absolute_point_to_normalized([x, y], 100, 50, 800, 600)
        self.assertAlmostEqual(back[0], 0.25, places=4)
        self.assertAlmostEqual(back[1], 0.5, places=4)

    def test_rect_to_screen_mss(self):
        mon = rect_to_screen_mss([0.1, 0.2, 0.3, 0.1], 0, 0, 1000, 500)
        self.assertEqual(mon, {"left": 100, "top": 100, "width": 300, "height": 50})

    def test_migrate_absolute_config(self):
        cfg = {
            COORDS_SPACE_KEY: COORDS_ABSOLUTE,
            "regions": {"hp_bar": [110, 210, 220, 24]},
            "blacklist_regions": [{"name": "chat", "rect": [10, 20, 30, 40]}],
            "quests": {"tracker_click": [150, 250]},
        }
        changed = migrate_absolute_config_to_window_relative(cfg, 100, 200, 1000, 500)
        self.assertTrue(changed)
        self.assertEqual(cfg[COORDS_SPACE_KEY], COORDS_WINDOW_RELATIVE)
        self.assertEqual(cfg["capture_client_size"], [1000, 500])
        self.assertAlmostEqual(cfg["regions"]["hp_bar"][0], 0.01, places=4)
        click = cfg["quests"]["tracker_click"]
        px, py = normalized_point_to_pixels(click, 1000, 500)
        self.assertEqual((px, py), (50, 50))

    def test_legacy_virtual_migration_still_absolute(self):
        cfg = {"regions": {"r": [1, 2, 3, 4]}}
        migrate_coords_to_absolute(cfg)
        self.assertEqual(cfg[COORDS_SPACE_KEY], COORDS_ABSOLUTE)


if __name__ == "__main__":
    unittest.main()