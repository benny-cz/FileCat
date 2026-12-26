"""Tests for upload_site.py: its plan, its refusals, the publish order, the certificate pin and the FTPS sessions, with
fakes. No network.

    python -I -m unittest discover -s eng/website -p "test_*.py"
"""
import ftplib
from datetime import datetime, timedelta, timezone
import hashlib
import io
import json
from pathlib import Path
import posixpath
import shutil
import ssl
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

DNF_SNAPSHOT = "fedora/snapshots/1.2.0-1/"
DNF_PACKAGE = f"fedora/pool/sha256/ab/{'ab' * 32}/filecat-1.2.0-1.fc45.x86_64.rpm"
DNF_SITE = {
    DNF_PACKAGE: b"package",
    DNF_SNAPSHOT + "FILECAT-SNAPSHOT-MANIFEST.txt": b"staging record",
    DNF_SNAPSHOT + f"repodata/{'cd' * 32}-primary.xml.zst": b"primary",
    DNF_SNAPSHOT + "repodata/repomd.xml": b"<repomd/>",
    DNF_SNAPSHOT + "repodata/repomd.xml.asc": b"signature",
    "fedora/filecat.repo": b"[filecat]\n",
    "fedora/index.html": b"<html>fedora</html>",
    "fedora/mirrorlist": b"https://www.filecat.eu/fedora/snapshots/1.2.0-1/\n",
}

