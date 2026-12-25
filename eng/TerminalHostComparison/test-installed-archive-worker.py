#!/usr/bin/env python3
"""Installed Linux archive writer check on a disposable machine.

Run with FILECAT_DISPOSABLE_MACHINE=1 and FILECAT_PYTE_PATH set to a pyte copy.
The default user-service lane keeps FileCat in the delegated cgroup while its
PTY stays attached to this driver. --tmux places the PTY inside a private tmux
pane. --direct launches without systemd-run and checks the resulting cgroup:
an ordinary SSH session must refuse before mutation, while a tmux pane moved
under the user service may qualify.
All fixtures, profile state and journals use a private /tmp tree.
"""
import argparse
import fcntl
import glob
import hashlib
import json
import os
import pty
import select
import shlex
import shutil
import struct
import subprocess
import sys
import tempfile
import termios
import threading
import time
import zipfile

if os.environ.get("FILECAT_DISPOSABLE_MACHINE") != "1":
    sys.exit("Set FILECAT_DISPOSABLE_MACHINE=1 on the disposable VM")
sys.path.insert(0, os.environ["FILECAT_PYTE_PATH"])
import pyte

parser = argparse.ArgumentParser()
parser.add_argument("command", nargs="?", default="/usr/bin/filecat-tui")
parser.add_argument("--direct", action="store_true", help="launch without systemd-run; infer expected writer availability from the actual cgroup")
parser.add_argument("--tmux", action="store_true", help="connect the app's PTY through a private tmux pane")
parser.add_argument("--deny-landlock", action="store_true", help="independently deny the Landlock ABI syscall in a disposable user service")
args = parser.parse_args()
if args.deny_landlock and args.direct:
    parser.error("--deny-landlock requires the delegated user-service lane")
COMMAND = args.command
UID = os.getuid()
CGROUP_ROOT = f"/sys/fs/cgroup/user.slice/user-{UID}.slice/user@{UID}.service"
root = tempfile.mkdtemp(prefix="filecat-archive-gate-", dir="/tmp")
os.chmod(root, 0o700)
home, data, left, right = (os.path.join(root, name) for name in ("home", "data", "left", "right"))
for path in (home, data, left, right):
    os.mkdir(path, 0o700)
source = os.path.join(left, "payload.bin")
source_hash = hashlib.sha256()
with open(source, "wb") as output:
    for _ in range(32):
        chunk = os.urandom(1024 * 1024)
        output.write(chunk)
        source_hash.update(chunk)
target = os.path.join(right, "payload.zip")
screen = pyte.Screen(80, 24)
stream = pyte.ByteStream(screen)
raw = bytearray()
observed = []
stop_observer = threading.Event()
ok = True


def check(label, passed, detail=""):
    global ok
    print(("PASS " if passed else "FAIL ") + label + (" (" + detail + ")" if detail and not passed else ""), flush=True)
    ok &= bool(passed)


def observe_cgroups():
    seen = set()
    while not stop_observer.is_set():
        for folder in glob.glob(CGROUP_ROOT + "/filecat-archive-*"):
            try:
                procs = open(folder + "/cgroup.procs").read().strip().split()
                limits = {name: open(folder + "/" + name).read().strip()
                          for name in ("memory.max", "memory.swap.max", "pids.max", "cgroup.max.depth", "cgroup.max.descendants")}
                for worker in procs:
                    membership = open("/proc/" + worker + "/cgroup").read().strip()
                    status = dict(line.split(":", 1) for line in open("/proc/" + worker + "/status").read().splitlines() if ":" in line)
                    # The worker makes itself non-dumpable before applying seccomp. After that, a peer of the same UID
                    # may still read status but may not read cmdline or the exe link; correlate the earlier identity by PID.
                    try:
                        command = open("/proc/" + worker + "/cmdline", "rb").read().rstrip(b"\0").split(b"\0")
                        executable = os.readlink("/proc/" + worker + "/exe")
                    except OSError:
                        command, executable = [], None
                    role = [arg.decode("utf-8", "replace") for arg in command[:2]]
                    # A new process can enter cgroup.procs before exec fills cmdline. Keep a later
                    # read of its actual role even when NoNewPrivs and Seccomp have not changed yet.
                    key = (folder, worker, membership, status.get("NoNewPrivs"), status.get("Seccomp"),
                           tuple(role), executable)
                    if key not in seen:
                        seen.add(key)
                        observed.append(dict(folder=folder, worker=worker, membership=membership, limits=limits,
                                             role=role,
                                             executable=executable, no_new_privs=status.get("NoNewPrivs", "").strip(),
                                             seccomp=status.get("Seccomp", "").strip()))
            except OSError:
                pass  # The worker may finish between two read-only observations.
        stop_observer.wait(0.005)


