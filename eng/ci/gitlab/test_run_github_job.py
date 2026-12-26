"""End-to-end test of run_github_job.py with a synthetic workflow (needs git and pwsh on PATH).

python -I -m unittest discover -s eng/ci/gitlab -p "test_*.py"
"""
import json
import os
import shutil
import subprocess
import sys
import tempfile
import unittest

HERE = os.path.dirname(os.path.abspath(__file__))
RUNNER = os.path.join(HERE, "run_github_job.py")
IS_WINDOWS = os.name == "nt"
LABEL = "windows-2025" if IS_WINDOWS else ("macos-26" if sys.platform == "darwin" else "ubuntu-24.04")
SHELL = "pwsh"
PYVER = "%d.%d" % sys.version_info[:2]

WORKFLOW = {
    "test": {
        "file": "unused", "sha256": "", "name": "Test", "on": {"workflow_dispatch": None},
        "env": {"WF_LEVEL": "wf-${{ github.event_name }}"},
        "jobs": {
            "producer": {
                "runs-on": LABEL,
                "outputs": {"x": "${{ steps.s2.outputs.x }}", "after": "${{ steps.s6.outputs.y }}"},
                "steps": [
                    {"uses": "actions/checkout@v9", "with": {"persist-credentials": False}},
                    {"uses": "actions/setup-python@v9", "id": "py", "with": {"python-version": PYVER}},
                    {"shell": SHELL, "run": "\n".join([
                        "python -m pip --version; if ($LASTEXITCODE) { throw 'no pip in the job Python' }",
                        "if ((python -c 'import sys; print(int(sys.prefix != sys.base_prefix))') -ne '1') { throw 'not a job venv' }",
                        "if (-not '${{ steps.py.outputs.python-path }}') { throw 'no python-path output' }",
                        "if (-not $IsWindows -and (bash -c umask) -ne '0022') { throw \"umask $(bash -c umask), not GitHub's 0022\" }"])},
                    {"id": "s2", "shell": SHELL, "run": "\n".join([
                        "\"x=hello\" | Out-File -Append -Encoding utf8 $env:GITHUB_OUTPUT",
                        "\"MYVAR=abc\" | Out-File -Append -Encoding utf8 $env:GITHUB_ENV",
                        "New-Item -ItemType Directory -Force (Join-Path $env:RUNNER_TEMP 'out/sub') | Out-Null",
                        "'payload' | Set-Content -NoNewline (Join-Path $env:RUNNER_TEMP 'out/sub/a.txt')",
                        "'hidden' | Set-Content -NoNewline (Join-Path $env:RUNNER_TEMP 'out/.hidden')",
                        "if ($env:WF_LEVEL -ne 'wf-workflow_dispatch') { throw 'workflow env' }"])},
                    {"id": "s3", "if": "env.MYVAR == 'abc'", "shell": SHELL,
                     "env": {"FOO": "${{ secrets.SECRET_X }}", "GH_TOKEN": "${{ github.token }}"},
                     "run": "\n".join([
                         "if ($env:MYVAR -ne 'abc') { throw 'GITHUB_ENV' }",
                         "if ($env:SECRET_X) { throw 'secret leaked into the environment' }",
                         "if ($env:CI_JOB_TOKEN) { throw 'job token leaked into the environment' }",
                         "if ($env:FOO -ne 'topsecret') { throw 'secret mapping' }",
                         "if ($env:GH_TOKEN -ne 'tok123') { throw 'github.token mapping' }",
                         "if ($env:GITHUB_REF -ne 'refs/heads/main') { throw \"ref $env:GITHUB_REF\" }",
                         "if ($env:GITHUB_ACTIONS) { throw 'GITHUB_ACTIONS on a persistent runner' }"])},
                    {"uses": "actions/upload-artifact@v9", "with": {"name": "art", "path": "${{ runner.temp }}/out", "if-no-files-found": "error"}},
                    {"id": "s5", "shell": SHELL, "continue-on-error": True, "run": "exit 3"},
                    {"id": "s6", "if": "always() && steps.s5.outcome == 'failure' && steps.s5.conclusion == 'success'", "shell": SHELL,
                     "run": "\"y=seen-failure\" | Out-File -Append -Encoding utf8 $env:GITHUB_OUTPUT"},
                    {"id": "s7", "if": "runner.os == 'NotThisOs'", "shell": SHELL, "run": "throw 'must be skipped'"},
                ],
            },
            "consumer": {
                "runs-on": LABEL, "needs": ["producer"],
                "steps": [
                    {"uses": "actions/download-artifact@v9", "with": {"name": "art", "path": "${{ runner.temp }}/in", "digest-mismatch": "error"}},
                    {"shell": SHELL, "env": {"X": "${{ needs.producer.outputs.x }}", "AFTER": "${{ needs.producer.outputs.after }}"},
                     "run": "\n".join([
                         "if ($env:X -ne 'hello') { throw \"needs output: $env:X\" }",
                         "if ($env:AFTER -ne 'seen-failure') { throw \"after: $env:AFTER\" }",
                         "if ((Get-Content -Raw (Join-Path $env:RUNNER_TEMP 'in/sub/a.txt')) -ne 'payload') { throw 'artifact content' }",
                         "if (Test-Path (Join-Path $env:RUNNER_TEMP 'in/.hidden')) { throw 'hidden file uploaded' }"])},
                ],
            },
            "gated": {
                "runs-on": LABEL, "needs": ["producer"], "if": "needs.producer.outputs.x == 'nope'",
                "steps": [{"shell": SHELL, "run": "throw 'must not run'"}],
            },
            "failing": {"runs-on": LABEL, "steps": [{"shell": SHELL, "run": "exit 5"}]},
            # A package job: "installs" a package into the fake dpkg database of test_kept_runner_packages (POSIX test).
            "installer": {"runs-on": LABEL, "steps": [{"shell": "bash", "run": "echo filecat-tui >> \"$FAKE_DPKG_STATE\""}]},
            # A step that records its own process and a child it started, then waits: GitLab cancels it (POSIX test).
            "sleeper": {"runs-on": LABEL, "steps": [{"shell": "bash",
                                                       "run": "sleep 300 & echo \"$$ $! $RUNNER_TEMP\" > \"$SLEEPER_PIDS.tmp\"; mv \"$SLEEPER_PIDS.tmp\" \"$SLEEPER_PIDS\"; wait"}]},
            # A step that leaves two processes running, one of them without the job's mark (POSIX test). They run this
            # Python: macOS shows no one the environment of Apple's own programs, such as /bin/sleep.
            "leaver": {"runs-on": LABEL, "steps": [{"shell": "bash", "run": "\n".join([
                "case \"$RUNNER_TRACKING_ID\" in github_*) ;; *) echo \"no RUNNER_TRACKING_ID\"; exit 1 ;; esac",
                "\"$LEAVER_PYTHON\" -c 'import time; time.sleep(300)' >/dev/null 2>&1 & marked=$!",
                "env -u RUNNER_TRACKING_ID \"$LEAVER_PYTHON\" -c 'import time; time.sleep(300)' >/dev/null 2>&1 & unmarked=$!",
                "echo \"$marked $unmarked\" > \"$LEAVER_PIDS\""])}]},
        },
    }
}


