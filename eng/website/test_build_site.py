"""Tests for build_site.py against a throwaway repository, a made-up release and its manifests. No network.

    python -I -m unittest discover -s eng/website -p "test_*.py"
"""
import hashlib
import tomllib
import io
import json
import os
import re
from pathlib import Path
import shutil
import subprocess
import sys
import tarfile
import tempfile
import unittest
import xml.etree.ElementTree as ET
import zipfile

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
import build_site  # noqa: E402

REPO = HERE.parents[1]
VERSION = "9.9.9"
CONTACT = "security-test@example.org"
COMMIT_DATE = "2026-12-20T12:00:00+00:00"
TAG_DATE = "2026-12-20T13:00:00+00:00"

DOCS = {
    "SECURITY.md": f"# Security policy\n\n## Reporting\n\nEmail the maintainer, {CONTACT}. See [servicing](docs/SERVICING.md)."
                   "\n<!-- a comment the site drops -->\n",
    "docs/PRIVACY.md": f"# FileCat privacy policy\n\nEmail {CONTACT}; see [Removing FileCat](DOWNLOAD.md#removing-filecat), "
                       "the [update channel](UPDATE_CHANNEL.md) and the [security policy](../SECURITY.md#reporting).\n",
    "docs/SUPPORT.md": f"# FileCat support\n\nEmail [{CONTACT}](mailto:{CONTACT}). See [downloads](DOWNLOAD.md) "
                       "and [security reporting](../SECURITY.md#reporting).\n",
    "docs/DOWNLOAD.md": f"# Download FileCat\n\nGet [FileCat {VERSION}](https://www.filecat.eu/releases/{VERSION}/): the "
                        f"[installer](https://www.filecat.eu/releases/{VERSION}/FileCat-{VERSION}-win-x64-setup.exe). "
                        "Read the [privacy policy](PRIVACY.md) and the [README](../README.md#build).\n\n"
                        "| System | File |\n|---|---|\n| Windows | `setup.exe` |\n\n"
                        "### Install with WinGet on Windows 11 x64\n\n"
                        "#### Install with Scoop on Windows x64\n\n## Removing FileCat\n\nDelete it.\n"
                        "\n### The terminal UI (filecat-tui)\n\n#### Install with mise on Windows or Linux x64\n"
                        "\n### First start: the launch guard\n",
    f"docs/release/{VERSION}/RELEASE_NOTES_{VERSION}.md":
        f"# FileCat {VERSION}\n\nSome **notes**: the [download page](https://www.filecat.eu/download/), "
        "[all releases](https://www.filecat.eu/releases/) and the [limits](#known-limitations).\n\n"
        "<!-- an ordinary comment -->\n\n## Known limitations\n\n- One.\n",
}
SOURCES = {
    "README.md": "# FileCat\n", "LICENSE": "MIT\n", "THIRD-PARTY-NOTICES.md": "notices\n", "global.json": "{}\n",
    "Directory.Build.props": "<Project />\n", "Directory.Build.targets": "<Project />\n",
    "Directory.Packages.props": "<Project />\n", "NuGet.Config": "<configuration />\n", "FileCat.slnx": "<Solution />\n",
    ".editorconfig": "root = true\n", ".gitignore": "bin/\n", ".gitlab-ci.yml": "job: x\n", "Zip-GitFiles.ps1": "#\n",
    ".gitattributes": "* text=auto\n*.cs text eol=crlf\n*.png binary\n*.ico binary\n*.bin binary\n",
    "src/App/Program.cs": "class P\n{\n}\n", "src/App/README.md": "dev notes\n", "src/App/data.bin": "\x00\x01\r\n",
    "src/ThirdParty/Lib/THIRD-PARTY-CHANGES.md": "changes\n", "licenses/dep/LICENSE.md": "license\n",
    "lang/languages.json": "{}\n", "lang/cs/notes.md": "dev notes\n",
    "eng/build.sh": "#!/bin/sh\necho build\n", "eng/notes.md": "dev notes\n", "eng/TerminalNotices/NOTICE.md": "n\n",
    "eng/validation/check.py": "print()\n", "eng/validation/Remove-BootstrapTemporary.ps1": "function R {}\n",
    "eng/validation/Stop-BootstrapCompiler.ps1": "function S {}\n", "eng/ci/job.yml": "x: 1\n",
    "tests/T.cs": "class T {}\n", "tools/x.py": "pass\n", ".github/workflows/ci.yml": "on: push\n",
    "docs/BUILDING.md": "building\n",
}
THEMES = ["windows/Terminal.png", "windows/Classic.png", "windows/Psychedelic.png", "windows/DosCommander.png",
          "macos/ClassicDark.png", "windows/Cyberpunk.png", "windows/Steampunk.png", "windows/HighContrast.png"]
TERMINAL_THEME_PICTURES = [
    f"screenshots/terminal/filecat-tui-theme-{theme}.png"
    for theme in ("classic-dark", "classic", "cyberpunk", "dos-commander", "high-contrast",
                  "psychedelic", "steampunk", "terminal")
]
PICTURES = ["docs/screenshots/windows/WorkspaceSelected-20261030.png", "docs/screenshots/terminal/filecat-tui-panels.png",
            "docs/screenshots/terminal/filecat-tui-copy-review.png", "docs/screenshots/ubuntu/ClassicDark.png",
            "docs/images/filecat-icon-72.png", "src/FileCat.App/Assets/filecat.ico"] + \
           ["docs/screenshots/" + theme for theme in THEMES] + ["docs/" + path for path in TERMINAL_THEME_PICTURES]
RELEASE_FILES = {
    "windows": {f"FileCat-{VERSION}-win-x64-setup.exe": b"MZ a made-up installer",
                f"sbom-{VERSION}-win-x64-setup-payload.spdx.json": b'{"spdxVersion": "SPDX-2.3"}\n'},
    "linux": {f"filecat_{VERSION}_amd64.deb": b"!<arch>\nmade-up", f"FileCat-{VERSION}-linux-x64.tar.gz": b"\x1f\x8b fake"},
    "macos": {f"FileCat-{VERSION}-osx-arm64.zip": b"PK made-up"},
}


def git_env(date: str) -> dict:
    env = dict(os.environ)
    env.update({"GIT_CONFIG_NOSYSTEM": "1", "GIT_AUTHOR_DATE": date, "GIT_COMMITTER_DATE": date,
                "GIT_AUTHOR_NAME": "Test", "GIT_AUTHOR_EMAIL": "test@example.invalid",
                "GIT_COMMITTER_NAME": "Test", "GIT_COMMITTER_EMAIL": "test@example.invalid"})
    return env


def run_git(repo: Path, *args: str, date: str = COMMIT_DATE):
    env = git_env(date)
    empty = repo.parent / "empty-gitconfig"
    empty.write_text("")
    env["GIT_CONFIG_GLOBAL"] = str(empty)
    subprocess.run(["git", "-C", str(repo), *args], check=True, capture_output=True, env=env)


