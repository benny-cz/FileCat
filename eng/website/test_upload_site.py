"""Tests for upload_site.py: its plan, its refusals, the publish order and the certificate pin, with fakes. No network.

    python -I -m unittest discover -s eng/website -p "test_*.py"
"""
import ftplib
from datetime import datetime, timedelta, timezone
import hashlib
import json
from pathlib import Path
import shutil
import sys
import tempfile
import types
import unittest
from unittest import mock

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
import upload_site  # noqa: E402

PIN_DER = b"the pinned certificate's DER bytes"
PIN = hashlib.sha256(PIN_DER).hexdigest()


def write_site(root: Path, files: dict) -> Path:
    out = root / "out"
    site = out / "site"
    entries = []
    for rel, data in sorted(files.items()):
        path = site / rel
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(data)
        entries.append({"path": rel, "bytes": len(data), "sha256": hashlib.sha256(data).hexdigest()})
    manifest = {"schema": "filecat-website/1", "site": "https://www.filecat.eu/", "releases": [], "update_files": None,
                "without": [], "files": entries}
    (out / "site-manifest.json").write_text(json.dumps(manifest, indent=2))
    return out


class FakeRemote:
    """The web root in memory; listings hide dot files, as some FTP servers do, but SIZE still finds them."""

    def __init__(self, files=None, dirs=None, hide_dot_files=True):
        self.files = dict(files or {})
        self.dirs = set(dirs or ())
        self.hide = hide_dot_files
        self.log = []
        self.fail_rename_to = set()

    def tree(self):
        files = {p: len(d) for p, d in self.files.items() if not (self.hide and p.rsplit("/", 1)[-1].startswith("."))}
        return files, set(self.dirs), []

    def size(self, rel):
        return len(self.files[rel]) if rel in self.files else None

    def read(self, rel):
        self.log.append(("read", rel))
        return self.files[rel]

    def store(self, rel, source):
        parent = rel.rsplit("/", 1)[0] if "/" in rel else ""
        if parent and parent not in self.dirs:
            raise ftplib.error_perm("553 no such folder")
        self.log.append(("store", rel))
        self.files[rel] = Path(source).read_bytes()

    def rename(self, old, new):
        if new in self.fail_rename_to:
            raise ftplib.error_perm("553 Prohibited file name")
        self.log.append(("rename", old, new))
        self.files[new] = self.files.pop(old)

    def mkdir(self, rel):
        self.log.append(("mkdir", rel))
        self.dirs.add(rel)

    def delete(self, rel):
        self.log.append(("delete", rel))
        del self.files[rel]


class Base(unittest.TestCase):
    def setUp(self):
        self.temp = Path(tempfile.mkdtemp(prefix="filecat-upload-test-"))
        self.addCleanup(shutil.rmtree, self.temp, True)

    def site(self, files: dict):
        out = write_site(self.temp, files)
        return upload_site.load_site(out)[1]


SITE = {
    ".htaccess": b"Options -Indexes\n",
    "index.html": b"<html>home</html>",
    "site.css": b"body{}",
    "releases/index.html": b"<html>releases</html>",
    "privacy/index.html": b"<html>privacy</html>",
    "screenshots/ubuntu/ClassicDark.png": b"\x89PNG fake",
}


class LocalSite(Base):
    def test_manifest_must_match_the_folder(self):
        out = write_site(self.temp, SITE)
        manifest, files = upload_site.load_site(out)
        self.assertEqual(sorted(files), sorted(SITE))
        (out / "site" / "site.css").write_bytes(b"body{color:red}")
        (out / "site" / "stray.txt").write_bytes(b"x")
        with self.assertRaises(upload_site.UploadError) as caught:
            upload_site.load_site(out)
        self.assertIn("site.css: changed since the build", str(caught.exception))
        self.assertIn("stray.txt: not in the manifest", str(caught.exception))

    def test_not_a_build(self):
        with self.assertRaises(upload_site.UploadError):
            upload_site.load_site(self.temp)


