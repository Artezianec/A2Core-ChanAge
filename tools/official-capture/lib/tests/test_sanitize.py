from __future__ import annotations

import json
import tempfile
import unittest
import zipfile
from pathlib import Path

import sys

LIB = Path(__file__).resolve().parents[1]
PKG = LIB.parent
sys.path.insert(0, str(PKG))

from lib.sanitize import build_volunteer_package, sanitize_jsonl  # noqa: E402


class SanitizeTests(unittest.TestCase):
    def test_masks_ip_and_email_in_jsonl(self):
        with tempfile.TemporaryDirectory() as tmp:
            src = Path(tmp) / "packets.jsonl"
            dest = Path(tmp) / "out.jsonl"
            row = {"t": "packet", "dst": "203.0.113.9", "note": "user@test.example"}
            src.write_text(json.dumps(row) + "\n", encoding="utf-8")
            sanitize_jsonl(src, dest, True, [])
            out = json.loads(dest.read_text(encoding="utf-8").strip())
            self.assertEqual(out["dst"], "<redacted>")
            self.assertIn("redacted", out["note"])

    def test_package_omits_pcap_by_default(self):
        with tempfile.TemporaryDirectory() as tmp:
            session = Path(tmp) / "official-capture-20260101-120000"
            session.mkdir()
            (session / "packets.jsonl").write_text('{"t":"marker"}\n', encoding="utf-8")
            (session / "session.json").write_text('{"kind":"test"}\n', encoding="utf-8")
            (session / "research_timeline.jsonl").write_text('{"kind":"state"}\n', encoding="utf-8")
            (session / "capture.pcapng").write_bytes(b"pcap")
            zpath = Path(tmp) / "vol.zip"
            build_volunteer_package(session, zpath)
            with zipfile.ZipFile(zpath) as zf:
                names = zf.namelist()
            self.assertTrue(any(n.endswith("packets.jsonl") for n in names))
            self.assertFalse(any(n.endswith("capture.pcapng") for n in names))
            self.assertFalse(any("research_timeline.jsonl" in n for n in names))
            self.assertTrue(any("SANITIZE_README.txt" in n for n in names))


if __name__ == "__main__":
    unittest.main()