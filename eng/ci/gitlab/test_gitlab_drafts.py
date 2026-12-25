"""GitLab-side tests against a local mock of GitLab's generic package registry (needs pwsh and git).

Covers GitLabDrafts.psm1 (upload with server digest check, no overwrite, existence probe, download and hash, patient
checks and bounded uploads again after an upload that got no answer), the
gh-release emulation of run_github_job.py, and the GitLab branch of eng/signing/Assert-SigningEnvironment.ps1.
python -I -m unittest discover -s eng/ci/gitlab -p "test_*.py"
"""
import hashlib
import http.server
import json
import os
import shutil
import subprocess
import sys
import tempfile
import threading
import unittest
import urllib.parse

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.normpath(os.path.join(HERE, "..", "..", ".."))
TOKEN = "job-token-123"


class Registry(http.server.BaseHTTPRequestHandler):
    files = {}
    ids = {}
    writes = {}
    stores = {}
    reads = {}
    packages = {}
    # What the next requests do in turn, per (method, file name), ("GET", "packages") or ("GET", "package_files"):
    # "drop" ends the connection without an answer (an upload is not stored), "store-drop" and "store-502" store an
    # upload first, a number answers that HTTP status and None answers as usual.
    faults = {}

    def log_message(self, *a):
        pass

    def _fault(self, method, name):
        script = Registry.faults.get((method, name))
        return script.pop(0) if script else None

    def _fail(self, fault):
        # Without an answer the connection just ends, as when the network between a runner and GitLab breaks off.
        if fault != "drop":
            self.send_error(fault)

    def _key(self):
        path = urllib.parse.urlsplit(self.path).path
        pre = "/api/v4/projects/1/packages/generic/"
        return tuple(urllib.parse.unquote(p) for p in path[len(pre):].split("/")) if path.startswith(pre) else None

    def do_PUT(self):
        if self.headers.get("JOB-TOKEN") != TOKEN:
            return self.send_error(401)
        key = self._key()
        data = self.rfile.read(int(self.headers["Content-Length"]))
        Registry.writes[key] = Registry.writes.get(key, 0) + 1
        fault = self._fault("PUT", key[2])
        if fault == "drop":
            return
        Registry.files[key] = data if key[2] != "timeout-altered.zip" else b"other bytes"
        Registry.stores[key] = Registry.stores.get(key, 0) + 1
        Registry.ids.setdefault(key, len(Registry.ids) + 1)
        Registry.packages.setdefault(key[:2], len(Registry.packages) + 77)
        if fault == "store-drop":
            return
        if fault == "store-502":
            return self.send_error(502)
        if key[2].startswith("timeout-"):
            return self.send_error(408)
        self._json(self._receipt(key), 201)

    def _receipt(self, key):
        data = Registry.files[key]
        return {"id": Registry.ids[key], "package_id": Registry.packages[key[:2]], "file_name": key[2], "size": len(data),
                "file_sha256": hashlib.sha256(data).hexdigest()}

    def _json(self, value, status=200):
        body = json.dumps(value).encode()
        self.send_response(status)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def do_GET(self):
        if self.path.startswith("/storage/"):
            if self.headers.get("JOB-TOKEN") is not None:
                return self.send_error(400)
            key = tuple(json.loads(urllib.parse.unquote(self.path[len("/storage/"):])))
            data = Registry.files[key]
            self.send_response(200)
            self.send_header("Content-Length", str(len(data)))
            self.end_headers()
            return self.wfile.write(data)
        if self.headers.get("JOB-TOKEN") != TOKEN:
            return self.send_error(401)
        request = urllib.parse.urlsplit(self.path)
        key = self._key()
        if key:
            Registry.reads[key] = Registry.reads.get(key, 0) + 1
        fault = self._fault("GET", key[-1] if key else request.path.rsplit("/", 1)[-1])
        if fault:
            return self._fail(fault)
        if request.path == "/api/v4/projects/1/packages":
            query = urllib.parse.parse_qs(request.query)
            name, version = query["package_name"][0], query["package_version"][0]
            package_id = Registry.packages.get((name, version))
            return self._json([{"id": package_id, "name": name, "version": version, "package_type": "generic"}] if package_id else [])
        if request.path.startswith("/api/v4/projects/1/packages/") and request.path.endswith("/package_files"):
            package_id = int(request.path.split("/")[-2])
            return self._json([self._receipt(stored) for stored in Registry.files if Registry.packages[stored[:2]] == package_id])
        if key and key[-1] == "server-error.zip":
            return self.send_error(500)
        if key not in Registry.files:
            return self.send_error(404)
        self.send_response(302)
        self.send_header("Location", "/storage/" + urllib.parse.quote(json.dumps(list(key))))
        self.send_header("Content-Length", "0")
        self.end_headers()


