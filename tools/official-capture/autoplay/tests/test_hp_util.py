from __future__ import annotations

import unittest
import sys
from pathlib import Path

import numpy as np

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))

from hp_util import calibrate_fill_color, estimate_hp_fraction  # noqa: E402


class HpUtilTests(unittest.TestCase):
    def test_full_bar_reads_high(self):
        bar = np.zeros((12, 100, 3), dtype=np.uint8)
        bar[:, :90] = (20, 180, 40)
        cal = calibrate_fill_color(bar[:, :90])
        frac = estimate_hp_fraction(bar, cal)
        self.assertIsNotNone(frac)
        assert frac is not None
        self.assertGreater(frac, 0.75)

    def test_gradient_full_bar_reads_high(self):
        bar = np.zeros((12, 100, 3), dtype=np.uint8)
        for i in range(100):
            t = i / 99.0
            bar[:, i] = (
                int(25 + 35 * t),
                int(80 + 100 * (1 - t)),
                int(30 + 20 * t),
            )
        cal = calibrate_fill_color(bar)
        frac = estimate_hp_fraction(bar, cal)
        self.assertIsNotNone(frac)
        assert frac is not None
        self.assertGreater(frac, 0.85)

    def test_empty_bar_reads_low(self):
        bar = np.zeros((12, 100, 3), dtype=np.uint8)
        bar[:, :10] = (20, 180, 40)
        cal = {"fill_bgr": [20, 180, 40], "tolerance": 42}
        frac = estimate_hp_fraction(bar, cal)
        self.assertIsNotNone(frac)
        assert frac is not None
        self.assertLess(frac, 0.25)


if __name__ == "__main__":
    unittest.main()