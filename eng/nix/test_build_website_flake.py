"""Tests for build_website_flake.py. Run with: python -I -m unittest discover -s eng/nix -p "test_*.py"."""

from __future__ import annotations

from datetime import datetime, timezone
import base64
import hashlib
import json
import sys
import tarfile
import tempfile
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))

import build_website_flake as builder  # noqa: E402

NOW = datetime(2026, 12, 23, 5, 6, 7, tzinfo=timezone.utc)


def sri(data: bytes) -> str:
    return "sha256-" + base64.b64encode(hashlib.sha256(data).digest()).decode()


class WebsiteFlakeTests(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory(prefix="filecat-nix-test-")
        self.addCleanup(temporary.cleanup)
        self.temp = Path(temporary.name)

    def release(self, version, *names):
        """A release folder with stand-in files, its manifest and its checksums."""
        folder = self.temp / version
        folder.mkdir()
        for name in names:
            (folder / name).write_bytes(b"stand-in for " + name.encode())
        files = [{"Name": name, "Bytes": (folder / name).stat().st_size,
                  "SHA256": hashlib.sha256((folder / name).read_bytes()).hexdigest()} for name in names]
        manifest = folder / f"FileCat-{version}-linux-assets.json"
        manifest.write_text(json.dumps({"Version": version, "Platform": "linux", "Files": files}), encoding="utf-8")
        (folder / "SHA256SUMS").write_text("".join(
            f"{hashlib.sha256((folder / name).read_bytes()).hexdigest()}  {name}\n" for name in (*names, manifest.name)),
            encoding="utf-8")
        return folder

    def build(self, version, folder):
        output = self.temp / f"out-{version}"
        builder.build(folder, version, output, NOW)
        with tarfile.open(output / "site/nix/filecat-flake.tar.gz") as archive:
            files = {member.name: archive.extractfile(member).read() for member in archive}
        return files, (output / "site/nix/index.html").read_text(encoding="utf-8")

    def test_a_later_release_brings_the_launch_service(self):
        image, service = "FileCat-9.8.7-x86_64.AppImage", "filecat-flatpak-bridge_9.8.7_all.deb"
        files, page = self.build("9.8.7", self.release("9.8.7", image, service))
        self.assertEqual(json.loads(files["filecat-nix/release.json"]), {
            "version": "9.8.7", "appImageHash": sri(b"stand-in for " + image.encode()),
            "flatpakBridgeHash": sri(b"stand-in for " + service.encode())})
        self.assertIn("programs.filecat.flatpakBridge.enable", page)
        self.assertNotRegex(page, "@[A-Z_]+@")
        # Every file that the flake's own files name is in the archive.
        for name, data in files.items():
            for part in data.decode("utf-8").replace("(", " ").replace(")", " ").split():
                if part.startswith("./") and part.rstrip(";").endswith((".nix", ".json")):
                    self.assertIn("filecat-nix/" + part.rstrip(";").removeprefix("./"), files, f"{name} names {part}")

    def test_a_release_without_the_service_has_no_hash_and_no_text_about_it(self):
        image = "FileCat-1.2.0-x86_64.AppImage"
        files, page = self.build("1.2.0", self.release("1.2.0", image))
        self.assertEqual(json.loads(files["filecat-nix/release.json"]),
                         {"version": "1.2.0", "appImageHash": sri(b"stand-in for " + image.encode())})
        self.assertNotIn("flatpak", page.lower())

    def test_a_file_that_differs_from_the_manifests_is_refused(self):
        image, service = "FileCat-9.8.7-x86_64.AppImage", "filecat-flatpak-bridge_9.8.7_all.deb"
        folder = self.release("9.8.7", image, service)
        (folder / service).write_bytes(b"other bytes")
        with self.assertRaisesRegex(ValueError, "does not match the published release manifests"):
            self.build("9.8.7", folder)
        self.assertFalse((self.temp / "out-9.8.7").exists())


if __name__ == "__main__":
    unittest.main()
