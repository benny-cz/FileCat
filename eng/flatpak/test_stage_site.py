"""Tests for stage_site.py. Run with: python -I -m unittest discover -s eng/flatpak -p "test_*.py"."""

from __future__ import annotations

import base64
import configparser
from datetime import datetime, timedelta, timezone
import gzip
import hashlib
import json
import shutil
import sys
import tempfile
import unittest
from pathlib import Path
from unittest import mock

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
sys.path.insert(0, str(HERE.parent / "website"))

import stage_site  # noqa: E402
import upload_site  # noqa: E402
from test_upload_site import FakeRemote  # noqa: E402

NOW = datetime(2026, 12, 23, 4, 45, 5, tzinfo=timezone.utc)
STAMP = "2026-12-23T04:45:05Z"
REF = b"app/eu.filecat.FileCat/x86_64/stable"
# A key made for this test, and the fingerprint that GnuPG prints for it.
TEST_KEY = base64.b64decode(
    "mDMEaVW5ABYJKwYBBAHaRw8BAQdAKGdjcCO2xAc7GxP+r2tptine3dg/KoH0ie0IQ0R5Zby0IUZpbGVDYXQgdGVzdCBrZXkgKG5vdCBhIHJlYWwgb25lKYiZBBMW"
    "CgBBFiEEsWlIGhIZoLAjf+4TfJOkFLMnU0YFAmlVuQACGwMFCQPCZwAFCwkIBwICIgIGFQoJCAsCBBYCAwECHgcCF4AACgkQfJOkFLMnU0Y1ygD/YvA0MF34poxs"
    "8O/pe+qU4I3+ScWT58G6xaSHvB1B/xwA/0Z/bC3pxbwiq/s7oGTFOOQ0g780wrrfm4tqr5TyY6wI")
TEST_FINGERPRINT = "B169481A1219A0B0237FEE137C93A414B3275346"


