#!/usr/bin/env python3
"""Verify a collected fuzz corpus without extracting untrusted tar members.

Usage: verify_collected_corpus.py ARCHIVE.tar.gz [EXPECTED_SHA256]
"""

import hashlib
import json
from pathlib import Path
import re
import sys
import tarfile


MEMBER = re.compile(r"corpora/([a-z0-9]+(?:-[a-z0-9]+)*)/([0-9a-f]{64})\Z")
MAX_MEMBERS = 200_000
MAX_BLOB = 1 << 20


def sha(data):
    return hashlib.sha256(data).hexdigest()


def verify(path, expected=None):
    archive_sha = sha(path.read_bytes())
    if expected is not None and archive_sha != expected.lower():
        raise ValueError("archive SHA-256 differs from the expected transport")
    entries = {}
    manifest = None
    count = 0
    with tarfile.open(path, "r|gz") as archive:
        for item in archive:
            count += 1
            if count > MAX_MEMBERS or not item.isfile() or item.size > MAX_BLOB:
                raise ValueError("invalid or oversized tar member")
            stream = archive.extractfile(item)
            if stream is None:
                raise ValueError("unreadable tar member")
            data = stream.read(MAX_BLOB + 1)
            if len(data) != item.size:
                raise ValueError("truncated tar member")
            if item.name == "manifest.json":
                if manifest is not None:
                    raise ValueError("duplicate manifest")
                manifest = json.loads(data)
                continue
            match = MEMBER.fullmatch(item.name)
            if match is None or sha(data) != match.group(2):
                raise ValueError("unsafe name or content hash mismatch: " + item.name)
            target, digest = match.groups()
            target_entries = entries.setdefault(target, {})
            if digest in target_entries:
                raise ValueError("duplicate corpus member: " + item.name)
            target_entries[digest] = len(data)
    if not isinstance(manifest, dict) or set(manifest) != {"image", "targets"}:
        raise ValueError("missing or malformed manifest")
    if not isinstance(manifest["image"], str) or not re.fullmatch(r"[a-z0-9]+(?:-[a-z0-9]+)*", manifest["image"]):
        raise ValueError("invalid image name")
    if not isinstance(manifest["targets"], dict) or not entries or set(entries) != set(manifest["targets"]):
        raise ValueError("target inventory differs from manifest")
    rows = {}
    for target, blobs in sorted(entries.items()):
        listing = "".join(f"{digest} {size}\n" for digest, size in sorted(blobs.items()))
        row = {"files": len(blobs), "bytes": sum(blobs.values()), "listing_sha256": sha(listing.encode())}
        if manifest["targets"][target] != row:
            raise ValueError("corpus inventory differs from manifest: " + target)
        rows[target] = row
    return {"schema": "filecat-fuzz-corpus-archive/1", "archive": path.as_posix(),
            "archiveSha256": archive_sha, "image": manifest["image"],
            "targets": rows, "files": sum(row["files"] for row in rows.values()),
            "bytes": sum(row["bytes"] for row in rows.values()), "verified": True}


if __name__ == "__main__":
    if len(sys.argv) not in (2, 3):
        raise SystemExit(__doc__)
    try:
        print(json.dumps(verify(Path(sys.argv[1]), sys.argv[2] if len(sys.argv) == 3 else None), indent=2))
    except (ValueError, OSError, tarfile.TarError, json.JSONDecodeError) as error:
        raise SystemExit(str(error)) from error
