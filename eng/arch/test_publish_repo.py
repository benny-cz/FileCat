"""Tests for publish_repo.py, which runs on Windows. Run with: python -m unittest discover -s eng/arch -p "test_*.py"."""

from __future__ import annotations

from datetime import datetime, timezone
import io
import sys
import tarfile
import tempfile
import unittest
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))

if sys.platform == "win32":
    import publish_repo
    from publish_repo import website

LAST_WITHOUT = "1.2.0"  # the last release without the launch service of the Flatpak
LATER = "9.8.7"
NOW = datetime(2026, 12, 23, 5, 6, 7, tzinfo=timezone.utc)


@unittest.skipUnless(sys.platform == "win32", "publish_repo.py runs on Windows")
class PublishRepoTests(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory(prefix="filecat-arch-test-")
        self.addCleanup(temporary.cleanup)
        self.temp = Path(temporary.name)

    def index(self, version, packages, **changes):
        """A pacman database with one desc file per package, as repo-add writes it."""
        path = self.temp / "filecat.db"
        with tarfile.open(path, "w:gz") as archive:
            for package, digest in packages.items():
                folder = f"{package}-{version}-1"
                arch = "any" if package.endswith("-bridge") else "x86_64"
                values = {"FILENAME": f"{folder}-{arch}.pkg.tar.zst", "NAME": package, "VERSION": f"{version}-1",
                          "SHA256SUM": digest, "PGPSIG": "stand-in", "ARCH": arch, **changes}
                data = "".join(f"%{key}%\n{value}\n\n" for key, value in values.items() if value).encode()
                directory = tarfile.TarInfo(folder)
                directory.type = tarfile.DIRTYPE
                archive.addfile(directory)
                entry = tarfile.TarInfo(folder + "/desc")
                entry.size = len(data)
                archive.addfile(entry, io.BytesIO(data))
        return path

    def test_the_launch_service_is_a_package_of_later_releases(self):
        self.assertEqual(publish_repo.archive_names(LAST_WITHOUT),
                         {"filecat-bin": "filecat-bin-1.2.0-1-x86_64.pkg.tar.zst"})
        self.assertEqual(publish_repo.archive_names("1.10.0"), {
            "filecat-bin": "filecat-bin-1.10.0-1-x86_64.pkg.tar.zst",
            "filecat-flatpak-bridge": "filecat-flatpak-bridge-1.10.0-1-any.pkg.tar.zst"})

    def test_routing_of_a_live_repository_does_not_change(self):
        # live_version accepts only the bytes that the publisher wrote for the release that is live.
        self.assertEqual(publish_repo.routing(LAST_WITHOUT), (
            "# FileCat pacman repository 1.2.0\n"
            "RewriteEngine On\n"
            "RewriteRule ^(filecat\\.(?:db|files)(?:\\.sig)?)$ snapshots/1.2.0-1/$1 [END]\n"
            "RewriteRule ^(filecat-bin-[0-9.]+-[0-9]+-x86_64\\.pkg\\.tar\\.zst(?:\\.sig)?)$ /arch/$1 [END]\n"
            'Header always set Cache-Control "no-store"\n').encode())

    def test_routing_of_a_later_release_serves_both_packages(self):
        text = publish_repo.routing(LATER).decode()
        self.assertIn("RewriteRule ^(filecat-bin-", text)
        self.assertIn("RewriteRule ^(filecat-flatpak-bridge-[0-9.]+-[0-9]+-any\\.pkg\\.tar\\.zst(?:\\.sig)?)$ "
                      "/arch/$1 [END]\n", text)
        self.assertEqual(text.splitlines()[-1], 'Header always set Cache-Control "no-store"')

    def test_an_index_must_list_exactly_the_packages_of_its_release(self):
        both = {"filecat-bin": "a" * 64, "filecat-flatpak-bridge": "b" * 64}
        self.assertEqual(publish_repo.index_packages(self.index(LATER, both), LATER), {
            f"filecat-bin-{LATER}-1-x86_64.pkg.tar.zst": "a" * 64,
            f"filecat-flatpak-bridge-{LATER}-1-any.pkg.tar.zst": "b" * 64})
        app = {"filecat-bin": "a" * 64}
        self.assertEqual(publish_repo.index_packages(self.index(LAST_WITHOUT, app), LAST_WITHOUT),
                         {"filecat-bin-1.2.0-1-x86_64.pkg.tar.zst": "a" * 64})
        for version, packages, changes in ((LATER, app, {}), (LAST_WITHOUT, both, {}), (LATER, both, {"PGPSIG": ""})):
            with self.subTest(version=version, packages=list(packages), changes=changes):
                with self.assertRaises(website.UploadError):
                    publish_repo.index_packages(self.index(version, packages, **changes), version)

    def test_the_page_names_the_launch_service_from_the_release_that_has_it(self):
        page = publish_repo.render_landing(LAST_WITHOUT, NOW)
        self.assertNotIn("flatpak", page.lower())
        self.assertNotIn("@", page)
        page = publish_repo.render_landing(LATER, NOW)
        self.assertIn("<code>sudo pacman -Syu filecat-flatpak-bridge</code>", page)
        self.assertIn("filecat-bin-9.8.7-1-x86_64.pkg.tar.zst", page)
        self.assertIn("Updated 23 Dec 2026, 05:06:07 UTC", page)
        self.assertNotIn("@", page)


if __name__ == "__main__":
    unittest.main()
