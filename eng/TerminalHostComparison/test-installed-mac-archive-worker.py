#!/usr/bin/env python3
"""Exercise Pack from an extracted macOS terminal archive in a real PTY.

Run only against a private, guard-provisioned Mac test installation. The
fixture creates one private /private/tmp tree and removes it after the run.
FILECAT_PYTE_PATH may point to a private pyte install.
"""

import argparse
import fcntl
import hashlib
import json
import os
from pathlib import Path
import pty
import select
import shutil
import signal
import struct
import subprocess
import sys
import tempfile
import termios
import threading
import time
import zipfile

if sys.platform != "darwin" or os.environ.get("FILECAT_MAC_PRIVATE_TEST") != "1":
    sys.exit("Run only on the private Mac test host with FILECAT_MAC_PRIVATE_TEST=1")
if os.environ.get("FILECAT_PYTE_PATH"):
    sys.path.insert(0, os.environ["FILECAT_PYTE_PATH"])
import pyte  # noqa: E402

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("command", help="absolute real path to the extracted filecat-tui apphost")
parser.add_argument("--expect-unavailable", action="store_true", help="verify a missing launcher refuses Pack before mutation")
parser.add_argument("--narrow-long-review", action="store_true", help="audit a 60x18 review with long source and target paths")
args = parser.parse_args()
if args.expect_unavailable and args.narrow_long_review:
    parser.error("choose the missing-launcher or narrow-review lane")
command = Path(args.command)
if not command.is_file() or str(command.resolve(strict=True)) != str(command):
    parser.error("the apphost must have an exact physical absolute path")
launcher = command.parent / "FileCatArchiveWorker"
if not args.expect_unavailable and (not launcher.is_file() or not os.access(launcher, os.X_OK)):
    parser.error("the extracted package has no executable Mac archive launcher")
if args.expect_unavailable and launcher.exists():
    parser.error("the negative fixture must withhold the archive launcher")

root = Path(tempfile.mkdtemp(prefix="filecat-mac-pack-", dir="/private/tmp"))
os.chmod(root, 0o700)
home, data, left, right, temp = (root / part for part in ("home", "data", "left", "right", "temp"))
if args.narrow_long_review:
    left /= "a-long-project-folder-for-review"
    right /= "another-long-target-folder-for-review"
for folder in (home, data, left, right, temp):
    folder.mkdir(mode=0o700, parents=True)
source = left / "payload.bin"
source_hash = hashlib.sha256()
with source.open("wb") as output:
    for _ in range(1 if args.narrow_long_review else 32):
        part = os.urandom(1 << 20)
        output.write(part)
        source_hash.update(part)
target = right / "payload.zip"
screen = pyte.Screen(60 if args.narrow_long_review else 80, 18 if args.narrow_long_review else 24)
stream = pyte.ByteStream(screen)
seen_roles = set()
stop_observer = threading.Event()
pid = None
master = None
reaped = False
passed = True


def check(label, condition, evidence=""):
    global passed
    passed &= bool(condition)
    print(("PASS " if condition else "FAIL ") + label + (" (" + evidence + ")" if evidence and not condition else ""), flush=True)


def observe_roles():
    while not stop_observer.is_set():
        try:
            listing = subprocess.check_output(["/bin/ps", "-axo", "command="], text=True, timeout=3)
            for line in listing.splitlines():
                if str(command) in line and "--archive-mac-worker" in line:
                    seen_roles.add("worker")
                if str(launcher) in line and "--archive-mac-launch" in line:
                    seen_roles.add("launcher")
        except (OSError, subprocess.SubprocessError):
            pass
        stop_observer.wait(0.01)


def view():
    return "\n".join(screen.display)


def pump(seconds, allow_eof=False):
    ready, _, _ = select.select([master], [], [], seconds)
    if not ready:
        return
    try:
        chunk = os.read(master, 65536)
    except OSError:
        if allow_eof:
            return
        raise
    if not chunk:
        if allow_eof:
            return
        raise AssertionError("PTY closed before the workflow completed")
    if b"\x1b[6n" in chunk:
        os.write(master, b"\x1b[1;1R")
    stream.feed(chunk)


def wait(fragment, seconds=30):
    deadline = time.monotonic() + seconds
    while time.monotonic() < deadline:
        if fragment in view():
            return True
        pump(min(0.05, max(0, deadline - time.monotonic())))
    print("TIMEOUT", repr(fragment), "\n" + view(), flush=True)
    return False


def send(keys):
    os.write(master, keys)
    pump(0.15)


def journals():
    found = []
    for path in data.rglob("job-*.fcj"):
        try:
            found.append([json.loads(line.partition(" ")[2]) for line in path.read_text().splitlines() if line.strip()])
        except (OSError, ValueError):
            pass
    return found


