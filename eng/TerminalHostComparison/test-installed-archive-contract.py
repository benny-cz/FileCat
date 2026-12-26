#!/usr/bin/env python3
"""Exercise the installed Linux archive-add review against physical bytes.

Run only on a disposable VM with FILECAT_DISPOSABLE_MACHINE=1 and
FILECAT_PYTE_PATH pointing at a private pyte/wcwidth extraction.
"""
import argparse
import fcntl
import hashlib
import io
import json
import os
import pty
import select
import shutil
import signal
import struct
import sys
import tarfile
import tempfile
import termios
import time

if os.environ.get("FILECAT_DISPOSABLE_MACHINE") != "1":
    sys.exit("Set FILECAT_DISPOSABLE_MACHINE=1 on the disposable VM")
sys.path.insert(0, os.environ["FILECAT_PYTE_PATH"])
import pyte

parser = argparse.ArgumentParser()
parser.add_argument("command", nargs="?", default="/usr/bin/filecat-tui")
parser.add_argument("--scenario", choices=("skip", "replace", "cancel", "interrupt"), default="skip")
args = parser.parse_args()
COMMAND = args.command
root = tempfile.mkdtemp(prefix="filecat-archive-contract-", dir="/tmp")
os.chmod(root, 0o700)
home, data, left, right = (os.path.join(root, name) for name in ("home", "data", "left", "right"))
for path in (home, data, left, right):
    os.mkdir(path, 0o700)
archive = os.path.join(right, "notes.tar")
with tarfile.open(archive, "w", format=tarfile.USTAR_FORMAT) as tar:
    old = b"original member\n"
    info = tarfile.TarInfo("notes.txt")
    info.size = len(old)
    info.mode = 0o644
    tar.addfile(info, io.BytesIO(old))
with open(os.path.join(left, "notes.txt"), "wb") as out:
    out.write(b"local conflict\n")
if args.scenario == "skip":
    with open(os.path.join(left, "fresh.txt"), "wb") as out:
        out.write(b"fresh bytes\n")
original_hash = hashlib.sha256(open(archive, "rb").read()).hexdigest()

screen = pyte.Screen(80, 24)
stream = pyte.ByteStream(screen)
ok = True


def check(label, passed, detail=""):
    global ok
    print(("PASS " if passed else "FAIL ") + label + (" (" + detail + ")" if detail and not passed else ""), flush=True)
    ok &= bool(passed)


def shown():
    return "\n".join(screen.display)


def pump(seconds):
    end = time.monotonic() + seconds
    while time.monotonic() < end:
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


def journals():
    result = []
    for folder, _, names in os.walk(data):
        for name in names:
            if name.startswith("job-") and name.endswith(".fcj"):
                try:
                    with open(os.path.join(folder, name), encoding="utf-8") as source:
                        result.append([json.loads(line.partition(" ")[2]) for line in source if line.strip()])
                except (OSError, ValueError):
                    pass
    return result


def archive_members():
    with tarfile.open(archive) as tar:
        return {member.name: tar.extractfile(member).read() for member in tar.getmembers() if member.isfile()}


argv = ["/usr/bin/systemd-run", "--user", "--pty", "--wait", "--collect",
        "--setenv=HOME=" + home, "--setenv=LANG=C.UTF-8", "--setenv=TERM=xterm-256color",
        "--setenv=FILECAT_UI_LANGUAGE=en", COMMAND, "--left", left, "--right", right, "--data", data]


def spawn():
    child, terminal = pty.fork()
    if child == 0:
        fcntl.ioctl(0, termios.TIOCSWINSZ, struct.pack("HHHH", 24, 80, 0, 0))
        os.execve(argv[0], argv, dict(os.environ, TERM="xterm-256color"))
    fcntl.ioctl(terminal, termios.TIOCSWINSZ, struct.pack("HHHH", 24, 80, 0, 0))
    return child, terminal


def fixture_app_pids():
    found = []
    for name in os.listdir("/proc"):
        if not name.isdecimal():
            continue
        try:
            with open("/proc/" + name + "/cmdline", "rb") as source:
                command = source.read()
            if command.split(b"\0", 1)[0] == COMMAND.encode() and left.encode() in command and b"--left" in command:
                found.append(int(name))
        except OSError:
            pass
    return found


