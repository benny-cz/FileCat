#!/usr/bin/env python3
"""Aggregate Czechia HTTP logs offline into privacy-safe, static release-file counts.

    python -I eng/website/download_counts.py --site-manifest OUT/site-manifest.json \
        --snapshot eng/website/download-counts.json [--write]

The host archives each completed local day under /log/_data/vh116180/YYYY/MM/DD.bz2.
Only exact published release-file paths are counted. No raw log, visitor address, referrer,
or User-Agent is written to the snapshot. Without --write this is a read-only dry run.
"""

from __future__ import annotations

import argparse
import bz2
from collections import Counter
from datetime import date, datetime, timedelta, timezone
import hashlib
import io
import json
from pathlib import Path
import re
import sys

SCHEMA = "filecat-download-counts/1"
METRIC = "successful_file_requests"
LOG_ROOT = "/log/_data/vh116180"
MAX_ARCHIVE_BYTES = 32 * 1024 * 1024
MAX_UNCOMPRESSED_BYTES = 256 * 1024 * 1024
MAX_LINE_BYTES = 16 * 1024
VERSION = re.compile(r"^[0-9]+(?:\.[0-9]+){2,3}$")
HEX64 = re.compile(r"^[0-9a-f]{64}$")
LOG = re.compile(
    rb'^[^\r\n]{0,256}\[(?P<when>[^\]\r\n]{1,64})\] '
    rb'"(?P<method>[A-Z]{1,16}) (?P<target>[^"\s]{1,2048}) HTTP/[0-9.]+" '
    rb'(?P<status>[0-9]{3}) (?P<bytes>[0-9]+|-)(?: |$)'
)
HERE = Path(__file__).resolve().parent
if str(HERE) not in sys.path:
    sys.path.insert(0, str(HERE))


class CountsError(Exception):
    """The snapshot or a hosting log cannot be trusted for a count."""


def strict_json(path: Path) -> dict:
    def pairs(items):
        out = {}
        for key, value in items:
            if key in out:
                raise CountsError(f"{path}: repeated JSON property {key!r}")
            out[key] = value
        return out

    try:
        value = json.loads(path.read_text(encoding="utf-8"), object_pairs_hook=pairs)
    except (OSError, UnicodeError, json.JSONDecodeError) as error:
        raise CountsError(f"{path}: cannot read JSON: {error}") from error
    if not isinstance(value, dict):
        raise CountsError(f"{path}: expected a JSON object")
    return value


def day(value: str) -> date:
    if not isinstance(value, str) or not re.fullmatch(r"\d{4}-\d{2}-\d{2}", value):
        raise CountsError(f"not a calendar date: {value!r}")
    try:
        return date.fromisoformat(value)
    except ValueError as error:
        raise CountsError(f"not a calendar date: {value!r}") from error


def archive_path(d: date) -> str:
    return f"{LOG_ROOT}/{d.year:04}/{d.month:02}/{d.day:02}.bz2"


def load_snapshot(path: Path) -> dict:
    snap = strict_json(path)
    if set(snap) != {"schema", "metric", "coverage", "archives"} or snap["schema"] != SCHEMA or snap["metric"] != METRIC:
        raise CountsError(f"{path}: unexpected snapshot schema or metric")
    coverage, archives = snap["coverage"], snap["archives"]
    if not isinstance(coverage, dict) or not coverage or not isinstance(archives, dict):
        raise CountsError(f"{path}: coverage and archives must be objects")
    for version, start in coverage.items():
        if not VERSION.fullmatch(version):
            raise CountsError(f"{path}: bad release version {version!r}")
        day(start)
    for label, item in archives.items():
        d = day(label)
        if not isinstance(item, dict) or set(item) != {"path", "sha256", "compressed_bytes", "lines", "counts"}:
            raise CountsError(f"{path}: bad archive record for {label}")
        if item["path"] != archive_path(d) or not isinstance(item["sha256"], str) or not HEX64.fullmatch(item["sha256"]):
            raise CountsError(f"{path}: bad archive identity for {label}")
        for field in ("compressed_bytes", "lines"):
            if type(item[field]) is not int or item[field] < 0:
                raise CountsError(f"{path}: bad {field} for {label}")
        if not isinstance(item["counts"], dict):
            raise CountsError(f"{path}: bad counts for {label}")
        for name, count in item["counts"].items():
            if not isinstance(name, str) or not name.startswith("releases/") or type(count) is not int or count < 1:
                raise CountsError(f"{path}: bad file count for {label}")
    return snap


