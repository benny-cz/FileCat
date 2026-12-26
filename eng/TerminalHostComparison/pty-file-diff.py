#!/usr/bin/env python3
"""Exercise the local file comparison screen in a real disposable Linux PTY.

Usage: python3 pty-file-diff.py /path/to/human-check/filecat-tui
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
    root = tempfile.mkdtemp(prefix="filecat-diff-pty-", dir="/tmp")
    paths = {name: os.path.join(root, name) for name in ("home", "data", "left", "right")}
    for path in paths.values():
        os.mkdir(path, 0o700)
    left = os.path.join(paths["left"], "notes.txt")
    right = os.path.join(paths["right"], "notes.txt")
    with open(left, "wb") as file:
        file.write(b"first\nsecond\n")
    with open(right, "wb") as file:
        file.write(b"first\r\nchanged\n")
    expected = ((left, b"first\nsecond\n"), (right, b"first\r\nchanged\n"))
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

    def wait_until(predicate, timeout=15):
        end = time.monotonic() + timeout
        while time.monotonic() < end:
            pump(0.1)
            if predicate():
                return True
        return False

    def wait_for(needle, timeout=15):
        return wait_until(lambda: needle in frame(), timeout)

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
        check("both panels listed", wait_until(lambda: "ACTIVE" in frame() and frame().count("notes.txt") >= 2))
        key(b"\x1bOF")  # End: the only file in the left panel.
        key(b"i")  # Ctrl+I is Tab on older terminal protocols.
        if "Wait for the other panel" in frame():
            wait_until(lambda: frame().count("notes.txt") >= 2)
            key(b"i")
        check("text diff opens", wait_for("FILE DIFF / TEXT"))
        check("line ending shown", "Line-ending change" in frame() and "[LF]" in frame() and
              "[CRLF]" in frame())
        key(b"\x1bOB")
        check("changed lines shown", "Changed" in frame() and "second" in frame() and "changed" in frame())
        key(b"\t")
        check("exact hex mode", wait_for("FILE DIFF / HEX") and "Offset 0x" in frame())
        key(b"p")
        check("full source and destination paths", left in frame() and right in frame())
        key(b"\x1b")
        check("back to comparison", "FILE DIFF / HEX" in frame())
        key(b"\x1b")
        check("back to panels", "ACTIVE" in frame() and "FILE DIFF" not in frame())
        key(b"\x1b[21~")
        end = time.monotonic() + 15
        while time.monotonic() < end:
            pump(0.1)
            done, status = os.waitpid(pid, os.WNOHANG)
            if done:
                break
        check("exit 0", status is not None and os.WIFEXITED(status) and os.WEXITSTATUS(status) == 0)
        check("keyboard mode restored", transcript.rfind(b"\x1b[?1l") > transcript.rfind(b"\x1b[?1h"))
        check("alternate screen left", transcript.rfind(b"\x1b[?1049l") > transcript.rfind(b"\x1b[?1049h"))
        check("compared files unchanged", all(Path(path).read_bytes() == data for path, data in expected))
        check("no job journal", not any(name.endswith(".fcj") for base, _, names in os.walk(paths["data"])
                                        for name in names))
    finally:
        if status is None:
            os.kill(pid, signal.SIGTERM)
            os.waitpid(pid, 0)
        os.close(master)
        shutil.rmtree(root)
    return 0 if passed else 1


if __name__ == "__main__":
    sys.exit(main(os.path.abspath(sys.argv[1])))
