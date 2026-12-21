"""Create the disposable, deterministic folders used by docs/video/PRODUCTION_SCRIPT.md.

Run with --root pointing at a new or empty directory. Existing data is never removed.
Only Python's standard library is needed.
"""

from __future__ import annotations

import argparse
import hashlib
import json
import os
from datetime import datetime, timezone
from pathlib import Path
from zipfile import ZIP_DEFLATED, ZipFile, ZipInfo


OLD = datetime(2026, 1, 10, 12, 0, tzinfo=timezone.utc).timestamp()
NEW = datetime(2026, 2, 10, 12, 0, tzinfo=timezone.utc).timestamp()


def write(root: Path, relative: str, content: str | bytes, modified: float = NEW) -> None:
    path = root / relative
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(content.encode("utf-8") if isinstance(content, str) else content)
    os.utime(path, (modified, modified))


def make_zip(root: Path, relative: str, members: dict[str, str]) -> None:
    path = root / relative
    path.parent.mkdir(parents=True, exist_ok=True)
    with ZipFile(path, "w") as archive:
        for name, content in members.items():
            item = ZipInfo(name, date_time=(2026, 2, 10, 12, 0, 0))
            item.compress_type = ZIP_DEFLATED
            item.external_attr = 0o100644 << 16
            archive.writestr(item, content.encode("utf-8"))
    os.utime(path, (NEW, NEW))


def prepare(root: Path) -> None:
    if root.exists() and any(root.iterdir()):
        raise SystemExit(f"Refusing nonempty destination: {root}")
    root.mkdir(parents=True, exist_ok=True)

    # Video 1: a small two-panel job, all files invented for the recording.
    base = "video1/windows"
    write(root, f"{base}/Source/brief.md", "# Project brief\n\nPrepare the release kit.\n")
    write(root, f"{base}/Source/notes.txt", "Check the destination before moving files.\n")
    write(root, f"{base}/Source/draft.tmp", "Disposable draft for the Trash and Undo scene.\n")
    write(root, f"{base}/Source/diagram.svg", '<svg xmlns="http://www.w3.org/2000/svg" width="640" height="360"><rect width="640" height="360" fill="#d5e8ff"/><text x="38" y="190" font-size="40">FileCat demo</text></svg>\n')
    (root / f"{base}/Backup").mkdir(parents=True)
    write(root, f"{base}/Reference/README.md", "# Reference\n\nKeep this location in a second tab.\n")

    # Video 2, Windows: browse and extract the archive; inspect a real app binary.
    base = "video2/windows"
    make_zip(root, f"{base}/Packages/release-kit.zip", {
        "release-kit/README.md": "# Release kit\n\nA fictional, local demo package.\n",
        "release-kit/manifest.csv": "name,status\nbrief,ready\ndiagram,ready\n",
        "release-kit/assets/palette.svg": '<svg xmlns="http://www.w3.org/2000/svg" width="320" height="120"><rect width="320" height="120" fill="#43c9aa"/></svg>\n',
    })
    (root / f"{base}/Extracted").mkdir(parents=True)
    write(root, f"{base}/Notes/workspace.md", "# Workspace\n\nFour panels can keep related places in view.\n")

    # Video 2, Ubuntu: a small but visibly uneven tree for Disk usage.
    base = "video2/ubuntu"
    write(root, f"{base}/Disk-usage/media/sample-data.bin", b"M" * (6 * 1024 * 1024))
    write(root, f"{base}/Disk-usage/exports/build-data.bin", b"E" * (3 * 1024 * 1024))
    write(root, f"{base}/Disk-usage/notes/plan.md", "# Capacity plan\n\nDemo content only.\n")
    (root / f"{base}/Incoming").mkdir(parents=True)

    # Video 2, macOS: Update adds a source-only folder; a second comparison
    # leaves one target-only file that Mirror previews for removal. Reviewed
    # synchronization does not replace existing differing files on macOS.
    base = "video2/macos"
    write(root, f"{base}/Project/overview.md", "# Release overview\n\nCurrent approved text.\n", NEW)
    write(root, f"{base}/Backup/overview.md", "# Release overview\n\nCurrent approved text.\n", NEW)
    write(root, f"{base}/Project/assets/diagram.svg", '<svg xmlns="http://www.w3.org/2000/svg" width="320" height="120"><text x="20" y="60">Current diagram</text></svg>\n', NEW)
    write(root, f"{base}/Project/notes.md", "# Notes\n\nNo changes here.\n", OLD)
    write(root, f"{base}/Backup/notes.md", "# Notes\n\nNo changes here.\n", OLD)
    write(root, f"{base}/Backup/retired-draft.txt", "Target-only file for the Mirror preview.\n", OLD)

    # Video 3: a terminal-sized local project, with a separate destination.
    base = "video3/macos"
    write(root, f"{base}/Projects/brief.md", "# Brief\n\nReview the files, then copy the approved set.\n")
    write(root, f"{base}/Projects/notes.txt", "A keyboard-first FileCat session.\n")
    write(root, f"{base}/Projects/report.csv", "item,count\nimages,4\ndocuments,3\n")
    write(root, f"{base}/Projects/scratch.tmp", "Temporary note for the Trash and Undo scene.\n")
    make_zip(root, f"{base}/Projects/reference.zip", {
        "reference/README.md": "# Reference\n\nA small archive for the terminal demo.\n",
        "reference/data.csv": "name,value\nalpha,1\nbeta,2\n",
    })
    (root / f"{base}/Backup").mkdir(parents=True)
    write(root, f"{base}/Reference/README.md", "# Tab reference\n\nA second terminal tab.\n")

    # Copy this tree to an isolated Ubuntu OpenSSH account for the SFTP scene.
    base = "sftp-demo/Release"
    write(root, f"{base}/build-notes.md", "# Demo release\n\nPrepared on the fictional FileCat demo server.\n")
    write(root, f"{base}/assets/cover.svg", '<svg xmlns="http://www.w3.org/2000/svg" width="320" height="120"><rect width="320" height="120" fill="#2879be"/><text x="20" y="72" fill="white">Demo server</text></svg>\n')
    write(root, f"{base}/logs/transfer.log", "2026-02-10 demo package prepared\n")

    manifest = {}
    for path in sorted(p for p in root.rglob("*") if p.is_file()):
        data = path.read_bytes()
        manifest[path.relative_to(root).as_posix()] = {
            "bytes": len(data),
            "sha256": hashlib.sha256(data).hexdigest(),
        }
    (root / "fixture-manifest.json").write_text(
        json.dumps(manifest, indent=2, sort_keys=True) + "\n", encoding="utf-8"
    )
    print(f"Prepared {len(manifest)} files in {root}")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--root", required=True, type=Path, help="new or empty recording folder")
    prepare(parser.parse_args().root.expanduser().resolve())
