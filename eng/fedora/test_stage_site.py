"""Tests for stage_site.py. Run with: python -I -m unittest discover -s eng/fedora -p "test_*.py"."""

from __future__ import annotations

from datetime import datetime, timedelta, timezone
import hashlib
import json
import shutil
import sys
import tempfile
import unittest
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
sys.path.insert(0, str(HERE.parent / "website"))

import stage_site  # noqa: E402
import upload_site  # noqa: E402
from test_upload_site import FakeRemote  # noqa: E402

SNAPSHOT = "1.2.0-1"
FINGERPRINT = "72007348715FBBAC82476A5A74DC017E83E60E41"
NOW = datetime(2026, 12, 21, 17, 45, 5, tzinfo=timezone.utc)
STAMP = "2026-12-21T17:45:05Z"
PACKAGES = {
    "filecat-1.2.0-1.fc45.x86_64.rpm": b"desktop package",
    "filecat-tui-1.2.0-1.fc45.x86_64.rpm": b"terminal package",
    "filecat-launch-guard-1.2.0-1.fc45.x86_64.rpm": b"launch guard package",
}
METADATA = {"primary": b"primary metadata", "filelists": b"file lists", "other": b"change logs"}
SIGNATURE = b"-----BEGIN PGP SIGNATURE-----\n\nstand-in\n-----END PGP SIGNATURE-----\n"
# The repository file that DNF used on the Fedora 45 test VMs (SHA-256 a87092f6...10dd85dc).
REPO_FILE = b"""# FileCat's signed DNF repository for Fedora: https://www.filecat.eu/download/
[filecat]
name=FileCat signed Fedora packages
mirrorlist=https://www.filecat.eu/fedora/mirrorlist
enabled=1
gpgcheck=1
repo_gpgcheck=1
gpgkey=https://www.filecat.eu/apt/filecat-archive-keyring.asc
skip_if_unavailable=0
metadata_expire=6h
"""


