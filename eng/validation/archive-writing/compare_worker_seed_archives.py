#!/usr/bin/env python3
"""Compare current make-worker-seeds output with pinned structured-lane seed archives.

Usage: compare_worker_seed_archives.py GENERATED_DIR ARCHIVE.tar.gz [ARCHIVE.tar.gz ...]
The archives must contain disjoint seeds-TARGET/ folders. This checks seed
bytes, not production-code equivalence between the source revisions.
"""

import hashlib
import json
from pathlib import Path
import subprocess
import sys
import tarfile


def sha(data):
    return hashlib.sha256(data).hexdigest()


def archive_seeds(path):
    targets = {}
    with tarfile.open(path, "r:gz") as archive:
        for item in archive:
            name = item.name.removeprefix("./")
            if item.isdir() and (name in ("", ".") or name.startswith("seeds-") and name.count("/") <= 1):
                continue
            parts = name.split("/")
            if (not item.isfile() or item.issym() or item.islnk() or len(parts) != 2 or
                    not parts[0].startswith("seeds-") or not parts[0][6:].replace("-", "").isalnum() or
                    parts[1] in ("", ".", "..") or item.size > 1024 * 1024):
                raise ValueError(f"Invalid seed archive member: {item.name}")
            target, leaf = parts[0][6:], parts[1]
            data = archive.extractfile(item).read()
            if len(data) != item.size or leaf in targets.setdefault(target, {}):
                raise ValueError(f"Truncated or duplicate seed: {item.name}")
            targets[target][leaf] = {"bytes": len(data), "sha256": sha(data)}
    if not targets or any(not seeds or len(seeds) > 256 for seeds in targets.values()):
        raise ValueError("An archive has no bounded target seed inventory")
    return targets


def main():
    if len(sys.argv) < 3:
        raise SystemExit("usage: compare_worker_seed_archives.py GENERATED_DIR ARCHIVE.tar.gz [ARCHIVE.tar.gz ...]")
    generated = Path(sys.argv[1]).resolve(strict=True)
    if not generated.is_dir():
        raise ValueError("Generated seed path is not a directory")
    rows = []
    seen = set()
    for argument in sys.argv[2:]:
        archive = Path(argument)
        source = archive_seeds(archive)
        overlap = seen.intersection(source)
        if overlap:
            raise ValueError("Duplicate target across archives: " + ", ".join(sorted(overlap)))
        seen.update(source)
        targets = {}
        for target, recorded in sorted(source.items()):
            folder = generated / target
            if not folder.is_dir() or folder.is_symlink():
                raise ValueError("Current seed folder missing: " + target)
            paths = list(folder.iterdir())
            if any(not path.is_file() or path.is_symlink() for path in paths):
                raise ValueError("Current seed folder has a non-file: " + target)
            current = {path.name: {"bytes": path.stat().st_size, "sha256": sha(path.read_bytes())}
                       for path in paths}
            targets[target] = {"recorded": len(recorded), "generated": len(current),
                               "missing": sorted(recorded.keys() - current.keys()),
                               "extra": sorted(current.keys() - recorded.keys()),
                               "changed": sorted(name for name in recorded.keys() & current.keys()
                                                 if recorded[name] != current[name])}
        rows.append({"archive": str(archive).replace("\\", "/"),
                     "archiveSha256": sha(archive.read_bytes()), "targets": targets})
    matched = all(not (item["missing"] or item["extra"] or item["changed"])
                  for row in rows for item in row["targets"].values())
    root = Path(__file__).resolve().parents[3]
    candidate = subprocess.check_output(["git", "-C", str(root), "rev-parse", "HEAD"], text=True).strip()
    harness = root / "eng/validation/archive-writing/ArchiveFuzzHarness/bin/Release/net10.0/FileCat.ArchiveFuzzHarness.dll"
    core = root / "src/FileCat.Core/bin/Release/net10.0/FileCat.Core.dll"
    print(json.dumps({"schema": "filecat-worker-seed-archive-parity/1", "candidateCommit": candidate,
                      "generatedDirectory": str(generated), "harnessSha256": sha(harness.read_bytes()),
                      "coreSha256": sha(core.read_bytes()), "archives": rows,
                      "targets": len(seen), "match": matched}, indent=2))
    return 0 if matched else 1


if __name__ == "__main__":
    sys.exit(main())
