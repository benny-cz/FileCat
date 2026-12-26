#!/usr/bin/env python3
"""Exercise reviewed terminal hex changes against real files in a private Linux PTY.

Usage: python3 pty-hex-edit.py /path/to/human-check/filecat-tui
Set FILECAT_PYTE_PATH if pyte is installed outside the interpreter's site packages.
"""
import fcntl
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
    root = tempfile.mkdtemp(prefix="filecat-hex-pty-", dir="/tmp")
    paths = {name: os.path.join(root, name) for name in ("home", "data", "left", "right")}
    for path in paths.values():
        os.mkdir(path, 0o700)
    source = Path(paths["left"]) / "notes.bin"
    copy = Path(paths["left"]) / "notes (edited).bin"
    source.write_bytes(b"ABC")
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
        print(("PASS " if condition else "FAIL ") + label, flush=True)
        if not condition:
            print(frame(), flush=True)
        passed &= bool(condition)

    try:
        check("panels listed", wait_for("notes.bin"))
        key(b"\x1bOF")  # End
        key(b"x")
        check("hex editor opened", wait_for("HEX PATCH / LOCAL") and "41 42 43" in frame())
        key(b"e")
        key(b"ff")
        key(b"\r")
        check("original and replacement reviewed", wait_for("41 → FF") and source.read_bytes() == b"ABC")
        key(b"\r")
        check("staged without a disk write", wait_for("1 changed") and source.read_bytes() == b"ABC")
        key(b"s")
        check("exact original save reviewed", wait_for("SAVE ORIGINAL") and str(source) in frame())
        key(b"\r")
        check("in-place save verified", wait_for("Saved, flushed") and source.read_bytes() == b"\xffBC")
        key(b"e")
        key(b"ee")
        key(b"\r")
        check("second value reviewed", wait_for("42 → EE"))
        key(b"\r")
        key(b"a")
        check("new name offered", wait_for("notes (edited).bin"))
        key(b"\r")
        check("new source and destination reviewed before write", wait_for("CREATE NEW COPY") and
              "NEW FILE" in frame() and wait_for("Enter Create exact new file") and not copy.exists())
        key(b"\r")
        check("new copy has edited bytes", wait_for("Created and verified") and
              copy.read_bytes() == b"\xff\xeeC" and source.read_bytes() == b"\xffBC")
        key(b"\x1b")
        check("unsaved original is retained until discard", wait_for("Discard 1 unsaved"))
        key(b"d")
        check("returned to panels", wait_for("ACTIVE"))
        key(b"y")
        check("recovery list is available without a selected file", wait_for("HEX RECOVERY") and
              wait_for("No interrupted hex saves"))
        key(b"\x1b")
        check("recovery list returns to panels", wait_for("ACTIVE"))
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
        check("no incomplete recovery journal", not list(Path(paths["data"]).rglob("hex-*.fcj")))
    finally:
        if status is None:
            os.kill(pid, signal.SIGTERM)
            os.waitpid(pid, 0)
        os.close(master)
        shutil.rmtree(root)
    return 0 if passed else 1


if __name__ == "__main__":
    sys.exit(main(os.path.abspath(sys.argv[1])))