class Planning(Base):
    def test_upload_replace_unchanged_extra(self):
        local = self.site(SITE)
        remote = FakeRemote({"index.html": b"<html>placeholder</html>", "site.css": b"body{}",
                             "privacy/index.html": b"<html>PRIVACY</html>", "old.html": b"x", ".htaccess": b"old"},
                            dirs={"privacy"})
        plan = upload_site.make_plan(local, remote)
        self.assertEqual(sorted(plan.upload), ["releases/index.html", "screenshots/ubuntu/ClassicDark.png"])
        self.assertEqual(sorted(plan.replace), [".htaccess", "index.html", "privacy/index.html"])
        self.assertEqual(plan.unchanged, ["site.css"])
        self.assertEqual(plan.extra, ["old.html"])
        self.assertEqual(plan.mkdirs, ["releases", "screenshots", "screenshots/ubuntu"])
        self.assertEqual(plan.refused, [])
        text = upload_site.describe(plan, local)
        self.assertIn("extra      old.html", text)
        self.assertIn("kept; only --delete removes it", text)

    def test_same_size_but_different_bytes_is_a_replace(self):
        local = self.site({"index.html": b"abc"})
        plan = upload_site.make_plan(local, FakeRemote({"index.html": b"abd"}))
        self.assertEqual(plan.replace, ["index.html"])

    def test_large_files_are_compared_by_size(self):
        local = self.site({"index.html": b"abc"})
        with mock.patch.object(upload_site, "COMPARE_LIMIT", 2):
            plan = upload_site.make_plan(local, FakeRemote({"index.html": b"abd"}))
        self.assertEqual(plan.unchanged_by_size, ["index.html"])

    def test_update_and_release_files_need_their_flags(self):
        files = {**SITE, "update/v1/stable.json": b"{}", "update/v1/preview.json": b"{}", "scoop/filecat.json": b"{}",
                 "pad/filecat-win-x64.xml": b"<pad />",
                 "releases/1.1.0/index.html": b"page", "releases/1.1.0/FileCat-1.1.0-win-x64-setup.exe": b"MZ"}
        local = self.site(files)
        plan = upload_site.make_plan(local, FakeRemote())
        refused = "\n".join(plan.refused)
        self.assertIn("update/v1/stable.json: an update file; publishing those needs --allow-update-files", refused)
        self.assertIn("scoop/filecat.json: an update file; publishing those needs --allow-update-files", refused)
        self.assertIn("pad/filecat-win-x64.xml: an update file; publishing those needs --allow-update-files", refused)
        self.assertIn("releases/1.1.0/index.html: a file of release 1.1.0; publishing it needs --allow-release 1.1.0",
                      refused)
        self.assertIn("releases/1.1.0/FileCat-1.1.0-win-x64-setup.exe: a file of release 1.1.0", refused)
        self.assertNotIn("releases/index.html", refused)
        allowed = upload_site.make_plan(local, FakeRemote(), allow_update=True, allow_releases={"1.1.0"})
        self.assertEqual(allowed.refused, [])
        other = upload_site.make_plan(local, FakeRemote(), allow_update=True, allow_releases={"1.2.0"})
        self.assertEqual(len(other.refused), 2)

    def test_unchanged_release_files_need_no_flag(self):
        files = {"releases/1.1.0/index.html": b"page", "releases/1.1.0/a.zip": b"PK"}
        local = self.site(files)
        remote = FakeRemote(dict(files), dirs={"releases", "releases/1.1.0"})
        self.assertEqual(upload_site.make_plan(local, remote).refused, [])

    def test_package_manager_history_and_publication_order(self):
        old = "a" * 40
        refs = upload_site.SCOOP_REFS
        versions = upload_site.MISE_VERSIONS
        commit = f"{upload_site.SCOOP_BUCKET}objects/{old[:2]}/{old[2:]}"
        config = "mise/filecat-tui/mise.toml"
        def feed(*items):
            return json.dumps({"releases": [{"version": version} for version in items]}).encode()

        remote = FakeRemote({refs: f"{old}\trefs/heads/main\n".encode(), versions: feed("1.1.0")})
        next_refs = ("b" * 40 + "\trefs/heads/main\n").encode()
        local = self.site({refs: next_refs, versions: feed("1.1.1")})
        refused = upload_site.make_plan(local, remote, allow_update=True).refused
        self.assertTrue(any("published bucket history" in item for item in refused))
        self.assertTrue(any("published version history" in item for item in refused))
        out = write_site(self.temp / "complete", {refs: next_refs, commit: b"old object", config: b"config",
                                                versions: feed("1.1.0", "1.1.1")})
        local = upload_site.load_site(out)[1]
        order = upload_site.make_plan(local, remote, allow_update=True)
        self.assertEqual(order.refused, [])
        self.assertLess(order.changes.index(commit), order.changes.index(refs))
        self.assertLess(order.changes.index(config), order.changes.index(versions))

    def test_nix_updates_preserve_versioned_archives(self):
        stable = "nix/filecat-flake.tar.gz"
        versioned = "nix/1.1.1/filecat-flake.tar.gz"
        landing = "nix/index.html"
        local = self.site({stable: b"flake", versioned: b"flake", landing: b"page"})
        plan = upload_site.make_plan(local, FakeRemote())
        self.assertEqual(plan.upload, [versioned, stable, landing])
        self.assertEqual(plan.refused, [f"{stable}: an update file; publishing those needs --allow-update-files"])

        plan = upload_site.make_plan(local, FakeRemote({versioned: b"other"}), allow_update=True)
        self.assertEqual(plan.refused, [f"{versioned}: an immutable versioned Nix flake"])

    def test_apt_snapshot_keeps_immutable_inputs_and_publishes_entrypoints_last(self):
        package = "apt/pool/main/f/filecat/filecat_1.1.0_amd64.deb"
        by_hash = "apt/dists/noble/main/binary-amd64/by-hash/SHA256/hash"
        index = "apt/dists/noble/main/binary-amd64/Packages"
        release = "apt/dists/noble/Release"
        in_release = "apt/dists/noble/InRelease"
        landing = "apt/index.html"
        local = self.site({path: b"current" for path in (package, by_hash, index, release, in_release, landing)})
        self.assertEqual(len(upload_site.make_plan(local, FakeRemote()).refused), 6)
        planned = upload_site.make_plan(local, FakeRemote(), allow_apt=True)
        self.assertEqual(planned.refused, [])
        self.assertEqual(set(planned.changes[:2]), {package, by_hash})
        self.assertEqual(planned.changes[2:], [index, release, in_release, landing])
        conflicting = upload_site.make_plan(local, FakeRemote({by_hash: b"old", package: b"old"}), allow_apt=True)
        self.assertEqual(len(conflicting.refused), 2)

    def test_delete_only_what_is_named(self):
        local = self.site(SITE)
        remote = FakeRemote({"old.html": b"x", "keep.html": b"y"})
        plan = upload_site.make_plan(local, remote, delete=["old.html", "index.html", "missing.html"])
        self.assertEqual(plan.delete, ["old.html"])
        self.assertEqual(plan.extra, ["keep.html", "old.html"])
        self.assertIn("--delete index.html: the site has that file", plan.refused)
        self.assertIn("--delete missing.html: the server has no such file", plan.refused)


