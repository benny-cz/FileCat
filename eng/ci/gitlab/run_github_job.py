"""Run one job of FileCat's GitHub workflows on a GitLab runner (standard library only, Python 3.8+).

The generated .gitlab-ci.yml calls this once per GitLab job. It reads the job from eng/ci/gitlab/workflows.json (the
generated copy of the GitHub workflow, checked against the workflow file's SHA-256) and runs its steps the way a
GitHub runner does:
  * contexts github, runner, env, vars, secrets, inputs, matrix, strategy, needs, steps and job, built from GitLab's
    predefined variables; GitHub's default environment variables for scripts (GITHUB_REF, GITHUB_SHA, RUNNER_TEMP, ...)
  * `run` steps with GitHub's shell commands; step outputs (GITHUB_OUTPUT), GITHUB_ENV, GITHUB_PATH; `if`,
    `continue-on-error`, `timeout-minutes`; the job's `if` (with skip propagation through `needs`) and `outputs`
  * the actions FileCat uses: checkout, setup-dotnet, setup-python, upload-artifact, download-artifact, and
    softprops/action-gh-release, which becomes a private draft in the project's generic package registry
Security: names used as `secrets.*` and GitLab's job token are removed from the steps' environment; a step gets them
only through its own `env:` mapping, as on GitHub (`secrets.GITHUB_TOKEN` / `github.token` map to CI_JOB_TOKEN).
GITHUB_ACTIONS=true is set only on runners that declare FILECAT_DISPOSABLE_RUNNER=true, because FileCat's scripts
treat it as "a throwaway CI machine" (installer round trips, destructive device tests).

Environment (set by .gitlab-ci.yml): FCGH_WORKFLOW, FCGH_JOB, FCGH_MATRIX, FCGH_SLUG, FCGH_RUNS_ON, FCGH_RUNNER_KIND.
Options: --dry-run (print the plan, run nothing), --workflows <json> (another workflows.json, for tests).
"""
import base64
import fnmatch
import glob
import hashlib
import http.client
import json
import os
import platform
import re
import shutil
import stat
import subprocess
import sys
import tempfile
import time
import urllib.error
import urllib.parse
import urllib.request
import uuid

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.normpath(os.path.join(HERE, "..", "..", ".."))
sys.path.insert(0, HERE)
import ghexpr  # noqa: E402

IS_WINDOWS = os.name == "nt"
STRIP_ALWAYS = ("CI_JOB_TOKEN", "CI_BUILD_TOKEN", "CI_JOB_JWT", "CI_JOB_JWT_V1", "CI_JOB_JWT_V2", "CI_REGISTRY_PASSWORD",
                "CI_DEPENDENCY_PROXY_PASSWORD", "CI_DEPLOY_PASSWORD", "CI_REPOSITORY_URL")
DRAFT_PACKAGE = "filecat-drafts"
# An upload to the draft that gets no answer may still have been stored, and a stored file is never uploaded again. So
# the draft is checked first, patiently: a network loss between a runner and GitLab can last minutes (95 s once, in a
# candidate's signing job). The checks wait these seconds before each try, about four minutes in all; tests set
# FCGH_UPLOAD_RETRY_DELAYS to zeros. Only while the draft does not hold the file is it uploaded again, up to
# UPLOAD_ATTEMPTS uploads in all.
UPLOAD_RETRY_DELAYS = "5,10,20,40,60,60,60"
UPLOAD_ATTEMPTS = 3
# How a request fails when its connection fails or breaks off: what the registry did with it is unknown.
CONNECTION_ERRORS = (OSError, EOFError, http.client.HTTPException)


class StepFailed(Exception):
    pass


class TryLater(Exception):
    """A registry answer that tells nothing about the draft (no connection, 408, 5xx): ask again after a wait."""


def log(msg):
    print(msg, flush=True)


def section(name, title, start=True):
    ts = int(time.time())
    if start:
        print(f"\x1b[0Ksection_start:{ts}:{name}[collapsed=false]\r\x1b[0K\x1b[36;1m{title}\x1b[0m", flush=True)
    else:
        print(f"\x1b[0Ksection_end:{ts}:{name}\r\x1b[0K", flush=True)


def env_key(s):
    return re.sub(r"[^A-Za-z0-9_]", "_", s)


def b64e(s):
    return "b64:" + base64.urlsafe_b64encode(s.encode("utf-8")).decode("ascii").rstrip("=")


def b64d(s):
    if not s.startswith("b64:"):
        return s
    s = s[4:]
    return base64.urlsafe_b64decode(s + "=" * (-len(s) % 4)).decode("utf-8")


def sha256_file(p):
    h = hashlib.sha256()
    with open(p, "rb") as f:
        for b in iter(lambda: f.read(1 << 20), b""):
            h.update(b)
    return h.hexdigest()


def glob_to_rx(pattern):
    out, i = "", 0
    while i < len(pattern):
        if pattern.startswith("**/", i):
            out += "(?:.*/)?"
            i += 3
        elif pattern.startswith("**", i):
            out += ".*"
            i += 2
        elif pattern[i] == "*":
            out += "[^/]*"
            i += 1
        elif pattern[i] == "?":
            out += "[^/]"
            i += 1
        else:
            out += re.escape(pattern[i])
            i += 1
    return re.compile("^" + out + "$")


# ---------------------------------------------------------------------------------------------------- job temp folders
# GitHub discards its runner after each job; these runners keep their machine. What a job attaches from its RUNNER_TEMP
# outlives the folder: a Windows job's FAT test disk (fc-fat.vhdx) stays attached, holding a drive letter and its file;
# a per-user Inno Setup installation keeps its uninstall entry, and the next acquisition refuses to share it; a failed
# Linux or macOS step leaves its loop device or disk image attached. The interpreter releases these when a job ends,
# and at the next job's start for jobs that could not: GitLab ends a canceled Windows job with its process tree, and a
# killed POSIX job runs no cleanup. A live job's folder holds an open (on POSIX, locked) owner file.
TEMP_PREFIX = "fcgh-runner-temp-"
OWNER_FILE = ".fcgh-owner"
WINDOWS_UNINSTALL_KEY = r"Software\Microsoft\Windows\CurrentVersion\Uninstall"
DISK_IMAGE_SUFFIXES = (".vhd", ".vhdx", ".avhdx", ".iso")


def inside(path, root):
    """True when path is root or lies below it, by name (case-insensitively on Windows)."""
    p = os.path.normcase(os.path.abspath(path))
    r = os.path.normcase(os.path.abspath(root))
    return p == r or p.startswith(r.rstrip(os.sep) + os.sep)


def job_temp_of(path, base):
    """The job temp folder below base (normcase form) that path lies in, or None."""
    p = os.path.normcase(os.path.abspath(path))
    b = os.path.normcase(os.path.abspath(base)).rstrip(os.sep) + os.sep
    if not p.startswith(b):
        return None
    first = p[len(b):].split(os.sep, 1)[0]
    return b + first if first.startswith(TEMP_PREFIX) else None


def claim_job_temp(root):
    """Mark root as a live job's folder for as long as the returned file stays open."""
    f = open(os.path.join(root, OWNER_FILE), "w")
    if not IS_WINDOWS:
        import fcntl
        fcntl.flock(f, fcntl.LOCK_EX)
    return f


def abandoned(root):
    """True when root is this user's job temp folder and no live interpreter holds its owner file."""
    owner = os.path.join(root, OWNER_FILE)
    if IS_WINDOWS:
        try:
            os.remove(owner)  # an open file cannot be deleted: its job still runs
        except FileNotFoundError:
            return True
        except OSError:
            return False
        return True
    try:
        if os.stat(root).st_uid != os.geteuid():
            return False
        f = open(owner)
    except FileNotFoundError:
        return True
    except OSError:
        return False
    import fcntl
    with f:
        try:
            fcntl.flock(f, fcntl.LOCK_EX | fcntl.LOCK_NB)
        except OSError:
            return False
    return True


def remove_tree(root):
    shutil.rmtree(root, ignore_errors=True)
    if os.path.lexists(root):
        log(f"WARNING: could not fully remove the runner temp folder {root} (in use?)")