@unittest.skipUnless(shutil.which("pwsh") and shutil.which("git"), "needs pwsh and git")
class EndToEnd(unittest.TestCase):
    def setUp(self):
        self.ws = tempfile.mkdtemp(prefix="fcgh-test-ws-")
        subprocess.run(["git", "init", "-q", self.ws], check=True)
        subprocess.run(["git", "-C", self.ws, "-c", "user.name=t", "-c", "user.email=t@t", "commit", "-q", "--allow-empty", "-m", "x"], check=True)
        subprocess.run(["git", "-C", self.ws, "remote", "add", "origin", "https://gitlab-ci-token:tok123@gitlab.example/p.git"], check=True)
        # What GitLab's runner leaves in a checkout: a credential helper and an included template configuration.
        subprocess.run(["git", "-C", self.ws, "config", "--local", "credential.https://gitlab.example.helper", "store"], check=True)
        subprocess.run(["git", "-C", self.ws, "config", "--local", "include.path", os.path.join(self.ws, "missing.gitconfig")], check=True)
        self.sha = subprocess.run(["git", "-C", self.ws, "rev-parse", "HEAD"], capture_output=True, text=True, check=True).stdout.strip()
        wf = json.loads(json.dumps(WORKFLOW))
        wf["test"]["expansions"] = {j: [{"matrix": {}, "slug": f"test_{j}", "kind": "windows-x64"}] for j in wf["test"]["jobs"]}
        self.wf_path = os.path.join(self.ws, "workflows.json")
        with open(self.wf_path, "w", encoding="utf-8") as f:
            json.dump(wf, f)
        # The jobs' temporary folder: each job releases earlier jobs' folders there, so never the machine's own.
        self.tmp = os.path.realpath(os.path.join(self.ws, "tmp"))
        os.makedirs(self.tmp)

    def tearDown(self):
        shutil.rmtree(self.ws, ignore_errors=True)

    def job_env(self, job):
        # A CI job's own variables must not leak in (FILECAT_DISPOSABLE_RUNNER would set GITHUB_ACTIONS).
        env = {k: v for k, v in os.environ.items() if not k.upper().startswith(("CI_", "FCGH_", "GITHUB_", "GITLAB_", "FILECAT_"))}
        env.update({"CI_PROJECT_DIR": self.ws, "CI_PIPELINE_SOURCE": "web", "CI_COMMIT_BRANCH": "main", "CI_COMMIT_REF_NAME": "main",
                    "CI_COMMIT_SHA": self.sha, "CI_PROJECT_PATH": "o/p", "CI_PIPELINE_ID": "9", "CI_JOB_TOKEN": "tok123",
                    "SECRET_X": "topsecret", "FCGH_WORKFLOW": "test", "FCGH_JOB": job, "FCGH_MATRIX": "{}",
                    "FCGH_SLUG": f"test_{job}", "FCGH_RUNS_ON": LABEL, "FILECAT_GITLAB_RUNNERS": "windows-x64",
                    "TMPDIR": self.tmp, "TMP": self.tmp, "TEMP": self.tmp})
        return env

    def run_job(self, job, extra=None):
        env = self.job_env(job)
        env.update(extra or {})
        p = subprocess.run([sys.executable, RUNNER, "--workflows", self.wf_path], env=env, capture_output=True, text=True)
        return p, os.path.join(self.ws, ".gitlab-ci-artifacts", f"test_{job}", "outputs.env")

    @staticmethod
    def dotenv(path):
        with open(path, encoding="utf-8") as f:
            return dict(line.split("=", 1) for line in f.read().splitlines() if "=" in line)

    def test_jobs(self):
        p, out = self.run_job("producer")
        self.assertEqual(p.returncode, 0, p.stdout + p.stderr)
        self.assertIn("removed the job token from the origin URL", p.stdout)
        url = subprocess.run(["git", "-C", self.ws, "remote", "get-url", "origin"], capture_output=True, text=True).stdout.strip()
        self.assertNotIn("tok123", url)
        left = subprocess.run(["git", "-C", self.ws, "config", "--local", "--name-only", "--list"], capture_output=True, text=True).stdout
        self.assertNotRegex(left, r"(?im)^(credential\.|include\.)", "persisted credential/include keys left behind")
        self.assertIn("-- skipped: Run throw 'must be skipped'", p.stdout)
        self.assertNotIn("ERROR: Run throw 'must be skipped'", p.stdout)
        dot = self.dotenv(out)
        self.assertEqual(dot["FCGH_RESULT__test_producer"], "success")
        p2, _ = self.run_job("consumer", dot)
        self.assertEqual(p2.returncode, 0, p2.stdout + p2.stderr)
        p3, out3 = self.run_job("gated", dot)
        self.assertEqual(p3.returncode, 0, p3.stdout + p3.stderr)
        self.assertEqual(self.dotenv(out3)["FCGH_RESULT__test_gated"], "skipped")
        p4, out4 = self.run_job("failing")
        self.assertEqual(p4.returncode, 1)
        self.assertEqual(self.dotenv(out4)["FCGH_RESULT__test_failing"], "failure")
        # a dependent of a skipped job is skipped too (GitHub semantics)
        p5, out5 = self.run_job("consumer", {"FCGH_RESULT__test_producer": "skipped"})
        self.assertEqual(p5.returncode, 0, p5.stdout + p5.stderr)
        self.assertEqual(self.dotenv(out5)["FCGH_RESULT__test_consumer"], "skipped")

    def test_reset_user_state(self):
        # Only temporary folders: the profile variables point into the test workspace, never at a real profile.
        home = os.path.join(self.ws, "home")
        fake = {"HOME": home, "USERPROFILE": home, "APPDATA": os.path.join(home, "AppData", "Roaming"),
                "LOCALAPPDATA": os.path.join(home, "AppData", "Local"), "XDG_CONFIG_HOME": os.path.join(home, ".config"),
                "XDG_DATA_HOME": os.path.join(home, ".local", "share")}
        if IS_WINDOWS:
            roots = [os.path.join(fake["APPDATA"], "FileCat"), os.path.join(fake["LOCALAPPDATA"], "FileCat")]
        elif sys.platform == "darwin":
            roots = [os.path.join(home, "Library", "Application Support", "FileCat")]
        else:
            roots = [os.path.join(fake["XDG_CONFIG_HOME"], "FileCat"), os.path.join(fake["XDG_DATA_HOME"], "FileCat")]
        keep = os.path.join(home, "unrelated.txt")
        for r in roots:
            os.makedirs(os.path.join(r, "profiles", "x"))
            with open(os.path.join(r, "profiles", "x", "instance.lock"), "w") as f:
                f.write("held")
        os.makedirs(home, exist_ok=True)
        with open(keep, "w") as f:
            f.write("keep")
        p, _ = self.run_job("failing", dict(fake))   # without the opt-in nothing is removed
        self.assertTrue(all(os.path.isdir(r) for r in roots), p.stdout)
        p, _ = self.run_job("failing", dict(fake, FILECAT_RESET_USER_STATE="1"))
        self.assertFalse(any(os.path.exists(r) for r in roots), p.stdout)
        self.assertTrue(os.path.isfile(keep))
        self.assertIn("reset FileCat user state", p.stdout)

    def test_abandoned_job_temp_folders_are_released(self):
        # Folders of jobs that ended without their cleanup go at the next job's start; a running job's folder stays.
        def folder(name, owner=False):
            path = os.path.join(self.tmp, name)
            os.makedirs(os.path.join(path, "sub"))
            with open(os.path.join(path, "sub", "data.bin"), "wb") as f:
                f.write(b"x" * 100)
            if owner:
                open(os.path.join(path, ".fcgh-owner"), "w").close()
            return path
        no_owner, released_owner, unrelated = folder("fcgh-runner-temp-old1"), folder("fcgh-runner-temp-old2", True), folder("unrelated")
        live = folder("fcgh-runner-temp-live")
        held = open(os.path.join(live, ".fcgh-owner"), "w")
        try:
            if not IS_WINDOWS:
                import fcntl
                fcntl.flock(held, fcntl.LOCK_EX)
            p, _ = self.run_job("failing")
            self.assertEqual(p.returncode, 1, p.stdout + p.stderr)
            self.assertFalse(os.path.exists(no_owner), p.stdout)
            self.assertFalse(os.path.exists(released_owner), p.stdout)
            self.assertTrue(os.path.isfile(os.path.join(live, "sub", "data.bin")), p.stdout)
            self.assertTrue(os.path.isdir(unrelated))
            self.assertIn("releasing the temp folder of an earlier job that ended without its cleanup", p.stdout)
            self.assertEqual(sorted(n for n in os.listdir(self.tmp) if n.startswith("fcgh-runner-temp-")), ["fcgh-runner-temp-live"],
                             "the job's own RUNNER_TEMP was left behind")
            p, _ = self.run_job("failing", {"FCGH_KEEP_TEMP": "1"})   # kept folders stay, and nothing is released
            kept = sorted(n for n in os.listdir(self.tmp) if n.startswith("fcgh-runner-temp-"))
            self.assertEqual(len(kept), 2, p.stdout)
        finally:
            held.close()

    @unittest.skipIf(IS_WINDOWS, ".NET leaves nothing in a Windows machine's temporary folder")
    def test_what_ended_dotnet_processes_left_is_removed(self):
        # A socket's path may have only about a hundred characters, so each is made by its name from within the folder.
        make = ("import os, socket, sys\n"
                "for name in sys.argv[1:]:\n"
                "    socket.socket(socket.AF_UNIX).bind(name) if name.endswith('socket') else os.mkfifo(name)\n")

        def files(pid):
            return [f"dotnet-diagnostic-{pid}-8041-socket", f"clr-debug-pipe-{pid}-8041-in", f"clr-debug-pipe-{pid}-8041-out"]
        ended = subprocess.Popen([sys.executable, "-c", "pass"])
        ended.wait()
        left, live = files(ended.pid), files(os.getpid())
        others = [f"dotnet-diagnostic-{ended.pid}-socket", f"my-dotnet-diagnostic-{ended.pid}-8041-socket"]
        subprocess.run([sys.executable, "-c", make] + left + live + others, cwd=self.tmp, check=True)
        text = f"clr-debug-pipe-{ended.pid}-9-in"   # a file of that name is no pipe: somebody else's
        with open(os.path.join(self.tmp, text), "w") as f:
            f.write("keep")
        keep = sorted(live + others + [text])
        p, _ = self.run_job("failing", {"FCGH_KEEP_TEMP": "1"})   # everything stays for inspection
        self.assertTrue(set(left + keep) <= set(os.listdir(self.tmp)), p.stdout)
        p, _ = self.run_job("failing")
        self.assertEqual(sorted(n for n in os.listdir(self.tmp) if "dotnet-diagnostic" in n or "clr-debug-pipe" in n), keep, p.stdout)
        self.assertIn("removed 3 sockets and pipes that ended .NET processes left in " + self.tmp, p.stdout)

    @unittest.skipIf(IS_WINDOWS, "dpkg packages are a Linux runner's")
    def test_kept_runner_packages_are_purged(self):
        # On a kept runner marked disposable, FileCat's packages go when a job starts (an earlier job's) and when it ends
        # (its own); a runner not marked disposable keeps them.
        bin_dir, state, calls = os.path.join(self.ws, "fakebin"), os.path.join(self.ws, "dpkg-state"), os.path.join(self.ws, "sudo-calls")
        os.makedirs(bin_dir)
        scripts = {
            "dpkg-query": "#!/bin/sh\n# dpkg-query -W -f=FORMAT NAME...: each name with dpkg's status, from the fake database\nshift 2\n"
                          "for n in \"$@\"; do if grep -qx \"$n\" \"$FAKE_DPKG_STATE\"; then printf '%s\\tii \\n' \"$n\"; "
                          "else printf '%s\\tun \\n' \"$n\"; fi; done\n",
            "sudo": "#!/bin/sh\n# sudo -n COMMAND...: records it; apt-get purge drops its packages from the fake database\n"
                    "[ \"$1\" = -n ] || exit 1\nshift\necho \"$*\" >> \"$FAKE_SUDO_CALLS\"\n"
                    "if [ \"$1\" = apt-get ] && [ \"$2\" = purge ]; then for a in \"$@\"; do "
                    "grep -vx -- \"$a\" \"$FAKE_DPKG_STATE\" > \"$FAKE_DPKG_STATE.new\"; mv \"$FAKE_DPKG_STATE.new\" \"$FAKE_DPKG_STATE\"; done; fi\n",
        }
        for name, text in scripts.items():
            path = os.path.join(bin_dir, name)
            with open(path, "w", encoding="utf-8", newline="\n") as f:
                f.write(text)
            os.chmod(path, 0o755)
        extra = {"PATH": bin_dir + os.pathsep + os.environ["PATH"], "FAKE_DPKG_STATE": state, "FAKE_SUDO_CALLS": calls}
        for disposable in (False, True):
            with open(state, "w", encoding="utf-8") as f:
                f.write("filecat\nunrelated-package\n")
            p, _ = self.run_job("installer", dict(extra, FILECAT_DISPOSABLE_RUNNER="true") if disposable else extra)
            self.assertEqual(p.returncode, 0, p.stdout + p.stderr)
            if not disposable:
                self.assertFalse(os.path.exists(calls), "a runner not marked disposable purged packages")
        self.assertEqual(p.returncode, 0, p.stdout + p.stderr)
        with open(calls, encoding="utf-8") as f:
            purges = [line.split() for line in f.read().splitlines()]
        self.assertEqual([c[-1] for c in purges], ["filecat", "filecat-tui"], p.stdout)
        self.assertTrue(all(c[:2] == ["apt-get", "purge"] and c.count("filecat") + c.count("filecat-tui") == 1 for c in purges), purges)
        self.assertIn("(left by an earlier job)", p.stdout)
        self.assertIn("(installed by this job)", p.stdout)
        with open(state, encoding="utf-8") as f:
            self.assertEqual(f.read().split(), ["unrelated-package"])

    @unittest.skipIf(IS_WINDOWS, "GitLab ends a Windows job's process tree itself")
    def test_cancel_ends_the_running_step(self):
        # GitLab cancels a job by signalling the job's process group. The step runs in its own session, so the interpreter
        # must end it: before, a canceled job's test run kept running for hours.
        import signal
        import time
        pids = os.path.join(self.ws, "sleeper.pids")
        env = dict(self.job_env("sleeper"), SLEEPER_PIDS=pids)
        job = subprocess.Popen([sys.executable, RUNNER, "--workflows", self.wf_path], env=env,
                               stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True)
        try:
            deadline = time.monotonic() + 60
            while not os.path.exists(pids) and time.monotonic() < deadline and job.poll() is None:
                time.sleep(0.1)
            self.assertTrue(os.path.exists(pids), "the step never started")
            with open(pids, encoding="utf-8") as f:
                shell, child, runner_temp = f.read().split(maxsplit=2)
            step = [int(shell), int(child)]
            self.assertTrue(os.path.isdir(runner_temp.strip()))
            job.send_signal(signal.SIGTERM)
            out, _ = job.communicate(timeout=30)
            self.assertEqual(job.returncode, -signal.SIGTERM, out)
            self.assertIn("ending the running step's process group", out)
            deadline = time.monotonic() + 10
            alive = step
            while alive and time.monotonic() < deadline:
                alive = [pid for pid in step if self.running(pid)]
                time.sleep(0.1)
            self.assertEqual(alive, [], "the canceled step's processes outlived the job")
            self.assertFalse(os.path.exists(runner_temp.strip()), "the canceled job's RUNNER_TEMP was left behind")
        finally:
            if job.poll() is None:
                job.kill()
                job.communicate()

    @unittest.skipIf(IS_WINDOWS, "GitLab Runner ends a Windows job's processes itself")
    def test_job_end_ends_the_processes_the_job_left_running(self):
        # As GitHub's runner does when a job ends: what still carries the job's RUNNER_TRACKING_ID ends with the job (on a
        # kept runner, MSBuild's build nodes and the compiler server lived on into later jobs); a process whose step
        # cleared that mark outlives it, as on GitHub.
        import signal
        import time
        sys.path.insert(0, HERE)
        import run_github_job as rgj
        probe = subprocess.Popen([sys.executable, "-c", "import time; time.sleep(60)"], env=dict(os.environ, FCGH_PROBE_MARK="x1"))
        try:
            if not any(pid == probe.pid for pid, _ in rgj.processes_with_environment("FCGH_PROBE_MARK=x1")):
                self.skipTest(f"the environment of {sys.executable} cannot be read here (macOS hides Apple programs')")
        finally:
            probe.kill()
            probe.wait()
        pids = os.path.join(self.ws, "leaver.pids")
        p, _ = self.run_job("leaver", {"LEAVER_PIDS": pids, "LEAVER_PYTHON": sys.executable})
        self.assertEqual(p.returncode, 0, p.stdout + p.stderr)
        with open(pids, encoding="utf-8") as f:
            marked, unmarked = (int(pid) for pid in f.read().split())
        try:
            deadline = time.monotonic() + 10
            while self.running(marked) and time.monotonic() < deadline:
                time.sleep(0.1)
            self.assertFalse(self.running(marked), "a process the job left running outlived it: " + p.stdout)
            self.assertRegex(p.stdout, rf"ended 1 process this job left running: \S+ \({marked}\)")
            self.assertTrue(self.running(unmarked), "a process whose step cleared RUNNER_TRACKING_ID was ended: " + p.stdout)
        finally:
            for pid in (marked, unmarked):
                try:
                    os.kill(pid, signal.SIGKILL)
                except ProcessLookupError:
                    pass

    @staticmethod
    def running(pid):
        try:
            os.kill(pid, 0)
        except ProcessLookupError:
            return False
        # A killed child of a step that has not been reaped yet is a zombie: it no longer runs.
        state = subprocess.run(["ps", "-o", "stat=", "-p", str(pid)], capture_output=True, text=True).stdout.strip()
        return bool(state) and not state.startswith("Z")