def make_repo(repo: Path) -> str:
    repo.mkdir(parents=True)
    run_git(repo, "init", "-q")
    for rel, text in {**SOURCES, **DOCS}.items():
        path = repo / rel
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(text.encode("utf-8"))
    for rel in PICTURES:
        (repo / rel).parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(REPO / rel, repo / rel)
    run_git(repo, "add", "-A")
    run_git(repo, "update-index", "--chmod=+x", "eng/build.sh")
    run_git(repo, "commit", "-q", "-m", "fixture")
    run_git(repo, "tag", "-a", f"v{VERSION}", "-m", f"FileCat {VERSION}", date=TAG_DATE)
    return subprocess.run(["git", "-C", str(repo), "rev-parse", "HEAD"], check=True, capture_output=True,
                          text=True).stdout.strip()


def make_release(folder: Path, commit: str, files=RELEASE_FILES) -> Path:
    folder.mkdir(parents=True)
    for platform, items in files.items():
        entries = []
        for name, data in items.items():
            (folder / name).write_bytes(data)
            entries.append({"Name": name, "Bytes": len(data), "SHA256": hashlib.sha256(data).hexdigest()})
        manifest = {"SourceCommit": commit, "Platform": platform, "Version": VERSION,
                    "CandidateRef": f"refs/tags/v{VERSION}-rc.1", "SelectorSHA256": "0" * 64, "Files": entries,
                    "CandidateQualified": False, "SigningVerified": False, "InstallerVersionSuffixPreserved": True}
        (folder / f"FileCat-{VERSION}-{platform}-assets.json").write_text(json.dumps(manifest, indent=2) + "\n")
    return folder