FLATPAK_OBJECT = f"flatpak/repo/objects/ab/{'ab' * 31}.filez"
FLATPAK_DELTA = f"flatpak/repo/deltas/Ab/{'c' * 41}/superblock"
FLATPAK_SITE = {
    FLATPAK_OBJECT: b"file",
    FLATPAK_DELTA: b"delta",
    f"flatpak/repo/delta-indexes/Ab/{'c' * 41}.index": b"delta index",
    "flatpak/repo/config": b"[core]\n",
    f"flatpak/repo/summaries/{'cd' * 32}.gz": b"summary of one processor",
    f"flatpak/repo/summaries/{'ef' * 32}.idx.sig": b"signature by digest",
    "flatpak/repo/summary": b"summary",
    "flatpak/repo/summary.sig": b"signature",
    "flatpak/repo/summary.idx": b"index",
    "flatpak/repo/summary.idx.sig": b"signature of the index",
    "flatpak/filecat.flatpakrepo": b"[Flatpak Repo]\n",
    "flatpak/filecat.flatpakref": b"[Flatpak Ref]\n",
    "flatpak/index.html": b"<html>flatpak</html>",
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

    def test_dnf_files_need_their_flag(self):
        local = self.site({**SITE, **DNF_SITE})
        self.assertEqual({upload_site.gate_of(path) for path in DNF_SITE}, {"dnf"})
        refused = [f"{path}: a DNF file; publishing those needs --allow-dnf-files"
                   for path in sorted(DNF_SITE, key=upload_site.order_key)]
        self.assertEqual(upload_site.make_plan(local, FakeRemote()).refused, refused)
        self.assertEqual(upload_site.make_plan(local, FakeRemote(), allow_apt=True).refused, refused)
        self.assertEqual(upload_site.make_plan(local, FakeRemote(), allow_dnf=True).refused, [])

    def test_dnf_packages_and_snapshots_are_never_replaced(self):
        local = self.site(DNF_SITE)
        older = FakeRemote({path: b"older " + data for path, data in DNF_SITE.items()})
        plan = upload_site.make_plan(local, older, allow_dnf=True)
        self.assertEqual(sorted(plan.replace), sorted(DNF_SITE))
        immutable = [path for path in plan.changes if path.startswith(("fedora/pool/", "fedora/snapshots/"))]
        self.assertEqual(len(immutable), 5)
        self.assertEqual(plan.refused, [f"{path}: an immutable DNF package or metadata snapshot file"
                                        for path in immutable])
        # The next snapshot goes beside the published ones; only the entry points are replaced.
        entry_points = ["fedora/filecat.repo", "fedora/index.html", "fedora/mirrorlist"]
        previous = "fedora/snapshots/1.1.9-1/repodata/repomd.xml"
        published = FakeRemote({previous: b"<repomd/>", **{path: b"older" for path in entry_points}})
        plan = upload_site.make_plan(local, published, allow_dnf=True)
        self.assertEqual((plan.refused, sorted(plan.replace), plan.extra), ([], entry_points, [previous]))

    def test_flatpak_files_need_their_flag(self):
        local = self.site({**SITE, **FLATPAK_SITE})
        self.assertEqual({upload_site.gate_of(path) for path in FLATPAK_SITE}, {"flatpak"})
        refused = [f"{path}: a Flatpak file; publishing those needs --allow-flatpak-files"
                   for path in sorted(FLATPAK_SITE, key=upload_site.order_key)]
        self.assertEqual(upload_site.make_plan(local, FakeRemote(), allow_apt=True, allow_dnf=True).refused, refused)
        self.assertEqual(upload_site.make_plan(local, FakeRemote(), allow_flatpak=True).refused, [])

    def test_flatpak_objects_and_deltas_are_never_replaced(self):
        local = self.site(FLATPAK_SITE)
        plan = upload_site.make_plan(local, FakeRemote({path: b"older " + data for path, data in FLATPAK_SITE.items()}),
                                     allow_flatpak=True)
        self.assertEqual(sorted(plan.replace), sorted(FLATPAK_SITE))
        self.assertEqual([refusal.partition(":")[0] for refusal in plan.refused], sorted([FLATPAK_OBJECT, FLATPAK_DELTA]))
        # Those of earlier releases stay, and the ones on the server already are not read back to compare them.
        older = f"flatpak/repo/objects/cd/{'cd' * 31}.filez"
        remote = FakeRemote({older: b"an earlier release's", FLATPAK_OBJECT: FLATPAK_SITE[FLATPAK_OBJECT]})
        with mock.patch.object(remote, "read", side_effect=AssertionError("read back")):
            plan = upload_site.make_plan(local, remote, allow_flatpak=True)
        self.assertEqual((plan.refused, plan.unchanged_by_size, plan.extra), ([], [FLATPAK_OBJECT], [older]))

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

    def test_dnf_mirror_list_switches_clients_after_the_repository(self):
        local = self.site({**SITE, **DNF_SITE})
        old_pointer = b"https://www.filecat.eu/fedora/snapshots/1.1.9-1/\n"
        remote = FakeRemote({"fedora/mirrorlist": old_pointer}, dirs={"fedora"})
        plan = upload_site.make_plan(local, remote, allow_dnf=True)
        upload_site.publish(remote, plan, local, self.temp / "backup", log=lambda *_: None)
        renamed = [op[2] for op in remote.log if op[0] == "rename"]
        self.assertEqual([path for path in renamed if path.startswith("fedora/")], [
            DNF_PACKAGE, DNF_SNAPSHOT + "FILECAT-SNAPSHOT-MANIFEST.txt",
            DNF_SNAPSHOT + f"repodata/{'cd' * 32}-primary.xml.zst", DNF_SNAPSHOT + "repodata/repomd.xml.asc",
            DNF_SNAPSHOT + "repodata/repomd.xml", "fedora/filecat.repo", "fedora/index.html", "fedora/mirrorlist"])
        self.assertEqual(renamed[-1], ".htaccess")
        self.assertEqual(remote.files["fedora/mirrorlist"], DNF_SITE["fedora/mirrorlist"])
        self.assertEqual([p.read_bytes() for p in (self.temp / "backup").rglob("mirrorlist")], [old_pointer])

    def test_flatpak_summaries_switch_clients_after_the_repository(self):
        remote = FakeRemote({"flatpak/repo/summary": b"old", "flatpak/repo/summary.idx": b"old index"},
                            dirs={"flatpak", "flatpak/repo"})
        local = self.site({**SITE, **FLATPAK_SITE})
        plan = upload_site.make_plan(local, remote, allow_flatpak=True)
        upload_site.publish(remote, plan, local, self.temp / "backup", log=lambda *_: None)
        renamed = [op[2] for op in remote.log if op[0] == "rename"]
        names = [path.removeprefix("flatpak/") for path in renamed if path.startswith("flatpak/")]
        self.assertEqual(names[:2], [FLATPAK_DELTA.removeprefix("flatpak/"), FLATPAK_OBJECT.removeprefix("flatpak/")])
        self.assertEqual([name for name in names[2:] if name.startswith("repo/summaries/")], names[4:6])
        self.assertEqual(names[6:], ["repo/summary.idx.sig", "repo/summary.sig", "repo/summary", "repo/summary.idx",
                                     "filecat.flatpakref", "filecat.flatpakrepo", "index.html"])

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


class CommandLine(Base):
    def test_allow_dnf_files_reaches_the_plan(self):
        out = write_site(self.temp, DNF_SITE)
        for flags, allowed in (([], False), (["--allow-dnf-files"], True)):
            with (mock.patch.object(upload_site.FtpRemote, "connect", return_value=mock.Mock(tls="TLS")),
                  mock.patch.object(upload_site, "make_plan", return_value=upload_site.Plan()) as make_plan,
                  mock.patch("builtins.print")):
                self.assertEqual(upload_site.main(["--site", str(out), *flags]), 0)
            self.assertEqual(make_plan.call_args.kwargs["allow_dnf"], allowed)
            self.assertFalse(make_plan.call_args.kwargs["allow_apt"])

    def test_allow_flatpak_files_reaches_the_plan(self):
        out = write_site(self.temp, FLATPAK_SITE)
        for flags, allowed in (([], False), (["--allow-flatpak-files"], True)):
            with (mock.patch.object(upload_site.FtpRemote, "connect", return_value=mock.Mock(tls="TLS")),
                  mock.patch.object(upload_site, "make_plan", return_value=upload_site.Plan()) as make_plan,
                  mock.patch("builtins.print")):
                self.assertEqual(upload_site.main(["--site", str(out), *flags]), 0)
            self.assertEqual((make_plan.call_args.kwargs["allow_flatpak"], make_plan.call_args.kwargs["allow_dnf"]), (allowed, False))


class FakeTLS:
    def __init__(self, der):
        self.der = der
        self.closed = False
        self.session = None

    def getpeercert(self, binary_form=False):
        return self.der if binary_form else {}

    def version(self):
        return "TLSv1.3"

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


class FakeFtpServer:
    """The hosting's FTPS server in memory, answering real PinnedFTP sessions. Like its Pure-FTPd, which ended a session
    after about 194 data connections on 2026-12-21, it drops a session whose data connections (MLSD, RETR, STOR) go
    past `limit`, and its listings hide dot files. Paths are kept relative to the web root."""

    def __init__(self, files=None, dirs=(), limit=194):
        self.files = dict(files or {})
        self.dirs = set(dirs)
        self.limit = limit
        self.sessions = []

    def login(self):
        """A new session, as upload_site.open_session leaves one: logged in, PROT P, the certificate pinned."""
        session = ServerSession(self)
        self.sessions.append(session)
        return session

    def rel(self, path):
        root = upload_site.WEB_ROOT
        assert path == root or path.startswith(root + "/"), path
        return path[len(root) + 1:]

    def answer(self, session, line):
        """The reply to a control command."""
        verb, _, arg = line.partition(" ")
        if verb in ("OPTS", "TYPE"):
            return "200 OK"
        if verb == "SIZE":
            data = self.files.get(self.rel(arg))
            return "550 Can't check for file existence" if data is None else f"213 {len(data)}"
        if verb == "RNFR":
            session.renaming = self.rel(arg)
            return "350 RNFR accepted - file exists, ready for destination"
        if verb == "RNTO":
            self.files[self.rel(arg)] = self.files.pop(session.renaming)
            return "250 File successfully renamed or moved"
        if verb == "MKD":
            self.dirs.add(self.rel(arg))
            return f'257 "{arg}" : The directory was successfully created'
        if verb == "DELE":
            del self.files[self.rel(arg)]
            return "250 Deleted"
        if verb == "QUIT":
            return "221 Logout."
        return f"500 Unknown command {verb}"

    def transfer(self, session, cmd):
        """A data connection, ftplib.FTP.ntransfercmd's part: past the limit the session is dropped; else a listing, a
        file, or an upload that is kept when its connection closes."""
        session.commands.append(cmd)
        session.opened += 1
        session.dropped = session.dropped or session.opened > self.limit
        if session.dropped:
            raise ConnectionResetError(10054, "An existing connection was forcibly closed by the remote host")
        verb, _, path = cmd.partition(" ")
        rel = self.rel(path)
        session.replies.append("226 Transfer complete")
        if verb == "MLSD":
            entries = ["type=cdir; .", "type=pdir; .."]
            entries += [f"type=dir; {posixpath.basename(d)}" for d in sorted(self.dirs) if posixpath.dirname(d) == rel]
            entries += [f"type=file;size={len(data)}; {posixpath.basename(p)}" for p, data in sorted(self.files.items())
                        if posixpath.dirname(p) == rel and not posixpath.basename(p).startswith(".")]
            return DataConnection("".join(entry + "\r\n" for entry in entries).encode())
        if verb == "RETR":
            return DataConnection(self.files[rel])
        assert verb == "STOR", cmd
        return DataConnection(keep=lambda data: self.files.__setitem__(rel, data))


class ServerSession(upload_site.PinnedFTP):
    """A PinnedFTP session that FakeFtpServer answers. Only ftplib's line layer and the socket part of a data connection
    (ftplib.FTP.ntransfercmd, see server_transfer) are replaced: PinnedFTP's own pin check and count run on each one."""

    def __init__(self, server):
        super().__init__()
        self.server = server
        self.pin = PIN
        self.host = "ftp.example"
        self.sock = FakeTLS(PIN_DER)
        self.context = types.SimpleNamespace(wrap_socket=lambda sock, server_hostname, session: sock)
        self._prot_p = True
        self.commands = []  # control and data commands, in order
        self.replies = []
        self.opened = 0  # data connections, as the server counts them
        self.dropped = False

    def putline(self, line):
        assert self.sock is not None, f"{line} on a closed session"
        if self.dropped:
            raise ConnectionResetError(10054, "An existing connection was forcibly closed by the remote host")
        self.commands.append(line)
        self.replies.append(self.server.answer(self, line))

    def getline(self):
        return self.replies.pop(0)


class DataConnection:
    """A data connection after TLS: the bytes the server sends, or those it receives, kept when it closes."""

    def __init__(self, data=b"", keep=None):
        self.data = io.BytesIO(data)
        self.sent = bytearray()
        self.keep = keep

    def getpeercert(self, binary_form=False):
        return PIN_DER if binary_form else {}

    def makefile(self, mode, encoding):
        return io.StringIO(self.data.getvalue().decode(encoding))

    def recv(self, size):
        return self.data.read(size)

    def sendall(self, data):
        self.sent += data

    def close(self):
        if self.keep is not None:
            self.keep(bytes(self.sent))
            self.keep = None

    def __enter__(self):
        return self

    def __exit__(self, *exc):
        self.close()


def server_transfer(ftp, cmd, rest=None):
    """Stands in for ftplib.FTP.ntransfercmd, which PinnedFTP.ntransfercmd calls to open a data connection."""
    return ftp.server.transfer(ftp, cmd), None


class Sessions(Base):
    """The hosting ends an FTPS session after about 194 data connections; FtpRemote moves to a new one before that."""

    def setUp(self):
        super().setUp()
        patcher = mock.patch.object(ftplib.FTP, "ntransfercmd", server_transfer)
        patcher.start()
        self.addCleanup(patcher.stop)
        self.messages = []

    def remote(self, server):
        return upload_site.FtpRemote(server.login(), new_session=server.login, log=self.messages.append)

    @staticmethod
    def renewals(*numbers):
        return [f"  (new FTPS session {number} before the server's limit)" for number in numbers]

    def test_tree_renews_between_listings_and_lists_what_one_session_would(self):
        # The web root and 314 folders, some nested: 315 listings, more than the server allows one session.
        dirs = {"deep", "deep/er", "deep/er/est", "releases"} | {f"releases/1.{n}.0" for n in range(310)}
        files = {f"{folder}/index.html": b"x" * n for n, folder in enumerate(sorted(dirs))}
        files.update({"index.html": b"home", ".htaccess": b"hidden from listings"})
        alone = FakeFtpServer(files, dirs, limit=10_000)
        expected = upload_site.FtpRemote(alone.login()).tree()
        self.assertEqual(expected, ({p: len(data) for p, data in files.items() if p != ".htaccess"}, dirs, []))
        server = FakeFtpServer(files, dirs)
        remote = self.remote(server)
        self.assertEqual(remote.tree(), expected)
        self.assertEqual([session.opened for session in server.sessions], [150, 150, 15])
        self.assertEqual([session.commands[-1] for session in server.sessions[:2]], ["QUIT", "QUIT"])
        self.assertIs(remote.ftp, server.sessions[2])
        self.assertEqual(self.messages, self.renewals(2, 3))

    def test_reads_and_uploads_renew_before_the_one_over_the_limit(self):
        server = FakeFtpServer({"a.html": b"A", "b.html": b"B"}, limit=3)
        source = self.temp / "c.html"
        source.write_bytes(b"C")
        with mock.patch.object(upload_site, "SESSION_DATA_LIMIT", 3):
            remote = self.remote(server)
            self.assertEqual(remote.read("a.html"), b"A")
            remote.store("c.html", source)
            self.assertEqual(remote.read("b.html"), b"B")
            self.assertEqual((len(server.sessions), self.messages), (1, []))
            self.assertEqual(remote.read("c.html"), b"C")
            remote.store("d.html", source)
        transfers = [[c for c in session.commands if c.startswith(("RETR ", "STOR "))] for session in server.sessions]
        first = ["RETR /public_html/a.html", "STOR /public_html/c.html", "RETR /public_html/b.html"]
        self.assertEqual(transfers, [first, ["RETR /public_html/c.html", "STOR /public_html/d.html"]])
        self.assertEqual((server.files["d.html"], self.messages), (b"C", self.renewals(2)))

    def test_a_publish_over_many_sessions_does_what_one_session_does(self):
        files = {**SITE, "update/v1/stable.json": b"{}", "releases/1.1.0/index.html": b"page",
                 "releases/1.1.0/a.zip": b"PK"}
        local = self.site(files)
        before = {"index.html": b"placeholder", "site.css": b"body{}", "privacy/index.html": b"<html>PRIVACY</html>",
                  ".htaccess": b"old rules\n", "old.html": b"x"}
        runs = []
        for limit in (1000, 2):
            server = FakeFtpServer(before, {"privacy"}, limit=limit)
            backup = self.temp / f"backup-{limit}"
            with mock.patch.object(upload_site, "SESSION_DATA_LIMIT", limit):
                remote = self.remote(server)
                plan = upload_site.make_plan(local, remote, allow_update=True, allow_releases={"1.1.0"})
                upload_site.publish(remote, plan, local, backup, log=lambda *_: None)
                remote.close()
            commands = [command for session in server.sessions for command in session.commands]
            renamed = [command[len("RNTO "):] for command in commands if command.startswith("RNTO ")]
            saved = sorted((p.relative_to(backup).parts[1:], p.read_bytes()) for p in backup.rglob("*") if p.is_file())
            runs.append((plan, server.files, renamed, saved))
            for session in server.sessions:
                self.assertLessEqual(session.opened, limit)
                # Each upload's STOR, SIZE and RNFR/RNTO go over one session.
                self.assertEqual([c[len("STOR "):] for c in session.commands if c.startswith("STOR ")],
                                 [c[len("RNFR "):] for c in session.commands if c.startswith("RNFR ")])
                self.assertEqual(session.commands[-1], "QUIT")
        self.assertEqual(runs[1], runs[0])
        self.assertEqual(len(server.sessions), 8)
        self.assertEqual(server.files, {**files, "old.html": b"x"})
        self.assertEqual(runs[1][2], [f"{upload_site.WEB_ROOT}/{path}" for path in plan.changes])
        self.assertEqual(self.messages, self.renewals(*range(2, 9)))

    def test_control_commands_do_not_count(self):
        server = FakeFtpServer({"a.html": b"A", **{f"old{n}.html": b"x" for n in range(5)}}, limit=1)
        with mock.patch.object(upload_site, "SESSION_DATA_LIMIT", 1):
            remote = self.remote(server)
            for n in range(5):
                self.assertEqual(remote.size("a.html"), 1)
                self.assertIsNone(remote.size(f"missing{n}.html"))
                remote.mkdir(f"folder{n}")
                remote.rename(f"old{n}.html", f"new{n}.html")
                remote.delete(f"new{n}.html")
            self.assertEqual(remote.ftp.data_connections, 0)
            self.assertEqual(remote.read("a.html"), b"A")
        self.assertEqual((len(server.sessions), remote.ftp.data_connections, self.messages), (1, 1, []))
        self.assertEqual(server.files, {"a.html": b"A"})

    def test_a_replaced_session_is_ended(self):
        server = FakeFtpServer({"a.html": b"A"}, limit=1)
        with mock.patch.object(upload_site, "SESSION_DATA_LIMIT", 1):
            remote = self.remote(server)
            remote.read("a.html")
            first_socket = remote.ftp.sock
            remote.read("a.html")
            second_socket = remote.ftp.sock
            remote.ftp.dropped = True  # the server has dropped it already: QUIT fails, the socket is closed anyway
            self.assertEqual(remote.read("a.html"), b"A")
        first, second, third = server.sessions
        self.assertIs(remote.ftp, third)
        self.assertEqual((first.commands[-1], first.sock, first_socket.closed), ("QUIT", None, True))
        self.assertNotIn("QUIT", second.commands)
        self.assertEqual((second.sock, second_socket.closed), (None, True))
        self.assertEqual(self.messages, self.renewals(2, 3))

    def test_a_new_session_that_fails_stops_the_operation_and_closing_still_works(self):
        server = FakeFtpServer({"a.html": b"A"}, limit=1)

        def refused():
            raise upload_site.PinError("control connection: not the pinned certificate; stopping")

        with mock.patch.object(upload_site, "SESSION_DATA_LIMIT", 1):
            remote = upload_site.FtpRemote(server.login(), new_session=refused, log=self.messages.append)
            remote.read("a.html")
            with self.assertRaises(upload_site.PinError):
                remote.read("a.html")
            remote.close()  # as main() does in its finally; the old session has ended already
        self.assertEqual((server.sessions[0].commands.count("QUIT"), server.sessions[0].opened), (1, 1))
        self.assertEqual(self.messages, [])

    def test_connect_opens_every_session_the_same_way(self):
        server = FakeFtpServer({"a.html": b"A"}, limit=1)
        password_file = self.temp / "password.dpapi"
        opened = []

        def open_session(*args):
            opened.append(args)
            return server.login()

        with (mock.patch.object(upload_site, "open_session", open_session),
              mock.patch.object(upload_site, "SESSION_DATA_LIMIT", 1)):
            remote = upload_site.FtpRemote.connect(password_file, timeout=7)
            remote.log = self.messages.append
            for _ in range(3):
                self.assertEqual(remote.read("a.html"), b"A")
        self.assertEqual(opened, [(password_file, 7)] * 3)
        self.assertEqual(remote.tls, "TLSv1.3, certificate pin checked")
        self.assertEqual(self.messages, self.renewals(2, 3))

    def test_a_session_is_opened_with_the_pin_the_password_and_prot_p(self):
        events = mock.Mock()
        events.ftp.pwd.return_value = upload_site.WEB_ROOT
        events.read_password.return_value = "not-the-password"
        password_file = self.temp / "password.dpapi"
        with (mock.patch.object(upload_site, "PinnedFTP", return_value=events.ftp) as pinned,
              mock.patch.object(upload_site, "read_password", events.read_password)):
            self.assertIs(upload_site.open_session(password_file, 7), events.ftp)
            events.ftp.pwd.return_value = "/"
            with self.assertRaisesRegex(upload_site.UploadError, "not the recorded web root"):
                upload_site.open_session(password_file, 7)
        context = pinned.call_args.kwargs["context"]
        self.assertEqual((context.check_hostname, context.verify_mode, context.minimum_version),
                         (False, ssl.CERT_NONE, ssl.TLSVersion.TLSv1_2))
        self.assertEqual(pinned.call_args.kwargs["timeout"], 7)
        steps = [mock.call.ftp.connect(upload_site.HOST, upload_site.PORT), mock.call.ftp.auth(),
                 mock.call.read_password(password_file), mock.call.ftp.login(upload_site.USER, "not-the-password"),
                 mock.call.ftp.prot_p(), mock.call.ftp.pwd()]
        self.assertEqual(events.mock_calls, steps + steps + [mock.call.ftp.quit()])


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
