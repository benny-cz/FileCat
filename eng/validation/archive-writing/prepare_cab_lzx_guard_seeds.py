#!/usr/bin/env python3
"""Make a new CAB LZX fuzz corpus with deterministic four-frame guard inputs.

The first frame cycles through all byte values. The harness's shape-5 input
builder appends three alternating-byte frames. With window 21, Normal and the
literal parser, this reaches the encoder's bounded frame fallback. Keep the
original seed directory untouched until its active run is sealed.
"""

import argparse
import hashlib
import json
from pathlib import Path
import shutil


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("source", type=Path, help="Existing synthetic .bin seed directory")
    parser.add_argument("destination", type=Path, help="New directory to create")
    parser.add_argument("--rotations", type=int, default=148)
    args = parser.parse_args()

    source = args.source.resolve(strict=True)
    destination = args.destination.absolute()
    if not source.is_dir() or destination.exists() or not 1 <= args.rotations <= 256:
        parser.error("Choose an existing seed directory, a new output directory and 1..256 rotations")
    originals = sorted(source.iterdir())
    if not originals or len(originals) + args.rotations > 256 or any(
        not item.is_file() or item.is_symlink() or item.suffix != ".bin" or item.stat().st_size > 1048576
        for item in originals
    ) or any((source / f"guard-{shift:03d}.bin").exists() for shift in range(args.rotations)):
        parser.error("Source entries must be bounded ordinary .bin files, with at most 256 total seeds")
    if sum(item.stat().st_size for item in originals) + 260 * args.rotations > 16 * 1048576:
        parser.error("Combined seeds exceed the fuzz supervisor's 16 MiB limit")

    destination.mkdir(parents=True)
    for item in originals:
        shutil.copyfile(item, destination / item.name)
    for shift in range(args.rotations):
        data = bytes((6, 0, 2, 5)) + bytes((index + shift) & 255 for index in range(256))
        (destination / f"guard-{shift:03d}.bin").write_bytes(data)

    entries = sorted(destination.iterdir())
    digest = hashlib.sha256()
    for item in entries:
        digest.update(item.name.encode("ascii"))
        digest.update(hashlib.sha256(item.read_bytes()).digest())
    print(json.dumps({"originals": len(originals), "rotations": args.rotations,
                      "seeds": len(entries), "inventory_sha256": digest.hexdigest()}))


if __name__ == "__main__":
    main()