def sha256(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def write(path: Path, data: bytes) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(data)


class StageTests(unittest.TestCase):
    """A stage root as stage-signed-snapshot.sh leaves it, with stand-in RPMs, metadata and signature."""

    def setUp(self):
        self.temp = Path(tempfile.mkdtemp(prefix="filecat-dnf-stage-test-"))
        self.addCleanup(shutil.rmtree, self.temp)
        self.root = self.temp / "stage"
        self.output = self.temp / "output"
        self.snapshot = self.root / "snapshots" / SNAPSHOT
        self.repodata = self.snapshot / "repodata"
        self.pool = {}
        for name, data in PACKAGES.items():
            self.add_package(name, data)
        self.metadata = {}
        for kind, data in METADATA.items():
            self.metadata[kind] = f"{sha256(data)}-{kind}.xml.zst"
            write(self.repodata / self.metadata[kind], data)
        self.write_repomd()
        write(self.repodata / "repomd.xml.asc", SIGNATURE)
        self.write_manifest()

    def add_package(self, name, data):
        relative = f"sha256/{sha256(data)[:2]}/{sha256(data)}/{name}"
        write(self.root / "pool" / relative, data)
        self.pool[relative] = sha256(data)

    def write_repomd(self, sizes=None):
        entries = ""
        for kind, name in self.metadata.items():
            data = (self.repodata / name).read_bytes()
            entries += (f'  <data type="{kind}">\n'
                        f'    <checksum type="sha256">{sha256(data)}</checksum>\n'
                        f'    <location href="repodata/{name}"/>\n'
                        f'    <size>{(sizes or {}).get(kind, len(data))}</size>\n'
                        "  </data>\n")
        write(self.repodata / "repomd.xml", (
            '<?xml version="1.0" encoding="UTF-8"?>\n'
            '<repomd xmlns="http://linux.duke.edu/metadata/repo" xmlns:rpm="http://linux.duke.edu/metadata/rpm">\n'
            f"  <revision>1797871257</revision>\n{entries}</repomd>\n").encode())

    def write_manifest(self, extra=(), **header):
        fields = {"snapshot": SNAPSHOT, "version_release": "1.2.0-1.fc45", "fingerprint": FINGERPRINT,
                  "package_base_url": "https://www.filecat.eu/fedora/pool/", **header}
        lines = [f"{key}={value}" for key, value in fields.items()]
        lines += [f"{digest}  {relative}" for relative, digest in self.pool.items()]
        work = f"/work/out/stage/snapshots/.building-{SNAPSHOT}-98/repodata"  # how the script names these two
        lines += [f"{sha256((self.repodata / name).read_bytes())}  {work}/{name}"
                  for name in ("repomd.xml", "repomd.xml.asc") if (self.repodata / name).exists()]
        write(self.snapshot / stage_site.MANIFEST, "".join(f"{line}\n" for line in [*lines, *extra]).encode())

    def assertRefused(self, pattern, snapshot_id=SNAPSHOT):
        with self.assertRaisesRegex(stage_site.StageError, pattern):
            stage_site.stage(self.root, snapshot_id, self.output, now=NOW)
        self.assertFalse(self.output.exists())

    def test_stages_the_repository_and_its_entry_points(self):
        files = stage_site.stage(self.root, SNAPSHOT, self.output, now=NOW)
        site = self.output / "site"
        expected = {f"fedora/pool/{relative}" for relative in self.pool}
        expected |= {f"fedora/snapshots/{SNAPSHOT}/{p.relative_to(self.snapshot).as_posix()}"
                     for p in self.snapshot.rglob("*") if p.is_file()}
        expected |= {"fedora/filecat.repo", "fedora/index.html", "fedora/mirrorlist"}
        self.assertEqual(len(expected), 3 + 6 + 3)
        self.assertEqual({item["path"] for item in files}, expected)
        self.assertEqual({p.relative_to(site).as_posix() for p in site.rglob("*") if p.is_file()}, expected)
        manifest = json.loads((self.output / "site-manifest.json").read_text(encoding="utf-8"))
        self.assertEqual(manifest, {"schema": "filecat-website/1", "files": files, "page_updated_at": STAMP,
                                    "releases": [], "update_files": None})
        for item in files:
            data = (site / item["path"]).read_bytes()
            self.assertEqual((item["bytes"], item["sha256"]), (len(data), sha256(data)))
        for relative, data in zip(self.pool, PACKAGES.values()):
            self.assertEqual((site / "fedora/pool" / relative).read_bytes(), data)
        self.assertEqual((site / "fedora/mirrorlist").read_bytes(),
                         b"https://www.filecat.eu/fedora/snapshots/1.2.0-1/\n")
        self.assertEqual((site / "fedora/filecat.repo").read_bytes(), REPO_FILE)
        page = (site / "fedora/index.html").read_text(encoding="utf-8")
        for text in (f'<time class="site-updated" datetime="{STAMP}">Updated 21 Dec 2026, 17:45:05 UTC</time>',
                     "repository for Fedora 45 on x86_64. It holds FileCat 1.2.0-1.fc45:",
                     "sudo curl -fsSL -o /etc/yum.repos.d/filecat.repo https://www.filecat.eu/fedora/filecat.repo\n"
                     "sudo dnf install filecat</code>",
                     "<code>sudo dnf install filecat-tui</code>", "DNF asks twice to import", '"FileCat APT Archive"',
                     f"<code>{FINGERPRINT}</code>", '<a href="https://www.filecat.eu/download/">'):
            self.assertIn(text, page)
        self.assertNotIn("@", page)
        self.assertNotIn("flatpak", page)

    def test_page_names_the_launch_service_when_the_snapshot_holds_it(self):
        self.add_package("filecat-flatpak-bridge-9.9.9-1.fc45.noarch.rpm", b"launch service of the Flatpak")
        self.write_manifest(version_release="9.9.9-1.fc45")
        files = stage_site.stage(self.root, SNAPSHOT, self.output, now=NOW)
        self.assertEqual(len(files), 4 + 6 + 3)
        page = (self.output / "site/fedora/index.html").read_text(encoding="utf-8")
        self.assertIn("<code>sudo dnf install filecat-flatpak-bridge</code>", page)
        self.assertIn('<a href="/flatpak/">Flatpak</a>', page)
        self.assertNotIn("@", page)

    def test_upload_site_accepts_the_staged_folder(self):
        stage_site.stage(self.root, SNAPSHOT, self.output, now=NOW)
        manifest, local = upload_site.load_site(self.output)
        self.assertEqual({upload_site.gate_of(path) for path in local}, {"dnf"})
        self.assertEqual(len(upload_site.make_plan(local, FakeRemote()).refused), len(local))
        remote = FakeRemote()
        plan = upload_site.make_plan(local, remote, allow_dnf=True)
        self.assertEqual(plan.refused, [])
        self.assertEqual(plan.changes[-1], "fedora/mirrorlist")
        upload_site.require_fresh_page_headers(manifest, local, plan, remote, NOW + timedelta(minutes=10))
        with self.assertRaises(upload_site.UploadError):
            upload_site.require_fresh_page_headers(manifest, local, plan, remote, NOW + timedelta(hours=7))

    def test_pool_file_that_differs_from_the_hash_in_its_path_is_refused(self):
        relative = next(iter(self.pool))
        write(self.root / "pool" / relative, b"other bytes")
        self.assertRefused(f"pool/{relative}: its SHA-256 differs from the hash in its path")

    def test_pool_file_that_differs_from_the_snapshot_manifest_is_refused(self):
        relative = next(iter(self.pool))
        self.pool[relative] = "0" * 64
        self.write_manifest()
        self.assertRefused(f"pool/{relative}: its SHA-256 differs from FILECAT-SNAPSHOT-MANIFEST.txt")

    def test_missing_pool_file_is_refused(self):
        relative = next(iter(self.pool))
        (self.root / "pool" / relative).unlink()
        self.assertRefused(f"pool/{relative} is listed in FILECAT-SNAPSHOT-MANIFEST.txt but missing")

    def test_missing_metadata_file_is_refused(self):
        (self.repodata / self.metadata["filelists"]).unlink()
        self.assertRefused(f"repodata/{self.metadata['filelists']} is listed in repomd.xml but missing")

    def test_metadata_that_differs_from_its_checksum_is_refused(self):
        write(self.repodata / self.metadata["primary"], METADATA["primary"].upper())
        self.assertRefused(f"repodata/{self.metadata['primary']} differs from its checksum in repomd.xml")

    def test_metadata_that_differs_from_its_size_is_refused(self):
        self.write_repomd(sizes={"other": 1})
        self.write_manifest()
        self.assertRefused(f"repodata/{self.metadata['other']} differs from its size in repomd.xml")

    def test_signed_metadata_changed_after_staging_is_refused(self):
        repomd = self.repodata / "repomd.xml"
        original = repomd.read_bytes()
        repomd.write_bytes(original.replace(b"1797871257", b"1797871258"))
        self.assertRefused("1.2.0-1/repodata/repomd.xml differs from its SHA-256 in FILECAT-SNAPSHOT-MANIFEST.txt")
        repomd.write_bytes(original)
        write(self.repodata / "repomd.xml.asc", SIGNATURE.replace(b"stand-in", b"another"))
        self.assertRefused("repodata/repomd.xml.asc differs from its SHA-256 in FILECAT-SNAPSHOT-MANIFEST.txt")

    def test_unsigned_snapshot_is_refused(self):
        (self.repodata / "repomd.xml.asc").unlink()
        self.write_manifest()
        self.assertRefused("snapshots/1.2.0-1 lacks repodata/repomd.xml.asc")
        write(self.repodata / "repomd.xml.asc", b"not a signature")
        self.write_manifest()
        self.assertRefused("repomd.xml.asc is not an ASCII-armored signature")

    def test_snapshot_id_must_be_a_plain_name(self):
        for snapshot_id in ("../1.2.0-1", "1.2.0-1/", "1.2.0-1/..", "..", ".building-1.2.0-1-98", "", "1.2.0 1",
                            "1.2.0-1\n", "C:1.2.0-1"):
            with self.subTest(snapshot_id=snapshot_id):
                self.assertRefused("is not a plain snapshot name", snapshot_id)

    def test_manifest_of_another_snapshot_key_or_pool_is_refused(self):
        local_qa = "file:///work/out/stage/pool/"
        for change, pattern in (
                ({"snapshot": "1.1.9-1"}, "describes snapshot '1.1.9-1', not '1.2.0-1'"),
                ({"fingerprint": "0" * 40}, "not FileCat's archive key"),
                ({"package_base_url": local_qa},
                 f"packages are at {local_qa}, not https://www.filecat.eu/fedora/pool/"),
                ({"version_release": "1.2.0 <b>"}, "is not an RPM version-release"),
                ({"extra": ["notes=draft"]}, "line 10: not a line that stage-signed-snapshot.sh writes")):
            with self.subTest(change=change):
                self.write_manifest(**change)
                self.assertRefused(pattern)

    def test_file_outside_the_snapshot_layout_is_refused(self):
        write(self.repodata / "updateinfo.xml.zst", b"unlisted")
        self.assertRefused("repodata/updateinfo.xml.zst: not listed in repomd.xml")
        (self.repodata / "updateinfo.xml.zst").unlink()
        write(self.snapshot / "notes.txt", b"draft")
        self.assertRefused("snapshots/1.2.0-1/notes.txt: not part of a signed snapshot")

    def test_missing_snapshot_and_existing_output_are_refused(self):
        self.assertRefused("has no snapshot 1.2.1-1", "1.2.1-1")
        self.output.mkdir()
        with self.assertRaisesRegex(stage_site.StageError, "already exists"):
            stage_site.stage(self.root, SNAPSHOT, self.output, now=NOW)
        self.assertEqual(list(self.output.iterdir()), [])


if __name__ == "__main__":
    unittest.main()
