#!/usr/bin/env python3
"""Compare a sealed target's seed folder with a fresh make-worker-seeds archive.

Usage: verify_fuzz_seed_parity.py TRANSPORT.tar.gz SEEDS.tar.gz TARGET
Run the normal transport verifier first; this additional check catches a stale
seed directory even when the transport faithfully records every seed it held.
"""

import hashlib
import json
from pathlib import Path, PurePosixPath
import re
import sys
import tarfile


def sha(path):
    digest = hashlib.sha256()
    with path.open("rb") as stream:
        for block in iter(lambda: stream.read(1024 * 1024), b""):
            digest.update(block)
    return digest.hexdigest()


def inventory(archive, prefix):
    found = {}
    total = 0
    for item in archive.getmembers():
        if not item.name.startswith(prefix):
            continue
        relative = item.name[len(prefix):]
        if not relative and item.isdir():
            continue
        parts = PurePosixPath(relative).parts
        if (not item.isfile() or item.issym() or item.islnk() or
                len(parts) != 1 or parts[0] != relative or
                not relative.endswith(".bin") or relative in found or
                item.size > 1024 * 1024):
            raise ValueError("Invalid or duplicate target seed: " + item.name)
        data = archive.extractfile(item).read()
        if len(data) != item.size:
            raise ValueError("Truncated target seed: " + item.name)
        total += len(data)
        found[relative] = {"bytes": len(data), "sha256": hashlib.sha256(data).hexdigest()}
    if not found or len(found) > 256 or total > 16 * 1024 * 1024:
        raise ValueError("Target seed inventory is absent or exceeds its bounds")
    return found


def main():
    if len(sys.argv) != 4 or not re.fullmatch(r"[a-z0-9-]+", sys.argv[3]):
        raise SystemExit("usage: verify_fuzz_seed_parity.py TRANSPORT.tar.gz SEEDS.tar.gz TARGET")
    transport, seeds, target = Path(sys.argv[1]), Path(sys.argv[2]), sys.argv[3]
    with tarfile.open(transport, "r:gz") as archive:
        index = json.load(archive.extractfile("index.json"))
        if index["target"] != target:
            raise ValueError("The sealed transport names another target")
        recorded = inventory(archive, f"image/seeds-{target}/")
    with tarfile.open(seeds, "r:gz") as archive:
        generated = inventory(archive, f"seeds-{target}/")
    missing = sorted(generated.keys() - recorded.keys())
    extra = sorted(recorded.keys() - generated.keys())
    changed = sorted(name for name in recorded.keys() & generated.keys()
                     if recorded[name] != generated[name])
    result = {"schema": "filecat-fuzz-seed-parity/1", "target": target,
              "candidate": index["candidate"], "image": index["image"],
              "transportSha256": sha(transport), "seedArchiveSha256": sha(seeds),
              "recordedCount": len(recorded), "generatedCount": len(generated),
              "missingFromImage": missing, "extraInImage": extra, "changed": changed,
              "match": not (missing or extra or changed)}
    print(json.dumps(result, indent=2))
    return 0 if result["match"] else 1


if __name__ == "__main__":
    sys.exit(main())