def detach_windows_images(folders):
    """Detach the attached virtual disks whose image files lie in folders (an attached image cannot be deleted)."""
    images = [os.path.join(d, n) for folder in folders for d, _, names in os.walk(folder)
              for n in names if n.lower().endswith(DISK_IMAGE_SUFFIXES)]
    if not images:
        return
    script = ("foreach ($path in $env:FCGH_DISK_IMAGES.Split([char]10)) { try {"
              " if ((Get-DiskImage -ImagePath $path -ErrorAction Stop).Attached) {"
              " Dismount-DiskImage -ImagePath $path -ErrorAction Stop | Out-Null; 'detached the virtual disk ' + $path } }"
              " catch { 'WARNING: could not detach the virtual disk ' + $path + ': ' + $_.Exception.Message } }")
    shell = os.path.join(os.environ.get("SystemRoot", r"C:\Windows"), "System32", "WindowsPowerShell", "v1.0", "powershell.exe")
    r = subprocess.run([shell, "-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-EncodedCommand",
                        base64.b64encode(script.encode("utf-16-le")).decode("ascii")],
                       env=dict(os.environ, FCGH_DISK_IMAGES="\n".join(images)), capture_output=True, text=True, timeout=600)
    for line in r.stdout.splitlines():
        if line.strip():
            log(line.strip())
    if r.returncode != 0:
        log(f"WARNING: detaching virtual disks failed ({r.returncode}): {r.stderr.strip()[-500:]}")


def forget_windows_installations(belongs):
    """Delete the per-user uninstall entries of programs installed where belongs(path) holds (Inno Setup, which the
    installer build acquires into RUNNER_TEMP): the folder they name is gone with its job."""
    import winreg
    try:
        parent = winreg.OpenKey(winreg.HKEY_CURRENT_USER, WINDOWS_UNINSTALL_KEY, 0, winreg.KEY_READ | winreg.KEY_WRITE)
    except FileNotFoundError:
        return
    with parent:
        names = []
        while True:
            try:
                names.append(winreg.EnumKey(parent, len(names)))
            except OSError:
                break
        for name in names:
            try:
                with winreg.OpenKey(parent, name) as entry:
                    where, kind = winreg.QueryValueEx(entry, "InstallLocation")
            except OSError:
                continue
            if kind == winreg.REG_EXPAND_SZ:
                where = os.path.expandvars(where)
            elif kind != winreg.REG_SZ:
                continue
            if where and belongs(where):
                try:
                    winreg.DeleteKey(parent, name)
                    log(f"removed the per-user uninstall entry {name!r} of a program installed in {where}")
                except OSError as ex:
                    log(f"WARNING: could not remove the per-user uninstall entry {name!r}: {ex}")


def detach_macos_images(belongs):
    """Detach the disk images attached from paths where belongs(path) holds."""
    import plistlib
    r = subprocess.run(["hdiutil", "info", "-plist"], capture_output=True, timeout=120)
    if r.returncode != 0 or not r.stdout.strip():
        return
    for image in plistlib.loads(r.stdout).get("images", []):
        path = image.get("image-path") or ""
        if not path or not belongs(os.path.realpath(path)):
            continue
        devices = sorted((e["dev-entry"] for e in image.get("system-entities", []) if e.get("dev-entry")), key=len)
        if devices:
            d = subprocess.run(["hdiutil", "detach", devices[0], "-force"], capture_output=True, text=True, timeout=300)
            log(f"detached the disk image {path} ({devices[0]})" if d.returncode == 0 else
                f"WARNING: could not detach the disk image {path} ({devices[0]}): {(d.stderr or d.stdout).strip()}")


def linux_mount_points(device):
    """Where device is mounted, the most recent mount first."""
    points = []
    with open("/proc/self/mountinfo", encoding="utf-8", errors="surrogateescape") as f:
        for line in f:
            left, _, right = line.partition(" - ")
            fields, tail = left.split(), right.split()
            if len(fields) >= 5 and len(tail) >= 2 and tail[1] == device:
                points.append(re.sub(r"\\([0-7]{3})", lambda m: chr(int(m.group(1), 8)), fields[4]))
    return points[::-1]


def detach_linux_loop_devices(belongs):
    """Unmount and detach the loop devices backed by files where belongs(path) holds (with sudo, as the steps made them)."""
    for backing in sorted(glob.glob("/sys/block/loop*/loop/backing_file")):
        try:
            with open(backing, encoding="utf-8", errors="surrogateescape") as f:
                path = f.read().rstrip("\n")
        except OSError:
            continue
        if path.endswith(" (deleted)"):
            path = path[:-len(" (deleted)")]
        if not path or not belongs(path):
            continue
        device = "/dev/" + backing.split("/")[3]
        points = linux_mount_points(device)
        for point in points:
            linux_sudo(["umount", point], path)
        for _ in range(10 if points else 0):  # `mount -o loop` devices detach themselves after their last unmount
            if not os.path.exists(backing):
                break
            time.sleep(0.1)
        if os.path.exists(backing):
            linux_sudo(["losetup", "-d", device], path)


def linux_sudo(command, path):
    r = subprocess.run(["sudo", "-n"] + command, capture_output=True, text=True, timeout=300)
    log(f"{' '.join(command)} ({path})" if r.returncode == 0 else
        f"WARNING: {' '.join(command)} ({path}) failed: {(r.stderr or r.stdout).strip()}")


def present_packages(names):
    """The ones of these Debian packages that dpkg has in any state but not-installed (none without dpkg-query)."""
    if not names or shutil.which("dpkg-query") is None:
        return []
    # dpkg-query exits 1 when it has never heard of a name, and still lists the others.
    r = subprocess.run(["dpkg-query", "-W", "-f=${Package}\t${db:Status-Abbrev}\n"] + list(names),
                       capture_output=True, text=True, timeout=60)
    found = set()
    for line in r.stdout.splitlines():
        name, _, status = line.partition("\t")
        if name in names and len(status) >= 2 and status[1] != "n":
            found.add(name)
    return sorted(found)


def purge_packages(names, why):
    """Purge these Debian packages with sudo -n; a failure is a warning, never the job's result."""
    try:
        present = present_packages(names)
        if present:
            linux_sudo(["apt-get", "purge", "-y", "-qq", "-o", "DPkg::Lock::Timeout=120"] + present, why)
    except Exception as ex:
        log(f"WARNING: purging {', '.join(names)} ({why}): {ex}")


def processes_with_environment(entry):
    """This user's other processes whose environment, as they started, holds entry ("NAME=value"): (pid, name) pairs.
    Linux reads /proc, macOS asks ps; a process whose environment cannot be read (another user's) is not listed."""
    me, found = os.getpid(), []
    if sys.platform == "darwin":
        r = subprocess.run(["ps", "-E", "-ww", "-o", "pid=", "-o", "command=", "-U", str(os.getuid())],
                           capture_output=True, text=True, errors="replace", timeout=60)
        for line in r.stdout.splitlines():
            pid, _, rest = line.strip().partition(" ")
            words = rest.split()
            if pid.isdigit() and int(pid) != me and entry in words:
                found.append((int(pid), os.path.basename(words[0])))
        return found
    wanted = entry.encode()
    for name in os.listdir("/proc"):
        if not name.isdigit() or int(name) == me:
            continue
        try:
            with open(f"/proc/{name}/environ", "rb") as f:
                if wanted not in f.read().split(b"\0"):
                    continue
            with open(f"/proc/{name}/comm", encoding="utf-8", errors="replace") as f:
                found.append((int(name), f.read().strip()))
        except OSError:
            continue  # ended meanwhile, or not ours
    return found


def release_attachments(belongs):
    """Undo what jobs attached from paths where belongs(path) holds; never fails the job."""
    try:
        if IS_WINDOWS:
            forget_windows_installations(belongs)
        elif sys.platform == "darwin":
            detach_macos_images(belongs)
        else:
            detach_linux_loop_devices(belongs)
    except Exception as ex:
        log(f"WARNING: releasing what a job attached from its temp folder: {ex}")


def release_job_temp(root):
    """At a job's end: release what it attached from its temp folder root, then delete the folder."""
    if IS_WINDOWS:
        try:
            detach_windows_images([root])
        except Exception as ex:
            log(f"WARNING: detaching virtual disks under {root}: {ex}")
    release_attachments(lambda path: inside(path, root))
    remove_tree(root)


def release_abandoned_job_temps(base, current=None):
    """At a job's start: release what earlier jobs attached from their temp folders below base, if no live job holds
    them (a resource whose folder is already gone counts too), and delete those folders."""
    base = os.path.realpath(base)
    try:
        folders = [os.path.realpath(e.path) for e in os.scandir(base)
                   if e.name.startswith(TEMP_PREFIX) and e.is_dir(follow_symlinks=False)]
    except OSError:
        return
    live = {os.path.normcase(f) for f in folders if (current is not None and os.path.normcase(f) == os.path.normcase(current))
            or not abandoned(f)}
    stale = [f for f in folders if os.path.normcase(f) not in live]
    for folder in stale:
        log(f"releasing the temp folder of an earlier job that ended without its cleanup: {folder}")
    if IS_WINDOWS and stale:
        try:
            detach_windows_images(stale)
        except Exception as ex:
            log(f"WARNING: detaching virtual disks of earlier jobs: {ex}")

    def belongs(path):
        folder = job_temp_of(path, base)
        return folder is not None and folder not in live

    release_attachments(belongs)
    for folder in stale:
        remove_tree(folder)


