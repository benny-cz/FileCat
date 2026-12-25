#!/usr/bin/env python3
"""Installed encrypted 7z F4 check on private Ubuntu and macOS PTYs.

Ubuntu: FILECAT_DISPOSABLE_MACHINE=1 FILECAT_PYTE_PATH=<pyte folder> \
  python3 test-installed-encrypted-edit.py /usr/bin/filecat-tui fixtures/EncryptedEdit.7z
macOS: FILECAT_MAC_PRIVATE_TEST=1 FILECAT_PYTE_PATH=<pyte folder> \
  python3 test-installed-encrypted-edit.py <extracted-apphost> fixtures/EncryptedEdit.7z
Set FILECAT_PTY_COLUMNS=60 FILECAT_PTY_ROWS=18 for the narrow review lane.

The public fixture uses the synthetic password below. The test only touches its
own private /tmp tree and checks the physical archive, journal and F3 readback.
"""
import fcntl
import hashlib
import json
import os
import pty
import select
import shutil
import signal
import struct
import sys
import tempfile
import termios
import time

if len(sys.argv) != 3:
    sys.exit("Expected <installed filecat-tui> <public encrypted 7z fixture>.")
mac = sys.platform == "darwin"
if mac and os.environ.get("FILECAT_MAC_PRIVATE_TEST") != "1":
    sys.exit("Set FILECAT_MAC_PRIVATE_TEST=1 on the private Mac test host.")
if not mac and (sys.platform != "linux" or os.environ.get("FILECAT_DISPOSABLE_MACHINE") != "1"):
    sys.exit("Set FILECAT_DISPOSABLE_MACHINE=1 on a disposable Ubuntu test machine.")
if not os.environ.get("FILECAT_PYTE_PATH"):
    sys.exit("Set FILECAT_PYTE_PATH to the installed pyte package directory.")
sys.path.insert(0, os.environ["FILECAT_PYTE_PATH"])
import pyte

command, source_fixture = sys.argv[1:]
if not os.path.isfile(command) or not os.path.isfile(source_fixture):
    sys.exit("The installed command or encrypted fixture is missing.")
if mac and not os.path.isfile(os.path.join(os.path.dirname(command), "FileCatArchiveWorker")):
    sys.exit("The extracted Mac package has no archive-worker launcher.")
fixture_sha256 = "0986cea8be657b1806ea6b494de81a217693cf6cfab7f827112e14f6d28818d3"
with open(source_fixture, "rb") as source:
    if hashlib.file_digest(source, "sha256").hexdigest() != fixture_sha256:
        sys.exit("The encrypted fixture differs from the reviewed public vector.")
password = " Public browsing é 🔐 "
columns = int(os.environ.get("FILECAT_PTY_COLUMNS", "100"))
height = int(os.environ.get("FILECAT_PTY_ROWS", "30"))
if not 60 <= columns <= 160 or not 18 <= height <= 50:
    sys.exit("PTY dimensions must be 60–160 columns and 18–50 rows.")
root = tempfile.mkdtemp(prefix="filecat-encrypted-edit-", dir="/private/tmp" if mac else "/tmp")
os.chmod(root, 0o700)
home, data, left, right = (os.path.join(root, name) for name in ("home", "data", "left", "right"))
for path in (home, data, left, right):
    os.mkdir(path, 0o700)
archive = os.path.join(left, "encrypted.7z")
shutil.copyfile(source_fixture, archive)
before = hashlib.sha256(open(archive, "rb").read()).hexdigest()
editor = os.path.join(root, "editor")
with open(editor, "w") as output:
    output.write("#!/bin/sh\nprintf 'encrypted archive F4 after\\n' > \"$1\"\n")
os.chmod(editor, 0o700)