def pump(seconds):
    end = time.monotonic() + seconds
    while time.monotonic() < end:
        ready, _, _ = select.select([master], [], [], 0.05)
        if not ready:
            continue
        try:
            chunk = os.read(master, 65536)
        except OSError:
            return
        if not chunk:
            return
        raw.extend(chunk)
        if b"\x1b[6n" in chunk:
            os.write(master, b"\x1b[1;1R")
        stream.feed(chunk)


def text():
    return "\n".join(screen.display)


def wait(fragment, seconds=20):
    end = time.monotonic() + seconds
    while time.monotonic() < end:
        pump(0.1)
        if fragment in text():
            return True
    print("TIMEOUT waiting for", repr(fragment), "\n", text(), flush=True)
    return False


def send(sequence):
    os.write(master, sequence)
    pump(0.25)


def journals():
    found = []
    for folder, _, names in os.walk(data):
        for name in names:
            if not (name.startswith("job-") and name.endswith(".fcj")):
                continue
            try:
                lines = open(os.path.join(folder, name), "r", encoding="utf-8").read().splitlines()
                found.append([json.loads(line.partition(" ")[2]) for line in lines if line.strip()])
            except (OSError, ValueError):
                pass
    return found


def source_unchanged():
    with open(source, "rb") as payload:
        return hashlib.file_digest(payload, "sha256").hexdigest() == source_hash.hexdigest()


def app_cgroup():
    for path in glob.glob("/proc/[0-9]*/cmdline"):
        try:
            command = open(path, "rb").read()
            if left.encode() not in command or b"--left" not in command:
                continue
            if not os.path.samefile(os.readlink(path[:-7] + "exe"), COMMAND):
                continue
            return open(path[:-7] + "cgroup").read().strip()
        except OSError:
            pass
    return None


landlock_filter = (["-p", "SystemCallFilter=~landlock_create_ruleset",
                    "-p", "SystemCallErrorNumber=EPERM"] if args.deny_landlock else [])
if args.deny_landlock:
    probe_code = ("import ctypes; c=ctypes.CDLL(None,use_errno=True); "
                  "n=c.syscall(444,0,0,1,0,0,0); print('LANDLOCK_PROBE',n,ctypes.get_errno())")
    def landlock_probe(filtered):
        command = ["/usr/bin/systemd-run", "--user", "--pipe", "--wait", "--collect",
                   *(landlock_filter if filtered else []), "/usr/bin/python3", "-c", probe_code]
        result = subprocess.run(command, capture_output=True, text=True, timeout=20)
        import re
        match = re.search(r"LANDLOCK_PROBE (-?\d+) (\d+)", result.stdout)
        return (result, tuple(map(int, match.groups())) if match else None)
    baseline, available = landlock_probe(False)
    denied, unavailable = landlock_probe(True)
    check("unfiltered user service has Landlock ABI 8 or later",
          baseline.returncode == 0 and available is not None and available[0] >= 8,
          baseline.stdout + baseline.stderr)
    check("user service independently denies the Landlock syscall",
          denied.returncode == 0 and unavailable is not None and unavailable[0] == -1 and unavailable[1] in (1, 38),
          denied.stdout + denied.stderr)

app = [COMMAND, "--left", left, "--right", right, "--data", data]
argv = (["/usr/bin/env", "HOME=" + home, "LANG=C.UTF-8", "TERM=xterm-256color", "FILECAT_UI_LANGUAGE=en", *app]
        if args.direct else
        ["/usr/bin/systemd-run", "--user", "--pty", "--wait", "--collect",
         *landlock_filter,
         "--setenv=HOME=" + home, "--setenv=LANG=C.UTF-8", "--setenv=TERM=xterm-256color",
         "--setenv=FILECAT_UI_LANGUAGE=en", *app])
tmux = ["/usr/bin/tmux", "-L", "filecat-archive-gate-" + os.path.basename(root), "-f", "/dev/null"]
if args.tmux:
    subprocess.run(tmux + ["new-session", "-d", "-s", "fc", "-x", "80", "-y", "24", shlex.join(argv)], check=True)
    subprocess.run(tmux + ["set-option", "-g", "status", "off"], check=True)
    argv = tmux + ["attach-session", "-t", "fc"]
pid, master = pty.fork()
if pid == 0:
    fcntl.ioctl(0, termios.TIOCSWINSZ, struct.pack("HHHH", 24, 80, 0, 0))
    os.execve(argv[0], argv, dict(os.environ, TERM="xterm-256color"))
