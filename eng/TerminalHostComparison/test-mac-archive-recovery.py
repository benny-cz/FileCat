#!/usr/bin/env python3
"""Crash a private macOS TAR writer after it has a private stage, then review and discard it in a real PTY.

Run only on the private Mac test host with FILECAT_MAC_PRIVATE_TEST=1 and FILECAT_PYTE_PATH set to a private
pyte/wcwidth extraction. Every source, profile, archive and journal is created inside an owner-only APFS fixture.
"""
import argparse
import fcntl
import hashlib
import json
import os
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

if sys.platform != "darwin" or os.environ.get("FILECAT_MAC_PRIVATE_TEST") != "1":
    sys.exit("Run only on the private Mac test host with FILECAT_MAC_PRIVATE_TEST=1")
sys.path.insert(0, os.environ["FILECAT_PYTE_PATH"])
import pyte

parser = argparse.ArgumentParser()
parser.add_argument("command", help="absolute real path to the extracted filecat-tui apphost")
args = parser.parse_args()
COMMAND = args.command
if not os.path.isabs(COMMAND) or os.path.realpath(COMMAND) != COMMAND or not os.access(COMMAND, os.X_OK):
    parser.error("the apphost must have an exact physical absolute executable path")

root = tempfile.mkdtemp(prefix="filecat-mac-archive-recovery-", dir="/private/tmp")
os.chmod(root, 0o700)
home, data, left, right, temp = (os.path.join(root, name) for name in ("home", "data", "left", "right", "temp"))
for path in (home, data, left, right, temp):
    os.mkdir(path, 0o700)
source = os.path.join(left, "payload.bin")
source_digest = hashlib.sha256()
with open(source, "wb") as output:
    for _ in range(192):
        chunk = os.urandom(1024 * 1024)
        output.write(chunk)
        source_digest.update(chunk)
archive = os.path.join(right, "payload.tar")

ok = True
master = None
child = None
screen = None
stream = None
stage = None
stop = threading.Event()
crashed = threading.Event()
crash_problem = []


def check(label, passed, detail=""):
    global ok
    print(("PASS " if passed else "FAIL ") + label + (" (" + str(detail)[:500] + ")" if detail and not passed else ""), flush=True)
    ok &= bool(passed)


def shown():
    return "\n".join(screen.display) if screen else ""


def pump(seconds):
    end = time.monotonic() + seconds
    while time.monotonic() < end and master is not None:
        readable, _, _ = select.select([master], [], [], 0.05)
        if not readable:
            continue
        try:
            chunk = os.read(master, 65536)
        except OSError:
            return
        if not chunk:
            return
        if b"\x1b[6n" in chunk:
            os.write(master, b"\x1b[1;1R")
        stream.feed(chunk)


def wait(fragment, seconds=25):
    end = time.monotonic() + seconds
    while time.monotonic() < end:
        pump(0.1)
        if fragment in shown():
            return True
    print("TIMEOUT waiting for", repr(fragment), "\n", shown(), flush=True)
    return False


def send(sequence):
    os.write(master, sequence)
    pump(0.25)


def journal_rows():
    found = []
    for folder, _, names in os.walk(data):
        for name in names:
            if not (name.startswith("job-") and name.endswith(".fcj")):
                continue
            path = os.path.join(folder, name)
            try:
                with open(path, encoding="utf-8") as source_file:
                    rows = []
                    for line in source_file:
                        if not line.strip():
                            continue
                        try:
                            rows.append(json.loads(line.partition(" ")[2]))
                        except ValueError:
                            break  # Concurrent durable append; retry the next poll.
                    found.append((path, rows))
            except OSError:
                pass
    return found


def fixture_app_pid():
    if child is None:
        return None
    try:
        command = subprocess.check_output(
            ["/bin/ps", "-ww", "-p", str(child), "-o", "command="], text=True, timeout=3).strip()
    except (OSError, subprocess.SubprocessError):
        return None
    return child if COMMAND in command and left in command and right in command and data in command else None


argv = [COMMAND, "--left", left, "--right", right, "--data", data]


def launch():
    global child, master, screen, stream
    screen = pyte.Screen(80, 24)
    stream = pyte.ByteStream(screen)
    child, master = pty.fork()
    if child == 0:
        fcntl.ioctl(0, termios.TIOCSWINSZ, struct.pack("HHHH", 24, 80, 0, 0))
        env = dict(os.environ, HOME=home, TMPDIR=temp, TERM="xterm-256color", LANG="en_US.UTF-8",
                   FILECAT_UI_LANGUAGE="en", XDG_CONFIG_HOME=os.path.join(home, ".config"),
                   XDG_DATA_HOME=os.path.join(home, ".local", "share"))
        os.execve(argv[0], argv, env)
    fcntl.ioctl(master, termios.TIOCSWINSZ, struct.pack("HHHH", 24, 80, 0, 0))


def wait_exit(seconds=30):
    global child, master
    end = time.monotonic() + seconds
    while time.monotonic() < end and child is not None:
        pump(0.1)
        done, status = os.waitpid(child, os.WNOHANG)
        if done:
            child = None
            os.close(master)
            master = None
            return status
    return None


