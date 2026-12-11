#!/usr/bin/env python3
"""Prepare one private, idempotent SQL import of pre-cutover release requests.

Run only after the hosting has archived the local day containing the UTC cutover.
The output contains aggregate counts and hashes, never raw log lines or visitor data.
"""

from __future__ import annotations

import argparse
from collections import Counter
from datetime import datetime, timedelta, timezone
import hashlib
import json
from pathlib import Path
import sys
from zoneinfo import ZoneInfo

HERE = Path(__file__).resolve().parent
if str(HERE) not in sys.path:
    sys.path.insert(0, str(HERE))
import download_counts as dc
from upload_site import FtpRemote


def cutoff(value: str) -> datetime:
    try:
        result = datetime.strptime(value, "%Y-%m-%dT%H:%M:%SZ").replace(tzinfo=timezone.utc)
    except ValueError as error:
        raise argparse.ArgumentTypeError("use YYYY-MM-DDTHH:MM:SSZ in UTC") from error
    return result


def make_sql(cutover: datetime, totals: dict[str, int]) -> str:
    stamp = cutover.strftime("%Y-%m-%d %H:%M:%S")
    canonical = json.dumps({"cutover": cutover.isoformat(), "counts": totals}, sort_keys=True,
                           separators=(",", ":")).encode("ascii")
    digest = hashlib.sha256(canonical).hexdigest()
    batch = hashlib.sha256(cutover.isoformat().encode("ascii")).hexdigest()
    lines = [
        "-- Pre-cutover successful static file requests (GET 200/206); one-time historical baseline.",
        f"-- Cutover UTC: {cutover.isoformat()}  Aggregate SHA-256: {digest}",
        "-- Run in one transaction on the FileCat database, then verify the import marker and totals.",
        "START TRANSACTION;",
        "INSERT INTO filecat_counter_imports (batch_key, cutover_utc, aggregate_sha256)",
        f"SELECT '{batch}', '{stamp}', '{digest}'",
        f"WHERE NOT EXISTS (SELECT 1 FROM filecat_counter_imports WHERE batch_key = '{batch}');",
        "SET @filecat_import_new = ROW_COUNT();",
    ]
    for path, count in sorted(totals.items()):
        if not count:
            continue
        id_ = hashlib.sha256(path.encode("ascii")).hexdigest()[:24]
        lines += [
            "INSERT INTO filecat_downloads (id, starts)",
            f"SELECT '{id_}', {count} WHERE @filecat_import_new = 1",
            f"ON DUPLICATE KEY UPDATE starts = starts + {count}; -- {path}",
        ]
    lines += ["COMMIT;", f"SELECT batch_key, cutover_utc, aggregate_sha256 FROM filecat_counter_imports "
              f"WHERE batch_key = '{batch}';", ""]
    return "\n".join(lines)


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    parser.add_argument("--site-manifest", required=True, type=Path)
    parser.add_argument("--snapshot", required=True, type=Path)
    parser.add_argument("--cutover-utc", required=True, type=cutoff)
    parser.add_argument("--output", required=True, type=Path)
    args = parser.parse_args(argv)
    site = dc.strict_json(args.site_manifest)
    if site.get("live_download_counts") is not True:
        parser.error("the site manifest must contain live download counts")
    snap = dc.load_snapshot(args.snapshot)
    allowed = dc.published_paths(args.site_manifest, snap["coverage"])
    first = min(dc.day(start) for start in snap["coverage"].values())
    last = (args.cutover_utc - timedelta(microseconds=1)).astimezone(ZoneInfo("Europe/Prague")).date()
    if last < first:
        parser.error("cutover precedes the first release day")
    if last >= datetime.now(ZoneInfo("Europe/Prague")).date():
        parser.error("wait for the hosting to archive the cutover day before importing")
    remote = FtpRemote.connect(timeout=30)
    try:
        sizes = dc.list_archive_sizes(remote.ftp, first, last + timedelta(days=1))
        totals: Counter[str] = Counter()
        day = first
        while day <= last:
            size = sizes.get(day)
            if size is None:
                raise dc.CountsError(f"missing HTTP log archive for {day}")
            raw = dc.fetch_archive(remote.ftp, dc.archive_path(day), size)
            counts, _ = dc.parse_archive(raw, day, allowed, before_utc=args.cutover_utc)
            totals.update(counts)
            day += timedelta(days=1)
    finally:
        remote.close()
    sql = make_sql(args.cutover_utc, {path: totals.get(path, 0) for path in sorted(allowed)})
    if args.output.exists():
        parser.error(f"{args.output} already exists; choose a fresh output file")
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_text(sql, encoding="ascii")
    print(f"Prepared {args.output}: {len(allowed)} published files, "
          f"{sum(totals.values())} pre-cutover successful file requests, through {last}.")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