def published_paths(manifest: Path, coverage: dict[str, str]) -> set[str]:
    site = strict_json(manifest)
    if site.get("schema") != "filecat-website/1" or not isinstance(site.get("files"), list):
        raise CountsError(f"{manifest}: not a FileCat site manifest")
    paths = {item.get("path") for item in site["files"] if isinstance(item, dict)}
    allowed = set()
    for version in coverage:
        prefix = f"releases/{version}/"
        found = {name for name in paths if isinstance(name, str) and name.startswith(prefix) and name != prefix + "index.html"}
        if not found or prefix + "SHA256SUMS" not in found:
            raise CountsError(f"{manifest}: release {version} has no complete file list")
        allowed.update(found)
    return allowed


def counts_for_release(snapshot: dict, version: str, names: list[str]) -> tuple[dict[str, int] | None, str | None]:
    """Return None until a contiguous daily archive covers this release's first day."""
    if version not in snapshot["coverage"]:
        raise CountsError(f"release {version} has no count coverage start")
    start = day(snapshot["coverage"][version])
    archived = sorted(day(label) for label in snapshot["archives"] if day(label) >= start)
    if not archived:
        return None, None
    expected = start
    for actual in archived:
        if actual != expected:
            raise CountsError(f"missing HTTP log archive for {expected.isoformat()}")
        expected += timedelta(days=1)
    allowed = {f"releases/{version}/{name}" for name in names}
    totals = {name: 0 for name in names}
    for d in archived:
        for path, count in snapshot["archives"][d.isoformat()]["counts"].items():
            if path.startswith(f"releases/{version}/"):
                if path not in allowed:
                    raise CountsError(f"snapshot counts an unpublished file: {path}")
                totals[path[len(f"releases/{version}/"):]] += count
    return totals, archived[-1].isoformat()


def parse_archive(raw: bytes, archive_day: date, allowed: set[str],
                  before_utc: datetime | None = None) -> tuple[dict[str, int], int]:
    counts: Counter[str] = Counter()
    lines = 0
    total_bytes = 0
    try:
        with bz2.open(io.BytesIO(raw), "rb") as stream:
            while line := stream.readline(MAX_LINE_BYTES + 1):
                lines += 1
                total_bytes += len(line)
                if len(line) > MAX_LINE_BYTES or total_bytes > MAX_UNCOMPRESSED_BYTES:
                    raise CountsError("HTTP log exceeds the bounded parser limits")
                match = LOG.match(line)
                if not match:
                    raise CountsError(f"HTTP log line {lines} has an unknown format")
                try:
                    when = datetime.strptime(match["when"].decode("ascii"), "%d/%b/%Y:%H:%M:%S %z")
                except (UnicodeError, ValueError) as error:
                    raise CountsError(f"HTTP log line {lines} has an unknown date") from error
                if when.date() != archive_day:
                    raise CountsError(f"HTTP log line {lines} is outside archive day {archive_day}")
                if before_utc is not None and when.astimezone(timezone.utc) >= before_utc:
                    continue
                if match["method"] != b"GET" or match["status"] not in (b"200", b"206"):
                    continue
                target = match["target"].split(b"?", 1)[0]
                try:
                    path = target.decode("ascii")
                except UnicodeError:
                    continue
                if path.startswith("/") and path[1:] in allowed:
                    counts[path[1:]] += 1
    except (OSError, EOFError, ValueError) as error:
        raise CountsError(f"HTTP log archive is damaged: {error}") from error
    return dict(sorted(counts.items())), lines


