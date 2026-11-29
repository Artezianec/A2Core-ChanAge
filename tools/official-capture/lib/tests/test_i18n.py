from __future__ import annotations

import unittest
import sys
from pathlib import Path

PKG = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(PKG))

from lib.i18n import init_language, resolve_language, set_language, t, wizard_hint  # noqa: E402


class I18nTests(unittest.TestCase):
    def test_default_english(self):
        init_language({"language": "en"})
        self.assertEqual(t("btn.capture"), "Capture")

    def test_russian(self):
        set_language("ru")
        self.assertEqual(t("btn.capture"), "Снять")

    def test_resolve_cli_over_config(self):
        self.assertEqual(resolve_language({"language": "ru"}, cli_lang="en"), "en")

    def test_wizard_hint_by_id(self):
        set_language("en")
        self.assertIn("quest", wizard_hint("quest_tracker_row").lower())


if __name__ == "__main__":
    unittest.main()