class Publishing(Base):
    def test_html_upload_requires_a_new_fresh_visible_header_time(self):
        stamp = "2026-12-10T21:19:19Z"
        marker = f'<time class="site-updated" datetime="{stamp}">Updated 10 Dec 2026, 21:19:19 UTC</time>'
        out = write_site(self.temp, {"index.html": marker.encode()})
        manifest, local = upload_site.load_site(out)
        manifest["page_updated_at"] = stamp
        old = b'<time class="site-updated" datetime="2026-12-09T12:00:00Z">Updated yesterday</time>'
        remote = FakeRemote({"index.html": old})
        plan = upload_site.make_plan(local, remote)
        now = datetime(2026, 12, 10, 21, 20, tzinfo=timezone.utc)
        upload_site.require_fresh_page_headers(manifest, local, plan, remote, now)
        with self.assertRaises(upload_site.UploadError):
            upload_site.require_fresh_page_headers({"page_updated_at": None}, local, plan, remote, now)
        with self.assertRaises(upload_site.UploadError):
            upload_site.require_fresh_page_headers(manifest, local, plan, remote, now + timedelta(hours=7))
        newer = FakeRemote({"index.html": marker.encode() + b" old"})
        newer_plan = upload_site.make_plan(local, newer)
        with self.assertRaises(upload_site.UploadError):
            upload_site.require_fresh_page_headers(manifest, local, newer_plan, newer, now)

    def test_order_temp_names_backups_and_htaccess_last(self):
        files = {**SITE, "update/v1/stable.json": b"{}", "releases/1.1.0/index.html": b"page",
                 "releases/1.1.0/a.zip": b"PK"}
        local = self.site(files)
        remote = FakeRemote({"index.html": b"placeholder", "old.html": b"x"})
        plan = upload_site.make_plan(local, remote, allow_update=True, allow_releases={"1.1.0"})
        backup = self.temp / "backup"
        upload_site.publish(remote, plan, local, backup, log=lambda *_: None)
        for path, data in files.items():
            self.assertEqual(remote.files[path], data)
        self.assertEqual(remote.files["old.html"], b"x")
        self.assertFalse(any(op[0] == "delete" for op in remote.log))
        saved = list(backup.rglob("index.html"))
        self.assertEqual([p.read_bytes() for p in saved], [b"placeholder"])
        stores = [op for op in remote.log if op[0] == "store"]
        renames = [op for op in remote.log if op[0] == "rename"]
        self.assertEqual(len(stores), len(files))
        for store, rename in zip(stores, renames):
            temp = store[1]
            self.assertTrue(temp.rsplit("/", 1)[-1].startswith(upload_site.TEMP_PREFIX), temp)
            self.assertEqual(rename[1], temp)
        order = [op[2] for op in renames]
        self.assertEqual(order[-1], ".htaccess")
        self.assertEqual(order[-2], "update/v1/stable.json")
        self.assertLess(order.index("releases/1.1.0/a.zip"), order.index("releases/1.1.0/index.html"))
        self.assertLess(order.index("releases/1.1.0/index.html"), order.index("releases/index.html"))
        self.assertLess(order.index("releases/index.html"), order.index("index.html"))
        self.assertLess(order.index("site.css"), order.index("index.html"))
        mkdirs = [op[1] for op in remote.log if op[0] == "mkdir"]
        self.assertLess(mkdirs.index("releases"), mkdirs.index("releases/1.1.0"))

    def test_bad_counter_preflight_stops_before_page_links_change(self):
        files = {"download/counter.php": b"<?php /* test */", "download/index.html": b"new links",
                 "releases/1.1.0/index.html": b"new links"}
        local = self.site(files)
        remote = FakeRemote({"download/index.html": b"old links",
                             "releases/1.1.0/index.html": b"old links"},
                            dirs={"download", "releases", "releases/1.1.0"})
        plan = upload_site.make_plan(local, remote, allow_releases={"1.1.0"})
        with self.assertRaisesRegex(upload_site.UploadError, "counter preflight failed"):
            upload_site.publish(remote, plan, local, self.temp / "backup", check_counter=lambda: "status 503",
                                log=lambda *_: None)
        self.assertEqual(remote.files["download/index.html"], b"old links")
        self.assertEqual(remote.files["releases/1.1.0/index.html"], b"old links")

    def test_refusals_change_nothing(self):
        local = self.site({**SITE, "update/v1/stable.json": b"{}"})
        remote = FakeRemote({"index.html": b"placeholder"})
        plan = upload_site.make_plan(local, remote)
        with self.assertRaises(upload_site.UploadError):
            upload_site.publish(remote, plan, local, self.temp / "b", log=lambda *_: None)
        self.assertEqual([op for op in remote.log if op[0] != "read"], [])
        self.assertEqual(remote.files, {"index.html": b"placeholder"})

    def test_replacing_needs_a_backup_folder(self):
        local = self.site(SITE)
        remote = FakeRemote({"index.html": b"placeholder"})
        plan = upload_site.make_plan(local, remote)
        with self.assertRaises(upload_site.UploadError):
            upload_site.publish(remote, plan, local, None, log=lambda *_: None)

    def test_named_deletes(self):
        local = self.site({"index.html": b"home"})
        remote = FakeRemote({"index.html": b"home", "fc-probe/x.html": b"x"}, dirs={"fc-probe"})
        plan = upload_site.make_plan(local, remote, delete=["fc-probe/x.html"])
        upload_site.publish(remote, plan, local, None, log=lambda *_: None)
        self.assertNotIn("fc-probe/x.html", remote.files)

    def test_a_failed_rename_removes_its_temporary_file(self):
        local = self.site({"index.html": b"home"})
        remote = FakeRemote()
        remote.fail_rename_to.add("index.html")
        plan = upload_site.make_plan(local, remote)
        with self.assertRaises(ftplib.error_perm):
            upload_site.publish(remote, plan, local, None, log=lambda *_: None)
        self.assertEqual(remote.files, {})

    def test_a_breaking_htaccess_is_undone(self):
        local = self.site(SITE)
        remote = FakeRemote({".htaccess": b"previous rules\n"})
        plan = upload_site.make_plan(local, remote)
        with self.assertRaises(upload_site.UploadError) as caught:
            upload_site.publish(remote, plan, local, self.temp / "backup", check_home=lambda: "status 500",
                                log=lambda *_: None)
        self.assertIn("status 500", str(caught.exception))
        self.assertEqual(remote.files[".htaccess"], b"previous rules\n")
        rejected = [p for p in remote.files if p.startswith(".htaccess-rejected-")]
        self.assertEqual(len(rejected), 1)
        self.assertEqual(remote.files[rejected[0]], SITE[".htaccess"])

    def test_a_good_htaccess_stays(self):
        local = self.site(SITE)
        remote = FakeRemote()
        plan = upload_site.make_plan(local, remote)
        upload_site.publish(remote, plan, local, None, check_home=lambda: None, log=lambda *_: None)
        self.assertEqual(remote.files[".htaccess"], SITE[".htaccess"])