def kill_at_written_stage():
    global stage
    deadline = time.monotonic() + 90
    while time.monotonic() < deadline and not stop.is_set():
        for _, rows in journal_rows():
            candidates = [row for row in rows if row.get("t") == "archive-transaction" and
                          row.get("phase") == "Rebuilding" and row.get("stage")]
            if not candidates:
                continue
            candidate = candidates[-1]["stage"]
            if not os.path.isabs(candidate) or os.path.commonpath([root, candidate]) != root:
                crash_problem.append("Recorded stage escaped the private fixture: " + repr(candidate))
                crashed.set()
                return
            try:
                if os.path.getsize(candidate) < 1024 * 1024:
                    continue
            except OSError:
                continue
            owner = fixture_app_pid()
            if owner is None:
                crash_problem.append("No uniquely identified fixture app was still running")
                crashed.set()
                return
            stage = candidate
            os.kill(owner, signal.SIGKILL)
            crashed.set()
            return
        time.sleep(0.01)
    crash_problem.append("No written Rebuilding stage was observed before the deadline")
    crashed.set()


try:
    launch()
    check("private Mac terminal opens on a PTY", wait("ACTIVE", 60))
    check("large local source listed", wait("payload.bin"))
    send(b"\x1bOF")  # End: focus payload.bin after ../.
    send(b"\x1b[15;3~")  # Alt+F5: Pack.
    check("Pack opens", wait("PACK / NEW ARCHIVE"))
    send(b"\x1bOQ")  # F2: ZIP -> TAR.
    check("TAR and exact destination reviewed", wait("Format  TAR") and wait("payload.tar"), shown())
    check("confinement admission passed", wait("Ready to pack this exact selection.", 30), shown())
    check("no archive or journal before approval", not os.path.exists(archive) and not journal_rows())

    watcher = threading.Thread(target=kill_at_written_stage, daemon=True)
    watcher.start()
    send(b"\r")  # Enter: approve Pack.
    deadline = time.monotonic() + 90
    while time.monotonic() < deadline and not crashed.is_set():
        pump(0.1)
    stop.set()
    watcher.join(2)
    check("killed one fixture writer with a written private stage", crashed.is_set() and stage is not None,
          crash_problem)
    status = wait_exit(30)
    check("writer PTY ended after crash", status is not None)
    rows = journal_rows()
    check("one unfinished archive journal retained", len(rows) == 1 and rows[0][1] and
          rows[0][1][-1].get("t") != "end")
    check("public archive never published", not os.path.exists(archive))
    check("private stage retained with bytes", stage is not None and os.path.isfile(stage) and
          os.path.getsize(stage) >= 1024 * 1024)
    with open(source, "rb") as original:
        check("source bytes unchanged after death", hashlib.file_digest(original, "sha256").hexdigest() ==
              source_digest.hexdigest())

    if ok:
        launch()
        check("same profile restarts", wait("ACTIVE"))
        send(b"\x1b[24~")  # F12.
        send(b"i")  # Interrupted jobs.
        check("recorded Rebuilding phase shown", wait("RECORDED PHASE  Rebuilding"), shown())
        check("native cleanup offered", "C Review exact archive cleanup" in shown(), shown())
        send(b"c")
        check("native cleanup review opens", wait("Exact archive recovery"), shown())
        check("public archive stays and stage removal is disclosed",
              "PUBLIC ARCHIVE" in shown() and "REMOVE AFTER RECHECK" in shown(), shown())
        check("review has not changed stage or journal", stage is not None and os.path.isfile(stage) and
              journal_rows()[0][1][-1].get("t") != "end")
        send(b"\x1b")  # Esc: keep.
        check("Esc keeps every private byte", stage is not None and os.path.isfile(stage) and
              "no cleanup was approved" in shown(), shown())
        send(b"c")
        check("native review reopens", wait("Exact archive recovery"), shown())
        send(b"d")  # D: explicit exact cleanup.
        check("native cleanup reports completion", wait("Exact native archive cleanup finished", 60), shown())
        rows = journal_rows()
        check("journal ends Canceled after unpublished discard", len(rows) == 1 and rows[0][1] and
              rows[0][1][-1].get("t") == "end" and rows[0][1][-1].get("state") == "Canceled", rows)
        check("private stage and creator folder removed", stage is not None and not os.path.exists(stage) and
              not os.path.exists(os.path.dirname(stage)))
        check("public archive still absent", not os.path.exists(archive))
        with open(source, "rb") as original:
            check("source bytes unchanged after cleanup", hashlib.file_digest(original, "sha256").hexdigest() ==
                  source_digest.hexdigest())
        send(b"\x1b[21~")  # F10.
        status = wait_exit(30)
        check("restarted terminal exits normally", status is not None and os.WIFEXITED(status) and
              os.WEXITSTATUS(status) == 0)
finally:
    stop.set()
    owner = fixture_app_pid()
    if owner is not None:
        try:
            os.kill(owner, signal.SIGKILL)
        except ProcessLookupError:
            pass
    if child is not None:
        wait_exit(15)
    if os.path.dirname(root) == "/private/tmp" and os.path.basename(root).startswith("filecat-mac-archive-recovery-") and not os.path.islink(root):
        shutil.rmtree(root)

print("RESULT " + ("PASS" if ok else "FAIL"), flush=True)
sys.exit(0 if ok else 1)