# On Linux and macOS each .NET process has a diagnostics socket and two debugger pipes in the temporary folder, named by its
# process ID, and deletes them when it ends by itself. The tests end many processes by force, which leaves theirs: on the
# Mac runner 37,000 had piled up by December 2026, and listing that folder over SFTP, which a test did, took 19 s each time.
DOTNET_LEFTOVER = re.compile(r"(?:dotnet-diagnostic|clr-debug-pipe)-([0-9]{1,9})-[0-9]+-(?:socket|in|out)")


def process_exists(pid):
    try:
        os.kill(pid, 0)
    except ProcessLookupError:
        return False
    except OSError:
        pass  # another user's process has this ID now
    return True


def remove_dotnet_leftovers(folder):
    """At a job's start: delete the sockets and pipes in folder that this user's ended .NET processes left behind."""
    if IS_WINDOWS:
        return
    removed = 0
    try:
        named = [(e.path, DOTNET_LEFTOVER.fullmatch(e.name)) for e in os.scandir(folder)]
    except OSError as ex:
        log(f"WARNING: looking for what ended .NET processes left in {folder}: {ex}")
        return
    for path, match in named:
        if match is None or process_exists(int(match.group(1))):
            continue
        try:
            found = os.lstat(path)
            if found.st_uid == os.geteuid() and (stat.S_ISSOCK(found.st_mode) or stat.S_ISFIFO(found.st_mode)):
                os.unlink(path)
                removed += 1
        except FileNotFoundError:
            pass  # its process deleted it as it ended
        except OSError as ex:
            log(f"WARNING: could not delete {path}: {ex}")
    if removed:
        log(f"removed {removed} sockets and pipes that ended .NET processes left in {folder}")


