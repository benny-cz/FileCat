"""Tests of promote_release.py against a local mock of GitLab's packages, tags and releases API.

python -I -m unittest discover -s eng/ci/gitlab -p "test_*.py"
"""
import contextlib
import hashlib
import http.server
import io
import json
import os
import shutil
import sys
import tempfile
import threading
import unittest
import urllib.parse

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import promote_release  # noqa: E402

TOKEN = "promotion-token-123"
SOURCE = "0123456789abcdef0123456789abcdef01234567"
OTHER = "1123456789abcdef0123456789abcdef01234567"
CANDIDATE = "v1.1.0-rc.2"
VERSION = "1.1.0"
NAMES = {
    "windows": ["FileCat-1.1.0-win-x64-setup.exe", "FileCat-1.1.0-win-x64-portable.zip", "sbom-1.1.0-win-x64-portable.spdx.json"],
    "linux": ["FileCat-1.1.0-linux-x64.tar.gz", "filecat_1.1.0_amd64.deb", "FileCat-1.1.0-x86_64.AppImage",
              "FileCat-1.1.0-linux-x64-appimage-runtime-source.tar.gz"],
    "macos": ["FileCat-1.1.0-osx-arm64.zip", "sbom-1.1.0-osx-arm64-macos-app.spdx.json"],
}


def sha(data):
    return hashlib.sha256(data).hexdigest()


def manifest(platform, files, version=VERSION, ref="refs/tags/" + CANDIDATE, source=SOURCE):
    entries = [{"Name": n, "Bytes": len(files[n]), "SHA256": sha(files[n])} for n in NAMES[platform]]
    return json.dumps({"SourceCommit": source, "Platform": platform, "Version": version, "CandidateRef": ref,
                       "Files": entries, "CandidateQualified": False}, indent=2).encode()


class GitLab(http.server.BaseHTTPRequestHandler):
    state = None

    def log_message(self, *a):
        pass

    def _send(self, status, body=b"", headers=None):
        self.send_response(status)
        for k, v in (headers or {}).items():
            self.send_header(k, v)
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def _json(self, status, obj):
        self._send(status, json.dumps(obj).encode(), {"Content-Type": "application/json"})

    def do_GET(self):
        s = GitLab.state
        u = urllib.parse.urlsplit(self.path)
        if u.path.startswith("/storage/"):
            s["storage_tokens"].append(self.headers.get("PRIVATE-TOKEN"))
            name = urllib.parse.unquote(u.path[len("/storage/"):])
            return self._send(200, s["files"][name])
        if self.headers.get("PRIVATE-TOKEN") != TOKEN:
            return self._send(401)
        q = dict(urllib.parse.parse_qsl(u.query))
        p = urllib.parse.unquote(u.path)
        if p == "/api/v4/projects/1/packages":
            if q.get("package_name") == "filecat-drafts" and q.get("package_version") == CANDIDATE:
                return self._json(200, [{"id": 7, "name": "filecat-drafts", "version": CANDIDATE}])
            return self._json(200, [])
        if p == "/api/v4/projects/1/packages/7/package_files":
            rows = [{"id": i, "file_name": n, "size": len(d), "file_sha256": s["gitlab_sha"].get(n, sha(d))}
                    for i, (n, d) in enumerate(sorted(s["files"].items()), 1)]
            rows += [dict(rows[0], id=999)] if s.get("duplicate") else []
            return self._json(200, rows)
        prefix = f"/api/v4/projects/1/packages/generic/filecat-drafts/{CANDIDATE}/"
        if p.startswith(prefix):
            name = p[len(prefix):]
            if name not in s["files"]:
                return self._send(404)
            return self._send(302, headers={"Location": "/storage/" + urllib.parse.quote(name)})
        if p.startswith("/api/v4/projects/1/repository/tags/"):
            tag = p.rsplit("/", 1)[1]
            commit = s["tags"].get(tag)
            return self._json(200, {"name": tag, "commit": {"id": commit}}) if commit else self._send(404)
        if p == "/api/v4/projects/1/releases/v1.1.0":
            return self._json(200, s["release"]) if s["release"] else self._json(404, {"message": "404 Not Found"})
        return self._send(404)

    def do_POST(self):
        s = GitLab.state
        if self.headers.get("PRIVATE-TOKEN") != TOKEN:
            return self._send(401)
        body = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
        if urllib.parse.urlsplit(self.path).path != "/api/v4/projects/1/releases":
            return self._send(404)
        s["posts"].append(body)
        s["release"] = body
        return self._json(201, body)


