#!/usr/bin/env python3
"""Exercise read-only disk-image undelete in a private Linux PTY.

Usage: python3 pty-image-recovery.py /path/to/filecat-tui
Set FILECAT_PYTE_PATH when pyte lives outside the interpreter's site packages.
"""
import fcntl
import gzip
import hashlib
import os
from pathlib import Path
import pty
import select
import shutil
import signal
import struct
import sys
import tempfile
import termios
import time

if os.environ.get("FILECAT_PYTE_PATH"):
    sys.path.insert(0, os.environ["FILECAT_PYTE_PATH"])
import pyte


def main(binary):
    root = Path(tempfile.mkdtemp(prefix="filecat-image-pty-", dir="/tmp"))
    paths = {name: root / name for name in ("home", "data", "left", "right")}
    for path in paths.values():
        path.mkdir(mode=0o700)
    packed = Path(__file__).resolve().parents[2] / "tests/FileCat.Core.Tests/TestData/Recovery/fat12.img.gz"
    image = paths["left"] / "deleted.img"
    with gzip.open(packed, "rb") as source, image.open("wb") as output:
        shutil.copyfileobj(source, output)
    source_hash = hashlib.sha256(image.read_bytes()).digest()
    expected = b"".join(f"tiny.txt:{i:08d}\n".encode() for i in range(8))[:60]
    recovered = paths["right"] / "tiny.txt"

    screen = pyte.Screen(100, 30)
    stream = pyte.ByteStream(screen)
    transcript = bytearray()
    pid, master = pty.fork()
    if pid == 0:
        env = {
            "HOME": str(paths["home"]), "XDG_CONFIG_HOME": str(paths["home"] / ".config"),
            "XDG_DATA_HOME": str(paths["home"] / ".local" / "share"),
            "TERM": "xterm-256color", "LANG": "C.UTF-8", "PATH": "/usr/bin:/bin", "FILECAT_UI_LANGUAGE": "en",
        }
        os.execve(binary, [binary, "--human-check", "--left", str(paths["left"]),
                          "--right", str(paths["right"]), "--data", str(paths["data"])], env)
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

    def wait_until(predicate, timeout=15):
        end = time.monotonic() + timeout
        while time.monotonic() < end:
            pump(0.1)
            if predicate():
                return True
        return False

    def key(data):
        os.write(master, data)
        pump(0.2)

    def journals():
        return sorted(paths["data"].rglob("job-*.fcj"))

    def check(label, condition):
        nonlocal passed
        print(("PASS " if condition else "FAIL ") + label, flush=True)
        if not condition:
            print(frame(), flush=True)
        passed &= bool(condition)

    try:
        check("image listed", wait_for("deleted.img"))
        key(b"\x1bOF")  # End
        key(b"r")
        check("image volumes", wait_for("Volume 1"))
        key(b"\x1bOF")
        key(b"\r")
        check("deleted entries", wait_for("tiny.txt"))
        key(b"s")
        key(b"tiny.txt")
        key(b"\r")
        check("exact item focused", wait_for(">  tiny.txt"))
        key(b"\x1bOR")  # F3
        check("read-only content", wait_for("tiny.txt:0000"))
        key(b"\x1b")
        key(b"\x1b[15~")  # F5
        check("review ready", wait_for("RECOVER / IMAGE") and wait_for("Ready."))
        key(b"\x1bOR")
        check("reviewed source evidence", wait_for("Recoverable") and "DESTINATION" in frame())
        key(b"\x1b")  # leave review without a write
        check("cancel left no output", not recovered.exists() and not journals())
        key(b"\x1b[15~")
        check("second review ready", wait_for("RECOVER / IMAGE") and wait_for("Ready."))
        key(b"\r")
        check("recovered exact bytes", wait_until(lambda: recovered.exists() and recovered.read_bytes() == expected))
        check("journal completed", wait_until(lambda: len(journals()) == 1 and
              b'"state":"Completed"' in journals()[0].read_bytes()))
        check("image unchanged", hashlib.sha256(image.read_bytes()).digest() == source_hash)
        key(b"\x1b[24~")  # F12
        check("outcome visible", wait_for("Recover 1 item(s) from deleted.img"))
        key(b"\x1b[21~")  # F10
        end = time.monotonic() + 15
        while time.monotonic() < end:
            pump(0.1)
            done, observed = os.waitpid(pid, os.WNOHANG)
            if done:
                status = observed
                break
        check("exit 0", status is not None and os.WIFEXITED(status) and os.WEXITSTATUS(status) == 0)
        check("keyboard mode restored", transcript.rfind(b"\x1b[?1l") > transcript.rfind(b"\x1b[?1h"))
        check("alternate screen left", transcript.rfind(b"\x1b[?1049l") > transcript.rfind(b"\x1b[?1049h"))
    finally:
        if status is None:
            os.kill(pid, signal.SIGTERM)
            os.waitpid(pid, 0)
        os.close(master)
        shutil.rmtree(root)
    return passed


if __name__ == "__main__":
    sys.exit(0 if main(os.path.abspath(sys.argv[1])) else 1)