class Fixture(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.temp = Path(tempfile.mkdtemp(prefix="filecat-website-test-"))
        cls.repo = cls.temp / "repo"
        cls.commit = make_repo(cls.repo)
        cls.release = make_release(cls.temp / "release", cls.commit)

    @classmethod
    def tearDownClass(cls):
        shutil.rmtree(cls.temp, ignore_errors=True)

    def out(self, name: str) -> Path:
        (self.temp / "out").mkdir(exist_ok=True)
        return Path(tempfile.mkdtemp(prefix=f"{self._testMethodName}-{name}-", dir=self.temp / "out")) / "o"

    def build(self, name="site", releases=((VERSION, None),), update=None, without=()):
        args = [(version, folder or self.release) for version, folder in releases]
        out = self.out(name)
        manifest = build_site.Builder(self.repo, out, args, update, set(without)).build()
        return out, manifest

    def assertRefused(self, fragment: str, **kwargs):
        with self.assertRaises(build_site.BuildError) as caught:
            self.build(**kwargs)
        self.assertIn(fragment, str(caught.exception))
        return str(caught.exception)


class SiteWithoutRelease(Fixture):
    def test_explicit_update_time_is_visible_in_every_page_header(self):
        at = build_site.utc_stamp("2026-12-10T21:19:19Z")
        out = self.out("updated")
        manifest = build_site.Builder(self.repo, out, [], None, {"download"}, at).build()
        self.assertEqual(manifest["page_updated_at"], "2026-12-10T21:19:19Z")
        for page in (out / "site").rglob("*.html"):
            html = page.read_text(encoding="utf-8")
            marker = '<time class="site-updated" datetime="2026-12-10T21:19:19Z">Updated 10 Dec 2026, 21:19:19 UTC</time>'
            self.assertEqual(html.count(marker), 1, page)
            self.assertLess(html.index(marker), html.index('<main class="inner">'), page)

    def test_pages_and_manifest(self):
        out, manifest = self.build(releases=(), without=("download",))
        site = out / "site"
        paths = [item["path"] for item in manifest["files"]]
        self.assertEqual(paths, [".htaccess", "favicon.ico", "filecat-icon-72.png", "filecat-tui/index.html",
                                 "heading-links.js",
                                 "index.html", "privacy/index.html", "releases/index.html", "robots.txt",
                                 "screenshots/macos/ClassicDark.png",
                                 "screenshots/terminal/filecat-tui-copy-review.png",
                                 "screenshots/terminal/filecat-tui-panels.png", *TERMINAL_THEME_PICTURES,
                                 "screenshots/ubuntu/ClassicDark.png",
                                 "screenshots/windows/Classic.png", "screenshots/windows/Cyberpunk.png",
                                 "screenshots/windows/DosCommander.png", "screenshots/windows/HighContrast.png",
                                 "screenshots/windows/Psychedelic.png", "screenshots/windows/Steampunk.png",
                                 "screenshots/windows/Terminal.png",
                                 "screenshots/windows/WorkspaceSelected-20261030.png", "security/index.html", "site.css",
                                 "sitemap.xml", "support/index.html"])
        # The home page's theme gallery, as the README has it.
        home = (site / "index.html").read_text(encoding="utf-8")
        for theme in THEMES:
            self.assertIn(f'<img src="/screenshots/{theme}"', home)
        self.assertIn('href="/filecat-tui/#themes"', home)
        terminal = (site / "filecat-tui/index.html").read_text(encoding="utf-8")
        for path in TERMINAL_THEME_PICTURES:
            self.assertIn(f'<a href="/{path}"><img src="/{path}"', terminal)
        for item in manifest["files"]:
            data = (site / item["path"]).read_bytes()
            self.assertEqual((len(data), hashlib.sha256(data).hexdigest()), (item["bytes"], item["sha256"]))
        self.assertEqual(json.loads((out / "site-manifest.json").read_text()), manifest)
        self.assertEqual((site / "screenshots/ubuntu/ClassicDark.png").read_bytes(),
                         (REPO / "docs/screenshots/ubuntu/ClassicDark.png").read_bytes())
        releases = (site / "releases/index.html").read_text(encoding="utf-8")
        self.assertIn("The first release on this website is being prepared.", releases)
        home = (site / "index.html").read_text(encoding="utf-8")
        self.assertIn("The first release on this website is being prepared.", home)
        self.assertNotIn('href="/download/"', home)
        self.assertNotIn("/download/", (site / "privacy/index.html").read_text(encoding="utf-8"))
        for page in ("index.html", "privacy/index.html", "security/index.html", "support/index.html"):
            self.assertIn(CONTACT, (site / page).read_text(encoding="utf-8"))
        self.assertNotIn(CONTACT, releases)
        self.assertFalse((site / "update").exists())

    def test_pages_are_static_and_self_contained(self):
        out, _ = self.build(releases=(), without=("download",))
        site = out / "site"
        css_version = hashlib.sha256((site / "site.css").read_bytes()).hexdigest()[:12]
        js_version = hashlib.sha256((site / "heading-links.js").read_bytes()).hexdigest()[:12]
        heading_script = f'<script src="/heading-links.js?v={js_version}" defer></script>'
        for page in site.rglob("*.html"):
            text = page.read_text(encoding="utf-8")
            self.assertTrue(text.startswith("<!DOCTYPE html>\n<html lang=\"en\">"))
            self.assertIn('<meta charset="utf-8">', text)
            self.assertIn('<meta name="viewport" content="width=device-width, initial-scale=1">', text)
            self.assertIn(f'<link rel="stylesheet" href="/site.css?v={css_version}">', text)
            self.assertIn('<link rel="icon" href="/favicon.ico">', text)
            self.assertEqual(text.count(heading_script), 1, page)
            text = text.replace(heading_script, "")
            for forbidden in ("<script", " style=", "<style", "http://", "github.com", "gitlab.com", "<iframe"):
                self.assertNotIn(forbidden, text, page)
        css = (out / "site/site.css").read_text(encoding="utf-8")
        self.assertIn("prefers-color-scheme: dark", css)
        self.assertNotIn("url(", css)
        self.assertNotIn("@import", css)

    def test_links_between_documents(self):
        out, _ = self.build(releases=(), without=("download",))
        privacy = (out / "site/privacy/index.html").read_text(encoding="utf-8")
        self.assertIn("see Removing FileCat, the update channel and the "
                      '<a href="/security/#reporting">security policy</a>', privacy)
        security = (out / "site/security/index.html").read_text(encoding="utf-8")
        self.assertIn("See servicing.", security)
        self.assertNotIn("comment the site drops", security)

    def test_favicon_holds_the_small_images(self):
        out, _ = self.build(releases=(), without=("download",))
        data = (out / "site/favicon.ico").read_bytes()
        count = int.from_bytes(data[4:6], "little")
        sizes = [data[6 + 16 * i] for i in range(count)]
        self.assertEqual(sizes, [16, 32, 48])

    def test_download_page_needs_its_release(self):
        message = self.assertRefused("which the site does not have", releases=())
        self.assertIn(f"download/index.html: href='https://www.filecat.eu/releases/{VERSION}/'", message)

    def test_output_folder_must_be_empty(self):
        out = self.out("site")
        out.mkdir(parents=True)
        (out / "old.txt").write_text("x")
        with self.assertRaises(build_site.BuildError):
            build_site.Builder(self.repo, out, [], None, {"download"}).build()

    def test_without_takes_known_pages_only(self):
        self.assertRefused("--without takes", releases=(), without=("download", "home"))


class SiteWithRelease(Fixture):
    def test_download_links_follow_the_stable_release(self):
        baseline = "9.9.8"
        guide = self.repo / "docs/DOWNLOAD.md"
        guide.write_text(f"<!-- filecat-download-release: {baseline} -->\n"
                         + DOCS["docs/DOWNLOAD.md"].replace(VERSION, baseline), encoding="utf-8")
        out, _ = self.build()
        html = (out / "site/download/index.html").read_text(encoding="utf-8")
        self.assertIn(f'href="https://www.filecat.eu/releases/{VERSION}/FileCat-{VERSION}-win-x64-setup.exe"', html)
        self.assertNotIn(f"/releases/{baseline}/", html)
        self.assertRefused("the download guide needs a stable release", releases=())

    def test_search_files_use_canonical_page_urls(self):
        out, _ = self.build()
        site = out / "site"
        origin = "https://www.filecat.eu"
        pages = ["/", "/download/", "/filecat-tui/", "/privacy/", "/releases/",
                 f"/releases/{VERSION}/", "/security/", "/support/"]
        sitemap = ET.parse(site / "sitemap.xml")
        listed = {entry.text for entry in sitemap.findall("{*}url/{*}loc")}
        self.assertEqual(listed, {origin + path for path in pages + ["/arch/", "/fedora/", "/snap/"]})
        for path in pages:
            html = (site / (path.lstrip("/") + "index.html")).read_text(encoding="utf-8")
            self.assertIn(f'<link rel="canonical" href="{origin}{path}">', html)
            self.assertIn('<meta name="description"', html)
            nav = html.split('<nav aria-label="Site">', 1)[1].split('</nav>', 1)[0]
            support_current = ' aria-current="page"' if path == "/support/" else ""
            self.assertIn(f'<a href="/support/"{support_current}>Support</a>', nav)
        self.assertIn(f"Sitemap: {origin}/sitemap.xml\n", (site / "robots.txt").read_text(encoding="utf-8"))

    def test_share_previews_point_to_published_screenshots(self):
        out, _ = self.build()
        site = out / "site"
        origin = "https://www.filecat.eu"
        for path, screenshot in (
            ("/", "windows/WorkspaceSelected-20261030.png"),
            ("/download/", "windows/WorkspaceSelected-20261030.png"),
            ("/filecat-tui/", "terminal/filecat-tui-panels.png"),
        ):
            with self.subTest(path=path):
                html = (site / (path.lstrip("/") + "index.html")).read_text(encoding="utf-8")
                image_path = f"screenshots/{screenshot}"
                self.assertIn(f'<meta property="og:url" content="{origin}{path}">', html)
                self.assertIn(f'<meta property="og:image" content="{origin}/{image_path}">', html)
                for property_name in ("title", "description", "image:alt", "image:width", "image:height"):
                    self.assertIn(f'<meta property="og:{property_name}"', html)
                self.assertTrue((site / image_path).is_file())

    def test_latest_appimage_redirect_uses_the_published_asset(self):
        appimage = f"FileCat-{VERSION}-x86_64.AppImage"
        files = {**RELEASE_FILES, "linux": {**RELEASE_FILES["linux"], appimage: b"test AppImage"}}
        release = make_release(self.temp / "appimage-release", self.commit, files)
        out, _ = self.build(releases=((VERSION, release),))
        config = (out / "site/.htaccess").read_text(encoding="utf-8")
        self.assertIn(
            rf"RewriteRule ^download/latest/FileCat-x86_64\.AppImage$ /releases/{VERSION}/{appimage} [R=302,L]",
            config,
        )
        self.assertIn('Header always set Cache-Control "no-store"', config)
        without_appimage, _ = self.build()
        config = (without_appimage / "site/.htaccess").read_text(encoding="utf-8")
        self.assertNotIn("/download/latest/FileCat-x86_64.AppImage", config)
        self.assertIn(
            rf"RewriteRule ^download/latest/FileCat-win-x64-setup\.exe$ "
            f"/releases/{VERSION}/FileCat-{VERSION}-win-x64-setup.exe [R=302,L]",
            config,
        )

    def test_latest_windows_installer_redirect_skips_preview_builds(self):
        def release(version):
            file = build_site.ReleaseFile(f"FileCat-{version}-win-x64-setup.exe", 10, "a" * 64, "windows")
            return build_site.Release(version, Path("."), f"v{version}", "0" * 40, 0, [file], "")

        preview = release("1.2.0-preview.1")
        config = build_site.latest_download_redirects([preview, release("1.1.1"), release("1.1.0")])
        self.assertIn("/releases/1.1.1/FileCat-1.1.1-win-x64-setup.exe [R=302,L]", config)
        self.assertIn('Header always set Cache-Control "no-store"', config)
        self.assertNotIn("/releases/1.1.0/", config)
        self.assertNotIn(preview.version, config)
        self.assertEqual("", build_site.latest_download_redirects([preview]))

    def test_static_download_counts_show_pending_then_verified_totals(self):
        snapshot = self.temp / "download-counts-test.json"
        record = {"schema": "filecat-download-counts/1", "metric": "successful_file_requests",
                  "coverage": {VERSION: "2026-12-20"}, "archives": {}}
        snapshot.write_text(json.dumps(record), encoding="utf-8")
        pending = self.out("pending-counts")
        build_site.Builder(self.repo, pending, [(VERSION, self.release)], None, set(),
                           count_snapshot=snapshot).build()
        page = (pending / "site" / "releases" / VERSION / "index.html").read_text(encoding="utf-8")
        self.assertIn("Downloads</th>", page)
        self.assertIn("data is pending", page)
        self.assertIn('<td class="num">—</td>', page)
        self.assertIn('colspan="5"', page)

        name = f"FileCat-{VERSION}-win-x64-setup.exe"
        record["archives"]["2026-12-20"] = {
            "path": "/log/_data/vh116180/2026/12/20.bz2", "sha256": "0" * 64,
            "compressed_bytes": 1, "lines": 3, "counts": {f"releases/{VERSION}/{name}": 3}}
        snapshot.write_text(json.dumps(record), encoding="utf-8")
        counted = self.out("counted")
        build_site.Builder(self.repo, counted, [(VERSION, self.release)], None, set(),
                           count_snapshot=snapshot).build()
        page = (counted / "site" / "releases" / VERSION / "index.html").read_text(encoding="utf-8")
        self.assertIn(f'href="/releases/{VERSION}/{name}">{name}</a></td><td class="num">3</td>', page)
        self.assertIn('hosting logs through 20 Dec 2026', page)
        self.assertIn('<td class="num">0</td>', page)

    def test_live_counts_route_only_published_site_links(self):
        out = self.out("live-counts")
        portable = f"FileCat-{VERSION}-win-x64-portable.zip"
        files = {**RELEASE_FILES, "windows": {**RELEASE_FILES["windows"], portable: b"PK made-up"}}
        release = make_release(self.out("release-with-portable"), self.commit, files)
        manifest = build_site.Builder(self.repo, out, [(VERSION, release)], None, set(),
                                      live_counts=True).build()
        site = out / "site"
        path = f"releases/{VERSION}/FileCat-{VERSION}-win-x64-setup.exe"
        id_ = hashlib.sha256(path.encode("ascii")).hexdigest()[:24]
        page = (site / f"releases/{VERSION}/index.html").read_text(encoding="utf-8")
        download = (site / "download/index.html").read_text(encoding="utf-8")
        home = (site / "index.html").read_text(encoding="utf-8")
        endpoint = (site / "download/counter.php").read_text(encoding="utf-8")
        self.assertIn(f'href="/download/counter.php?id={id_}"', page)
        self.assertIn(f'href="/download/counter.php?id={id_}"', download)
        self.assertIn(f'href="/download/counter.php?id={id_}" class="home-download-primary"', home)
        portable_path = f"releases/{VERSION}/{portable}"
        portable_id = hashlib.sha256(portable_path.encode("ascii")).hexdigest()[:24]
        self.assertIn(f'href="/download/counter.php?id={portable_id}" aria-label="Portable ZIP for Windows x64"', home)
        self.assertIn(f"'{portable_id}' => '/{portable_path}'", endpoint)
        self.assertIn(f'data-count-id="{id_}"', page)
        self.assertIn(f"'{id_}' => '/{path}'", endpoint)
        self.assertIn('<script src="/download/live-counts.js" defer></script>', page)
        self.assertNotIn('/download/live-counts.js', download)
        self.assertEqual((site / path).read_bytes(), (self.release / path.rsplit('/', 1)[-1]).read_bytes())
        self.assertTrue(manifest["live_download_counts"])

    def test_release_page_files_and_checksums(self):
        out, manifest = self.build()
        site = out / "site"
        base = site / "releases" / VERSION
        names = sorted(p.name for p in base.iterdir())
        listed = [n for items in RELEASE_FILES.values() for n in items]
        manifests = [f"FileCat-{VERSION}-{p}-assets.json" for p in ("windows", "linux", "macos")]
        sources = [f"FileCat-{VERSION}-source.tar.gz", f"FileCat-{VERSION}-source.zip"]
        self.assertEqual(names, sorted(listed + manifests + sources + ["SHA256SUMS", "index.html"]))
        sums = (base / "SHA256SUMS").read_text(encoding="utf-8")
        lines = sums.splitlines()
        self.assertEqual(len(lines), len(listed) + len(manifests) + len(sources))
        self.assertEqual([line.split("  ", 1)[1] for line in lines], sorted(listed + manifests + sources))
        for line in lines:
            digest, name = line.split("  ", 1)
            self.assertEqual(hashlib.sha256((base / name).read_bytes()).hexdigest(), digest)
        page = (base / "index.html").read_text(encoding="utf-8")
        self.assertIn(f'<h1 id="filecat-999">FileCat {VERSION}</h1>\n<p class="release-meta">Released 2026-12-20 from '
                      f"tag <code>v{VERSION}</code>, commit <code>{self.commit}</code>. 11 files", page)
        self.assertIn("<strong>notes</strong>", page)
        self.assertNotIn("ordinary comment", page)
        for name in listed + manifests + sources + ["SHA256SUMS"]:
            data = (base / name).read_bytes()
            row = (f'<tr><td><a href="/releases/{VERSION}/{name}">{name}</a></td><td class="num">{len(data):,}</td>'
                   f'<td class="num">{build_site.mib(len(data))}</td><td><code class="hash">'
                   f"{hashlib.sha256(data).hexdigest()}</code></td></tr>")
            self.assertIn(row, page)
        self.assertLess(page.index('id="release-files"'), page.index('id="packed-sources"'))
        self.assertLess(page.index('id="packed-sources"'), page.index('id="checksums"'))
        for name in listed + manifests:
            self.assertEqual((base / name).read_bytes(), (self.release / name).read_bytes())
        releases = (site / "releases/index.html").read_text(encoding="utf-8")
        self.assertIn(f'<a href="/releases/{VERSION}/">FileCat {VERSION}</a> · release · 2026-12-20', releases)
        home = (site / "index.html").read_text(encoding="utf-8")
        self.assertIn(f'<a href="/releases/{VERSION}/">FileCat {VERSION}</a>, released 2026-12-20', home)
        self.assertIn('<a href="/download/">All download options</a>', home)
        self.assertIn('<a href="/download/#install-with-winget-on-windows-11-x64">WinGet</a>', home)
        self.assertIn(f'<a href="/releases/{VERSION}/#packed-sources">Source code (MIT)</a>', home)
        self.assertIn(f'href="/releases/{VERSION}/FileCat-{VERSION}-win-x64-setup.exe"', home)
        self.assertNotIn(">Portable ZIP</a>", home)
        self.assertEqual(manifest["releases"], [VERSION])

    def test_same_inputs_give_the_same_bytes(self):
        first, m1 = self.build("one")
        second, m2 = self.build("two")
        self.assertEqual(m1, m2)
        self.assertEqual((first / "site-manifest.json").read_bytes(), (second / "site-manifest.json").read_bytes())

    def test_mib_column(self):
        self.assertEqual(build_site.mib(1), "< 0.01")
        self.assertEqual(build_site.mib(10 * 1048576 + 524288), "10.50")
        self.assertEqual(build_site.mib(2048 * 1048576), "2,048.00")


class ReleaseRefusals(Fixture):
    def variant(self, change) -> Path:
        (self.temp / "variants").mkdir(exist_ok=True)
        folder = Path(tempfile.mkdtemp(prefix=self._testMethodName + "-", dir=self.temp / "variants")) / "release"
        shutil.copytree(self.release, folder)
        change(folder)
        return folder

    def refused(self, change, fragment: str):
        folder = self.variant(change)
        return self.assertRefused(fragment, releases=((VERSION, folder),))

    def edit_manifest(self, platform: str, edit):
        def change(folder: Path):
            path = folder / f"FileCat-{VERSION}-{platform}-assets.json"
            data = json.loads(path.read_text())
            edit(data)
            path.write_text(json.dumps(data, indent=2) + "\n")
        return change

    def test_changed_file(self):
        name = f"FileCat-{VERSION}-osx-arm64.zip"
        self.refused(lambda f: (f / name).write_bytes(b"PK made-uq"), f"{name}: SHA-256")

    def test_wrong_size(self):
        name = f"filecat_{VERSION}_amd64.deb"
        self.refused(lambda f: (f / name).write_bytes(b"short"), f"{name}: 5 bytes, the manifest says")

    def test_missing_file(self):
        name = f"FileCat-{VERSION}-linux-x64.tar.gz"
        self.refused(lambda f: (f / name).unlink(), f"{name}: missing")

    def test_extra_file(self):
        self.refused(lambda f: (f / "notes.txt").write_text("x"), "notes.txt: not in any manifest")

    def test_subfolder(self):
        self.refused(lambda f: (f / "sub").mkdir(), "sub: not a regular file")

    def test_missing_manifest(self):
        self.refused(lambda f: (f / f"FileCat-{VERSION}-macos-assets.json").unlink(),
                     f"FileCat-{VERSION}-macos-assets.json: missing")

    def test_manifest_of_another_commit(self):
        self.refused(self.edit_manifest("linux", lambda d: d.update(SourceCommit="1" * 40)),
                     "the manifests name different source commits")
        change = self.edit_manifest("windows", lambda d: d.update(SourceCommit="2" * 40))

        def all_other(folder: Path):
            for platform in ("windows", "linux", "macos"):
                self.edit_manifest(platform, lambda d: d.update(SourceCommit="2" * 40))(folder)

        folder = self.variant(all_other)
        self.assertRefused(f"is not tag v{VERSION}'s commit", releases=((VERSION, folder),))
        del change

    def test_manifest_fields(self):
        self.refused(self.edit_manifest("macos", lambda d: d.update(Version="9.9.8")), "Version is '9.9.8'")
        self.refused(self.edit_manifest("macos", lambda d: d.update(Platform="linux")), "Platform is 'linux'")

    def test_unsafe_or_reserved_names(self):
        for bad in ("../evil.exe", ".htaccess", "index.html", "SHA256SUMS", f"FileCat-{VERSION}-source.zip", "a/b"):
            with self.subTest(name=bad):
                def add(d, bad=bad):
                    d["Files"].append({"Name": bad, "Bytes": 1, "SHA256": "0" * 64})
                self.refused(self.edit_manifest("windows", add), "is not a release file name")

    def test_file_listed_twice(self):
        name = f"FileCat-{VERSION}-osx-arm64.zip"

        def add(d):
            d["Files"].append({"Name": name, "Bytes": 10, "SHA256": "0" * 64})
        self.refused(self.edit_manifest("linux", add), f"{name}: listed twice")

    def test_repeated_json_property(self):
        def change(folder: Path):
            path = folder / f"FileCat-{VERSION}-macos-assets.json"
            text = path.read_text()
            path.write_text(text.replace('"Platform": "macos",', '"Platform": "macos", "Platform": "macos",'))
        self.refused(change, "repeats a property")

    def test_unfinished_notes(self):
        notes = self.repo / "docs" / "release" / VERSION / f"RELEASE_NOTES_{VERSION}.md"
        original = notes.read_bytes()
        try:
            for addition, fragment in (("Tag at `[[candidate commit]]`.\n", "the placeholder [[candidate commit]]"),
                                       ("Text <!-- WORKER: fill in after the GO -->\n", "a <!-- WORKER --> marker"),
                                       ("Run [[N]] jobs.\n", "the placeholder [[N]]")):
                with self.subTest(addition=addition):
                    notes.write_bytes(original + addition.encode())
                    message = self.assertRefused(fragment)
                    self.assertIn("not finished, so no release page is built", message)
        finally:
            notes.write_bytes(original)

    def test_notes_heading_must_name_the_release(self):
        notes = self.repo / "docs" / "release" / VERSION / f"RELEASE_NOTES_{VERSION}.md"
        original = notes.read_bytes()
        try:
            notes.write_bytes(original.replace(b"# FileCat 9.9.9", b"# FileCat 9.9"))
            self.assertRefused("its first heading must be")
        finally:
            notes.write_bytes(original)

    def test_untagged_release(self):
        self.assertRefused("tag v9.9.10 does not exist", releases=(("9.9.10", self.release),))

    def test_bad_version(self):
        self.assertRefused("is not a release version", releases=(("v9.9.9", self.release),))


class UpdateFiles(Fixture):
    def test_only_when_asked_and_as_documented(self):
        out, manifest = self.build(update=VERSION)
        site = out / "site"
        for name in ("stable.json", "preview.json"):
            data = (site / "update" / "v1" / name).read_bytes()
            self.assertEqual(data.decode("utf-8"), "{\n"
                             '  "schema": "filecat-update/1",\n'
                             f'  "version": "{VERSION}",\n'
                             f'  "page": "https://www.filecat.eu/releases/{VERSION}/",\n'
                             '  "published": "2026-12-20T13:00:00Z"\n'
                             "}\n")
        feed = json.loads((site / "update/v1/freshcode/release.json").read_text(encoding="utf-8"))
        self.assertEqual(feed, {
            "version": VERSION,
            "state": "stable",
            "changes": "Some notes: the download page, all releases and the limits.",
            "download": f"https://www.filecat.eu/releases/{VERSION}/",
        })
        canonical_pad = site / build_site.WINDOWS_X64_PAD
        self.assertEqual(canonical_pad.read_bytes(), (site / build_site.SOFT112_FEED).read_bytes())
        pad = ET.parse(canonical_pad)
        self.assertEqual(pad.findtext("Program_Info/Program_Version"), VERSION)
        self.assertEqual(pad.findtext("Program_Info/Program_Language"), "English")
        for language in ("English", "German"):
            descriptions = pad.find(f"Program_Descriptions/{language}")
            self.assertTrue(descriptions.findtext("Keywords"))
            for limit in (45, 80, 250, 450, 2000):
                description = descriptions.findtext(f"Char_Desc_{limit}")
                self.assertTrue(description)
                self.assertLessEqual(len(description), limit)
        self.assertEqual(pad.findtext("Web_Info/Application_URLs/Application_XML_File_URL"),
                         "https://www.filecat.eu/pad/filecat-win-x64.xml")
        download_urls = pad.find("Web_Info/Download_URLs")
        self.assertEqual([(child.tag, child.text) for child in download_urls], [(
            "Primary_Download_URL", f"https://www.filecat.eu/releases/{VERSION}/FileCat-{VERSION}-win-x64-setup.exe",
        )])
        self.assertEqual(pad.findtext("Company_Info/Support_Info/Support_Email"), CONTACT)
        self.assertEqual(manifest["update_files"], VERSION)
        plain, _ = self.build("plain")
        self.assertFalse((plain / "site" / "update").exists())

    def test_refused_for_a_release_not_in_the_build(self):
        self.assertRefused("not part of this build", releases=(), update=VERSION, without=("download",))

    def test_channel_choice(self):
        builder = build_site.Builder(self.repo, self.out("x"), [], "1.2.0-preview.1", set())
        written = {}

        class Site:
            def write(self, rel, data):
                written[rel] = json.loads(data) if rel.endswith(".json") else data

            def copy(self, rel, source):
                written[rel] = source.read_bytes()

        def release(version):
            assets = [build_site.ReleaseFile(name, 10, "a" * 64, "windows") for name in (
                f"FileCat-{version}-win-x64-portable.zip", f"filecat-tui-{version}-win-x64.zip",
                f"filecat-tui-{version}-linux-x64.tar.gz")]
            if version == "1.2.0":
                assets.append(build_site.ReleaseFile(f"filecat-tui-{version}-osx-arm64.tar.gz", 10, "b" * 64, "macos"))
            return build_site.Release(version, Path("."), f"v{version}", "0" * 40, 0, assets, "")

        builder.site = Site()
        builder.update_files([release("1.2.0-preview.1"), release("1.1.0"), release("1.0.0")])
        self.assertEqual(written["update/v1/preview.json"]["version"], "1.2.0-preview.1")
        self.assertEqual(written["update/v1/stable.json"]["version"], "1.1.0")
        self.assertEqual(written["update/v1/freshcode/release.json"]["version"], "1.1.0")
        self.assertNotIn(build_site.WINDOWS_X64_PAD, written)
        self.assertNotIn(build_site.SOFT112_FEED, written)
        scoop = written["scoop/filecat.json"]
        self.assertEqual(scoop["version"], "1.1.0")
        self.assertEqual(scoop["persist"], "Data")
        self.assertEqual(scoop["architecture"]["64bit"], {
            "url": "https://www.filecat.eu/releases/1.1.0/FileCat-1.1.0-win-x64-portable.zip",
            "hash": "a" * 64,
        })
        bucket = build_site.SCOOP_BUCKET
        previous_tip = written[f"{bucket}/refs/heads/main"].decode().strip()
        self.assertEqual(written[f"{bucket}/HEAD"], b"ref: refs/heads/main\n")
        version_file = f"{build_site.MISE_TUI}/versions.json"
        self.assertEqual([item["version"] for item in written[version_file]["releases"]], ["1.1.0"])
        written.clear()
        builder.update_version = "1.1.0"
        builder.update_files([release("1.2.0-preview.1"), release("1.1.0")])
        self.assertEqual(written["update/v1/stable.json"]["version"], "1.1.0")
        self.assertEqual(written["update/v1/preview.json"]["version"], "1.2.0-preview.1")
        self.assertEqual(written["update/v1/freshcode/release.json"]["version"], "1.1.0")
        self.assertEqual(written[f"{bucket}/refs/heads/main"].decode().strip(), previous_tip)

        written.clear()
        builder.update_version = "1.2.0-preview.1"
        builder.update_files([release("1.2.0-preview.1")])
        self.assertNotIn("update/v1/freshcode/release.json", written)

        builder.update_version = "1.2.0"
        builder.update_files([release("1.2.0"), release("1.1.0")])
        feed = written["update/v1/freshcode/release.json"]
        self.assertEqual(feed["version"], "1.2.0")
        self.assertEqual(feed["download"], "https://www.filecat.eu/releases/1.2.0/")
        self.assertNotEqual(written[f"{bucket}/refs/heads/main"].decode().strip(), previous_tip)
        self.assertIn(f"{bucket}/objects/{previous_tip[:2]}/{previous_tip[2:]}", written)
        self.assertEqual([item["version"] for item in written[version_file]["releases"]], ["1.1.0", "1.2.0"])
        macos_path = f"{build_site.MISE_TUI}/macos"
        self.assertEqual([item["version"] for item in written[f"{macos_path}/versions.json"]["releases"]], ["1.2.0"])
        macos = tomllib.loads(written[f"{macos_path}/mise.toml"])["tools"]["http:filecat-tui"]
        self.assertEqual(macos["version_list_url"], f"https://www.filecat.eu/{macos_path}/versions.json")
        self.assertEqual(macos["platforms"], {"macos-arm64": {
            "url": "https://www.filecat.eu/releases/{{ version }}/filecat-tui-{{ version }}-osx-arm64.tar.gz",
            "bin": "filecat-tui",
        }})


class PackedSources(Fixture):
    def pack(self, name="pack"):
        out = self.out(name)
        return build_site.pack_sources(self.repo, f"refs/tags/v{VERSION}", VERSION, out)

    def test_selection_metadata_and_contents(self):
        tar_path, zip_path = self.pack()
        top = f"FileCat-{VERSION}"
        with tarfile.open(tar_path, "r:gz") as archive:
            members = archive.getmembers()
            files = {m.name: archive.extractfile(m).read() for m in members if m.isfile()}
            modes = {m.name: m.mode for m in members}
        expected = sorted([f"{top}/{p}" for p in (
            "README.md", "SECURITY.md", "src/FileCat.App/Assets/filecat.ico",
            "LICENSE", "THIRD-PARTY-NOTICES.md", "global.json", "Directory.Build.props",
            "Directory.Build.targets", "Directory.Packages.props", "NuGet.Config", "FileCat.slnx", ".editorconfig",
            "src/App/Program.cs", "src/App/data.bin", "src/ThirdParty/Lib/THIRD-PARTY-CHANGES.md",
            "lang/languages.json", "licenses/dep/LICENSE.md", "eng/build.sh", "eng/TerminalNotices/NOTICE.md",
            "eng/validation/Remove-BootstrapTemporary.ps1", "eng/validation/Stop-BootstrapCompiler.ps1",
            "SOURCE.txt")])
        self.assertEqual(sorted(files), expected)
        for m in members:
            self.assertEqual((m.uid, m.gid, m.uname, m.gname), (0, 0, "", ""))
            self.assertEqual(m.mtime, 1797768000)  # the commit's time, 2026-12-20T12:00:00Z
        self.assertEqual(modes[f"{top}/eng/build.sh"], 0o755)
        self.assertEqual(modes[f"{top}/README.md"], 0o644)
        self.assertEqual(modes[f"{top}/src"], 0o755)
        self.assertEqual(files[f"{top}/src/App/Program.cs"], b"class P\r\n{\r\n}\r\n")  # .gitattributes eol=crlf
        self.assertEqual(files[f"{top}/eng/build.sh"], b"#!/bin/sh\necho build\n")
        self.assertEqual(files[f"{top}/src/App/data.bin"], b"\x00\x01\r\n")
        source = files[f"{top}/SOURCE.txt"].decode("utf-8")
        self.assertIn(f"Version: {VERSION}\nSource: tag v{VERSION}, commit {self.commit} (2026-12-20T12:00:00Z)", source)
        self.assertIn("Included: lang/", source)
        self.assertIn("Left out: docs/", source)
        self.assertIn("dotnet build src/FileCat.App/FileCat.App.csproj -c Release", source)
        self.assertNotIn("Test", source.replace("tests/", ""))
        with zipfile.ZipFile(zip_path) as archive:
            infos = archive.infolist()
            self.assertEqual([i.filename.rstrip("/") for i in infos], [m.name for m in members])
            for info in infos:
                self.assertEqual(info.date_time, (2026, 12, 20, 12, 0, 0))
                if not info.is_dir():
                    self.assertEqual(archive.read(info), files[info.filename])
            self.assertEqual(archive.getinfo(f"{top}/eng/build.sh").external_attr >> 16, 0o100755)
        with open(tar_path, "rb") as raw:
            header = raw.read(10)
        self.assertEqual(header[3], 0)  # no file name in the gzip header

    def test_deterministic(self):
        first = [p.read_bytes() for p in self.pack("a")]
        second = [p.read_bytes() for p in self.pack("b")]
        self.assertEqual(first, second)

    def test_selection_rules(self):
        cases = {
            "src/x.cs": True, "src/a/README.md": False, "src/ThirdParty/X/CHANGES.md": True, "licenses/x/a.md": True,
            "lang/languages.json": True, "lang/cs/a.md": False, "eng/x.ps1": True, "eng/a.md": False,
            "eng/TerminalNotices/a.md": True, "eng/validation/x.py": False, "eng/ci/x.yml": False,
            "eng/validation/Remove-BootstrapTemporary.ps1": True, "docs/a.md": False, "tests/a.cs": False,
            "tools/a.py": False, ".github/x.yml": False, ".gitlab-ci.yml": False, "Zip-GitFiles.ps1": False,
            ".gitignore": False, ".gitattributes": False, "README.md": True, "SECURITY.md": True, "LICENSE": True,
            "NOTES.md": False, "src/x.MD": False,
        }
        for path, selected in cases.items():
            with self.subTest(path=path):
                self.assertEqual(build_site.source_selected(path), selected)


class Htaccess(unittest.TestCase):
    """The Apache rules, read as text (their effect is checked over HTTPS after each publish)."""

    text = (HERE / "content" / "htaccess").read_text(encoding="utf-8")

    def lines(self):
        return [line.strip() for line in self.text.splitlines() if line.strip() and not line.startswith("#")]

    def test_redirects(self):
        lines = self.lines()
        rule = lines.index("RewriteRule ^(.*)$ https://www.filecat.eu/$1 [R=301,L]")
        self.assertEqual(lines[rule - 3: rule], [
            "RewriteCond %{REQUEST_URI} !^/\\.well-known/",
            "RewriteCond %{HTTPS} !=on [OR]",
            "RewriteCond %{HTTP_HOST} !^www\\.filecat\\.eu$ [NC]",
        ])
        alias = lines.index(r"RewriteRule ^(.*/)?index\.html$ https://www.filecat.eu/$1 [R=301,L]")
        self.assertEqual(lines[alias - 4: alias], [
            "RewriteEngine On",
            r"RewriteCond %{REQUEST_URI} !^/\.well-known/",
            r'RewriteCond %{THE_REQUEST} "\s/+[^?\s]*index\.html[?\s]"',
            "RewriteCond %{REQUEST_FILENAME} -f",
        ])
        self.assertLess(alias, rule)
        self.assertEqual(sum(line.startswith("RewriteRule") for line in lines), 2)
        self.assertNotIn("https://filecat.eu", self.text)  # never from www to the bare name

    def test_security_headers(self):
        lines = self.lines()
        self.assertIn("Options -Indexes", lines)
        self.assertIn('Header always set Strict-Transport-Security "max-age=31536000" "expr=%{HTTPS} == \'on\'"', lines)
        rules = "\n".join(lines)
        self.assertNotIn("includeSubDomains", rules)
        self.assertNotIn("preload", rules)
        self.assertEqual(sum("Strict-Transport-Security" in line for line in lines), 1)
        self.assertIn('Header always set X-Content-Type-Options "nosniff"', lines)
        self.assertIn('Header always set Referrer-Policy "no-referrer"', lines)
        csp = [line for line in lines if "Content-Security-Policy" in line]
        self.assertEqual(len(csp), 1)
        self.assertIn("default-src 'self'", csp[0])
        self.assertNotIn("unsafe", csp[0])

    def test_types_and_caching(self):
        lines = self.lines()
        for line in ("AddType video/mp4 .mp4", "AddType text/vtt .vtt", "AddType application/json .json", "AddType application/vnd.appimage .AppImage",
                     "AddType application/vnd.debian.binary-package .deb", "AddType application/x-apple-diskimage .dmg",
                     "AddType application/vnd.microsoft.portable-executable .exe", "AddType application/zip .zip",
                     "AddType application/gzip .gz", "RemoveEncoding .gz", "ForceType application/spdx+json",
                     "AddType application/vnd.flatpak.repo .flatpakrepo", "AddType application/vnd.flatpak.ref .flatpakref"):
            self.assertIn(line, lines)
        self.assertIn('Header set Cache-Control "max-age=3600" "expr=%{REQUEST_URI} =~ m#^/update/v1/[^/]+\\.json$#"',
                      lines)
        release, flatpak = [line for line in lines if "max-age=31536000, immutable" in line]
        self.assertIn("m#^/releases/[^/]+/[^/]+$#", release)
        self.assertIn("m#^/flatpak/repo/(objects|deltas)/#", flatpak)
        # What tells a Flatpak client of a new release is asked for again every time.
        fresh = re.compile(next(line for line in lines if "/flatpak/(" in line).split("m#")[1].split("#")[0])
        digest = "ab" * 32
        for name in ("repo/summary", "repo/summary.sig", "repo/summary.idx", "repo/summary.idx.sig", "repo/config", f"repo/summaries/{digest}.gz",
                     f"repo/delta-indexes/Ab/{'c' * 41}.index", "filecat.flatpakrepo", "filecat.flatpakref"):
            self.assertRegex("/flatpak/" + name, fresh)
        for name in (f"repo/objects/ab/{digest[2:]}.filez", f"repo/deltas/Ab/{'c' * 41}/0", "filecat.png"):
            self.assertNotRegex("/flatpak/" + name, fresh)
        self.assertIn("!~ m#/index\\.html$#", release)

    def test_built_site_carries_it_with_lf(self):
        site = Path(tempfile.mkdtemp(prefix="filecat-website-htaccess-"))
        try:
            builder = build_site.Builder(REPO, site / "out", [], None, {"download"})
            builder.build()
            self.assertEqual((site / "out/site/.htaccess").read_bytes(), self.text.replace("\r\n", "\n").encode())
        finally:
            shutil.rmtree(site, ignore_errors=True)


class Validation(unittest.TestCase):
    def site(self, pages: dict) -> Path:
        root = Path(tempfile.mkdtemp(prefix="filecat-website-validate-"))
        self.addCleanup(shutil.rmtree, root, True)
        for rel, text in pages.items():
            (root / rel).parent.mkdir(parents=True, exist_ok=True)
            (root / rel).write_text(text, encoding="utf-8")
        return root

    def page(self, body: str) -> str:
        return f'<!DOCTYPE html><html><head><link rel="stylesheet" href="/site.css"></head><body>{body}</body></html>'

    def check(self, pages: dict, fragment: str | None):
        base = {"site.css": "", "index.html": self.page(f"<p>{CONTACT}</p>"),
                "privacy/index.html": self.page(f'<p id="top">{CONTACT}</p>'),
                "security/index.html": self.page(f"<p>{CONTACT}</p>")}
        root = self.site({**base, **pages})
        if fragment is None:
            build_site.validate_site(root, CONTACT, ["privacy", "security"])
            return
        with self.assertRaises(build_site.BuildError) as caught:
            build_site.validate_site(root, CONTACT, ["privacy", "security"])
        self.assertIn(fragment, str(caught.exception))

    def test_accepts_a_good_site(self):
        self.check({"a/index.html": self.page('<a href="/privacy/#top">p</a> <a href="../privacy/">q</a> '
                                              '<a href="https://www.filecat.eu/security/">s</a> '
                                              '<a href="https://www.filecat.eu/apt/">APT</a> '
                                              '<a href="https://www.filecat.eu/fedora/">DNF</a> '
                                              '<a href="https://www.rfc-editor.org/rfc/rfc8259">rfc</a>')}, None)

    def test_refusals(self):
        cases = {
            '<a href="/missing/">x</a>': "which the site does not have",
            '<a href="/privacy/#nowhere">x</a>': "has no id 'nowhere'",
            '<img src="https://cdn.example/x.png" alt="x">': "loads https://cdn.example/x.png from another site",
            '<a href="https://github.com/x/y">x</a>': "links https://github.com/x/y",
            '<a href="javascript:x()">x</a>': "has a scheme the site does not use",
            "<p>raw **Markdown** here</p>": "unrendered strong emphasis",
            f"<p>{CONTACT}</p>": "shows the contact address",
        }
        for body, fragment in cases.items():
            with self.subTest(body=body):
                self.check({"releases/index.html": self.page(body)}, fragment)

    def test_contact_must_be_on_its_pages(self):
        self.check({"security/index.html": self.page("<p>no address</p>")}, "security/index.html: lacks the contact")


class Versions(unittest.TestCase):
    def test_release_version_order(self):
        ordered = ["1.0.0-dev", "1.0.0-preview.9", "1.0.0-preview.10", "1.0.0-rc.1", "1.0.0", "1.0.1", "1.1.0-preview.1",
                   "1.1.0", "1.10.0"]
        self.assertEqual(sorted(reversed(ordered), key=build_site.version_key), ordered)


class RealRepository(unittest.TestCase):
    def test_distribution_instructions_match_readme(self):
        readme = (REPO / "README.md").read_text(encoding="utf-8")
        downloads = (REPO / "docs/DOWNLOAD.md").read_text(encoding="utf-8")
        for channel in ("### Install on Arch Linux", "#### Install with Scoop on Windows x64",
                        "#### Run the AppImage on Linux x86_64", "#### Install on NixOS",
                        "##### Run the original AppImage on NixOS",
                        "#### Install from the signed APT repository"):
            with self.subTest(channel=channel):
                heading = f"\n{channel}\n"
                self.assertEqual(readme.count(heading), 1)
                self.assertEqual(downloads.count(heading), 1)
                self.assertEqual(readme.split(heading, 1)[1].split("\n##", 1)[0].strip(),
                                 downloads.split(heading, 1)[1].split("\n##", 1)[0].strip())

    def test_the_site_builds_without_releases(self):
        temp = Path(tempfile.mkdtemp(prefix="filecat-website-real-"))
        try:
            manifest = build_site.Builder(REPO, temp / "out", [], None, {"download"}).build()
            paths = {item["path"] for item in manifest["files"]}
            self.assertTrue({"index.html", "releases/index.html", "privacy/index.html", "security/index.html",
                             "screenshots/ubuntu/ClassicDark.png", ".htaccess", "site.css"} <= paths)
            contact = build_site.contact_address(REPO)
            home = (temp / "out/site/index.html").read_text(encoding="utf-8")
            self.assertIn(f"<strong>Contact:</strong> {contact}", home)
            self.assertNotIn("/download/", home)
            sitemap = ET.parse(temp / "out/site/sitemap.xml")
            indexed = {entry.text for entry in sitemap.findall("{*}url/{*}loc")}
            for name, info in build_site.VIDEO_INFO.items():
                path = f'videos/{info["slug"]}/index.html'
                page = (temp / "out/site" / path).read_text(encoding="utf-8")
                self.assertIn(f'<source src="/videos/{name}.mp4" type="video/mp4">', page)
                self.assertIn(f'<track src="/videos/{name}.vtt" kind="captions"', page)
                self.assertIn(f'<link rel="canonical" href="https://www.filecat.eu/videos/{info["slug"]}/">', page)
                metadata = json.loads(page.split('<script type="application/ld+json">', 1)[1].split('</script>', 1)[0])
                self.assertEqual(metadata["@type"], "VideoObject")
                self.assertEqual(metadata["duration"], info["duration"])
                self.assertEqual(metadata["contentUrl"], f"https://www.filecat.eu/videos/{name}.mp4")
                self.assertTrue((temp / "out/site/videos" / f"{name}.mp4").is_file())
                self.assertIn(f'https://www.filecat.eu/videos/{info["slug"]}/', indexed)
        finally:
            shutil.rmtree(temp, ignore_errors=True)

    def test_release_notes_in_progress_are_refused(self):
        notes = (REPO / "docs/release/1.1.0/RELEASE_NOTES_1.1.0.md").read_text(encoding="utf-8")
        problems = build_site.notes_problems(notes)
        if problems:  # until the GO fills them in, the 1.1.0 notes hold markers and placeholders
            self.assertTrue(all("marker" in p or "placeholder" in p for p in problems))


if __name__ == "__main__":
    unittest.main()