class FakeTLS:
    def __init__(self, der):
        self.der = der
        self.closed = False
        self.session = None

    def getpeercert(self, binary_form=False):
        return self.der if binary_form else {}

    def close(self):
        self.closed = True


class Pin(unittest.TestCase):
    def test_check_pin(self):
        self.assertEqual(upload_site.check_pin(FakeTLS(PIN_DER), "control", PIN), PIN)
        with self.assertRaises(upload_site.PinError) as caught:
            upload_site.check_pin(FakeTLS(b"another certificate"), "data connection", PIN)
        self.assertIn("data connection", str(caught.exception))
        with self.assertRaises(upload_site.PinError):
            upload_site.check_pin(FakeTLS(None), "control", PIN)

    def test_the_configured_pin(self):
        self.assertEqual(upload_site.PIN_SHA256,
                         "F7A59969D270FB3E5182D270416F3998185DDEA7EEB79544E667196CEC2CBB77".lower())
        self.assertEqual((upload_site.HOST, upload_site.PORT, upload_site.USER, upload_site.WEB_ROOT),
                         ("ftp.filecat.eu", 21, "filecat", "/public_html"))

    def ftp(self, der):
        ftp = upload_site.PinnedFTP()
        ftp.pin = PIN
        ftp.host = "ftp.example"
        ftp.sock = FakeTLS(PIN_DER)
        ftp.context = types.SimpleNamespace(wrap_socket=lambda sock, server_hostname, session: FakeTLS(der))
        ftp._prot_p = True
        return ftp

    def test_every_data_connection_is_checked(self):
        plain = FakeTLS(b"")
        with mock.patch.object(ftplib.FTP, "ntransfercmd", return_value=(plain, None)):
            conn, _ = self.ftp(PIN_DER).ntransfercmd("RETR x")
            self.assertEqual(conn.der, PIN_DER)
            with self.assertRaises(upload_site.PinError):
                self.ftp(b"a man in the middle").ntransfercmd("RETR x")

    def test_no_data_connection_without_prot_p(self):
        ftp = self.ftp(PIN_DER)
        ftp._prot_p = False
        with mock.patch.object(ftplib.FTP, "ntransfercmd") as plain:
            with self.assertRaises(upload_site.UploadError):
                ftp.ntransfercmd("LIST")
            plain.assert_not_called()

    def test_control_connection_is_checked_after_auth(self):
        ftp = upload_site.PinnedFTP()
        ftp.pin = PIN

        def fake_auth(self):
            self.sock = FakeTLS(b"someone else")
            return "234 AUTH TLS OK."

        with mock.patch.object(ftplib.FTP_TLS, "auth", fake_auth):
            with self.assertRaises(upload_site.PinError):
                ftp.auth()