fcntl.ioctl(master, termios.TIOCSWINSZ, struct.pack("HHHH", 24, 80, 0, 0))
observer = threading.Thread(target=observe_cgroups, daemon=True)
try:
    lane = "plain launch" if args.direct else "user service"
    check("installed terminal starts in " + lane + (" via tmux" if args.tmux else "") + " PTY", wait("ACTIVE"))
    scope = app_cgroup()
    check("application cgroup recorded", bool(scope), str(scope))
    if scope:
        print("APP_CGROUP " + scope, flush=True)
    service_scope = "0::" + CGROUP_ROOT.removeprefix("/sys/fs/cgroup")
    expect_refusal = args.deny_landlock or args.direct and not (
        scope == service_scope or (scope or "").startswith(service_scope + "/"))
    check("payload listed", wait("payload.bin"))
    send(b"\x1bOF")  # End focuses the only file after ../.
    send(b"\x1b[15;3~")  # Alt+F5 opens Pack.
    check("Pack opens", wait("PACK / NEW ARCHIVE"))
    if expect_refusal:
        refused = wait("Pack unavailable", 30)
        check("missing Landlock ABI refused Pack" if args.deny_landlock else
              "unconfined SSH scope refused Pack", refused)
        if args.deny_landlock:
            check("refusal names the missing Landlock ABI", "Landlock ABI 8" in text(), text())
        if refused:
            print("REFUSAL_SCREEN " + " | ".join(line.strip() for line in screen.display if line.strip()), flush=True)
        send(b"\r")
        check("refusal created no archive, stage or journal", not os.listdir(right) and not journals() and
              os.path.isfile(source) and source_unchanged())
    else:
        ready = wait("Ready to pack this exact selection.", 30)
        check("confined writer admitted", ready)
    if not expect_refusal and ready:
        observer.start()
        send(b"\r")
        check("Pack returns to panels", wait("ACTIVE", 20))
        end = time.monotonic() + 90
        while time.monotonic() < end:
            pump(0.1)
            if os.path.exists(target) and any(rows and rows[-1].get("t") == "end" for rows in journals()):
                break
        check("archive published", os.path.isfile(target))
        rows = journals()
        check("one archive journal completed", len(rows) == 1 and rows[0][-1].get("t") == "end" and
              rows[0][-1].get("state") == "Completed", str(rows)[:300])
        if os.path.isfile(target):
            with zipfile.ZipFile(target) as z:
                with z.open("payload.bin") as entry:
                    copied_hash = hashlib.file_digest(entry, "sha256").hexdigest()
            check("packed bytes match source", copied_hash == source_hash.hexdigest())
        stop_observer.set()
        observer.join(3)
        good = [row for row in observed if row["membership"] == "0::" + row["folder"].removeprefix("/sys/fs/cgroup") and
                row["limits"] == {"memory.max": str(768 << 20), "memory.swap.max": "0", "pids.max": "128",
                                  "cgroup.max.depth": "0", "cgroup.max.descendants": "0"}]
        check("worker attached with exact native limits", bool(good), str(observed)[:500])
        role_rows = [row for row in good if row["role"][1:2] == ["--archive-linux-worker"]
                     and row["executable"] and os.path.samefile(row["executable"], COMMAND)]
        identified = {row["worker"] for row in role_rows}
        confined = [row for row in good if row["worker"] in identified
                    and row["no_new_privs"] == "1" and row["seccomp"] == "2"]
        check("worker role and kernel policy", bool(confined), str(good)[:700])
        if confined:
            role = next(row for row in role_rows if row["worker"] == confined[0]["worker"])
            print("WORKER_ROLE_EVIDENCE " + json.dumps(role, sort_keys=True), flush=True)
            print("WORKER_POLICY_EVIDENCE " + json.dumps(confined[0], sort_keys=True), flush=True)
    send(b"\x1b") if "PACK / NEW ARCHIVE" in text() else None
    send(b"\x1b[21~")  # F10
    end = time.monotonic() + 30
    status = None
    while time.monotonic() < end:
        pump(0.1)
        done, result = os.waitpid(pid, os.WNOHANG)
        if done:
            status = result
            break
    check("terminal and systemd-run exited", status is not None and os.WIFEXITED(status) and os.WEXITSTATUS(status) == 0,
          str(status))
    check("archive cgroup removed", not glob.glob(CGROUP_ROOT + "/filecat-archive-*"))
    print("RESULT " + ("PASS" if ok else "FAIL"), flush=True)
finally:
    stop_observer.set()
    if observer.is_alive():
        observer.join(3)
    try:
        os.close(master)
    except OSError:
        pass
    try:
        done, _ = os.waitpid(pid, os.WNOHANG)
        if not done:
            os.kill(pid, 9)
            os.waitpid(pid, 0)
    except ChildProcessError:
        pass
    if args.tmux:
        subprocess.run(tmux + ["kill-server"], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, check=False)
    shutil.rmtree(root)
sys.exit(0 if ok else 1)
