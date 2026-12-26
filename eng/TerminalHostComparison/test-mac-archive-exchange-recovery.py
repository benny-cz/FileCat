#!/usr/bin/env python3
"""Stop a real Mac archive exchange after publication and exercise terminal backup-removal approval.

Run only on the private Mac test host with FILECAT_MAC_PRIVATE_TEST=1 and FILECAT_PYTE_PATH set to pyte/wcwidth.
The exact-source CoreCrashHarness and WorkerProbe create a real APFS exchange in one owner-only fixture; the driver kills
only that fixture's process group at the durable Exchanged checkpoint. Its journal is copied into the terminal's private
profile, as in the desktop recovery test, so the real terminal review can inspect and resolve the retained version.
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
import tarfile
import tempfile
import termios
import time

if sys.platform != "darwin" or os.environ.get("FILECAT_MAC_PRIVATE_TEST") != "1":
    sys.exit("Run only on the private Mac test host with FILECAT_MAC_PRIVATE_TEST=1")
sys.path.insert(0, os.environ["FILECAT_PYTE_PATH"])
import pyte

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("command", help="absolute real path to the extracted filecat-tui apphost")
parser.add_argument("harness", help="exact-source FileCat.CoreCrashHarness.dll")
parser.add_argument("probe", help="exact-source FileCat.WorkerProbe.dll")
args = parser.parse_args()
for path in (args.command, args.harness, args.probe):
    if not os.path.isabs(path) or os.path.realpath(path) != path or not os.path.isfile(path):
        parser.error("every executable input must be an existing physical absolute path: " + path)
if not os.access(args.command, os.X_OK):
    parser.error("the packaged apphost is not executable")

root = tempfile.mkdtemp(prefix="filecat-mac-exchange-recovery-", dir="/private/tmp")
os.chmod(root, 0o700)
home, data, left, temp = (os.path.join(root, name) for name in ("home", "data", "left", "temp"))
for directory in (home, data, left, temp):
    os.mkdir(directory, 0o700)
archive = os.path.join(root, "original.tar")
source = os.path.join(root, "added.bin")
old_member = b"kept member"
added_member = b"added by the crashed update"
with tarfile.open(archive, "w", format=tarfile.PAX_FORMAT) as output:
    entry = tarfile.TarInfo("kept.txt")
    entry.mode = 0o644
    entry.mtime = 1700000000
    entry.size = len(old_member)
    import io
    output.addfile(entry, io.BytesIO(old_member))
os.chmod(archive, 0o640)
with open(source, "wb") as output:
    output.write(added_member)
os.chmod(source, 0o600)
os.utime(source, (1700000002, 1700000002))
with open(archive, "rb") as original:
    old_hash = hashlib.file_digest(original, "sha256").hexdigest()
source_hash = hashlib.sha256(added_member).hexdigest()

ok = True
child = None
master = None
screen = None
stream = None
crash = None


def check(label, passed, detail=""):
    global ok
    print(("PASS " if passed else "FAIL ") + label + (" (" + str(detail)[:500] + ")" if detail and not passed else ""), flush=True)
    ok &= bool(passed)


def digest(path):
    with open(path, "rb") as content:
        return hashlib.file_digest(content, "sha256").hexdigest()


def records(path):
    with open(path, encoding="utf-8") as content:
        return [json.loads(line.partition(" ")[2]) for line in content if line.strip()]


def view():
    return "\n".join(screen.display) if screen else ""


def pump(seconds):
    if master is None:
        return
    deadline = time.monotonic() + seconds
    while time.monotonic() < deadline:
        ready, _, _ = select.select([master], [], [], 0.05)
        if not ready:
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
    deadline = time.monotonic() + seconds
    while time.monotonic() < deadline:
        pump(0.1)
        if fragment in view():
            return True
    print("TIMEOUT", repr(fragment), "\n" + view(), flush=True)
    return False


def send(keys):
    os.write(master, keys)
    pump(0.25)


def resize(columns, lines):
    screen.resize(lines=lines, columns=columns)
    fcntl.ioctl(master, termios.TIOCSWINSZ, struct.pack("HHHH", lines, columns, 0, 0))
    os.kill(child, signal.SIGWINCH)
    pump(0.5)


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
        os.execve(args.command, [args.command, "--left", left, "--right", root, "--data", data], env)
    fcntl.ioctl(master, termios.TIOCSWINSZ, struct.pack("HHHH", 24, 80, 0, 0))


def wait_exit(seconds=30):
    global child, master
    deadline = time.monotonic() + seconds
    while time.monotonic() < deadline and child is not None:
        pump(0.1)
        done, status = os.waitpid(child, os.WNOHANG)
        if done:
            child = None
            os.close(master)
            master = None
            return status
    return None


try:
    runtime = "/Users/benny/.dotnet/dotnet"
    crash = subprocess.Popen([runtime, args.harness, "--archive-unix-exchange-crash", root,
                              "after:Exchanged", args.probe], stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                             stderr=subprocess.PIPE, text=True, start_new_session=True)
    ready, _, _ = select.select([crash.stdout], [], [], 120)
    checkpoint = crash.stdout.readline().strip() if ready else ""
    check("real exchange reached durable Exchanged checkpoint",
          checkpoint.startswith("archive-unix-exchange-checkpoint:after:Exchanged:") and crash.poll() is None,
          checkpoint + " " + (crash.stderr.read() if crash.poll() is not None else ""))
    if crash.poll() is None:
        os.killpg(crash.pid, signal.SIGKILL)
        crash.wait(timeout=30)
    check("fixture process group terminated", crash.poll() is not None and crash.returncode != 0)
    journal_dir = os.path.join(root, "journals")
    originals = [os.path.join(journal_dir, name) for name in os.listdir(journal_dir) if name.endswith(".fcj")]
    check("one unfinished exchange journal", len(originals) == 1 and records(originals[0])[-1].get("t") != "end")
    exchange = [row for row in records(originals[0]) if row.get("t") == "archive-exchange-update"][-1]
    private = exchange["privateDirectory"]
    backup = exchange["stage"]
    check("exchange published and retained previous version",
          exchange["phase"] == "Exchanged" and exchange["published"] is not None and
          os.path.isdir(private) and os.path.isfile(backup) and
          os.path.commonpath([root, private, backup]) == root)
    check("private backup equals old archive", digest(backup) == old_hash)
    new_hash = digest(archive)
    check("public archive changed", new_hash != old_hash)
    with tarfile.open(archive) as current:
        check("public TAR keeps old and added members", current.extractfile("kept.txt").read() == old_member and
              current.extractfile("added.bin").read() == added_member)
    check("input source unchanged", digest(source) == source_hash)

    terminal_journals = os.path.join(data, "local", "journal")
    os.makedirs(terminal_journals, mode=0o700)
    journal = os.path.join(terminal_journals, os.path.basename(originals[0]))
    shutil.copy2(originals[0], journal)
    before_journal = digest(journal)
    launch()
    check("packaged Mac terminal opens private PTY", wait("ACTIVE", 60))
    send(b"\x1b[24~")  # F12.
    send(b"i")
    check("exchange cleanup is offered", wait("C Review exact archive cleanup"), view())
    send(b"c")
    check("exchange review opens", wait("Exact archive recovery"), view())
    check("review discloses published update and B gate",
          "The recorded update is public" in view() and "PROTOCOL  Exchange cleanup" in view() and
          "B Acknowledge" in view(), view())
    check("backup-removal warning stays visible above 80-column path evidence",
          "CAUTION · B acknowledges, then D removes the retained previous archive version." in screen.display[1],
          view())
    resize(60, 18)
    check("backup-removal warning and B gate stay visible at 60 columns",
          wait("CAUTION · B acknowledges; D removes previous version", 10) and "B Acknowledge" in view(), view())
    resize(80, 24)
    check("review kept public, backup and journal unchanged",
          digest(archive) == new_hash and digest(backup) == old_hash and digest(journal) == before_journal)
    send(b"d")
    check("D alone refuses backup deletion", wait("Press B, then D"), view())
    check("D refusal kept both versions and open journal",
          digest(archive) == new_hash and digest(backup) == old_hash and digest(journal) == before_journal)
    send(b"\x1b")
    check("Esc keeps previous version", wait("no cleanup was approved") and digest(backup) == old_hash)
    send(b"c")
    check("review reopens with B gate", wait("B Acknowledge"), view())
    send(b"b")
    check("B acknowledges old-version removal", wait("Retained previous version acknowledged"), view())
    check("B alone still keeps both versions", digest(archive) == new_hash and digest(backup) == old_hash)
    send(b"d")
    check("explicit B then D finishes native exchange cleanup", wait("Exact native archive cleanup finished", 60), view())
    check("public version unchanged after cleanup", digest(archive) == new_hash)
    check("previous version and private folder removed", not os.path.exists(backup) and not os.path.exists(private))
    ending = records(journal)
    check("journal records Completed exchange and end", any(row.get("t") == "archive-exchange-update" and
          row.get("phase") == "Completed" for row in ending) and ending[-1].get("t") == "end")
    check("input source still unchanged", digest(source) == source_hash)
    send(b"\x1b[21~")  # F10.
    status = wait_exit(30)
    check("terminal exits normally", status is not None and os.WIFEXITED(status) and os.WEXITSTATUS(status) == 0)
finally:
    if crash is not None and crash.poll() is None:
        os.killpg(crash.pid, signal.SIGKILL)
        crash.wait(timeout=30)
    if child is not None:
        try:
            os.kill(child, signal.SIGKILL)
        except ProcessLookupError:
            pass
        wait_exit(15)
    if os.path.dirname(root) == "/private/tmp" and os.path.basename(root).startswith("filecat-mac-exchange-recovery-") and not os.path.islink(root):
        shutil.rmtree(root)

print("RESULT " + ("PASS" if ok else "FAIL"), flush=True)
sys.exit(0 if ok else 1)