class Password(unittest.TestCase):
    def test_missing_file_stops(self):
        with self.assertRaises(upload_site.UploadError) as caught:
            upload_site.read_password(Path(tempfile.gettempdir()) / "no-such-filecat-password.dpapi")
        self.assertIn("does not exist yet", str(caught.exception))


class Verification(Base):
    def responses(self, overrides=None):
        local = self.site(SITE)
        table = {}
        for path, item in local.items():
            table[upload_site.url_for(path)] = (200, {}, SITE[path])
        good = {"strict-transport-security": ["max-age=31536000"], "x-content-type-options": ["nosniff"],
                "referrer-policy": ["no-referrer"], "content-security-policy": ["default-src 'self'"]}
        table["https://www.filecat.eu/"] = (200, good, SITE["index.html"])
        for start, target in upload_site.REDIRECT_CHECKS:
            table[start] = (301, {"location": [target]}, b"")
        table["https://www.filecat.eu/screenshots/ubuntu/"] = (403, {}, b"")
        table.update(overrides or {})
        return local, (lambda url, timeout=60, max_bytes=None: table[url])

    def test_all_good(self):
        local, get = self.responses()
        self.assertEqual(upload_site.verify(local, list(local), get=get, log=lambda *_: None), [])

    def test_problems_are_reported(self):
        bad = {"https://www.filecat.eu/site.css": (200, {}, b"stale"),
               "http://filecat.eu/": (200, {}, b""),
               "https://filecat.eu/security/": (301, {"location": ["https://www.filecat.eu/"]}, b""),
               "https://www.filecat.eu/screenshots/ubuntu/": (200, {}, b"<html>Index of</html>"),
               "http://www.filecat.eu/": (301, {"location": ["https://www.filecat.eu/"],
                                                "strict-transport-security": ["max-age=1"]}, b"")}
        local, get = self.responses(bad)
        problems = "\n".join(upload_site.verify(local, list(local), get=get, log=lambda *_: None))
        self.assertIn("https://www.filecat.eu/site.css: SHA-256", problems)
        self.assertIn("http://filecat.eu/: 200", problems)
        self.assertIn("https://filecat.eu/security/: 301 to 'https://www.filecat.eu/'", problems)
        self.assertIn("directory listings must be off", problems)
        self.assertIn("http://www.filecat.eu/: sends HSTS over plain HTTP", problems)

    def test_home_needs_hsts(self):
        local, get = self.responses({"https://www.filecat.eu/": (200, {}, SITE["index.html"])})
        problems = "\n".join(upload_site.verify(local, ["index.html"], get=get, log=lambda *_: None))
        self.assertIn("Strict-Transport-Security is []", problems)

    def test_urls(self):
        self.assertEqual(upload_site.url_for("index.html"), "https://www.filecat.eu/")
        self.assertEqual(upload_site.url_for("releases/1.1.0/index.html"), "https://www.filecat.eu/releases/1.1.0/")
        self.assertEqual(upload_site.url_for("site.css"), "https://www.filecat.eu/site.css")

    def test_home_problem(self):
        self.assertIsNone(upload_site.home_problem(lambda url: (200, {}, b"")))
        self.assertEqual(upload_site.home_problem(lambda url: (500, {}, b"")), "status 500")
        self.assertEqual(upload_site.home_problem(lambda url: (301, {"location": ["https://www.filecat.eu/"]}, b"")),
                         "status 301 to https://www.filecat.eu/")


