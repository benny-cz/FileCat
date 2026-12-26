#!/usr/bin/env python3
"""Exercise FileCat's Unix suspend/fg cycle in a disposable controlling PTY.

Usage: python3 pty-suspend.py /path/to/private/filecat-tui.dll
The harness owns the PTY and keeps a shell-like supervisor in another process
group, so SIGTSTP has the same job-control semantics as an interactive shell.
"""

import errno
import fcntl
import os
from pathlib import Path
import select
import signal
import struct
import subprocess
import sys
import tempfile
import termios
import time


def send(fd, line):
    os.write(fd, (line + "\n").encode())


def supervisor(slave, ready, commands, dll, fixture):
    os.setsid()
    fcntl.ioctl(slave, termios.TIOCSCTTY, 0)
    signal.signal(signal.SIGTTOU, signal.SIG_IGN)
    env = os.environ.copy()
    env.update(TERM="xterm-256color", NO_COLOR="1", FILECAT_UI_LANGUAGE="en")
    for key in ("DISPLAY", "WAYLAND_DISPLAY", "DBUS_SESSION_BUS_ADDRESS"):
        env.pop(key, None)
    app = subprocess.Popen(["dotnet", str(dll), "--fixture", str(fixture)],
                           stdin=slave, stdout=slave, stderr=slave, cwd=fixture,
                           env=env, preexec_fn=lambda: os.setpgid(0, 0))
    os.tcsetpgrp(slave, app.pid)
    send(ready, f"READY {app.pid}")
    while True:
        _, status = os.waitpid(app.pid, os.WUNTRACED)
        if os.WIFSTOPPED(status):
            mode = termios.tcgetattr(slave)[3]
            os.tcsetpgrp(slave, os.getpgrp())
            send(ready, f"STOP {os.WSTOPSIG(status)} {int(bool(mode & termios.ICANON))} "
                 f"{int(bool(mode & termios.ECHO))}")
            if os.read(commands, 1) != b"C":
                os.killpg(app.pid, signal.SIGKILL)
                return 1
            os.tcsetpgrp(slave, app.pid)
            os.killpg(app.pid, signal.SIGCONT)
            send(ready, "CONT")
        else:
            code = os.waitstatus_to_exitcode(status)
            send(ready, f"EXIT {code}")
            return code


def run(dll):
    with tempfile.TemporaryDirectory(prefix="filecat-terminal-suspend-") as temporary:
        fixture = Path(temporary)
        (fixture / "src").mkdir()
        (fixture / "dst").mkdir()
        (fixture / "src" / "alpha.txt").write_text("hello\n")
        master, slave = os.openpty()
        fcntl.ioctl(slave, termios.TIOCSWINSZ, struct.pack("HHHH", 24, 80, 0, 0))
        control_read, control_write = os.pipe()
        commands_read, commands_write = os.pipe()
        pid = os.fork()
        if pid == 0:
            os.close(master)
            os.close(control_read)
            os.close(commands_write)
            try:
                code = supervisor(slave, control_write, commands_read, dll, fixture)
            except BaseException as error:
                send(control_write, f"ERROR {error!r}")
                code = 1
            os._exit(code)
        os.close(control_write)
        os.close(commands_read)
        transcript = bytearray()
        control = bytearray()
        messages = []

        def pump():
            available, _, _ = select.select([master, control_read], [], [], 0.1)
            for fd in available:
                try:
                    chunk = os.read(fd, 65536)
                except OSError as error:
                    if error.errno != errno.EIO:
                        raise
                    continue
                if fd == master:
                    transcript.extend(chunk)
                    if b"\x1b[6n" in chunk:
                        os.write(master, b"\x1b[1;1R")
                else:
                    control.extend(chunk)
                    while b"\n" in control:
                        line, _, remaining = control.partition(b"\n")
                        messages.append(line.decode())
                        control[:] = remaining

        def until(predicate, description, seconds=15):
            deadline = time.monotonic() + seconds
            while time.monotonic() < deadline:
                pump()
                if any(message.startswith("ERROR ") for message in messages):
                    raise AssertionError(messages)
                if predicate():
                    return
            raise AssertionError(f"Timed out waiting for {description}; messages={messages}; "
                                 f"tail={bytes(transcript[-800:])!r}")

        try:
            until(lambda: any(message.startswith("READY ") for message in messages), "app start")
            app_pid = int(next(message.split()[1] for message in messages if message.startswith("READY ")))
            until(lambda: b"alpha.txt" in transcript, "initial file listing")
            os.write(master, b"z")
            until(lambda: any(message.startswith("STOP ") for message in messages), "SIGTSTP")
            stop = next(message.split() for message in messages if message.startswith("STOP "))
            assert stop[1:] == [str(signal.SIGTSTP), "1", "1"], stop
            redraw_start = len(transcript)
            os.write(commands_write, b"C")
            until(lambda: "CONT" in messages, "foreground continuation")
            until(lambda: b"alpha.txt" in transcript[redraw_start:], "full redraw on return")
            resumed = termios.tcgetattr(slave)[3]
            assert not resumed & termios.ICANON and not resumed & termios.ECHO, "raw input was not restored"
            os.write(master, b"\x1b[21~")  # F10 Quit
            until(lambda: any(message.startswith("EXIT ") for message in messages), "clean exit")
            exit_code = int(next(message.split()[1] for message in messages if message.startswith("EXIT ")))
            assert exit_code == 0, f"FileCat exited {exit_code}"
            restored = termios.tcgetattr(slave)[3]
            assert restored & termios.ICANON and restored & termios.ECHO, "shell modes were not restored"
            print(f"PASS suspend=SIGTSTP modes=canonical+echo resume=raw redraw=yes exit={exit_code} "
                  f"vt_bytes={len(transcript)}")
        finally:
            try:
                os.killpg(app_pid, signal.SIGKILL)
            except (NameError, ProcessLookupError):
                pass
            try:
                os.kill(pid, signal.SIGKILL)
            except ProcessLookupError:
                pass
            os.waitpid(pid, 0)
            for fd in (master, slave, control_read, commands_write):
                os.close(fd)


