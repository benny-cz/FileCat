#!/usr/bin/env python3
"""Launch a human-check ELF with no flags in a private Linux PTY, then exit with F10."""
import fcntl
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

if os.environ.get("FILECAT_PYTE_PATH"):
    sys.path.insert(0, os.environ["FILECAT_PYTE_PATH"])
import pyte


def main(binary):
    root = tempfile.mkdtemp(prefix="filecat-bare-pty-", dir="/tmp")
    home = os.path.join(root, "home")
    os.mkdir(home, 0o700)
    screen = pyte.Screen(80, 24)
    stream = pyte.ByteStream(screen)
    pid, master = pty.fork()
    if pid == 0:
        os.chdir(root)
        env = {
            "HOME": home, "XDG_CONFIG_HOME": os.path.join(home, ".config"),
            "XDG_DATA_HOME": os.path.join(home, ".local", "share"),
            "TERM": "xterm-256color", "LANG": "C.UTF-8", "PATH": "/usr/bin:/bin", "FILECAT_UI_LANGUAGE": "en",
        }
        os.execve(binary, [binary], env)
    fcntl.ioctl(master, termios.TIOCSWINSZ, struct.pack("HHHH", 24, 80, 0, 0))
    status = None
    try:
        end = time.monotonic() + 15
        while time.monotonic() < end and "ACTIVE" not in "\n".join(screen.display):
            ready, _, _ = select.select([master], [], [], 0.1)
            if not ready:
                continue
            try:
                chunk = os.read(master, 65536)
            except OSError:
                break
            if not chunk:
                break
            if b"\x1b[6n" in chunk:
                os.write(master, b"\x1b[1;1R")
            stream.feed(chunk)
        panels = "ACTIVE" in "\n".join(screen.display)
        print(("PASS " if panels else "FAIL ") + "no-flag startup reached panels", flush=True)
        if panels:
            os.write(master, b"\x1b[21~")
            end = time.monotonic() + 15
            while time.monotonic() < end:
                done, status = os.waitpid(pid, os.WNOHANG)
                if done:
                    break
                time.sleep(0.1)
        exited = status is not None and os.WIFEXITED(status) and os.WEXITSTATUS(status) == 0
        print(("PASS " if exited else "FAIL ") + "F10 exited 0", flush=True)
        return 0 if panels and exited else 1
    finally:
        if status is None:
            os.kill(pid, signal.SIGTERM)
            os.waitpid(pid, 0)
        os.close(master)
        shutil.rmtree(root)


if __name__ == "__main__":
    sys.exit(main(os.path.abspath(sys.argv[1])))