screen = pyte.Screen(columns, height)
stream = pyte.ByteStream(screen)
raw = bytearray()
if mac:
    argv = [command, "--left", left, "--right", right, "--data", data]
    child_env = dict(os.environ, HOME=home, TMPDIR=root, EDITOR=editor,
                     TERM="xterm-256color", LANG="en_US.UTF-8", FILECAT_UI_LANGUAGE="en",
                     XDG_CONFIG_HOME=os.path.join(home, ".config"),
                     XDG_DATA_HOME=os.path.join(home, ".local", "share"))
else:
    argv = ["/usr/bin/systemd-run", "--user", "--pty", "--wait", "--collect",
            "--setenv=HOME=" + home, "--setenv=EDITOR=" + editor,
            "--setenv=LANG=C.UTF-8", "--setenv=TERM=xterm-256color", "--setenv=FILECAT_UI_LANGUAGE=en",
            command, "--left", left, "--right", right, "--data", data]
    child_env = dict(os.environ, TERM="xterm-256color")
pid, master = pty.fork()
if pid == 0:
    fcntl.ioctl(0, termios.TIOCSWINSZ, struct.pack("HHHH", height, columns, 0, 0))
    os.execve(argv[0], argv, child_env)
fcntl.ioctl(master, termios.TIOCSWINSZ, struct.pack("HHHH", height, columns, 0, 0))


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


def shown():
    return "\n".join(screen.display)


def wait(fragment, seconds=30):
    end = time.monotonic() + seconds
    while time.monotonic() < end:
        pump(0.1)
        if fragment in shown():
            return True
    print("TIMEOUT", repr(fragment), "SCREEN\n" + shown(), flush=True)
    return False


def send(value):
    os.write(master, value)
    pump(0.2)


def unlock():
    assert wait("Password >"), "password prompt absent"
    send(b"\x1b[200~" + password.encode("utf-8") + b"\x1b[201~")
    assert password not in shown(), "password echoed"
    send(b"\r")


def inspect_paths(stage, archive_hash):
    assert "F3 Paths" in shown(), "complete-path inspection hint absent"
    send(b"\x1bOR")  # The evidence page cannot submit a commit.
    assert wait("PRIVATE ARCHIVE / PATHS"), "full-path inspection did not open"
    assert archive in "".join(line.rstrip() for line in screen.display), "complete archive path not inspectable"
    assert "Enter cannot commit" in shown(), "read-only detail warning absent"
    send(b"\x1bOF")  # End of scrollable evidence.
    assert "BASE MEMBER SHA-256" in shown(), "complete member hash not inspectable"
    if archive_hash:
        assert "REVIEWED ARCHIVE SHA-256" in shown(), "reviewed archive hash not inspectable"
    send(b"\r")
    assert "PRIVATE ARCHIVE / PATHS" in shown() and not journals(), "detail submitted a job"
    send(b"\x1b")
    assert wait(stage), "private edit review not restored"


def journals():
    found = []
    for folder, _, names in os.walk(data):
        for name in names:
            if name.startswith("job-") and name.endswith(".fcj"):
                with open(os.path.join(folder, name), encoding="utf-8") as source:
                    found.append([json.loads(line.partition(" ")[2]) for line in source if line.strip()])
    return found