def run_without_parent_shell(dll):
    with tempfile.TemporaryDirectory(prefix="filecat-terminal-suspend-") as temporary:
        fixture = Path(temporary)
        (fixture / "src").mkdir()
        (fixture / "dst").mkdir()
        (fixture / "src" / "alpha.txt").write_text("hello\n")
        master, slave = os.openpty()
        fcntl.ioctl(slave, termios.TIOCSWINSZ, struct.pack("HHHH", 24, 80, 0, 0))
        env = os.environ.copy()
        env.update(TERM="xterm-256color", NO_COLOR="1", FILECAT_UI_LANGUAGE="en")

        def claim_tty():
            os.setsid()
            fcntl.ioctl(0, termios.TIOCSCTTY, 0)

        app = subprocess.Popen(["dotnet", str(dll), "--fixture", str(fixture)],
                               stdin=slave, stdout=slave, stderr=slave, cwd=fixture,
                               env=env, preexec_fn=claim_tty)
        transcript = bytearray()

        def until(fragment, description):
            deadline = time.monotonic() + 15
            while time.monotonic() < deadline:
                if select.select([master], [], [], 0.1)[0]:
                    try:
                        chunk = os.read(master, 65536)
                    except OSError as error:
                        if error.errno != errno.EIO:
                            raise
                        chunk = b""
                    transcript.extend(chunk)
                    if b"\x1b[6n" in chunk:
                        os.write(master, b"\x1b[1;1R")
                if fragment in transcript:
                    return
            raise AssertionError(f"Timed out waiting for {description}; tail={bytes(transcript[-800:])!r}")

        try:
            until(b"alpha.txt", "orphan-session listing")
            os.write(master, b"z")
            until(b"Suspend needs an interactive parent shell", "safe suspend refusal")
            assert app.poll() is None, "the parent-less app stopped or exited"
            os.write(master, b"\x1b[21~")
            assert app.wait(timeout=10) == 0
            restored = termios.tcgetattr(slave)[3]
            assert restored & termios.ICANON and restored & termios.ECHO
            print("PASS parent-less PTY=suspend refused exit=0 shell modes restored")
        finally:
            if app.poll() is None:
                os.killpg(app.pid, signal.SIGKILL)
                app.wait()
            os.close(master)
            os.close(slave)


if __name__ == "__main__":
    if len(sys.argv) != 2:
        raise SystemExit(__doc__)
    target = Path(sys.argv[1]).resolve()
    run(target)
    run_without_parent_shell(target)