@unittest.skipUnless(IS_WINDOWS, "per-user uninstall entries are Windows registry keys")
class WindowsUninstallEntries(unittest.TestCase):
    def test_entries_of_programs_in_released_job_temp_folders_are_forgotten(self):
        # The installer build installs Inno Setup per user into RUNNER_TEMP; its uninstall entry outlives the folder, and
        # the next acquisition refuses to share it. A test key stands in for HKCU's Uninstall key.
        import uuid
        import winreg
        sys.path.insert(0, HERE)
        import run_github_job as rgj
        base = os.path.realpath(tempfile.mkdtemp(prefix="fcgh-test-temp-"))
        test_key = r"Software\FileCatGitLabTests" + "\\" + uuid.uuid4().hex
        saved, rgj.WINDOWS_UNINSTALL_KEY = rgj.WINDOWS_UNINSTALL_KEY, test_key
        live = os.path.join(base, "fcgh-runner-temp-live")
        os.makedirs(live)
        held = rgj.claim_job_temp(live)
        try:
            entries = {
                "Inno Setup 6_is1": os.path.join(base, "fcgh-runner-temp-gone", "FileCat-Inno-1", "compiler") + "\\",
                "Live tool": os.path.join(live, "tool") + "\\",
                "Elsewhere": os.path.join(base, "not-a-job-folder", "tool"),
                "No location": None,
            }
            for name, where in entries.items():
                with winreg.CreateKey(winreg.HKEY_CURRENT_USER, test_key + "\\" + name) as key:
                    winreg.SetValueEx(key, "DisplayName", 0, winreg.REG_SZ, name)
                    if where:
                        winreg.SetValueEx(key, "InstallLocation", 0, winreg.REG_SZ, where)
            rgj.release_abandoned_job_temps(base)
            with winreg.OpenKey(winreg.HKEY_CURRENT_USER, test_key) as parent:
                left = sorted(winreg.EnumKey(parent, i) for i in range(winreg.QueryInfoKey(parent)[0]))
            self.assertEqual(left, ["Elsewhere", "Live tool", "No location"])
            self.assertTrue(os.path.isdir(live))
            # At the job's own end, its own folder's entries go too.
            held.close()
            rgj.release_job_temp(live)
            with winreg.OpenKey(winreg.HKEY_CURRENT_USER, test_key) as parent:
                left = sorted(winreg.EnumKey(parent, i) for i in range(winreg.QueryInfoKey(parent)[0]))
            self.assertEqual(left, ["Elsewhere", "No location"])
            self.assertFalse(os.path.exists(live))
        finally:
            held.close()
            rgj.WINDOWS_UNINSTALL_KEY = saved
            for name in list(entries):
                try:
                    winreg.DeleteKey(winreg.HKEY_CURRENT_USER, test_key + "\\" + name)
                except OSError:
                    pass
            for key in (test_key, r"Software\FileCatGitLabTests"):
                try:
                    winreg.DeleteKey(winreg.HKEY_CURRENT_USER, key)
                except OSError:
                    pass
            shutil.rmtree(base, ignore_errors=True)


if __name__ == "__main__":
    unittest.main()
