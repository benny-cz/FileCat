#!/usr/bin/env python3
"""Guard the collected-corpus verifier against changed input bytes and paths."""

import hashlib
import importlib.util
import io
import json
from pathlib import Path
import tarfile
import tempfile
import unittest


SCRIPT = Path(__file__).with_name("verify_collected_corpus.py")
SPEC = importlib.util.spec_from_file_location("verify_collected_corpus", SCRIPT)
MODULE = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(MODULE)


def sha(data):
    return hashlib.sha256(data).hexdigest()


def make_archive(path, member_name, data):
    digest = sha(b"expected")
    listing = f"{digest} {len(data)}\n".encode()
    manifest = {"image": "cab-fuzz-test", "targets": {"cab-reader": {
        "files": 1, "bytes": len(data), "listing_sha256": sha(listing)}}}
    with tarfile.open(path, "w:gz") as archive:
        for name, body in ((member_name, data), ("manifest.json", json.dumps(manifest).encode())):
            item = tarfile.TarInfo(name)
            item.size = len(body)
            archive.addfile(item, io.BytesIO(body))


class CollectedCorpusTests(unittest.TestCase):
    def test_accepts_bounded_archive_and_rejects_changed_bytes_or_path(self):
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder) / "corpus.tar.gz"
            digest = sha(b"expected")
            name = f"corpora/cab-reader/{digest}"
            make_archive(path, name, b"expected")
            self.assertTrue(MODULE.verify(path, sha(path.read_bytes()))["verified"])
            make_archive(path, name, b"modified")
            with self.assertRaisesRegex(ValueError, "content hash mismatch"):
                MODULE.verify(path)
            make_archive(path, f"corpora/cab-reader/../../{digest}", b"expected")
            with self.assertRaisesRegex(ValueError, "unsafe name"):
                MODULE.verify(path)


if __name__ == "__main__":
    unittest.main()