class IndexNow(Base):
    SITE = "https://www.filecat.eu"
    KEY = "sample-key"

    def test_notifies_only_changed_sitemap_pages(self):
        key_file = self.temp / "indexnow.key"
        key_file.write_text(self.KEY, encoding="ascii")
        sitemap = f"""<urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9">
          <url><loc>{self.SITE}/</loc></url>
          <url><loc>{self.SITE}/support/</loc></url>
          <url><loc>{self.SITE}/download/</loc></url>
        </urlset>""".encode()
        get = mock.Mock(side_effect=[(200, {}, sitemap), (200, {}, self.KEY.encode())])
        post = mock.Mock(return_value=200)
        upload_site.notify_indexnow(["support/index.html", "index.html", "site.css", "private/index.html",
                                     "support/index.html"], [], key_file, get, post, log=mock.Mock())
        post.assert_called_once_with({"host": "www.filecat.eu", "key": self.KEY,
                                      "urlList": [f"{self.SITE}/", f"{self.SITE}/support/"]})

    def test_fails_when_bing_rejects_submission(self):
        key_file = self.temp / "indexnow.key"
        key_file.write_text(self.KEY, encoding="ascii")
        sitemap = f"""<urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9">
          <url><loc>{self.SITE}/</loc></url>
        </urlset>""".encode()
        get = mock.Mock(side_effect=[(200, {}, sitemap), (200, {}, self.KEY.encode())])
        with self.assertRaisesRegex(upload_site.UploadError, "HTTP 403"):
            upload_site.notify_indexnow(["index.html"], [], key_file, get, mock.Mock(return_value=403),
                                        log=mock.Mock())

    def test_regular_publish_calls_indexnow_only_after_verification(self):
        out = write_site(self.temp, {"index.html": b"<html>home</html>"})
        events = mock.Mock()
        with (mock.patch.object(upload_site.FtpRemote, "connect", return_value=events.remote),
              mock.patch.object(upload_site, "make_plan", return_value=upload_site.Plan(upload=["index.html"])),
              mock.patch.object(upload_site, "require_fresh_page_headers"),
              mock.patch.object(upload_site, "publish", events.publish),
              mock.patch.object(upload_site, "verify", events.verify),
              mock.patch.object(upload_site, "notify_indexnow", events.notify),
              mock.patch("builtins.print")):
            for problems in ([], ["HTTPS did not match"]):
                events.reset_mock()
                events.verify.return_value = problems
                self.assertEqual(upload_site.main(["--site", str(out), "--publish"]), bool(problems))
                expected = ["publish", "verify", "remote.close"]
                if not problems:
                    expected.append("notify")
                    events.notify.assert_called_once_with(["index.html"], [], upload_site.INDEXNOW_KEY_FILE)
                self.assertEqual([call[0] for call in events.mock_calls if call[0] in (*expected, "notify")],
                                 expected)


if __name__ == "__main__":
    unittest.main()