@unittest.skipUnless(shutil.which("pwsh") and shutil.which("git"), "needs pwsh and git")
class GitLabDrafts(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.server = http.server.ThreadingHTTPServer(("127.0.0.1", 0), Registry)
        threading.Thread(target=cls.server.serve_forever, daemon=True).start()
        cls.api = f"http://127.0.0.1:{cls.server.server_address[1]}/api/v4"

    @classmethod
    def tearDownClass(cls):
        cls.server.shutdown()
        cls.server.server_close()

    def pwsh(self, script, extra=None):
        # Hermetic: no CI_/GITLAB_/FILECAT_ variables of a real CI job leak in. The exception message is printed raw:
        # PowerShell's error view wraps long lines (to the console or a default width), splitting the phrases checked.
        env = {k: v for k, v in os.environ.items() if not k.upper().startswith(("CI_", "GITLAB_", "FILECAT_", "GITHUB_"))}
        env.update(CI_API_V4_URL=self.api, CI_PROJECT_ID="1", GH_TOKEN=TOKEN)
        env.update(extra or {})
        wrapped = f"try {{ {script} }} catch {{ [Console]::Error.WriteLine($_.Exception.Message); exit 1 }}"
        return subprocess.run(["pwsh", "-NoProfile", "-Command", wrapped], cwd=ROOT, env=env, capture_output=True, text=True)

    def test_module(self):
        d = tempfile.mkdtemp()
        try:
            f = os.path.join(d, "FileCat-x.zip")
            with open(f, "wb") as h:
                h.write(os.urandom(300000))
            with open(f, "rb") as h:
                sha = hashlib.sha256(h.read()).hexdigest()
            mod = "Import-Module ./eng/ci/gitlab/GitLabDrafts.psm1 -Force; "
            p = self.pwsh(mod + f"$r = Send-FileCatGitLabDraftFile -Package p -Version v1.0.0-rc.9 -Path '{f}'; $r | ConvertTo-Json -Compress")
            self.assertEqual(p.returncode, 0, p.stdout + p.stderr)
            self.assertEqual(json.loads(p.stdout)["digest"], "sha256:" + sha)
            p = self.pwsh(mod + f"Send-FileCatGitLabDraftFile -Package p -Version v1.0.0-rc.9 -Path '{f}'")
            self.assertNotEqual(p.returncode, 0)
            self.assertIn("never replaced", p.stdout + p.stderr)
            p = self.pwsh(mod + "(Test-FileCatGitLabDraftFile -Package p -Version v1.0.0-rc.9 -Name FileCat-x.zip), (Test-FileCatGitLabDraftFile -Package p -Version v1.0.0-rc.9 -Name nope.zip) -join ','")
            self.assertEqual(p.stdout.strip(), "True,False", p.stdout + p.stderr)
            p = self.pwsh(mod + "$r = Get-FileCatGitLabDraftFile -Package p -Version v1.0.0-rc.9 -Name FileCat-x.zip; $r.SHA256 + ' ' + $r.Size; if ($null -eq (Get-FileCatGitLabDraftFile -Package p -Version v1.0.0-rc.9 -Name nope.zip)) { 'absent' }")
            self.assertEqual(p.stdout.split(), [sha, "300000", "absent"], p.stdout + p.stderr)
            p = self.pwsh(mod + "Test-FileCatGitLabDraftFile -Package p -Version v1.0.0-rc.9 -Name x.zip", {"GH_TOKEN": "wrong"})
            self.assertNotEqual(p.returncode, 0)
            # Any other answer is an error that names the registry's status (it named an unset variable once).
            p = self.pwsh(mod + "Test-FileCatGitLabDraftFile -Package p -Version v1.1.0-rc.1 -Name server-error.zip")
            self.assertNotEqual(p.returncode, 0)
            self.assertIn("answered 500 for p/v1.1.0-rc.1/server-error.zip", p.stdout + p.stderr)
        finally:
            shutil.rmtree(d, ignore_errors=True)

    def test_committed_upload_after_timeout_matches_registry_and_bytes_without_another_put(self):
        mod = "Import-Module ./eng/ci/gitlab/GitLabDrafts.psm1 -Force; "
        with tempfile.TemporaryDirectory() as folder:
            for name in ("timeout-confirmed.zip", "timeout-altered.zip"):
                with self.subTest(name=name):
                    path = os.path.join(folder, name)
                    data = b"reviewed terminal setup"
                    with open(path, "wb") as item:
                        item.write(data)
                    cmd = f"Send-FileCatGitLabDraftFile -Package timeout -Version v1.2.0-rc.3 -Path '{path}'"
                    result = self.pwsh(mod + cmd + " | ConvertTo-Json -Compress", {"FCGH_UPLOAD_RETRY_DELAYS": "0,0,0,0"})
                    key = ("timeout", "v1.2.0-rc.3", name)
                    self.assertEqual(Registry.writes[key], 1)
                    if name == "timeout-confirmed.zip":
                        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
                        receipt = json.loads(result.stdout.strip().splitlines()[-1])  # after the upload's progress lines
                        self.assertEqual(receipt["id"], Registry.ids[key])
                        self.assertEqual(receipt["digest"], "sha256:" + hashlib.sha256(data).hexdigest())
                    else:
                        self.assertNotEqual(result.returncode, 0)
                        self.assertIn("verifiable stored bytes", result.stderr)

    def send_records(self, version, name, faults, delays="0,0,0,0"):
        # Send-FileCatGitLabDraftFile of a new file of this name to records/<version>, as the signing job sends its
        # records, with these Registry.faults. Returns the process and the receipt it printed last (None if none).
        Registry.faults.clear()
        Registry.faults.update({what: list(script) for what, script in faults.items()})
        self.addCleanup(Registry.faults.clear)
        folder = tempfile.mkdtemp(prefix="fcgl-send-")
        self.addCleanup(shutil.rmtree, folder, ignore_errors=True)
        path = os.path.join(folder, name)
        with open(path, "wb") as item:
            item.write(name.encode() * 1000)
        mod = "Import-Module ./eng/ci/gitlab/GitLabDrafts.psm1 -Force; "
        p = self.pwsh(mod + f"Send-FileCatGitLabDraftFile -Package records -Version {version} -Path '{path}' | ConvertTo-Json -Compress",
                      {"FCGH_UPLOAD_RETRY_DELAYS": delays})
        lines = p.stdout.strip().splitlines()
        receipt = json.loads(lines[-1]) if p.returncode == 0 and lines else None
        return p, receipt

    def test_send_uploads_again_when_the_connection_broke_off_before_the_draft_stored_the_file(self):
        # R4-4 for the signing records: an upload that got no answer, which the draft did not hold.
        version, name = "v1.2.0-rc.51", "lost-record.json"
        p, receipt = self.send_records(version, name, {("PUT", name): ["drop"]})
        key = ("records", version, name)
        self.assertEqual(p.returncode, 0, p.stdout + p.stderr)
        # Uploaded again only after a check found that the draft did not hold the file.
        self.assertEqual((Registry.writes[key], Registry.stores[key], Registry.reads[key]), (2, 1, 2))
        self.assertEqual(receipt["id"], Registry.ids[key])
        self.assertEqual(receipt["digest"], "sha256:" + hashlib.sha256(name.encode() * 1000).hexdigest())
        self.assertIn(f"the draft does not hold {name}; uploading it again (attempt 2 of 3)", p.stdout)

    def test_send_accepts_a_stored_upload_whose_answer_was_a_server_error(self):
        version, name = "v1.2.0-rc.52", "stored-502.json"
        p, receipt = self.send_records(version, name, {("PUT", name): ["store-502"]})
        key = ("records", version, name)
        self.assertEqual(p.returncode, 0, p.stdout + p.stderr)
        self.assertEqual((Registry.writes[key], Registry.stores[key], Registry.reads[key]), (1, 1, 2))
        self.assertEqual(receipt["id"], Registry.ids[key])

    # .NET's HTTP handler sends a GET again by itself (a few times) when the connection ends before any answer, so a
    # check counts as one try of its own however many such requests it made: where these tests count requests, checks
    # fail with server errors; a dropped check is tested by its outcome. An upload (PUT) is never sent again that way.

    def test_send_gives_up_on_a_file_the_draft_never_holds_or_never_answers_for(self):
        # Bounds: 3 uploads, each followed by a check; 4 tries of a check (FCGH_UPLOAD_RETRY_DELAYS of the test).
        for version, name, faults, uploads, reads, message in (
                ("v1.2.0-rc.53", "never-stored.json", {("PUT", "never-stored.json"): ["drop"] * 9}, 3, 1 + 3,
                 "The private draft still does not hold never-stored.json after 3 uploads that got no answer; nothing was overwritten."),
                ("v1.2.0-rc.54", "never-checked.json", {("PUT", "never-checked.json"): ["drop"],
                                                        ("GET", "never-checked.json"): [None] + [503] * 9},
                 1, 1 + 4, "checking the draft for never-checked.json after its upload: no answer from the registry in 4 tries; "
                 "nothing was overwritten.")):
            with self.subTest(name=name):
                p, _ = self.send_records(version, name, faults)
                key = ("records", version, name)
                self.assertNotEqual(p.returncode, 0)
                self.assertIn(message, p.stderr)
                self.assertEqual((Registry.writes[key], Registry.reads[key]), (uploads, reads))
                self.assertNotIn(key, Registry.files)

    def test_send_asks_again_when_a_check_of_the_draft_gets_no_answer(self):
        # Lost connections and server errors on the checks themselves: before an upload, and after one that got no
        # answer, on the file and on both inventory reads.
        version, before, after = "v1.2.0-rc.55", "check-before.json", "check-after.json"
        p, receipt = self.send_records(version, before, {("GET", before): [503, 502]})
        key = ("records", version, before)
        self.assertEqual(p.returncode, 0, p.stdout + p.stderr)
        self.assertEqual((Registry.writes[key], Registry.stores[key], Registry.reads[key]), (1, 1, 3))
        self.assertEqual(receipt["id"], Registry.ids[key])
        faults = {("PUT", after): ["store-drop"], ("GET", after): [None, 503, 502],
                  ("GET", "packages"): [503], ("GET", "package_files"): [504]}
        p, receipt = self.send_records(version, after, faults, delays="0,0,0,0,0,0")
        key = ("records", version, after)
        self.assertEqual(p.returncode, 0, p.stdout + p.stderr)
        self.assertEqual((Registry.writes[key], Registry.stores[key], Registry.reads[key]), (1, 1, 1 + 5))
        self.assertEqual(receipt["id"], Registry.ids[key])
        self.assertEqual({what: script for what, script in Registry.faults.items() if script}, {}, "every fault happened")
        self.assertIn(f"checking the draft for {after} after its upload: try 1 of 6 got no answer", p.stdout)

    def test_send_asks_again_when_checks_of_the_draft_lose_their_connection(self):
        # Dropped connections on the checks (see above), before an upload and after one that got no answer: the upload
        # completes once the registry answers again, with one stored file. Four drops in a row fail a try whether or not
        # the handler repeats a GET by itself (up to four sends were seen), and the tries cover four failing ones in a row.
        version, name = "v1.2.0-rc.56", "check-dropped.json"
        faults = {("GET", name): ["drop"] * 4 + [None] + ["drop"] * 4, ("PUT", name): ["store-drop"],
                  ("GET", "packages"): ["drop"] * 4}
        p, receipt = self.send_records(version, name, faults, delays="0,0,0,0,0,0,0,0,0,0")
        key = ("records", version, name)
        self.assertEqual(p.returncode, 0, p.stdout + p.stderr)
        self.assertEqual((Registry.writes[key], Registry.stores[key]), (1, 1))
        self.assertEqual(receipt["id"], Registry.ids[key])
        self.assertEqual({what: script for what, script in Registry.faults.items() if script}, {}, "every fault happened")
        self.assertIn(f"checking the draft for {name}: try 1 of 11 got no answer", p.stdout)
        self.assertIn(f"checking the draft for {name} after its upload: try 1 of 10 got no answer", p.stdout)

    SIGNING_BASE = {"FILECAT_CI_PROVIDER": "gitlab", "CI_JOB_MANUAL": "true", "CI_COMMIT_REF_PROTECTED": "true",
                    "CI_COMMIT_TAG": "v1.1.0-rc.1", "CI_COMMIT_REF_NAME": "v1.1.0-rc.1", "CI_COMMIT_BRANCH": "",
                    "FILECAT_SIGNING_APPROVERS": "alice, carol", "GITLAB_USER_LOGIN": "alice"}

    def test_signing_environment(self):
        base = self.SIGNING_BASE
        cmd = "./eng/signing/Assert-SigningEnvironment.ps1 -Repository o/p -Environment signing"
        p = self.pwsh(cmd, base)
        self.assertEqual(p.returncode, 0, p.stdout + p.stderr)
        for change, needle in (({"GITLAB_USER_LOGIN": "bob"}, "may not start"), ({"CI_JOB_MANUAL": ""}, "by hand"),
                               ({"CI_COMMIT_REF_PROTECTED": "false"}, "not a protected ref"),
                               ({"CI_COMMIT_TAG": "", "CI_COMMIT_BRANCH": "feature", "CI_COMMIT_REF_NAME": "feature"}, "not main or a v* tag"),
                               ({"FILECAT_SIGNING_APPROVERS": ""}, "is not set")):
            env = dict(base)
            env.update(change)
            p = self.pwsh(cmd, env)
            self.assertNotEqual(p.returncode, 0, change)
            self.assertIn(needle, p.stdout + p.stderr, change)

    def test_signing_environment_preflight(self):
        # The automatic package job of a candidate tag: not started by hand, by whoever pushed the tag.
        base = dict(self.SIGNING_BASE, CI_JOB_MANUAL="", GITLAB_USER_LOGIN="bob")
        cmd = "./eng/signing/Assert-SigningEnvironment.ps1 -Repository o/p -Environment signing -Preflight"
        p = self.pwsh(cmd, base)
        self.assertEqual(p.returncode, 0, p.stdout + p.stderr)
        self.assertIn("pre-flight", p.stdout)
        self.assertIn("must still be started by hand", p.stdout)
        for change, needle in (({"CI_COMMIT_REF_PROTECTED": "false"}, "not a protected ref"),
                               ({"CI_COMMIT_TAG": "", "CI_COMMIT_BRANCH": "feature", "CI_COMMIT_REF_NAME": "feature"}, "not main or a v* tag"),
                               ({"FILECAT_SIGNING_APPROVERS": " , "}, "is not set")):
            env = dict(base)
            env.update(change)
            p = self.pwsh(cmd, env)
            self.assertNotEqual(p.returncode, 0, change)
            self.assertIn(needle, p.stdout + p.stderr, change)
        # Without -Preflight the same automatic job is refused: only the hand-started signing job passes.
        p = self.pwsh(cmd.replace(" -Preflight", ""), base)
        self.assertNotEqual(p.returncode, 0)
        self.assertIn("by hand", p.stdout + p.stderr)
        self.assertIn("may not start", p.stdout + p.stderr)

    def run_gh_release(self, tag, names, faults=None, delays="0,0,0,0"):
        # A job whose one step uploads files of these names, made in a new workspace, to filecat-drafts/<tag>, with these
        # Registry.faults. Returns the process and the job's assets output (None when the job has none).
        Registry.faults.clear()
        Registry.faults.update({what: list(script) for what, script in (faults or {}).items()})
        self.addCleanup(Registry.faults.clear)
        ws = tempfile.mkdtemp(prefix="fcgh-rel-")
        self.addCleanup(shutil.rmtree, ws, ignore_errors=True)
        subprocess.run(["git", "init", "-q", ws], check=True)
        subprocess.run(["git", "-C", ws, "-c", "user.name=t", "-c", "user.email=t@t", "commit", "-q", "--allow-empty", "-m", "x"], check=True)
        for n in names:
            with open(os.path.join(ws, n), "wb") as h:
                h.write(n.encode() * 1000)
        label = "windows-2025" if os.name == "nt" else ("macos-26" if sys.platform == "darwin" else "ubuntu-24.04")
        wf = {"t": {"file": "", "sha256": "", "name": "T", "on": {"push": None}, "env": {},
                    "expansions": {"rel": [{"matrix": {}, "slug": "t_rel", "kind": "x"}]},
                    "jobs": {"rel": {"runs-on": label, "outputs": {"assets": "${{ steps.d.outputs.assets }}", "id": "${{ steps.d.outputs.id }}"},
                                     "steps": [{"id": "d", "uses": "softprops/action-gh-release@v3",
                                                "with": {"draft": True, "prerelease": True, "name": "FileCat ${{ github.ref_name }}",
                                                         "files": "\n".join(names), "fail_on_unmatched_files": True, "overwrite_files": False}}]}}}}
        wfp = os.path.join(ws, "wf.json")
        with open(wfp, "w", encoding="utf-8") as h:
            json.dump(wf, h)
        sha = subprocess.run(["git", "-C", ws, "rev-parse", "HEAD"], capture_output=True, text=True).stdout.strip()
        env = {k: v for k, v in os.environ.items() if not k.startswith(("CI_", "FCGH_", "GITHUB_"))}
        env.update({"CI_PROJECT_DIR": ws, "CI_PIPELINE_SOURCE": "push", "CI_COMMIT_TAG": tag, "CI_COMMIT_SHA": sha,
                    "CI_API_V4_URL": self.api, "CI_PROJECT_ID": "1", "CI_JOB_TOKEN": TOKEN, "CI_PROJECT_URL": "http://x/p",
                    "FCGH_WORKFLOW": "t", "FCGH_JOB": "rel", "FCGH_MATRIX": "{}", "FCGH_SLUG": "t_rel", "FCGH_RUNS_ON": label,
                    "FCGH_UPLOAD_RETRY_DELAYS": delays})
        p = subprocess.run([sys.executable, os.path.join(HERE, "run_github_job.py"), "--workflows", wfp], env=env, capture_output=True, text=True)
        dot = {}
        outputs = os.path.join(ws, ".gitlab-ci-artifacts", "t_rel", "outputs.env")
        if os.path.exists(outputs):
            with open(outputs, encoding="utf-8") as h:
                dot = dict(l.split("=", 1) for l in h.read().splitlines())
        sys.path.insert(0, HERE)
        import run_github_job as r
        assets = dot.get("FCGH_OUT__t_rel__assets")
        return p, json.loads(r.b64d(assets)) if assets else None

    def test_gh_release_emulation(self):
        names = ("a.zip", "b.json", "timeout-confirmed.zip")
        p, assets = self.run_gh_release("v1.0.0-rc.12", names)
        self.assertEqual(p.returncode, 0, p.stdout + p.stderr)
        self.assertIn(("filecat-drafts", "v1.0.0-rc.12", "a.zip"), Registry.files)
        self.assertEqual(sorted(a["name"] for a in assets), ["a.zip", "b.json", "timeout-confirmed.zip"])
        self.assertTrue(all(a["digest"].startswith("sha256:") and a["id"] > 0 for a in assets))
        delayed = ("filecat-drafts", "v1.0.0-rc.12", "timeout-confirmed.zip")
        self.assertEqual(Registry.writes[delayed], 1)
        self.assertEqual(next(a["id"] for a in assets if a["name"] == delayed[2]), Registry.ids[delayed])
        p2, _ = self.run_gh_release("v1.0.0-rc.12", names)
        self.assertNotEqual(p2.returncode, 0, "a second upload of the same draft file must fail (overwrite_files: false)")
        self.assertIn("filecat-drafts/v1.0.0-rc.12/a.zip already exists", p2.stdout)
        self.assertEqual(Registry.writes[("filecat-drafts", "v1.0.0-rc.12", "a.zip")], 1)

    def test_gh_release_uploads_again_when_the_connection_broke_off_before_the_draft_stored_the_file(self):
        # Signing job 19175155272: a network loss of about 95 s between the runner and GitLab (TCP connect timeouts)
        # failed one upload, which the draft did not hold; the job failed with 47 of the candidate's 55 files there.
        tag, name = "v1.2.0-rc.41", "lost-upload.zip"
        p, assets = self.run_gh_release(tag, [name], {("PUT", name): ["drop"]})
        key = ("filecat-drafts", tag, name)
        self.assertEqual(p.returncode, 0, p.stdout + p.stderr)
        # Uploaded again only after a check found that the draft did not hold the file.
        self.assertEqual((Registry.writes[key], Registry.stores[key], Registry.reads[key]), (2, 1, 2))
        self.assertEqual([a["id"] for a in assets], [Registry.ids[key]])
        self.assertIn(f"the draft does not hold {name}; uploading it again (attempt 2 of 3)", p.stdout)

    def test_gh_release_accepts_a_stored_upload_whose_answer_was_a_server_error(self):
        tag, name = "v1.2.0-rc.42", "stored-502.zip"
        p, assets = self.run_gh_release(tag, [name], {("PUT", name): ["store-502"]})
        key = ("filecat-drafts", tag, name)
        self.assertEqual(p.returncode, 0, p.stdout + p.stderr)
        self.assertEqual((Registry.writes[key], Registry.stores[key], Registry.reads[key]), (1, 1, 2))
        self.assertEqual([a["id"] for a in assets], [Registry.ids[key]])

    def test_gh_release_never_uploads_over_other_stored_bytes(self):
        tag, name = "v1.2.0-rc.43", "timeout-altered.zip"  # the registry stores other bytes and answers 408
        p, _ = self.run_gh_release(tag, [name])
        self.assertNotEqual(p.returncode, 0)
        self.assertIn(f"upload of {name} has no matching stored bytes; inspect the draft before retrying", p.stdout)
        # At once: the existence check and one check after the upload.
        key = ("filecat-drafts", tag, name)
        self.assertEqual((Registry.writes[key], Registry.reads[key]), (1, 2))

    def test_gh_release_gives_up_on_a_file_the_draft_never_holds_or_never_answers_for(self):
        # Bounds: 3 uploads, each followed by a check; 4 tries of a check (FCGH_UPLOAD_RETRY_DELAYS of the test).
        never = ["drop"] * 9
        for tag, name, faults, uploads, reads, message in (
                ("v1.2.0-rc.44", "never-stored.zip", {("PUT", "never-stored.zip"): never}, 3, 1 + 3,
                 "the draft still does not hold never-stored.zip after 3 uploads that got no answer; nothing was overwritten"),
                ("v1.2.0-rc.45", "never-checked.zip", {("PUT", "never-checked.zip"): ["drop"], ("GET", "never-checked.zip"): [None] + never}, 1, 1 + 4,
                 "checking the draft for never-checked.zip after its upload: no answer from the registry in 4 tries; "
                 "nothing was overwritten")):
            with self.subTest(name=name):
                p, _ = self.run_gh_release(tag, [name], faults)
                key = ("filecat-drafts", tag, name)
                self.assertNotEqual(p.returncode, 0)
                self.assertIn(message, p.stdout)
                self.assertEqual((Registry.writes[key], Registry.reads[key]), (uploads, reads))
                self.assertNotIn(key, Registry.files)

    def test_gh_release_asks_again_when_a_check_of_the_draft_gets_no_answer(self):
        # Lost connections and server errors on the checks themselves: before an upload, and after one that got no
        # answer, on the file and on both inventory reads.
        tag, before, after = "v1.2.0-rc.46", "check-before.zip", "check-after.zip"
        faults = {("GET", before): ["drop", 503], ("PUT", after): ["store-drop"], ("GET", after): [None, "drop", 502],
                  ("GET", "packages"): ["drop"], ("GET", "package_files"): [504]}
        p, assets = self.run_gh_release(tag, [before, after], faults, delays="0,0,0,0,0,0")
        self.assertEqual(p.returncode, 0, p.stdout + p.stderr)
        keys = [("filecat-drafts", tag, name) for name in (before, after)]
        self.assertEqual([(Registry.writes[k], Registry.stores[k], Registry.reads[k]) for k in keys], [(1, 1, 3), (1, 1, 1 + 5)])
        self.assertEqual(sorted(a["id"] for a in assets), sorted(Registry.ids[k] for k in keys))
        self.assertEqual({what: script for what, script in Registry.faults.items() if script}, {}, "every fault happened")
        self.assertIn(f"checking the draft for {after} after its upload: try 1 of 6 got no answer", p.stdout)


if __name__ == "__main__":
    unittest.main()
