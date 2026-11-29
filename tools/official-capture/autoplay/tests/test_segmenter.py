from __future__ import annotations

import json
import tempfile
import unittest
from datetime import datetime, timezone, timedelta
from pathlib import Path
import sys

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))

from segmenter import Segmenter, _parse_packet_ts, _slug  # noqa: E402


class SegmenterTests(unittest.TestCase):
    def test_slug(self):
        self.assertEqual(_slug("Main Quest #1"), "Main-Quest-1")

    def test_parse_packet_ts_iso(self):
        line = json.dumps({"t": "packet", "utc": "2026-01-01T12:00:00+00:00"})
        ts = _parse_packet_ts(line)
        self.assertIsNotNone(ts)

    def test_split_packets_by_quest_window(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            seg = Segmenter(root, decoder_command=[])
            start = datetime(2026, 1, 1, 12, 0, tzinfo=timezone.utc)
            q = seg.begin_quest("intro", level=3)
            q.started_at = start
            seg.close_active(start + timedelta(minutes=5))
            jsonl = root / "all.jsonl"
            t_in = (start + timedelta(minutes=2)).isoformat()
            t_out = (start + timedelta(minutes=10)).isoformat()
            jsonl.write_text(
                "\n".join(
                    [
                        json.dumps({"utc": t_in, "opcode": 1}),
                        json.dumps({"utc": t_out, "opcode": 2}),
                    ]
                ),
                encoding="utf-8",
            )
            outs = seg.split_packets_jsonl(jsonl, root)
            self.assertEqual(len(outs), 1)
            lines = outs[0].read_text(encoding="utf-8").strip().splitlines()
            self.assertEqual(len(lines), 1)
            self.assertIn("opcode", lines[0])


if __name__ == "__main__":
    unittest.main()