def sha256(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


class StageTests(unittest.TestCase):
    """A stage root as stage-signed-repo.sh leaves it, with stand-in objects, summaries and signatures."""

    def setUp(self):
        self.temp = Path(tempfile.mkdtemp(prefix="filecat-flatpak-stage-test-"))
        self.addCleanup(shutil.rmtree, self.temp, True)
        self.root = self.temp / "stage"
        self.repo = self.root / "repo"
        self.commit = sha256(b"commit of 1.9.0")
        self.summary = b"summary\0" + REF + b"\0" + bytes.fromhex(self.commit)
        self.index = b"index\0" + hashlib.sha256(self.summary).digest()
        for data, suffix in ((b"commit of 1.9.0", "commit"), (b"a folder", "dirtree"), (b"its mode", "dirmeta")):
            self.write_object(sha256(data), suffix, data)
        self.write_object(self.commit, "commitmeta", b"signature of the commit")
        self.write_object("ab" * 32, "filez", b"a compressed file")
        for path, data in {
            "config": b"[core]\nmode=archive-z2\n", f"deltas/Ab/{'c' * 41}/superblock": b"delta", f"deltas/Ab/{'c' * 41}/0": b"part",
            f"delta-indexes/Ab/{'c' * 41}.index": b"delta index", "summary": self.summary, "summary.sig": b"signature",
            "summary.idx": self.index, "summary.idx.sig": b"signature of the index",
            f"summaries/{sha256(self.summary)}.gz": gzip.compress(self.summary, mtime=0),
            f"summaries/{sha256(self.index)}.idx.sig": b"signature of the index",
            # The publisher's own files, which clients never read.
            f"refs/heads/{REF.decode()}": self.commit.encode() + b"\n", ".lock": b"", "tmp/cache/x": b"x", "state/y": b"y",
        }.items():
            self.write(path, data)
        (self.root / stage_site.KEY).write_bytes(TEST_KEY)
        self.write_manifest()
        patch = mock.patch.object(stage_site, "ARCHIVE_FINGERPRINT", TEST_FINGERPRINT)
        patch.start()
        self.addCleanup(patch.stop)

    def write(self, path: str, data: bytes) -> None:
        target = self.repo / path
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_bytes(data)

    def write_object(self, name: str, suffix: str, data: bytes) -> None:
        self.write(f"objects/{name[:2]}/{name[2:]}.{suffix}", data)

    def write_manifest(self, extra: tuple[str, ...] = (), **changes: str) -> None:
        header = {"version": "1.9.0", "commit": self.commit, "bundle_commit": "12" * 32, "bundle_sha256": "34" * 32,
                  "fingerprint": TEST_FINGERPRINT, **changes}
        files = sorted(path.relative_to(self.repo).as_posix() for path in self.repo.rglob("*") if path.is_file())
        lines = [f"{name}={value}" for name, value in header.items() if value]
        lines += [f"{sha256((self.repo / path).read_bytes())}  {path}" for path in files
                  if not path.startswith(("refs/", "tmp/", "state/", ".lock"))]
        (self.root / stage_site.MANIFEST).write_bytes(("\n".join([*lines, *extra]) + "\n").encode())

    def refused(self, *fragments: str) -> None:
        output = self.temp / "out"
        with self.assertRaises(stage_site.StageError) as raised:
            stage_site.stage(self.root, output, NOW)
        self.assertFalse(output.exists())
        for fragment in fragments:
            self.assertIn(fragment, str(raised.exception))

    def test_stages_what_clients_read(self):
        header, files = stage_site.stage(self.root, self.temp / "out", NOW)
        self.assertEqual(header["commit"], self.commit)
        site = self.temp / "out/site"
        paths = {item["path"] for item in files}
        self.assertEqual(paths, {path.relative_to(site).as_posix() for path in site.rglob("*") if path.is_file()})
        # Five objects, two parts of a delta and its index, the configuration, the four entry points and two summaries.
        self.assertEqual(sum(path.startswith("flatpak/repo/") for path in paths), 5 + 3 + 1 + 4 + 2)
        self.assertFalse([path for path in paths if "refs/" in path or "/tmp/" in path or path.endswith(".lock")])
        key = base64.b64encode(TEST_KEY).decode()
        for name, section, expected in (
                ("filecat.flatpakrepo", "Flatpak Repo", {"defaultbranch": "stable"}),
                ("filecat.flatpakref", "Flatpak Ref", {"name": "eu.filecat.FileCat", "branch": "stable", "isruntime": "false",
                                                       "suggestremotename": "filecat",
                                                       "runtimerepo": "https://dl.flathub.org/repo/flathub.flatpakrepo"})):
            parser = configparser.ConfigParser(interpolation=None)
            parser.read_string((site / "flatpak" / name).read_text(encoding="utf-8"))
            values = dict(parser[section])
            self.assertLessEqual({"url": "https://www.filecat.eu/flatpak/repo/", "gpgkey": key, **expected}.items(), values.items())
        page = (site / "flatpak/index.html").read_text(encoding="utf-8")
        self.assertIn("FileCat 1.9.0 for x86_64 Linux", page)
        self.assertIn(f'<time class="site-updated" datetime="{STAMP}">Updated 23 Dec 2026, 04:45:05 UTC</time>', page)
        self.assertNotIn("@", page)
        self.assertEqual(json.loads((self.temp / "out/site-manifest.json").read_text())["page_updated_at"], STAMP)

    def test_the_uploader_takes_it_with_its_flag(self):
        stage_site.stage(self.root, self.temp / "out", NOW)
        manifest, local = upload_site.load_site(self.temp / "out")
        self.assertTrue(upload_site.make_plan(local, FakeRemote()).refused)
        remote = FakeRemote()
        plan = upload_site.make_plan(local, remote, allow_flatpak=True)
        self.assertEqual(plan.refused, [])
        upload_site.require_fresh_page_headers(manifest, local, plan, remote, NOW + timedelta(minutes=1))

    def test_refuses_a_repository_that_changed_after_signing(self):
        self.write_object("cd" * 32, "filez", b"added later")
        self.refused("is not in FILECAT-REPOSITORY-MANIFEST.txt")
        (self.repo / f"objects/cd/{'cd' * 31}.filez").unlink()
        self.write_object("ab" * 32, "filez", b"another file")
        self.refused(f"objects/ab/{'ab' * 31}.filez differs")
        (self.repo / f"objects/ab/{'ab' * 31}.filez").unlink()
        self.refused("is not a file there")

    def test_refuses_an_object_that_is_not_what_its_name_says(self):
        self.write_object("ef" * 32, "dirtree", b"a folder")
        self.write_manifest()
        self.refused(f"objects/ef/{'ef' * 31}.dirtree", "its name promises")

    def test_refuses_an_unsigned_commit(self):
        (self.repo / f"objects/{self.commit[:2]}/{self.commit[2:]}.commitmeta").unlink()
        self.write_manifest()
        self.refused("lacks its commit's signature")

    def test_refuses_summaries_that_do_not_name_the_commit(self):
        for missing in ("summary", "summary.sig", "summary.idx", "summary.idx.sig"):
            with self.subTest(missing=missing):
                kept = (self.repo / missing).read_bytes()
                (self.repo / missing).unlink()
                self.write_manifest()
                self.refused(f"lacks {missing} ")
                self.write(missing, kept)
        self.write("summary", REF + bytes.fromhex(sha256(b"commit of 1.8.0")))
        self.write_manifest()
        self.refused("repo/summary does not name commit " + self.commit)
        self.write("summary", self.summary)
        self.write("summary.idx", b"index\0" + bytes(32))
        self.write_manifest()
        self.refused("repo/summary.idx lists no summary that names commit")
        self.write("summary.idx", self.index)
        (self.repo / f"summaries/{sha256(self.index)}.idx.sig").unlink()
        self.write_manifest()
        self.refused("lacks the index's signature")

    def test_refuses_a_summary_under_a_wrong_name(self):
        self.write(f"summaries/{'ab' * 32}.gz", gzip.compress(self.summary, mtime=0))
        self.write_manifest()
        self.refused(f"summaries/{'ab' * 32}.gz", "its name promises")

    def test_refuses_another_key(self):
        self.write_manifest(fingerprint="0" * 40)
        self.refused("not FileCat's archive key")
        self.write_manifest()
        with mock.patch.object(stage_site, "key_fingerprint", return_value="1" * 40):
            self.refused("holds the key " + "1" * 40)
        (self.root / stage_site.KEY).write_bytes(b"-----BEGIN PGP PUBLIC KEY BLOCK-----\n")
        self.refused("is not a binary OpenPGP public key")

    def test_refuses_a_malformed_manifest(self):
        for extra in ("nonsense", f"{'0' * 64}  objects/../config", f"{'0' * 64}  refs/heads/x", "version=1.9.1"):
            with self.subTest(extra=extra):
                self.write_manifest((extra,))
                self.refused("not a line that stage-signed-repo.sh writes")
        for name in stage_site.HEADER_KEYS:
            with self.subTest(name=name):
                self.write_manifest(**{name: ""})
                self.refused(f"has no {name}= line")

    def test_never_overwrites(self):
        (self.temp / "out").mkdir()
        with self.assertRaisesRegex(stage_site.StageError, "already exists"):
            stage_site.stage(self.root, self.temp / "out", NOW)


class KeyTests(unittest.TestCase):
    def test_fingerprint_is_the_one_gnupg_prints(self):
        self.assertEqual(stage_site.key_fingerprint(TEST_KEY), TEST_FINGERPRINT)

    def test_a_cut_off_key_is_refused(self):
        for data in (b"", TEST_KEY[:1], TEST_KEY[:20], b"\x00" + TEST_KEY[1:]):
            with self.subTest(length=len(data)), self.assertRaises(stage_site.StageError):
                stage_site.key_fingerprint(data)


if __name__ == "__main__":
    unittest.main()