def list_archive_sizes(ftp, start: date, today: date) -> dict[date, int]:
    """Read only complete prior-day archives. The account's log root is fixed above."""
    found = {}
    month = date(start.year, start.month, 1)
    while month < today:
        folder = f"{LOG_ROOT}/{month.year:04}/{month.month:02}"
        try:
            entries = list(ftp.mlsd(folder, facts=["type", "size"]))
        except Exception as error:
            raise CountsError(f"cannot list hosting logs under {folder}: {error}") from error
        for name, facts in entries:
            if facts.get("type") != "file" or not re.fullmatch(r"\d{2}\.bz2", name):
                continue
            try:
                d = date(month.year, month.month, int(name[:2]))
                size = int(facts["size"])
            except (ValueError, KeyError) as error:
                raise CountsError(f"bad log archive listing in {folder}") from error
            if start <= d < today:
                if not 0 < size <= MAX_ARCHIVE_BYTES:
                    raise CountsError(f"{archive_path(d)} exceeds the compressed size limit")
                found[d] = size
        month = date(month.year + (month.month == 12), month.month % 12 + 1, 1)
    return found


def fetch_archive(ftp, path: str, expected_bytes: int) -> bytes:
    data = io.BytesIO()

    def collect(block):
        if data.tell() + len(block) > MAX_ARCHIVE_BYTES:
            raise CountsError(f"{path} exceeds the compressed size limit")
        data.write(block)

    ftp.retrbinary("RETR " + path, collect, blocksize=64 * 1024)
    raw = data.getvalue()
    if len(raw) != expected_bytes:
        raise CountsError(f"{path} changed size during download")
    return raw


def update_snapshot(snapshot: dict, allowed: set[str], archive_sizes: dict[date, int], fetch) -> tuple[dict, list[str]]:
    updated = json.loads(json.dumps(snapshot))
    starts = [day(value) for value in snapshot["coverage"].values()]
    first = min(starts)
    latest = max([*archive_sizes, *(day(label) for label in snapshot["archives"])], default=None)
    if latest is None:
        return updated, []
    current = first
    added = []
    while current <= latest:
        label = current.isoformat()
        size = archive_sizes.get(current)
        old = updated["archives"].get(label)
        if old is not None:
            if size is not None and old["compressed_bytes"] != size:
                raise CountsError(f"previously processed log changed size: {archive_path(current)}")
        elif size is None:
            raise CountsError(f"missing HTTP log archive for {label}")
        else:
            raw = fetch(archive_path(current), size)
            counts, lines = parse_archive(raw, current, allowed)
            updated["archives"][label] = {"path": archive_path(current), "sha256": hashlib.sha256(raw).hexdigest(),
                                           "compressed_bytes": size, "lines": lines, "counts": counts}
            added.append(label)
        current += timedelta(days=1)
    return updated, added


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    parser.add_argument("--site-manifest", required=True, type=Path)
    parser.add_argument("--snapshot", required=True, type=Path)
    parser.add_argument("--write", action="store_true", help="atomically update the aggregate snapshot")
    args = parser.parse_args(argv)
    try:
        snapshot = load_snapshot(args.snapshot)
        allowed = published_paths(args.site_manifest, snapshot["coverage"])
        from upload_site import FtpRemote
        remote = FtpRemote.connect(timeout=30)
        try:
            today = date.today()  # the operator machine uses the host's Europe/Prague date
            first = min(day(x) for x in snapshot["coverage"].values())
            # Keep lifetime totals after the host's older archives expire. Previously
            # processed days live in the aggregate snapshot and need no new listing.
            last_saved = max((day(label) for label in snapshot["archives"]), default=None)
            inventory_start = max(first, last_saved + timedelta(days=1)) if last_saved else first
            sizes = list_archive_sizes(remote.ftp, inventory_start, today)
            updated, added = update_snapshot(snapshot, allowed, sizes,
                                             lambda path, size: fetch_archive(remote.ftp, path, size))
        finally:
            remote.close()
        print(f"Read-only FTPS log inventory: {len(sizes)} complete daily archives; "
              f"{len(added)} new; {len(allowed)} published files allowed.")
        if not args.write:
            print("Dry run: snapshot unchanged.")
        elif added:
            temp = args.snapshot.with_suffix(args.snapshot.suffix + ".part")
            temp.write_text(json.dumps(updated, indent=2, sort_keys=True) + "\n", encoding="utf-8")
            temp.replace(args.snapshot)
            print(f"Updated {args.snapshot} through {added[-1]} with aggregate counts only.")
        else:
            print("Snapshot unchanged: no new completed log day.")
        return 0
    except CountsError as error:
        parser.exit(1, f"download_counts: {error}\n")


if __name__ == "__main__":
    raise SystemExit(main())