passed = False
try:
    assert wait("encrypted.7z") and wait("ACTIVE"), "panels/listing absent"
    print("PASS installed panels and encrypted archive listed", flush=True)
    send(b"\x1bOF")  # End
    send(b"\r")
    assert wait("UNLOCK ARCHIVE"), "archive read prompt absent"
    print("PASS encrypted archive read requested a masked password", flush=True)
    unlock()
    assert wait("private.bin"), "encrypted member not listed"
    print("PASS exact encrypted member listed", flush=True)
    send(b"\x1bOF")
    send(b"\x1bOS")  # F4
    assert wait("PRIVATE ARCHIVE EDIT"), "F4 did not open"
    unlock()
    assert wait("Working copy: Unchanged"), "private edit did not become ready"
    inspect_paths("Working copy: Unchanged", archive_hash=False)
    assert hashlib.sha256(open(archive, "rb").read()).hexdigest() == before and not journals()
    print("PASS private copy prepared with full paths and no archive or journal write", flush=True)
    send(b"\r")  # Editor writes only private copy.
    assert wait("Working copy: Modified", 30), "editor did not return modified copy"
    assert hashlib.sha256(open(archive, "rb").read()).hexdigest() == before and not journals()
    print("PASS editor changed private copy only", flush=True)
    send(b"\r")  # Review Commit; password lifetime deliberately requires a fresh answer.
    unlock()
    assert wait("Enter Commit after review", 30), "complete Commit review absent"
    inspect_paths("Enter Commit after review", archive_hash=True)
    assert hashlib.sha256(open(archive, "rb").read()).hexdigest() == before
    print("PASS complete encrypted Commit review and F3 evidence kept archive unchanged", flush=True)
    send(b"\r")
    assert wait("Commit the edit to the archive? Y commits it"), "Commit confirmation absent"
    assert hashlib.sha256(open(archive, "rb").read()).hexdigest() == before and not journals()
    send(b"Y")
    end = time.monotonic() + 90
    while time.monotonic() < end:
        pump(0.1)
        rows = journals()
        if len(rows) == 1 and rows[0] and rows[0][-1].get("t") == "end":
            break
    rows = journals()
    assert len(rows) == 1 and rows[0][-1].get("state") == "Completed", str(rows)[:500]
    assert hashlib.sha256(open(archive, "rb").read()).hexdigest() != before
    print("PASS one Completed journal and changed encrypted archive", flush=True)
    send(b"\x1b")  # Back to panels.
    assert wait("ACTIVE"), "panels not restored"
    send(b"\x1bOF")  # Focus the reviewed member.
    send(b"\x1bOR")  # The old encrypted read view was retired at Commit.
    assert wait("Refresh or reopen") and wait("enter its password."), "password lifetime guidance absent"
    send(b"\x1b")
    assert wait("ACTIVE"), "panels not restored after retired-view guidance"
    send(b"\x7f")  # Backspace to outer folder.
    assert wait("encrypted.7z"), "outer archive folder not restored"
    send(b"\x1bOF")
    send(b"\r")
    assert wait("UNLOCK ARCHIVE"), "fresh archive view did not request password"
    unlock()
    assert wait("private.bin"), "committed encrypted member not listed"
    send(b"\x1bOF")
    send(b"\x1bOR")  # F3 reads the committed member through a fresh archive view.
    assert wait("encrypted archive F4 after", 30), "committed member bytes were not visible"
    print("PASS installed F3 readback showed exact committed member text", flush=True)
    send(b"\x1b")
    assert wait("ACTIVE"), "panels not restored after F3"
    send(b"\x1b[21~")  # F10
    end = time.monotonic() + 10
    while time.monotonic() < end:
        finished, status = os.waitpid(pid, os.WNOHANG)
        if finished:
            assert os.waitstatus_to_exitcode(status) == 0, status
            break
        pump(0.1)
    else:
        raise AssertionError("installed terminal did not exit")
    assert not os.listdir(right), "unexpected target-side writes"
    print("PASS clean exit and no target-side write", flush=True)
    print("RESULT PASS", flush=True)
    passed = True
except Exception as error:
    print("FIXTURE_ROOT", root, flush=True)
    print("RESULT FAIL", repr(error), "SCREEN\n" + shown(), flush=True)
    try:
        os.kill(pid, signal.SIGTERM)
        deadline = time.monotonic() + 2
        while time.monotonic() < deadline:
            finished, _ = os.waitpid(pid, os.WNOHANG)
            if finished:
                break
            time.sleep(0.05)
        else:
            os.kill(pid, signal.SIGKILL)
            deadline = time.monotonic() + 2
            while time.monotonic() < deadline:
                finished, _ = os.waitpid(pid, os.WNOHANG)
                if finished:
                    break
                time.sleep(0.05)
    except (OSError, ChildProcessError):
        pass
    raise
finally:
    os.close(master)
    if passed:
        shutil.rmtree(root)