pid, master = spawn()
try:
    check("installed terminal starts", wait("ACTIVE"))
    check("source and archive listed", wait("fresh.txt" if args.scenario == "skip" else "notes.txt") and
          wait("notes.tar"))
    send(b"\t")  # Destination panel.
    send(b"\x1bOF")  # End focuses notes.tar after ../.
    send(b"\r")
    check("archive opens", wait("notes.txt"))
    send(b"\t")
    if args.scenario == "skip":
        send(b"\x01")  # Ctrl+A marks both local roots.
    else:
        send(b"\x1bOF")  # End focuses the only local file.
    send(b"\x1b[15~")  # F5: add to archive.
    expected_roots = "ROOTS 2 of 2" if args.scenario == "skip" else "ROOTS 1 of 1"
    check("exact root count reviewed", wait("ADD TO ARCHIVE") and wait(expected_roots), shown())
    check("review leaves archive and journal untouched",
          hashlib.sha256(open(archive, "rb").read()).hexdigest() == original_hash and not journals())
    send(b"\x1bOR")  # F3: exact paths.
    paths = "".join(line.strip() for line in screen.display)
    selected = "fresh.txt" if args.scenario == "skip" else "notes.txt"
    check("exact source, archive and member visible", os.path.join(left, selected) in paths and
          archive in paths and "MEMBER" in shown(), shown())
    send(b"\r")  # Return to review without submitting.
    send(b"\x1b")  # Pre-submit cancellation.
    check("pre-submit cancel has no filesystem or journal effect",
          hashlib.sha256(open(archive, "rb").read()).hexdigest() == original_hash and not journals() and
          os.path.isfile(os.path.join(left, "notes.txt")) and
          (args.scenario != "skip" or os.path.isfile(os.path.join(left, "fresh.txt"))))
    send(b"\x1b[15~")
    check("review reopens", wait("ADD TO ARCHIVE") and wait(expected_roots), shown())
    send(b"\x1bOQ")  # F2: Ask -> Skip.
    if args.scenario == "skip":
        check("Skip conflict rule reviewed", wait("CONFLICTS  SKIP"), shown())
    else:
        send(b"\x1bOQ")  # Skip -> Replace.
        check("Replace conflict rule reviewed", wait("CONFLICTS  REPLACE"), shown())
    send(b"\r")
    if args.scenario != "skip":
        send(b"\x1b[24~")  # F12: Operations.
        check("conflict is awaiting a bound decision", wait("Waiting for your decision"), shown())
        send(b"\x1bOF")  # End: latest job.
        send(b"\r")
        check("exact archive conflict shown", wait("Names already in the archive"), shown())
        check("archive still unchanged before decision",
              hashlib.sha256(open(archive, "rb").read()).hexdigest() == original_hash)
        if args.scenario == "interrupt":
            targets = fixture_app_pids()
            check("one fixture-owned app process at conflict decision", len(targets) == 1, str(targets))
            if len(targets) != 1:
                raise RuntimeError("Refusing to signal an ambiguous fixture process")
            os.kill(targets[0], signal.SIGKILL)
            end = time.monotonic() + 15
            ended = None
            while time.monotonic() < end:
                done, result = os.waitpid(pid, os.WNOHANG)
                if done:
                    ended = result
                    break
                pump(0.1)
            check("forced app death ends its service PTY", ended is not None, str(ended))
            if ended is None:
                raise RuntimeError("Refusing to restart while the first service PTY may still be live")
            interrupted = journals()
            check("unfinished archive journal has begin and no end", len(interrupted) == 1 and
                  interrupted[0] and interrupted[0][0].get("t") == "begin" and
                  all(row.get("t") != "end" for row in interrupted[0]), str(interrupted)[:500])
            check("death before decision leaves both sides untouched",
                  hashlib.sha256(open(archive, "rb").read()).hexdigest() == original_hash and
                  open(os.path.join(left, "notes.txt"), "rb").read() == b"local conflict\n")
            os.close(master)
            screen = pyte.Screen(80, 24)
            stream = pyte.ByteStream(screen)
            pid, master = spawn()
            check("same private profile restarts", wait("ACTIVE"))
            send(b"\x1b[24~")  # F12 Operations.
            send(b"i")  # Read-only interrupted jobs.
            check("interrupted archive job appears after restart", wait("INTERRUPTED JOBS / READ ONLY") and
                  wait("Add 1 local root") and "No interrupted jobs found" not in shown(), shown())
            check("recovery inspection does not mutate archive or source",
                  hashlib.sha256(open(archive, "rb").read()).hexdigest() == original_hash and
                  open(os.path.join(left, "notes.txt"), "rb").read() == b"local conflict\n" and
                  all(row.get("t") != "end" for row in journals()[0]))
            send(b"\x1b")  # Leave read-only recovery.
            send(b"\x1b")  # Leave Operations.
        else:
            send(b"c" if args.scenario == "cancel" else b"p")
    if args.scenario != "interrupt":
        end = time.monotonic() + 40
        rows = []
        while time.monotonic() < end:
            pump(0.1)
            entries = journals()
            if len(entries) == 1 and entries[0] and entries[0][-1].get("t") == "end":
                rows = entries[0]
                break
        if not rows:
            print("JOB_TIMEOUT_SCREEN\n" + shown(), flush=True)
    if args.scenario == "skip":
        check("one archive journal ended with skipped conflict", bool(rows) and
              rows[-1].get("state") == "CompletedWithIssues", str(rows[-2:])[:500])
        check("archive contains original conflict and verified new root", archive_members() ==
              {"notes.txt": b"original member\n", "fresh.txt": b"fresh bytes\n"})
        check("both local sources remain byte-exact", open(os.path.join(left, "notes.txt"), "rb").read() ==
              b"local conflict\n" and open(os.path.join(left, "fresh.txt"), "rb").read() == b"fresh bytes\n")
    elif args.scenario == "cancel":
        check("decision cancellation journaled", bool(rows) and rows[-1].get("state") == "Canceled",
              str(rows[-2:])[:500])
        check("decision cancellation preserves old archive and local source",
              hashlib.sha256(open(archive, "rb").read()).hexdigest() == original_hash and
              archive_members() == {"notes.txt": b"original member\n"} and
              open(os.path.join(left, "notes.txt"), "rb").read() == b"local conflict\n")
    elif args.scenario == "replace":
        check("replacement journal ended", bool(rows) and
              rows[-1].get("state") in ("Completed", "CompletedWithIssues"), str(rows[-2:])[:500])
        check("archive physically contains approved replacement", archive_members() ==
              {"notes.txt": b"local conflict\n"})
        check("local source retained after archive copy",
              open(os.path.join(left, "notes.txt"), "rb").read() == b"local conflict\n")
        record_types = {row.get("t") for row in rows}
        check("journal records guarded archive publication",
              {"archive-transaction", "archive-exchange-update"}.issubset(record_types),
              str(sorted(record_types)))
        check("successful replacement leaves no private stage next to archive",
              os.listdir(right) == ["notes.tar"], str(os.listdir(right)))
    if args.scenario in ("replace", "cancel"):
        send(b"\x1b")  # Leave Operations after resolving the decision.
    send(b"\x1b[21~")  # F10.
    end = time.monotonic() + 30
    status = None
    while time.monotonic() < end:
        pump(0.1)
        done, result = os.waitpid(pid, os.WNOHANG)
        if done:
            status = result
            break
    check("terminal and user service exit", status is not None and os.WIFEXITED(status) and
          os.WEXITSTATUS(status) == 0, str(status))
    print("RESULT " + ("PASS" if ok else "FAIL"), flush=True)
finally:
    try:
        os.close(master)
    except OSError:
        pass
    try:
        done, _ = os.waitpid(pid, os.WNOHANG)
        if not done:
            for app in fixture_app_pids():
                try:
                    os.kill(app, signal.SIGTERM)
                except ProcessLookupError:
                    pass
            os.kill(pid, signal.SIGTERM)
            os.waitpid(pid, 0)
    except (ChildProcessError, ProcessLookupError):
        pass
    if not root.startswith("/tmp/filecat-archive-contract-"):
        raise RuntimeError("Refusing to remove unexpected fixture path")
    shutil.rmtree(root)
sys.exit(0 if ok else 1)