observer = threading.Thread(target=observe_roles, daemon=True)
try:
    pid, master = pty.fork()
    if pid == 0:
        fcntl.ioctl(0, termios.TIOCSWINSZ, struct.pack("HHHH", 18 if args.narrow_long_review else 24,
                                                      60 if args.narrow_long_review else 80, 0, 0))
        env = dict(os.environ, HOME=str(home), TMPDIR=str(temp), TERM="xterm-256color", LANG="en_US.UTF-8",
                   FILECAT_UI_LANGUAGE="en", XDG_CONFIG_HOME=str(home / ".config"),
                   XDG_DATA_HOME=str(home / ".local" / "share"))
        os.execve(str(command), [str(command), "--left", str(left), "--right", str(right), "--data", str(data)], env)
    fcntl.ioctl(master, termios.TIOCSWINSZ, struct.pack("HHHH", 18 if args.narrow_long_review else 24,
                                                       60 if args.narrow_long_review else 80, 0, 0))
    check("installed Mac panels started", wait("ACTIVE", 60))
    check("payload listed", wait("payload.bin", 60))
    send(b"\x1bOF")  # End focuses the only file after ../.
    send(b"\x1b[15;3~")  # Alt+F5.
    check("Pack review opened", wait("PACK / NEW ARCHIVE"))
    ready = False
    if args.expect_unavailable:
        refused = wait("launcher", 60)
        check("missing launcher refused Pack", refused, " | ".join(row.strip() for row in screen.display if row.strip()))
        print("REFUSAL_SCREEN " + " | ".join(row.strip() for row in screen.display if row.strip()), flush=True)
        check("refusal names the launcher", "launcher" in view().lower() and "Pack unavailable" in view())
        send(b"\r")
        check("refusal created no archive or journal", not list(right.iterdir()) and not journals())
        with source.open("rb") as remaining:
            check("refusal preserved the source", hashlib.file_digest(remaining, "sha256").hexdigest() == source_hash.hexdigest())
    else:
        ready = wait("Ready to pack this exact selection.", 60)
        check("confined worker admitted", ready, " | ".join(row.strip() for row in screen.display if row.strip()))
    if ready:
        if args.narrow_long_review:
            check("ready Pack action is visible", wait("Enter Pack", 10))
            check("full-path key is visible", "F3 Paths" in view())
            send(b"\x1bOR")  # F3 opens exact paths.
            check("Pack path detail opened", wait("PACK / ROOT", 10) and wait("F3 Review", 10))
            print("REVIEW_SCREEN " + " | ".join(row.strip() for row in screen.display if row.strip()), flush=True)
            flat = "".join(view().split())
            check("complete source is inspectable", str(source) in flat)
            check("complete destination is inspectable", str(target) in flat)
            check("detail cannot submit", "F3 Review" in view())
            send(b"\x1b")
            check("review cancellation wrote nothing", not list(right.iterdir()) and not journals())
        else:
            check("review names the destination folder", str(right) in view())
    if ready and not args.narrow_long_review:
        observer.start()
        send(b"\r")
        check("Pack returns to panels", wait("ACTIVE", 30))
        deadline = time.monotonic() + 120
        while time.monotonic() < deadline:
            pump(0.1)
            records = journals()
            if target.is_file() and len(records) == 1 and records[0] and records[0][-1].get("t") == "end":
                break
        check("archive published", target.is_file())
        records = journals()
        check("one archive journal completed", len(records) == 1 and bool(records[0]) and records[0][-1].get("state") == "Completed",
              str(records)[-400:])
        if target.is_file():
            with zipfile.ZipFile(target) as archive, archive.open("payload.bin") as entry:
                packed_hash = hashlib.file_digest(entry, "sha256").hexdigest()
            check("packed bytes match the source", packed_hash == source_hash.hexdigest())
        with source.open("rb") as remaining:
            check("source remains unchanged", hashlib.file_digest(remaining, "sha256").hexdigest() == source_hash.hexdigest())
        check("no staging residue", sorted(path.name for path in right.iterdir()) == ["payload.zip"])
        print("WORKER_ROLES " + ",".join(sorted(seen_roles)), flush=True)
    if "PACK / NEW ARCHIVE" in view():
        send(b"\x1b")
    send(b"\x1b[21~")  # F10.
    deadline = time.monotonic() + 30
    while time.monotonic() < deadline:
        ended, status = os.waitpid(pid, os.WNOHANG)
        if ended:
            reaped = True
            check("clean terminal exit", os.waitstatus_to_exitcode(status) == 0, str(status))
            break
        pump(0.05, allow_eof=True)
    else:
        check("clean terminal exit", False, "F10 did not exit")
    print("RESULT " + ("PASS" if passed else "FAIL"), flush=True)
finally:
    stop_observer.set()
    if observer.is_alive():
        observer.join(3)
    if pid is not None and not reaped:
        try:
            os.kill(pid, signal.SIGKILL)
        except ProcessLookupError:
            pass
        try:
            os.waitpid(pid, 0)
        except ChildProcessError:
            pass
    if master is not None:
        os.close(master)
    if root.parent == Path("/private/tmp") and root.name.startswith("filecat-mac-pack-") and not root.is_symlink():
        shutil.rmtree(root)
sys.exit(0 if passed else 1)
