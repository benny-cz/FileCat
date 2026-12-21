"""Focused checks for offline log counting, replay and pending-data display."""

import bz2
from datetime import date, datetime, timezone
import hashlib
import json
from pathlib import Path
import sys
import tempfile
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parent))
import download_counts as dc  # noqa: E402
import seed_live_downloads as live  # noqa: E402


FILE = "releases/1.1.0/FileCat-1.1.0-win-x64-setup.exe"
OTHER = "releases/1.1.0/SHA256SUMS"
DAY = date(2026, 12, 11)


def line(method="GET", target="/" + FILE, status=200, when="11/Dec/2026:12:00:00 +0100"):
    return (f'192.0.2.1 - - [{when}] "{method} {target} HTTP/1.1" {status} 123 "-" "test"\n').encode()


def snapshot():
    return {"schema": dc.SCHEMA, "metric": dc.METRIC, "coverage": {"1.1.0": "2026-12-11"}, "archives": {}}


class OfflineCounts(unittest.TestCase):
    def test_only_successful_gets_of_exact_published_paths_count(self):
        raw = bz2.compress(b"".join([
            line(), line(target="/" + FILE + "?from=page", status=206),
            line(method="HEAD"), line(status=404), line(target="/releases/1.1.0/not-published.exe"),
            line(target="/" + OTHER),
        ]))
        counts, lines = dc.parse_archive(raw, DAY, {FILE, OTHER})
        self.assertEqual(lines, 6)
        self.assertEqual(counts, {FILE: 2, OTHER: 1})

    def test_archive_day_and_format_must_match(self):
        for raw in (bz2.compress(line(when="10/Dec/2026:23:59:59 +0100")),
                    bz2.compress(b"unrecognized\n")):
            with self.subTest(raw=raw):
                with self.assertRaises(dc.CountsError):
                    dc.parse_archive(raw, DAY, {FILE})

    def test_historical_cutover_excludes_the_live_counter_period(self):
        raw = bz2.compress(line(when="11/Dec/2026:12:59:59 +0100") +
                           line(when="11/Dec/2026:13:00:00 +0100"))
        cutoff = datetime(2026, 12, 11, 12, 0, 0, tzinfo=timezone.utc)
        counts, lines = dc.parse_archive(raw, DAY, {FILE}, before_utc=cutoff)
        self.assertEqual(lines, 2)
        self.assertEqual(counts, {FILE: 1})

    def test_one_time_import_marks_the_cutover_and_gates_all_increments(self):
        cutoff = datetime(2026, 12, 11, 12, 0, 0, tzinfo=timezone.utc)
        sql = live.make_sql(cutoff, {FILE: 2, OTHER: 0})
        self.assertIn("WHERE NOT EXISTS (SELECT 1 FROM filecat_counter_imports", sql)
        self.assertNotIn("ROW_COUNT()", sql)
        self.assertIn("SELECT '" + hashlib.sha256(FILE.encode()).hexdigest()[:24] +
                      "', 2 WHERE NOT EXISTS (SELECT 1 FROM filecat_counter_imports", sql)
        self.assertEqual(sql.count("ON DUPLICATE KEY UPDATE"), 1)
        self.assertGreater(sql.index("INSERT INTO filecat_counter_imports"),
                           sql.index("ON DUPLICATE KEY UPDATE"))

    def test_replaying_one_archive_does_not_double_count(self):
        raw = bz2.compress(line() + line(status=206))
        sizes = {DAY: len(raw)}
        first, added = dc.update_snapshot(snapshot(), {FILE, OTHER}, sizes, lambda path, size: raw)
        self.assertEqual(added, ["2026-12-11"])
        totals, through = dc.counts_for_release(first, "1.1.0", [FILE.split("/")[-1], "SHA256SUMS"])
        self.assertEqual(totals, {FILE.split("/")[-1]: 2, "SHA256SUMS": 0})
        self.assertEqual(through, "2026-12-11")
        again, added = dc.update_snapshot(first, {FILE, OTHER}, sizes, lambda path, size: self.fail("refetched"))
        self.assertEqual(added, [])
        self.assertEqual(again, first)
        # Older hosting archives can expire without erasing the saved totals.
        retained, added = dc.update_snapshot(first, {FILE, OTHER}, {},
                                             lambda path, size: self.fail("refetched"))
        self.assertEqual(added, [])
        self.assertEqual(retained, first)

    def test_missing_first_day_is_pending_and_later_gap_is_refused(self):
        self.assertEqual(dc.counts_for_release(snapshot(), "1.1.0", ["SHA256SUMS"]), (None, None))
        with self.assertRaisesRegex(dc.CountsError, "missing HTTP log archive"):
            dc.update_snapshot(snapshot(), {FILE}, {date(2026, 12, 12): 1}, lambda path, size: b"")

    def test_snapshot_rejects_repeated_keys_and_bad_counts(self):
        with tempfile.TemporaryDirectory() as temp:
            path = Path(temp) / "counts.json"
            path.write_text('{"schema":"x","schema":"y"}', encoding="utf-8")
            with self.assertRaisesRegex(dc.CountsError, "repeated JSON property"):
                dc.load_snapshot(path)
            bad = snapshot()
            bad["archives"] = {"2026-12-11": {"path": dc.archive_path(DAY), "sha256": "0" * 64,
                                               "compressed_bytes": 1, "lines": 1, "counts": {FILE: -1}}}
            path.write_text(json.dumps(bad), encoding="utf-8")
            with self.assertRaisesRegex(dc.CountsError, "bad file count"):
                dc.load_snapshot(path)


if __name__ == "__main__":
    unittest.main()