class Promotion(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.server = http.server.ThreadingHTTPServer(("127.0.0.1", 0), GitLab)
        threading.Thread(target=cls.server.serve_forever, daemon=True).start()
        cls.api = f"http://127.0.0.1:{cls.server.server_address[1]}/api/v4"

    @classmethod
    def tearDownClass(cls):
        cls.server.shutdown()
        cls.server.server_close()

    def setUp(self):
        self.dir = tempfile.mkdtemp(prefix="fc-promotion-test-")
        files = {n: (n * 40).encode() for names in NAMES.values() for n in names}
        for platform in NAMES:
            files[f"FileCat-1.1.0-{platform}-assets.json"] = manifest(platform, files)
        GitLab.state = {"files": files, "gitlab_sha": {}, "tags": {CANDIDATE: SOURCE, "v1.1.0": SOURCE},
                        "release": None, "posts": [], "storage_tokens": []}
        self.notes = os.path.join(self.dir, "RELEASE_NOTES_1.1.0.md")
        with open(self.notes, "wb") as f:
            f.write("# FileCat 1.1.0\n\nNotes.\n".encode())

    def tearDown(self):
        shutil.rmtree(self.dir, ignore_errors=True)

    def pins(self):
        files = GitLab.state["files"]
        return [f"{p}={sha(files[f'FileCat-1.1.0-{p}-assets.json'])}" for p in NAMES]

    def notes_sha(self):
        with open(self.notes, "rb") as f:
            return sha(f.read())

    def run_tool(self, *extra, pins=None, notes_sha=None):
        argv = ["--candidate", CANDIDATE, "--source", SOURCE, "--api", self.api, "--project", "1", "--notes", self.notes,
                "--notes-sha256", notes_sha or self.notes_sha()]
        for p in pins or self.pins():
            argv += ["--manifest-sha256", p]
        argv += list(extra)
        out, err = io.StringIO(), io.StringIO()
        old = os.environ.get("GITLAB_TOKEN")
        os.environ["GITLAB_TOKEN"] = TOKEN
        try:
            with contextlib.redirect_stdout(out), contextlib.redirect_stderr(err):
                code = promote_release.main(argv)
        finally:
            if old is None:
                os.environ.pop("GITLAB_TOKEN", None)
            else:
                os.environ["GITLAB_TOKEN"] = old
        return code, out.getvalue() + err.getvalue()

    def test_dry_run_checks_everything_and_creates_nothing(self):
        code, text = self.run_tool()
        self.assertEqual(code, 0, text)
        self.assertIn("Dry run: would create the Release v1.1.0", text)
        self.assertIn("12 links", text)
        self.assertEqual(GitLab.state["posts"], [])
        self.assertTrue(GitLab.state["storage_tokens"])
        self.assertEqual(set(GitLab.state["storage_tokens"]), {None}, "the token must never reach the storage host")

    def test_create_links_the_candidate_files_then_verify(self):
        receipt = os.path.join(self.dir, "receipt.json")
        code, text = self.run_tool("--create", "--receipt", receipt)
        self.assertEqual(code, 0, text)
        self.assertEqual(len(GitLab.state["posts"]), 1)
        release = GitLab.state["posts"][0]
        self.assertEqual((release["tag_name"], release["name"]), ("v1.1.0", "FileCat 1.1.0"))
        self.assertEqual(release["description"], "# FileCat 1.1.0\n\nNotes.\n")
        links = {l["name"]: l for l in release["assets"]["links"]}
        self.assertEqual(set(links), set(GitLab.state["files"]))
        self.assertEqual(links["FileCat-1.1.0-win-x64-setup.exe"]["url"],
                         f"{self.api}/projects/1/packages/generic/filecat-drafts/{CANDIDATE}/FileCat-1.1.0-win-x64-setup.exe")
        types = {n: l["link_type"] for n, l in links.items()}
        for n in ("FileCat-1.1.0-win-x64-setup.exe", "FileCat-1.1.0-linux-x64.tar.gz", "filecat_1.1.0_amd64.deb",
                  "FileCat-1.1.0-x86_64.AppImage", "FileCat-1.1.0-osx-arm64.zip"):
            self.assertEqual(types[n], "package", n)
        for n in ("sbom-1.1.0-osx-arm64-macos-app.spdx.json", "FileCat-1.1.0-linux-assets.json",
                  "FileCat-1.1.0-linux-x64-appimage-runtime-source.tar.gz"):
            self.assertEqual(types[n], "other", n)
        with open(receipt, encoding="utf-8") as f:
            rec = json.load(f)
        self.assertTrue(rec["ReleaseCreated"])
        self.assertEqual(len(rec["Files"]), 12)
        # Afterwards the same tool checks the Release it made, and refuses to make it twice.
        code, text = self.run_tool("--verify-existing")
        self.assertEqual(code, 0, text)
        self.assertIn("links exactly the 12 files", text)
        code, text = self.run_tool("--create")
        self.assertEqual(code, 1)
        self.assertIn("already exists", text)
        self.assertEqual(len(GitLab.state["posts"]), 1)

    def test_verify_existing_refuses_other_links(self):
        GitLab.state["release"] = {"tag_name": "v1.1.0", "assets": {"links": [{"name": "x.zip", "url": "https://elsewhere/x.zip"}]}}
        code, text = self.run_tool("--verify-existing")
        self.assertEqual(code, 1)
        self.assertIn("does not link exactly", text)

    def refused(self, needle, pins=None, notes_sha=None):
        code, text = self.run_tool("--create", pins=pins, notes_sha=notes_sha)
        self.assertEqual(code, 1, text)
        self.assertIn(needle, text)
        self.assertEqual(GitLab.state["posts"], [], "nothing may be created after a refusal")

    def test_refusals(self):
        s = GitLab.state
        cases = []
        cases.append(("release notes", lambda: {"notes_sha": "0" * 64}))
        cases.append(("differs from the SHA-256 the GO names",
                      lambda: {"pins": [p if not p.startswith("windows=") else "windows=" + "0" * 64 for p in self.pins()]}))

        def changed_package():
            s["files"]["FileCat-1.1.0-osx-arm64.zip"] = b"other bytes"
        cases.append(("differs from its manifest", changed_package))

        def gitlab_disagrees():
            s["gitlab_sha"]["FileCat-1.1.0-osx-arm64.zip"] = "0" * 64
        cases.append(("differs from GitLab's own", gitlab_disagrees))

        def extra_file():
            s["files"]["unexpected.zip"] = b"extra"
        cases.append(("not the manifests' file set", extra_file))

        def missing_file():
            del s["files"]["FileCat-1.1.0-x86_64.AppImage"]
        cases.append(("not the manifests' file set", missing_file))

        def wrong_version():
            s["files"]["FileCat-1.1.0-macos-assets.json"] = manifest("macos", s["files"], version="1.0.0")
        cases.append(("does not pin version", wrong_version))

        def wrong_ref():
            s["files"]["FileCat-1.1.0-linux-assets.json"] = manifest("linux", s["files"], ref="refs/tags/v1.1.0-rc.1")
        cases.append(("does not pin version", wrong_ref))

        def wrong_source():
            s["files"]["FileCat-1.1.0-windows-assets.json"] = manifest("windows", s["files"], source=OTHER)
        cases.append(("does not pin version", wrong_source))

        def tag_elsewhere():
            s["tags"]["v1.1.0"] = OTHER
        cases.append(("does not point at", tag_elsewhere))

        def no_tag():
            del s["tags"]["v1.1.0"]
        cases.append(("does not exist", no_tag))

        def release_exists():
            s["release"] = {"tag_name": "v1.1.0"}
        cases.append(("already exists", release_exists))

        def duplicate():
            s["duplicate"] = True
        cases.append(("more than one file named", duplicate))

        for needle, mutate in cases:
            with self.subTest(needle=needle, mutate=getattr(mutate, "__name__", "pins")):
                self.tearDown()
                self.setUp()
                s = GitLab.state
                extra = mutate() or {}
                self.refused(needle, **extra)

    def test_refuses_a_tag_that_is_not_a_candidate(self):
        code, text = self.run_tool()
        self.assertEqual(code, 0, text)
        argv_candidate = ["--candidate", "v1.1.0", "--source", SOURCE, "--api", self.api, "--project", "1", "--notes",
                          self.notes, "--notes-sha256", "0" * 64] + sum((["--manifest-sha256", p] for p in self.pins()), [])
        os.environ["GITLAB_TOKEN"] = TOKEN
        try:
            with contextlib.redirect_stdout(io.StringIO()), contextlib.redirect_stderr(io.StringIO()) as err:
                code = promote_release.main(argv_candidate)
        finally:
            os.environ.pop("GITLAB_TOKEN", None)
        self.assertEqual(code, 1)
        self.assertIn("is not a release candidate tag", err.getvalue())

    def test_link_types(self):
        self.assertEqual(promote_release.link_type("filecat-tui-1.1.0-linux-x64.tar.gz"), "package")
        self.assertEqual(promote_release.link_type("filecat-tui-1.1.0-win-x64.zip"), "package")
        self.assertEqual(promote_release.link_type("SHA256SUMS-terminal-1.1.0-linux-x64"), "other")
        self.assertEqual(promote_release.link_type("FileCat-1.1.0-windows-assets.json"), "other")


if __name__ == "__main__":
    unittest.main()
