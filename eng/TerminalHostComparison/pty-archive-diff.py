#!/usr/bin/env python3
"""Compare a ZIP and TAR member with a local namesake in isolated Linux PTYs.

Usage: python3 pty-archive-diff.py /path/to/filecat-tui
Set FILECAT_PYTE_PATH when pyte lives outside the interpreter's site packages.
"""
import fcntl
import io
import os
from pathlib import Path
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
import zipfile

if os.environ.get("FILECAT_PYTE_PATH"):
    sys.path.insert(0, os.environ["FILECAT_PYTE_PATH"])
import pyte


def run_case(binary, kind):
    root = tempfile.mkdtemp(prefix="filecat-archive-diff-", dir="/tmp")
    paths = {name: os.path.join(root, name) for name in ("home", "data", "left", "right")}
    for path in paths.values():
        os.mkdir(path, 0o700)
    archive = Path(paths["left"]) / ("bundle." + kind)
    local = Path(paths["right"]) / "notes.txt"
    member_bytes = b"first\nchanged\n"
    local.write_bytes(b"first\nsecond\n")
    if kind == "zip":
        with zipfile.ZipFile(archive, "w") as output:
            output.writestr("notes.txt", member_bytes)
    else:
        with tarfile.open(archive, "w") as output:
            entry = tarfile.TarInfo("notes.txt")
            entry.size = len(member_bytes)
            output.addfile(entry, io.BytesIO(member_bytes))
    before_archive, before_local = archive.read_bytes(), local.read_bytes()
    screen = pyte.Screen(100, 30)
    stream = pyte.ByteStream(screen)
    transcript = bytearray()
    pid, master = pty.fork()
    if pid == 0:
        env = {
            "HOME": paths["home"], "XDG_CONFIG_HOME": os.path.join(paths["home"], ".config"),
            "XDG_DATA_HOME": os.path.join(paths["home"], ".local", "share"),
            "TERM": "xterm-256color", "LANG": "C.UTF-8", "PATH": "/usr/bin:/bin", "FILECAT_UI_LANGUAGE": "en",
        }
        os.execve(binary, [binary, "--human-check", "--left", paths["left"],
                          "--right", paths["right"], "--data", paths["data"]], env)
    fcntl.ioctl(master, termios.TIOCSWINSZ, struct.pack("HHHH", 30, 100, 0, 0))
    status = None
    passed = True

    def frame():
        return "\n".join(screen.display)

    def pump(duration):
        end = time.monotonic() + duration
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
            transcript.extend(chunk)
            if b"\x1b[6n" in chunk:
                os.write(master, b"\x1b[1;1R")
            stream.feed(chunk)

    def wait_for(needle, timeout=15):
        end = time.monotonic() + timeout
        while time.monotonic() < end:
            pump(0.1)
            if needle in frame():
                return True
        return False

    def key(data):
        os.write(master, data)
        pump(0.2)

    def check(label, condition):
        nonlocal passed
        print(("PASS " if condition else "FAIL ") + kind + " " + label, flush=True)
        if not condition:
            print(frame(), flush=True)
        passed &= bool(condition)

    try:
        check("archive listed", wait_for(archive.name))
        key(b"\x1bOF")  # End
        key(b"\r")
        check("member listed", wait_for("notes.txt"))
        pump(0.5)  # The row can precede the final listing-settled notification.
        key(b"\x1bOF")
        key(b"i")
        check("member compared", wait_for("FILE DIFF / TEXT") and wait_for("Changed"))
        key(b"\t")
        check("exact hex available", wait_for("FILE DIFF / HEX") and "Offset 0x" in frame())
        key(b"p")
        check("both paths available", wait_for(str(archive)) and str(local) in frame())
        key(b"\x1b")
        key(b"\x1b")
        check("returned to panels", wait_for("ACTIVE"))
        key(b"\x1b[21~")  # F10
        end = time.monotonic() + 15
        while time.monotonic() < end:
            pump(0.1)
            done, status = os.waitpid(pid, os.WNOHANG)
            if done:
                break
        check("exit 0", status is not None and os.WIFEXITED(status) and os.WEXITSTATUS(status) == 0)
        check("keyboard mode restored", transcript.rfind(b"\x1b[?1l") > transcript.rfind(b"\x1b[?1h"))
        check("alternate screen left", transcript.rfind(b"\x1b[?1049l") > transcript.rfind(b"\x1b[?1049h"))
        check("archive unchanged", archive.read_bytes() == before_archive)
        check("local file unchanged", local.read_bytes() == before_local)
        check("no job journal", not list(Path(paths["data"]).rglob("job-*.fcj")))
    finally:
        if status is None:
            os.kill(pid, signal.SIGTERM)
            os.waitpid(pid, 0)
        os.close(master)
        shutil.rmtree(root)
    return passed


if __name__ == "__main__":
    binary = os.path.abspath(sys.argv[1])
    sys.exit(0 if all(run_case(binary, kind) for kind in ("zip", "tar")) else 1)