class Job:
    def __init__(self, args):
        self.dry = "--dry-run" in args
        wf_json = args[args.index("--workflows") + 1] if "--workflows" in args else os.path.join(HERE, "workflows.json")
        self.workflows = json.load(open(wf_json, encoding="utf-8"))
        self.config = json.load(open(os.path.join(HERE, "config.json"), encoding="utf-8"))
        self.wid = os.environ["FCGH_WORKFLOW"]
        self.jid = os.environ["FCGH_JOB"]
        self.matrix = json.loads(os.environ.get("FCGH_MATRIX") or "{}")
        self.slug = os.environ.get("FCGH_SLUG") or env_key(f"{self.wid}_{self.jid}")
        self.label = os.environ.get("FCGH_RUNS_ON", "")
        self.wf = self.workflows[self.wid]
        self.job = self.wf["jobs"][self.jid]
        self.workspace = os.path.abspath(os.environ.get("CI_PROJECT_DIR") or ROOT)
        if "--workflows" not in args:
            path = os.path.join(self.workspace, self.wf["file"])
            with open(path, "rb") as f:
                normalized = f.read().replace(b"\r\n", b"\n")  # Git's text form, whatever the checkout's line endings
            if hashlib.sha256(normalized).hexdigest() != self.wf["sha256"]:
                raise SystemExit(f"{self.wf['file']} changed after eng/ci/gitlab/workflows.json was generated: run "
                                 "python3 eng/ci/gitlab/generate.py and commit the result")
        ro = self.config["runs_on"].get(self.label) or {}
        self.os_name = ro.get("os") or {"nt": "Windows", "posix": "macOS" if sys.platform == "darwin" else "Linux"}[os.name]
        self.arch = ro.get("arch") or ("ARM64" if platform.machine().lower() in ("arm64", "aarch64") else "X64")
        actual = "Windows" if IS_WINDOWS else ("macOS" if sys.platform == "darwin" else "Linux")
        if actual != self.os_name and not self.dry and os.environ.get("FCGH_ALLOW_OTHER_OS") != "1":
            raise SystemExit(f"this job needs a {self.os_name} runner (runs-on {self.label}); this machine runs {actual}")
        self.out = os.path.join(self.workspace, ".gitlab-ci-artifacts", self.slug)
        self.status_ok = True
        self.steps_ctx = {}
        self.env_added = {}
        self.path_added = []
        self.secret_names = set(re.findall(r"secrets\.([A-Za-z0-9_]+)", json.dumps(self.wf))) | {"GITHUB_TOKEN"}
        self.base_env = {k: v for k, v in os.environ.items() if k not in STRIP_ALWAYS and k not in self.secret_names}
        tok = os.environ.get("CI_JOB_TOKEN")
        if tok:
            self.base_env = {k: v for k, v in self.base_env.items() if v != tok}
        # Without links, as GitHub's runner folders are: macOS's temporary folder lies below the /var link, and FileCat's
        # release-asset and private-storage checks refuse a path that passes one.
        self.temp = os.path.realpath(tempfile.mkdtemp(prefix=TEMP_PREFIX))
        self.owner = None if self.dry else claim_job_temp(self.temp)
        self.tool_cache = os.path.realpath(os.environ.get("RUNNER_TOOL_CACHE") or os.path.join(tempfile.gettempdir(), "fcgh-tool-cache"))
        self.active = None  # the running step's process
        # GitHub's runner marks every process of a job with this, and ends the ones still marked when the job ends.
        self.tracking_id = "github_" + str(uuid.uuid4())

    # ------------------------------------------------------------------ contexts
    def github_ctx(self):
        e = os.environ
        src = e.get("CI_PIPELINE_SOURCE", "push")
        event = {"push": "push", "merge_request_event": "pull_request", "schedule": "schedule"}.get(src, "workflow_dispatch")
        if os.environ.get("FCGH_EVENT_NAME"):
            event = os.environ["FCGH_EVENT_NAME"]
        iid = e.get("CI_MERGE_REQUEST_IID", "")
        if e.get("CI_COMMIT_TAG"):
            ref, ref_name, ref_type = "refs/tags/" + e["CI_COMMIT_TAG"], e["CI_COMMIT_TAG"], "tag"
        elif event == "pull_request":
            ref, ref_name, ref_type = f"refs/pull/{iid}/merge", f"{iid}/merge", "branch"
        else:
            br = e.get("CI_COMMIT_BRANCH") or e.get("CI_COMMIT_REF_NAME", "")
            ref, ref_name, ref_type = "refs/heads/" + br, br, "branch"
        labels = [x for x in e.get("CI_MERGE_REQUEST_LABELS", "").split(",") if x]
        inputs = self.inputs_ctx()
        ev = {"action": "synchronize" if event == "pull_request" else "", "label": {"name": ""}, "inputs": inputs,
              "repository": {"full_name": e.get("CI_PROJECT_PATH", "")}}
        if event == "pull_request":
            ev["pull_request"] = {"number": int(iid) if iid.isdigit() else iid, "labels": [{"name": x} for x in labels],
                                  "head": {"ref": e.get("CI_MERGE_REQUEST_SOURCE_BRANCH_NAME", ""), "sha": e.get("CI_COMMIT_SHA", "")},
                                  "base": {"ref": e.get("CI_MERGE_REQUEST_TARGET_BRANCH_NAME", "")}}
        return {
            "event_name": event, "event": ev, "ref": ref, "ref_name": ref_name, "ref_type": ref_type,
            "ref_protected": e.get("CI_COMMIT_REF_PROTECTED") == "true", "sha": e.get("CI_COMMIT_SHA", ""),
            "repository": e.get("CI_PROJECT_PATH", ""), "repository_owner": e.get("CI_PROJECT_NAMESPACE", ""),
            "run_id": e.get("CI_PIPELINE_ID", "0"), "run_number": e.get("CI_PIPELINE_IID", "0"), "run_attempt": "1",
            "workflow": self.wf.get("name") or self.wid, "job": self.jid, "actor": e.get("GITLAB_USER_LOGIN", ""),
            "triggering_actor": e.get("GITLAB_USER_LOGIN", ""), "server_url": e.get("CI_SERVER_URL", ""),
            "api_url": e.get("CI_API_V4_URL", ""), "graphql_url": (e.get("CI_SERVER_URL", "") + "/api/graphql") if e.get("CI_SERVER_URL") else "",
            "base_ref": e.get("CI_MERGE_REQUEST_TARGET_BRANCH_NAME", "") if event == "pull_request" else "",
            "head_ref": e.get("CI_MERGE_REQUEST_SOURCE_BRANCH_NAME", "") if event == "pull_request" else "",
            "workspace": self.workspace, "action": "", "token": e.get("CI_JOB_TOKEN", ""), "retention_days": "30",
        }

    def inputs_ctx(self):
        on = self.wf.get("on") or {}
        spec = ((on.get("workflow_dispatch") or {}) if isinstance(on, dict) else {}).get("inputs") or {}
        out = {}
        for name, d in spec.items():
            v = os.environ.get("FILECAT_INPUT_" + env_key(name).upper())
            out[name] = v if v is not None else (d or {}).get("default", "")
        return out

    def needs_ctx(self):
        needs = self.job.get("needs") or []
        needs = [needs] if isinstance(needs, str) else needs
        available = {k.strip() for k in os.environ.get("FILECAT_GITLAB_RUNNERS", "").split(",") if k.strip()}
        exp = self.wf.get("expansions") or {}
        out = {}
        for n in needs:
            results, outputs, seen = [], {}, False
            for inst in exp.get(n, [{"slug": env_key(f"{self.wid}_{n}"), "kind": ""}]):
                key = env_key(inst["slug"])
                r = os.environ.get("FCGH_RESULT__" + key)
                if r is not None:
                    seen = True
                    results.append(r)
                    pre = f"FCGH_OUT__{key}__".upper()  # Windows upper-cases environment names
                    for k, v in os.environ.items():
                        if k.upper().startswith(pre):
                            outputs[k[len(pre):]] = b64d(v)
                elif inst.get("kind") and inst["kind"] not in available:
                    results.append("unavailable")
                else:
                    results.append("success")
            if "failure" in results:
                res = "failure"
            elif results and all(r == "skipped" for r in results):
                res = "skipped"
            elif "unavailable" in results and not seen and all(r == "unavailable" for r in results):
                res = "unavailable"
            else:
                res = "success" if "skipped" not in results else "skipped"
            out[n] = {"result": res, "outputs": self.restore_output_names(n, outputs)}
        return out

    def restore_output_names(self, need, outputs):
        declared = (self.wf["jobs"].get(need) or {}).get("outputs") or {}
        names = {env_key(k).upper(): k for k in declared}
        return {names.get(k.upper(), k): v for k, v in outputs.items()}

    def ctx(self, extra_env=None):
        env_ctx = dict(self.wf_env)
        env_ctx.update(self.job_env)
        env_ctx.update(self.env_added)
        if extra_env:
            env_ctx.update(extra_env)
        sec = {n: os.environ.get(n, "") for n in self.secret_names}
        sec["GITHUB_TOKEN"] = os.environ.get("CI_JOB_TOKEN", "")
        return {"github": self.github, "runner": self.runner, "env": env_ctx, "vars": {}, "secrets": sec,
                "inputs": self.inputs, "matrix": self.matrix, "strategy": self.strategy, "needs": self.needs,
                "steps": self.steps_ctx, "job": {"status": "success" if self.status_ok else "failure"},
                "__workspace__": self.workspace}

    def status(self):
        return {"success": self.status_ok, "failure": not self.status_ok, "cancelled": False}

    # ------------------------------------------------------------------ setup
    def prepare(self):
        self.github = self.github_ctx()
        self.inputs = self.inputs_ctx()
        self.needs = self.needs_ctx()
        combos = (self.wf.get("expansions") or {}).get(self.jid) or [{}]
        idx = next((i for i, c in enumerate(combos) if c.get("slug") == self.slug), 0)
        self.strategy = {"fail-fast": (self.job.get("strategy") or {}).get("fail-fast", True), "job-index": idx,
                         "job-total": len(combos), "max-parallel": len(combos)}
        self.runner = {"os": self.os_name, "arch": self.arch, "temp": self.temp, "tool_cache": self.tool_cache,
                       "name": os.environ.get("CI_RUNNER_DESCRIPTION", platform.node()), "environment": "self-hosted",
                       "debug": ""}
        base_ctx = {"github": self.github, "secrets": {}, "inputs": self.inputs, "vars": {}, "env": {},
                    "matrix": self.matrix, "strategy": self.strategy, "needs": self.needs, "runner": self.runner,
                    "job": {"status": "success"}, "steps": {}, "__workspace__": self.workspace}
        self.wf_env = {k: ghexpr.to_str(ghexpr.interpolate(v, base_ctx)) for k, v in (self.wf.get("env") or {}).items()}
        base_ctx["env"] = dict(self.wf_env)
        self.job_env = {k: ghexpr.to_str(ghexpr.interpolate(v, base_ctx)) for k, v in (self.job.get("env") or {}).items()}
        event_path = os.path.join(self.temp, "event.json")
        with open(event_path, "w", encoding="utf-8") as f:
            json.dump(self.github["event"], f)
        g, e = self.github, os.environ
        self.default_env = {
            "CI": "true", "GITHUB_WORKSPACE": self.workspace, "GITHUB_REF": g["ref"], "GITHUB_REF_NAME": g["ref_name"],
            "GITHUB_REF_TYPE": g["ref_type"], "GITHUB_REF_PROTECTED": "true" if g["ref_protected"] else "false",
            "GITHUB_SHA": g["sha"], "GITHUB_REPOSITORY": g["repository"], "GITHUB_REPOSITORY_OWNER": g["repository_owner"],
            "GITHUB_RUN_ID": g["run_id"], "GITHUB_RUN_NUMBER": g["run_number"], "GITHUB_RUN_ATTEMPT": g["run_attempt"],
            "GITHUB_WORKFLOW": g["workflow"], "GITHUB_JOB": self.jid, "GITHUB_ACTOR": g["actor"],
            "GITHUB_TRIGGERING_ACTOR": g["actor"], "GITHUB_EVENT_NAME": g["event_name"], "GITHUB_EVENT_PATH": event_path,
            "GITHUB_SERVER_URL": g["server_url"], "GITHUB_API_URL": g["api_url"], "GITHUB_GRAPHQL_URL": g["graphql_url"],
            "GITHUB_HEAD_REF": g["head_ref"], "GITHUB_BASE_REF": g["base_ref"], "RUNNER_OS": self.os_name,
            "RUNNER_ARCH": self.arch, "RUNNER_TEMP": self.temp, "RUNNER_TOOL_CACHE": self.tool_cache,
            "RUNNER_NAME": self.runner["name"], "RUNNER_ENVIRONMENT": "self-hosted", "RUNNER_TRACKING_ID": self.tracking_id,
            "FILECAT_CI_PROVIDER": "gitlab",
            "FILECAT_CI_PIPELINE_URL": e.get("CI_PIPELINE_URL", ""), "FILECAT_CI_JOB_URL": e.get("CI_JOB_URL", ""),
        }
        if e.get("FILECAT_DISPOSABLE_RUNNER") == "true":
            self.default_env["GITHUB_ACTIONS"] = "true"
        else:
            self.base_env.pop("GITHUB_ACTIONS", None)

    # ------------------------------------------------------------------ job-level gates
    def paths_ignored(self):
        on = self.wf.get("on") or {}
        push = on.get("push") if isinstance(on, dict) else None
        ignore = (push or {}).get("paths-ignore") if isinstance(push, dict) else None
        if not ignore or self.github["event_name"] != "push" or self.github["ref_type"] != "branch":
            return False
        before, sha = os.environ.get("CI_COMMIT_BEFORE_SHA", ""), self.github["sha"]
        if not before or set(before) == {"0"}:
            return False
        p = subprocess.run(["git", "diff", "--name-only", before, sha], cwd=self.workspace, capture_output=True, text=True)
        if p.returncode != 0:
            return False
        files = [f for f in p.stdout.splitlines() if f]
        rxs = [glob_to_rx(x) for x in ignore]
        return bool(files) and all(any(r.match(f) for r in rxs) for f in files)

    # ------------------------------------------------------------------ run
    @staticmethod
    def filecat_user_state_roots():
        """The per-user folders FileCat's AppPaths uses by default (ApplicationData and LocalApplicationData + FileCat)."""
        home = os.path.expanduser("~")
        if IS_WINDOWS:
            bases = [os.environ.get("APPDATA"), os.environ.get("LOCALAPPDATA")]
        elif sys.platform == "darwin":
            bases = [os.path.join(home, "Library", "Application Support")]
        else:
            bases = [os.environ.get("XDG_CONFIG_HOME") or os.path.join(home, ".config"),
                     os.environ.get("XDG_DATA_HOME") or os.path.join(home, ".local", "share")]
        return [os.path.join(b, "FileCat") for b in bases if b]

    def reset_user_state(self):
        """FILECAT_RESET_USER_STATE=1, set only in the runner environment of a dedicated CI account: like a fresh
        hosted runner, each job starts without FileCat's per-user state (profiles, locks, journals, settings) that
        earlier jobs' tests left. Never set it for a person's own account."""
        if os.environ.get("FILECAT_RESET_USER_STATE") != "1":
            return
        for root in self.filecat_user_state_roots():
            if not os.path.lexists(root):
                continue
            if os.path.islink(root) or not os.path.isdir(root):
                os.remove(root)
            else:
                shutil.rmtree(root, ignore_errors=True)
            log(f"reset FileCat user state: removed {root}" if not os.path.lexists(root)
                else f"WARNING: could not fully remove FileCat user state {root} (in use?)")

    def release_packages(self, why):
        """On a kept runner marked disposable, purge the Debian packages config.json lists: a hosted runner starts
        without them, and FileCat's package jobs install them and leave them installed (at a job's start: an earlier
        job's that ended without this; at its end: the job's own)."""
        if self.dry or os.environ.get("FILECAT_DISPOSABLE_RUNNER") != "true":
            return
        purge_packages(self.config.get("kept_runner_packages", {}).get("debian", []), why)

    def stop_on_signals(self):
        """On a POSIX runner, end the running step when the job is canceled or times out.

        Each step runs in its own session so that a step timeout can end its whole process group. GitLab ends a canceled or
        timed-out job by signalling the job's process group, which that session is not part of: without this, the step and
        everything it started kept running after the job (a Core test run outlived its job by five hours).
        """
        if IS_WINDOWS:
            return  # GitLab ends a Windows job's whole process tree, and a step is a child of this process.
        import signal

        def stop(signum, frame):
            proc = self.active
            if proc is not None and proc.poll() is None:
                log(f"signal {signum}: ending the running step's process group")
                self.kill_tree(proc)
                try:
                    proc.wait(timeout=10)
                except subprocess.TimeoutExpired:
                    pass
            self.end_leftover_processes()
            self.release_temp()
            self.release_packages("installed by this canceled job")
            signal.signal(signum, signal.SIG_DFL)
            os.kill(os.getpid(), signum)

        for signum in (signal.SIGTERM, signal.SIGINT, signal.SIGHUP):
            signal.signal(signum, stop)

    def run(self):
        self.stop_on_signals()
        if not IS_WINDOWS:
            # GitHub's hosted Linux and macOS jobs run with umask 022. GitLab's shell executor starts the job through
            # `su`, which on Debian/Ubuntu gives a user whose group has its name umask 002 (pam_umask usergroups):
            # every folder a step made would be group-writable, and FileCat rightly refuses such trust roots.
            old = os.umask(0o022)
            if old != 0o022:
                log(f"umask {old:04o} -> 0022, as on GitHub's hosted runners")
        if not self.dry and os.environ.get("FCGH_KEEP_TEMP") != "1":
            release_abandoned_job_temps(os.path.dirname(self.temp), current=self.temp)
            remove_dotnet_leftovers(os.path.dirname(self.temp))
        self.release_packages("left by an earlier job")
        self.reset_user_state()
        self.prepare()
        os.makedirs(self.out, exist_ok=True)
        unavailable = [n for n, v in self.needs.items() if v["result"] == "unavailable"]
        for n in unavailable:
            log(f"NOTE: needed job {n!r} has no runner kind in FILECAT_GITLAB_RUNNERS on this GitLab project; it did not run.")
        if self.paths_ignored():
            log("Skipped: this push changes only paths the workflow's paths-ignore excludes.")
            return self.finish("skipped")
        job_status = {"success": all(v["result"] in ("success", "unavailable") for v in self.needs.values()),
                      "failure": any(v["result"] == "failure" for v in self.needs.values()), "cancelled": False}
        cond = self.job.get("if")
        if not ghexpr.evaluate_if(cond, self.ctx(), job_status):
            log(f"Skipped: the job's condition is false: if: {cond if cond is not None else 'success() (a needed job did not succeed)'}")
            return self.finish("skipped")
        if self.dry:
            log(f"[dry-run] {self.wid}:{self.jid} {self.matrix or ''} on {self.label} ({self.os_name} {self.arch}) would run")
        for i, step in enumerate(self.job.get("steps") or []):
            self.run_step(i, step)
        return self.finish("success" if self.status_ok else "failure")

    def finish(self, result):
        lines = [f"FCGH_RESULT__{env_key(self.slug)}={result}"]
        if result == "success" and not self.dry:
            for name, expr in (self.job.get("outputs") or {}).items():
                try:
                    val = ghexpr.to_str(ghexpr.interpolate(expr, self.ctx()))
                except ghexpr.ExprError as ex:
                    log(f"WARNING: output {name}: {ex}")
                    val = ""
                lines.append(f"FCGH_OUT__{env_key(self.slug)}__{env_key(name)}={b64e(val)}")
        if not self.dry:
            with open(os.path.join(self.out, "outputs.env"), "w", encoding="utf-8", newline="\n") as f:
                f.write("\n".join(lines) + "\n")
        self.end_leftover_processes()
        self.release_temp()
        self.release_packages("installed by this job")
        log(f"Job result: {result}")
        return 0 if result in ("success", "skipped") else 1

    def end_leftover_processes(self):
        """End what this job's steps left running, as GitHub's runner does when a job ends ("Cleaning up orphan
        processes"): the processes whose environment still carries this job's RUNNER_TRACKING_ID; a step clears it for a
        process that is to outlive the job. A kept Linux or macOS runner otherwise carried MSBuild's reusable build nodes,
        the compiler server and whatever a test left behind into later jobs. macOS shows no one the environment of Apple's
        own programs (/bin/sleep, say), so such a process outlives the job there. GitLab Runner ends a Windows job's
        processes itself."""
        if self.dry or IS_WINDOWS:
            return
        import signal
        ended = []
        for _ in range(3):  # what a process started while the ones before it were being ended
            try:
                left = [p for p in processes_with_environment("RUNNER_TRACKING_ID=" + self.tracking_id) if p not in ended]
            except Exception as ex:
                log(f"WARNING: looking for processes this job left running: {ex}")
                break
            if not left:
                break
            for pid, name in left:
                try:
                    os.kill(pid, signal.SIGKILL)
                    ended.append((pid, name))
                except ProcessLookupError:
                    pass
                except OSError as ex:
                    log(f"WARNING: could not end process {pid} ({name}): {ex}")
        if ended:
            log(f"ended {len(ended)} process{'es' if len(ended) > 1 else ''} this job left running: "
                + ", ".join(f"{name} ({pid})" for pid, name in ended))

    def release_temp(self):
        """Release what this job attached from RUNNER_TEMP and delete it, unless FCGH_KEEP_TEMP=1 keeps it to inspect
        (then no job start releases kept folders either)."""
        if os.environ.get("FCGH_KEEP_TEMP") == "1":
            return
        if self.owner is not None:
            self.owner.close()
            self.owner = None
        if self.dry:
            shutil.rmtree(self.temp, ignore_errors=True)
        else:
            release_job_temp(self.temp)

    def run_step(self, i, step):
        name = step.get("name") or (f"Run {step['uses'].split('@')[0]}" if "uses" in step else "Run " + (step.get("run") or "").strip().splitlines()[0][:60] if step.get("run") else f"step {i}")
        sid = step.get("id") or f"__step{i}"
        try:
            name = ghexpr.interpolate(name, self.ctx())
        except ghexpr.ExprError:
            pass
        rec = {"outputs": {}, "outcome": "skipped", "conclusion": "skipped"}
        self.steps_ctx[sid] = rec
        try:
            run_it = ghexpr.evaluate_if(step.get("if"), self.ctx(), self.status())
        except ghexpr.ExprError as ex:
            run_it = False
            log(f"ERROR: step condition: {ex}")
            self.status_ok = False
        if not run_it:
            log(f"\x1b[33m-- skipped: {name}\x1b[0m")
            return
        section(f"step_{i}", name)
        started = time.time()
        try:
            step_env = {k: ghexpr.to_str(ghexpr.interpolate(v, self.ctx())) for k, v in (step.get("env") or {}).items()}
            if "uses" in step:
                self.run_action(step, step_env, rec)
            else:
                self.run_script(step, step_env, rec)
            rec["outcome"] = "success"
        except (StepFailed, ghexpr.ExprError, OSError) as ex:
            log(f"\x1b[31mERROR: {name}: {ex}\x1b[0m")
            rec["outcome"] = "failure"
        coe = step.get("continue-on-error")
        coe = ghexpr.truthy(ghexpr.interpolate(coe, self.ctx())) if isinstance(coe, str) else bool(coe)
        rec["conclusion"] = "success" if rec["outcome"] == "success" or coe else "failure"
        if rec["conclusion"] == "failure":
            self.status_ok = False
        section(f"step_{i}", name, start=False)
        log(f"-- {rec['outcome']} ({time.time() - started:.0f}s): {name}")

    # ------------------------------------------------------------------ run steps
    def process_env(self, step_env):
        env = dict(self.base_env)
        env.update(self.default_env)
        env.update(self.wf_env)
        env.update(self.job_env)
        env.update(self.env_added)
        env.update(step_env)
        if self.path_added:
            key = next((k for k in env if k.upper() == "PATH"), "PATH")
            env[key] = os.pathsep.join(list(reversed(self.path_added)) + [env.get(key, "")])
        return {k: str(v) for k, v in env.items()}

    def shell_command(self, shell, script_path):
        if shell == "pwsh":
            return ["pwsh", "-command", f". '{script_path}'"]
        if shell == "powershell":
            return ["powershell", "-command", f". '{script_path}'"]
        if shell in ("bash", "default-bash"):
            bash = self.find_bash()
            return [bash, "--noprofile", "--norc", "-eo", "pipefail", script_path] if shell == "bash" else [bash, "-e", script_path]
        if shell == "sh":
            return ["sh", "-e", script_path]
        if shell == "python":
            return [sys.executable if not shutil.which("python") else "python", script_path]
        if shell == "cmd":
            return [os.environ.get("ComSpec", "cmd.exe"), "/D", "/E:ON", "/V:OFF", "/S", "/C", f'CALL "{script_path}"']
        raise StepFailed(f"unsupported shell {shell!r}")

    @staticmethod
    def find_bash():
        if IS_WINDOWS:
            for c in (os.environ.get("FCGH_BASH", ""), r"C:\Program Files\Git\bin\bash.exe", r"C:\Program Files\Git\usr\bin\bash.exe"):
                if c and os.path.exists(c):
                    return c
            w = shutil.which("bash")
            if w and "system32" not in w.lower():
                return w
            raise StepFailed("Git for Windows' bash.exe is needed for bash steps")
        return shutil.which("bash") or "/bin/bash"

    def run_script(self, step, step_env, rec):
        script = ghexpr.interpolate(step["run"], self.ctx(step_env))
        shell = step.get("shell")
        shell = ghexpr.interpolate(shell, self.ctx(step_env)) if shell else ("pwsh" if IS_WINDOWS else "default-bash")
        wd = step.get("working-directory")
        cwd = os.path.join(self.workspace, ghexpr.interpolate(wd, self.ctx(step_env))) if wd else self.workspace
        files = {k: os.path.join(self.temp, f"{k.lower()}_{uuid.uuid4().hex}") for k in ("GITHUB_OUTPUT", "GITHUB_ENV", "GITHUB_PATH", "GITHUB_STEP_SUMMARY", "GITHUB_STATE")}
        for p in files.values():
            open(p, "w").close()
        ext = {"pwsh": ".ps1", "powershell": ".ps1", "python": ".py", "cmd": ".cmd"}.get(shell, ".sh")
        sp = os.path.join(self.temp, uuid.uuid4().hex + ext)
        if shell in ("pwsh", "powershell"):
            body = "$ErrorActionPreference = 'stop'\n" + script + "\nif ((Test-Path -LiteralPath variable:\\LASTEXITCODE)) { exit $LASTEXITCODE }\n"
        else:
            body = script
        with open(sp, "w", encoding="utf-8", newline="\r\n" if shell == "cmd" else "\n") as f:
            f.write(body)
        env = self.process_env(step_env)
        env.update(files)
        cmd = self.shell_command(shell, sp)
        if self.dry:
            first = script.strip().splitlines()[0] if script.strip() else ""
            log(f"[dry-run] {shell}: {first[:150]}{' ...' if len(script.strip().splitlines()) > 1 else ''}")
            log(f"[dry-run]   env: {sorted(step_env)}")
            return
        timeout = step.get("timeout-minutes")
        timeout = float(ghexpr.to_str(ghexpr.interpolate(timeout, self.ctx()))) * 60 if timeout else None
        kwargs = {"creationflags": subprocess.CREATE_NEW_PROCESS_GROUP} if IS_WINDOWS else {"start_new_session": True}
        proc = subprocess.Popen(cmd, cwd=cwd, env=env, **kwargs)
        self.active = proc
        try:
            rc = proc.wait(timeout=timeout)
        except subprocess.TimeoutExpired:
            self.kill_tree(proc)
            raise StepFailed(f"the step exceeded its timeout of {step.get('timeout-minutes')} minutes")
        finally:
            self.active = None
        self.read_files(files, rec)
        if rc != 0:
            raise StepFailed(f"process exited with code {rc}")

    @staticmethod
    def kill_tree(proc):
        try:
            if IS_WINDOWS:
                subprocess.run(["taskkill", "/T", "/F", "/PID", str(proc.pid)], capture_output=True)
            else:
                import signal
                os.killpg(proc.pid, signal.SIGKILL)
        except Exception:
            proc.kill()

    @staticmethod
    def parse_kv(path):
        out, lines = {}, open(path, encoding="utf-8", errors="replace").read().splitlines()
        i = 0
        while i < len(lines):
            line = lines[i]
            m = re.match(r"^([^=<]+)<<(.+)$", line)
            if m:
                name, delim, val = m.group(1), m.group(2), []
                i += 1
                while i < len(lines) and lines[i] != delim:
                    val.append(lines[i])
                    i += 1
                out[name] = "\n".join(val)
            elif "=" in line:
                k, v = line.split("=", 1)
                out[k] = v
            i += 1
        return out

    def read_files(self, files, rec):
        rec["outputs"].update(self.parse_kv(files["GITHUB_OUTPUT"]))
        self.env_added.update(self.parse_kv(files["GITHUB_ENV"]))
        for line in open(files["GITHUB_PATH"], encoding="utf-8").read().splitlines():
            if line.strip():
                self.path_added.append(line.strip())
        summary = open(files["GITHUB_STEP_SUMMARY"], encoding="utf-8").read()
        if summary.strip():
            with open(os.path.join(self.out, "step-summary.md"), "a", encoding="utf-8") as f:
                f.write(summary + "\n")

    # ------------------------------------------------------------------ actions
    def run_action(self, step, step_env, rec):
        uses = step["uses"].split("@")[0]
        w = {k: ghexpr.interpolate(v, self.ctx(step_env)) for k, v in (step.get("with") or {}).items()}
        handler = {"actions/checkout": self.act_checkout, "actions/setup-dotnet": self.act_setup_dotnet,
                   "actions/setup-python": self.act_setup_python, "actions/upload-artifact": self.act_upload,
                   "actions/download-artifact": self.act_download, "softprops/action-gh-release": self.act_gh_release}.get(uses)
        if not handler:
            raise StepFailed(f"the action {uses} has no GitLab emulation in eng/ci/gitlab/run_github_job.py")
        if self.dry:
            log(f"[dry-run] action {uses} with {sorted(w)}")
            return
        handler(w, rec)

    def act_checkout(self, w, rec):
        unsupported = set(w) - {"persist-credentials", "fetch-depth"}
        if unsupported:
            raise StepFailed(f"checkout inputs not emulated: {sorted(unsupported)}")
        head = subprocess.run(["git", "rev-parse", "HEAD"], cwd=self.workspace, capture_output=True, text=True).stdout.strip()
        if self.github["sha"] and head and head != self.github["sha"]:
            raise StepFailed(f"the GitLab checkout is at {head}, not {self.github['sha']}")
        if str(w.get("fetch-depth", "1")) == "0":   # fetch while the runner's credentials are still configured
            subprocess.run(["git", "fetch", "--unshallow"], cwd=self.workspace)
        if str(w.get("persist-credentials", "true")).lower() == "false":
            url = subprocess.run(["git", "remote", "get-url", "origin"], cwd=self.workspace, capture_output=True, text=True).stdout.strip()
            clean = re.sub(r"(https?://)[^/@]+@", r"\1", url)
            if clean != url:
                subprocess.run(["git", "remote", "set-url", "origin", clean], cwd=self.workspace, check=True)
                log("checkout: removed the job token from the origin URL (persist-credentials: false)")
            # GitLab's runner also leaves its credential helper and an included template configuration in the
            # checkout's local config; actions/checkout with persist-credentials: false leaves no such keys. Names only
            # are logged, never values.
            names = subprocess.run(["git", "config", "--local", "--name-only", "--list"], cwd=self.workspace,
                                   capture_output=True, text=True).stdout.splitlines()
            persisted = sorted({n for n in names if re.match(
                r"(?i)^(http\..*\.extraheader|credential\..*|core\.sshcommand|include\..*|includeif\..*)$", n)})
            for n in persisted:
                subprocess.run(["git", "config", "--local", "--unset-all", n], cwd=self.workspace)
            if persisted:
                log("checkout: removed persisted credential and include configuration: " + ", ".join(persisted))
        log(f"checkout: using GitLab's checkout at {head}")

    def act_setup_dotnet(self, w, rec):
        version, roll = None, "latestPatch"
        if w.get("global-json-file"):
            text = open(os.path.join(self.workspace, w["global-json-file"]), encoding="utf-8").read()
            gj = json.loads(re.sub(r"(?m)^\s*//.*$", "", text))
            version, roll = gj["sdk"]["version"], gj["sdk"].get("rollForward", "latestPatch")
        elif w.get("dotnet-version"):
            version, roll = str(w["dotnet-version"]).strip(), "latestPatch"
        if not version:
            raise StepFailed("setup-dotnet: no SDK version given")
        have = self.installed_sdks()
        ok = [v for v in have if self.sdk_matches(v, version, roll)]
        if ok:
            log(f"setup-dotnet: SDK {version} (rollForward {roll}) satisfied by installed {max(ok, key=self.vkey)}")
            return
        install = os.path.join(self.tool_cache, "dotnet")
        os.makedirs(install, exist_ok=True)
        script = os.path.join(self.temp, "dotnet-install" + (".ps1" if IS_WINDOWS else ".sh"))
        url = "https://dot.net/v1/dotnet-install" + (".ps1" if IS_WINDOWS else ".sh")
        log(f"setup-dotnet: installing SDK {version} into {install} with {url}")
        urllib.request.urlretrieve(url, script)
        if IS_WINDOWS:
            cmd = ["pwsh", "-NoProfile", "-File", script, "-Version", version, "-InstallDir", install]
        else:
            os.chmod(script, 0o755)
            cmd = ["bash", script, "--version", version, "--install-dir", install]
        if subprocess.run(cmd).returncode != 0:
            raise StepFailed("dotnet-install failed")
        self.path_added.append(install)
        self.env_added["DOTNET_ROOT"] = install

    @staticmethod
    def vkey(v):
        return tuple(int(x) if x.isdigit() else 0 for x in re.split(r"[.-]", v)[:3])

    def installed_sdks(self):
        exe = shutil.which("dotnet", path=self.process_env({}).get("PATH"))
        if not exe:
            return []
        p = subprocess.run([exe, "--list-sdks"], capture_output=True, text=True)
        return [line.split()[0] for line in p.stdout.splitlines() if line.strip()]

    def sdk_matches(self, have, want, roll):
        h, w_ = self.vkey(have), self.vkey(want)
        if have == want:
            return True
        hb, wb = (h[0], h[1], h[2] // 100), (w_[0], w_[1], w_[2] // 100)
        r = roll.lower()
        if r in ("patch", "latestpatch"):
            return hb == wb and h[2] >= w_[2]
        if r in ("feature", "latestfeature"):
            return h[:2] == w_[:2] and h[2] >= w_[2]
        if r in ("minor", "latestminor"):
            return h[0] == w_[0] and h[1:] >= w_[1:]
        if r in ("major", "latestmajor"):
            return h >= w_
        return False

    def act_setup_python(self, w, rec):
        ver = str(w.get("python-version") or "3").strip()
        exe = None
        if IS_WINDOWS and shutil.which("py"):
            p = subprocess.run(["py", f"-{ver}", "-c", "import sys; print(sys.executable)"], capture_output=True, text=True)
            exe = p.stdout.strip() if p.returncode == 0 else None
        for cand in ([] if exe else [f"python{ver}", "python3", "python"]):
            c = shutil.which(cand)
            if not c:
                continue
            p = subprocess.run([c, "-c", "import sys; print(sys.executable, '%d.%d' % sys.version_info[:2])"], capture_output=True, text=True)
            if p.returncode == 0 and p.stdout.split()[-1] == ver:
                exe = p.stdout.rsplit(" ", 1)[0].strip()
                break
        if not exe:
            raise StepFailed(f"setup-python: Python {ver} is not installed on this runner")
        # Like the hosted tool cache, the job gets a Python of its own: a fresh virtual environment in the job's temp
        # folder, so `python -m pip install` works and never touches the machine's Python (Ubuntu's is externally
        # managed).
        venv = os.path.join(self.temp, f"python-{ver}")
        if not os.path.isdir(venv):
            p = subprocess.run([exe, "-m", "venv", venv], capture_output=True, text=True)
            if p.returncode != 0:
                raise StepFailed(f"setup-python: no virtual environment from {exe} "
                                 f"(on Debian/Ubuntu install python3-venv): {(p.stderr or p.stdout).strip()[-400:]}")
        vbin = os.path.join(venv, "Scripts" if IS_WINDOWS else "bin")
        vexe = os.path.join(vbin, "python.exe" if IS_WINDOWS else "python")
        if IS_WINDOWS:
            with open(os.path.join(vbin, "python3.cmd"), "w") as f:
                f.write(f'@"{vexe}" %*\r\n')
        self.path_added.append(vbin)
        self.env_added["pythonLocation"] = venv
        p = subprocess.run([vexe, "-c", "import platform; print(platform.python_version())"], capture_output=True, text=True)
        rec["outputs"].update({"python-version": p.stdout.strip(), "python-path": vexe, "cache-hit": "false"})
        log(f"setup-python: Python {p.stdout.strip()} in a job virtual environment ({venv}) made from {exe}")

    # -- artifacts
    def resolve_paths(self, spec, include_hidden):
        """upload-artifact's rules: each line is a path or glob (`!` excludes); a directory brings everything under it;
        the artifact's root is the least common ancestor of the search paths (a lone file's root is its directory)."""
        patterns = [p.strip() for p in str(spec).splitlines() if p.strip()]
        inc = [p for p in patterns if not p.startswith("!")]
        exc = [p[1:] for p in patterns if p.startswith("!")]
        files, search = set(), []
        for p in inc:
            full = os.path.normpath(p if os.path.isabs(p) else os.path.join(self.workspace, p))
            g = re.search(r"[*?\[]", full)
            if g:
                prefix = full[:g.start()]
                search.append(prefix[:prefix.rfind(os.sep)] if os.sep in prefix else prefix)
                matches = glob.glob(full, recursive=True)
            else:
                search.append(full)
                matches = [full] if os.path.exists(full) else []
            for m in matches:
                if os.path.isdir(m):
                    for dp, dn, fn in os.walk(m):
                        files.update(os.path.join(dp, f) for f in fn)
                elif os.path.isfile(m):
                    files.add(m)
        ex = [os.path.normpath(e if os.path.isabs(e) else os.path.join(self.workspace, e)) for e in exc]
        files = {f for f in files if not any(fnmatch.fnmatch(f, e) or f.startswith(e + os.sep) for e in ex)}
        if not search:
            return [], None
        root = os.path.commonpath(search) if len(search) > 1 else search[0]
        if os.path.isfile(root):
            root = os.path.dirname(root)
        if not include_hidden:
            files = {f for f in files if not any(part.startswith(".") for part in os.path.relpath(f, root).split(os.sep))}
        return sorted(files), root

    def act_upload(self, w, rec):
        name = str(w.get("name") or "artifact")
        mode = str(w.get("if-no-files-found") or "warn").lower()
        include_hidden = str(w.get("include-hidden-files", "false")).lower() == "true"
        files, root = self.resolve_paths(w.get("path", ""), include_hidden)
        if not files:
            msg = f"upload-artifact {name!r}: no files found for {w.get('path')!r}"
            if mode == "error":
                raise StepFailed(msg)
            log(("WARNING: " if mode == "warn" else "") + msg)
            return
        dest = os.path.join(self.out, "artifacts", name)
        if os.path.exists(dest) and str(w.get("overwrite", "false")).lower() != "true":
            raise StepFailed(f"upload-artifact: an artifact named {name!r} already exists in this job")
        shutil.rmtree(dest, ignore_errors=True)
        manifest = []
        for f in files:
            rel = os.path.relpath(f, root)
            t = os.path.join(dest, rel)
            os.makedirs(os.path.dirname(t), exist_ok=True)
            shutil.copy2(f, t)
            manifest.append({"path": rel.replace(os.sep, "/"), "size": os.path.getsize(f), "sha256": sha256_file(t)})
        digest = hashlib.sha256(json.dumps(manifest, sort_keys=True).encode()).hexdigest()
        with open(os.path.join(self.out, "artifacts", name + ".fcgh-manifest.json"), "w", encoding="utf-8") as f:
            json.dump({"name": name, "digest": digest, "files": manifest}, f, indent=1)
        rec["outputs"].update({"artifact-id": name, "artifact-digest": digest,
                               "artifact-url": os.environ.get("CI_JOB_URL", "") + "/artifacts/browse"})
        log(f"upload-artifact {name!r}: {len(manifest)} files, {sum(m['size'] for m in manifest)} bytes")

    def act_download(self, w, rec):
        name = w.get("name")
        if not name:
            raise StepFailed("download-artifact without a name is not emulated")
        found = [d for d in glob.glob(os.path.join(self.workspace, ".gitlab-ci-artifacts", "*", "artifacts", name))
                 if os.path.isdir(d) and not d.startswith(self.out + os.sep)]
        if len(found) != 1:
            raise StepFailed(f"download-artifact {name!r}: found {len(found)} copies among the needed jobs' artifacts")
        src = found[0]
        mf = src + ".fcgh-manifest.json"
        dest = w.get("path") or self.workspace
        dest = dest if os.path.isabs(dest) else os.path.join(self.workspace, dest)
        os.makedirs(dest, exist_ok=True)
        manifest = json.load(open(mf, encoding="utf-8")) if os.path.exists(mf) else None
        mode = str(w.get("digest-mismatch") or "error").lower()
        for dp, dn, fn in os.walk(src):
            for f in fn:
                s = os.path.join(dp, f)
                t = os.path.join(dest, os.path.relpath(s, src))
                os.makedirs(os.path.dirname(t), exist_ok=True)
                shutil.copy2(s, t)
        if manifest is not None:
            bad = [m["path"] for m in manifest["files"] if sha256_file(os.path.join(dest, *m["path"].split("/"))) != m["sha256"]]
            if bad:
                msg = f"download-artifact {name!r}: {len(bad)} files do not match the uploaded digests"
                if mode == "error":
                    raise StepFailed(msg)
                log("WARNING: " + msg)
        rec["outputs"]["download-path"] = dest
        log(f"download-artifact {name!r} -> {dest}")

    # -- releases: a private draft in the generic package registry
    def gitlab_api(self, method, path, data=None, headers=None):
        url = os.environ["CI_API_V4_URL"].rstrip("/") + path
        req = urllib.request.Request(url, data=data, method=method, headers=headers or {})
        req.add_unredirected_header("JOB-TOKEN", os.environ.get("CI_JOB_TOKEN", ""))
        try:
            with urllib.request.urlopen(req, timeout=1800) as r:
                return r.status, r.read()
        except urllib.error.HTTPError as ex:
            return ex.code, ex.read()

    def gitlab_get(self, path):
        try:
            status, body = self.gitlab_api("GET", path)
        except CONNECTION_ERRORS as ex:
            raise TryLater(f"no answer ({ex})") from None
        if status == 408 or status >= 500:
            raise TryLater(f"HTTP {status}")
        return status, body

    def gitlab_patiently(self, what, delays, ask, *args):
        """ask(*args), tried after each wait of delays (seconds) in turn until the registry's answer tells something"""
        for i, wait in enumerate(delays, 1):
            if wait:
                log(f"gh-release: {what}: waiting {wait:g} s before try {i} of {len(delays)}")
                time.sleep(wait)
            try:
                return ask(*args)
            except TryLater as ex:
                log(f"gh-release: {what}: try {i} of {len(delays)} got {ex}")
        raise StepFailed(f"gh-release: {what}: no answer from the registry in {len(delays)} tries; nothing was overwritten")

    def gitlab_package_rows(self, path):
        separator = "&" if "?" in path else "?"
        for page in range(1, 101):
            status, body = self.gitlab_get(f"{path}{separator}per_page=100&page={page}")
            if status != 200:
                raise StepFailed(f"gh-release: registry inventory returned HTTP {status}")
            rows = json.loads(body)
            if not isinstance(rows, list):
                raise StepFailed("gh-release: malformed registry inventory")
            yield from rows
            if len(rows) < 100:
                return
        raise StepFailed("gh-release: registry inventory reached its page limit")

    def gitlab_recover_upload(self, project, version, name, path, size, digest):
        """The registry's record of an upload that got no answer, or None when the draft does not hold the file"""
        status, stored = self.gitlab_get(path)
        if status == 404:
            return None
        if status != 200 or len(stored) != size or hashlib.sha256(stored).hexdigest() != digest:
            raise StepFailed(f"gh-release: upload of {name} has no matching stored bytes; inspect the draft before retrying")
        registry = f"/projects/{project}/packages"
        query = urllib.parse.urlencode({"package_type": "generic", "package_name": DRAFT_PACKAGE, "package_version": version})
        packages = [row for row in self.gitlab_package_rows(f"{registry}?{query}")
                    if (row.get("name"), row.get("version"), row.get("package_type")) == (DRAFT_PACKAGE, version, "generic")]
        if len(packages) != 1 or not isinstance(packages[0].get("id"), int) or packages[0]["id"] <= 0:
            raise StepFailed("gh-release: could not identify one exact draft package after the upload")
        package = packages[0]["id"]
        matches = [row for row in self.gitlab_package_rows(f"{registry}/{package}/package_files") if row.get("file_name") == name]
        if len(matches) != 1:
            raise StepFailed(f"gh-release: could not identify one registry file for {name} after the upload")
        return {**matches[0], "package_id": package}

    def gitlab_upload(self, project, version, name, path, data, size, digest, delays):
        for attempt in range(1, UPLOAD_ATTEMPTS + 1):
            if attempt > 1:
                # A lost upload that the registry stores only after the check found nothing would leave two files of
                # this name; the draft inventory check after this step (eng/Assert-DraftReleaseAssets.ps1) refuses that.
                log(f"gh-release: the draft does not hold {name}; uploading it again (attempt {attempt} of {UPLOAD_ATTEMPTS})")
            try:
                status, body = self.gitlab_api("PUT", path + "?select=package_file", data=data,
                                               headers={"Content-Type": "application/octet-stream"})
                answer = f"HTTP {status}"
            except CONNECTION_ERRORS as ex:
                status, body, answer = 408, b"", f"no answer ({ex})"
            if status in (200, 201):
                return json.loads(body)
            if status != 408 and status < 500:
                raise StepFailed(f"gh-release: upload of {name} failed: HTTP {status} {body[:200]!r}")
            log(f"gh-release: upload of {name} (attempt {attempt} of {UPLOAD_ATTEMPTS}) got {answer}")
            stored = self.gitlab_patiently(f"checking the draft for {name} after its upload", delays,
                                           self.gitlab_recover_upload, project, version, name, path, size, digest)
            if stored is not None:
                return stored
        raise StepFailed(f"gh-release: the draft still does not hold {name} after {UPLOAD_ATTEMPTS} uploads that got no "
                         "answer; nothing was overwritten")

    def act_gh_release(self, w, rec):
        tag = str(w.get("tag_name") or self.github["ref_name"])
        version = re.sub(r"[^A-Za-z0-9._+-]", "-", tag)
        pats = [p.strip() for p in re.split(r"[\n,]", str(w.get("files") or "")) if p.strip()]
        files = []
        for p in pats:
            full = p if os.path.isabs(p) else os.path.join(self.workspace, p)
            m = [x for x in glob.glob(full) if os.path.isfile(x)]
            if not m and str(w.get("fail_on_unmatched_files", "false")).lower() == "true":
                raise StepFailed(f"gh-release: no file matches {p}")
            files += m
        names = [os.path.basename(f) for f in files]
        if len(set(names)) != len(names):
            raise StepFailed("gh-release: two files share a name")
        pid = os.environ.get("CI_PROJECT_ID")
        if not pid:
            raise StepFailed("gh-release: not running in GitLab CI")
        q = urllib.parse.quote
        delays = [float(s) for s in os.environ.get("FCGH_UPLOAD_RETRY_DELAYS", UPLOAD_RETRY_DELAYS).split(",") if s.strip()]
        assets, package_id = [], None
        for f in files:
            n = os.path.basename(f)
            path = f"/projects/{pid}/packages/generic/{DRAFT_PACKAGE}/{q(version, safe='')}/{q(n, safe='')}"
            st, _ = self.gitlab_patiently(f"checking the draft for {n}", [0] + delays, self.gitlab_get, path)
            if st != 404:
                raise StepFailed(f"gh-release: {DRAFT_PACKAGE}/{version}/{n} already exists or could not be checked (HTTP {st})")
            digest = sha256_file(f)
            size = os.path.getsize(f)
            with open(f, "rb") as fh:
                data = fh.read()
            pf = self.gitlab_upload(pid, version, n, path, data, size, digest, delays)
            registry_id, registry_package = pf.get("id"), pf.get("package_id")
            if (not isinstance(registry_id, int) or registry_id <= 0 or not isinstance(registry_package, int) or
                    registry_package <= 0 or package_id not in (None, registry_package) or pf.get("file_name") != n or
                    pf.get("size") != size or pf.get("file_sha256") != digest):
                raise StepFailed(f"gh-release: registry identity, size or SHA-256 for {n} differs from the upload")
            package_id = registry_package
            assets.append({"id": registry_id, "name": n, "size": size, "digest": "sha256:" + digest,
                           "url": os.environ["CI_API_V4_URL"] + path, "browser_download_url": os.environ["CI_API_V4_URL"] + path,
                           "state": "uploaded", "content_type": "application/octet-stream"})
            log(f"gh-release: uploaded {n} to the private draft {DRAFT_PACKAGE}/{version}")
        rec["outputs"].update({"id": str(package_id or ""), "url": f"{os.environ.get('CI_PROJECT_URL', '')}/-/packages/{package_id}",
                               "upload_url": "", "assets": json.dumps(assets)})
        log(f"gh-release: '{w.get('name')}' kept as the private draft package {DRAFT_PACKAGE}/{version} ({len(assets)} files)")


def main():
    args = sys.argv[1:]
    job = Job(args)
    sys.exit(job.run())


if __name__ == "__main__":
    main()
