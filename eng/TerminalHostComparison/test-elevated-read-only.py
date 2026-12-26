#!/usr/bin/env python3
"""Exercise the installed Unix TUI's explicit root inspection in a disposable PTY.

Run as root after provisioning the package's machine launch guard. The command
must be the installed apphost, not a dotnet test assembly. This probe uses only
its own protected fixture and checks that caller HOME and TMPDIR stay untouched.
"""

import argparse
import fcntl
import glob
import os
import pty
import re
import select
import shutil
import signal
import struct
import subprocess
import sys
import tempfile
import termios
import time

parser = argparse.ArgumentParser()
parser.add_argument("command", help="installed root-owned filecat-tui-admin launcher")
parser.add_argument("--apphost", help="installed filecat-tui apphost for direct-start refusal checks")
args = parser.parse_args()
if os.geteuid() != 0:
    parser.error("run as root on a disposable Linux or macOS test host")

command = os.path.realpath(args.command)
parent = "/private/tmp" if sys.platform == "darwin" else "/tmp"
root = tempfile.mkdtemp(prefix="filecat-elevated-qa-", dir=parent)
os.chmod(root, 0o700)
protected, home, caller_temp = (os.path.join(root, n) for n in ("protected", "home", "caller-tmp"))
for folder in (protected, home, caller_temp):
    os.mkdir(folder, 0o700)
secret = os.path.join(protected, "root-only.txt")
with open(secret, "w", encoding="utf-8") as file:
    file.write("filecat elevated inspection fixture\n")
for folder in (home, caller_temp):
    with open(os.path.join(folder, "sentinel"), "w", encoding="ascii") as file:
        file.write("unchanged\n")

def tree(folder):
    return sorted((os.path.relpath(os.path.join(path, name), folder),
                   open(os.path.join(path, name), "rb").read())
                  for path, _, names in os.walk(folder) for name in names)

baseline = (tree(home), tree(caller_temp))
sessions_before = set(glob.glob(os.path.join(parent, "filecat-root-*")))
env = {"HOME": home, "TMPDIR": caller_temp, "TERM": "xterm-256color",
       "LANG": "C.UTF-8", "PATH": "/usr/bin:/bin:/usr/local/bin", "FILECAT_UI_LANGUAGE": "en"}
pid = 0
master = -1
raw = bytearray()
passed = True

def check(name, condition):
    global passed
    passed &= condition
    print(("PASS " if condition else "FAIL ") + name, flush=True)

def visible():
    text = raw.decode("utf-8", "replace")
    return re.sub(r"\x1b(?:\[[0-?]*[ -/]*[@-~]|\][^\x07]*(?:\x07|\x1b\\)|[=>])", "", text)

def pump(seconds):
    until = time.monotonic() + seconds
    while time.monotonic() < until:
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

def await_text(fragment, seconds=20):
    until = time.monotonic() + seconds
    while time.monotonic() < until:
        pump(0.1)
        if fragment in visible():
            return True
    return False

def send(key):
    os.write(master, key)
    pump(0.25)

try:
    if args.apphost:
        default_refusal = subprocess.run([args.apphost], env=env, capture_output=True, text=True, timeout=15)
        check("direct root start refused", default_refusal.returncode == 65 and
              "root requires" in default_refusal.stderr)
        direct_flag = subprocess.run([args.apphost, "--elevated"], env=env,
                                     capture_output=True, text=True, timeout=15)
        check("direct elevated flag refused", direct_flag.returncode == 65 and
              "filecat-tui-admin" in direct_flag.stderr)
    profile_refusal = subprocess.run([command, "--profile", "unsafe"], env=env,
                                    capture_output=True, text=True, timeout=15)
    profile_blocked = profile_refusal.returncode == 2 and "refuses --profile" in profile_refusal.stderr
    check("root profile override refused", profile_blocked)
    if not profile_blocked:
        print("PROFILE EVIDENCE " + repr((profile_refusal.returncode, profile_refusal.stderr[-300:])), flush=True)
    pid, master = pty.fork()
    if pid == 0:
        os.execve(command, [command, "--left", protected, "--right", protected], env)
    fcntl.ioctl(master, termios.TIOCSWINSZ, struct.pack("HHHH", 24, 80, 0, 0))
    banner = await_text("ROOT / READ ONLY")
    check("root banner", banner)
    if not banner:
        print("STARTUP EVIDENCE " + repr(visible()[-1200:]), flush=True)
        sys.exit(1)
    check("protected file listed", await_text("root-only.txt"))
    send(b"\x1bOH")  # Home, then the fixture row after the parent row.
    send(b"\x1bOB")
    send(b"\x1b[19~")  # F8 must not open a deletion review.
    check("delete refused", os.path.exists(secret))
    send(b"\x1bOR")  # F3 views the held protected file.
    check("protected file inspected", await_text("filecat elevated inspection fixture"))
    send(b"\x1b[21~")  # F10
    until = time.monotonic() + 15
    status = None
    while time.monotonic() < until:
        pump(0.1)
        finished, result = os.waitpid(pid, os.WNOHANG)
        if finished:
            status = os.waitstatus_to_exitcode(result)
            pid = 0
            break
    check("clean exit", status == 0)
    check("caller profile and temporary trees untouched", baseline == (tree(home), tree(caller_temp)))
    check("root session removed", sessions_before == set(glob.glob(os.path.join(parent, "filecat-root-*"))))
    print("RESULT " + ("PASS" if passed else "FAIL"), flush=True)
    sys.exit(0 if passed else 1)
finally:
    if pid:
        try:
            os.kill(pid, signal.SIGKILL)
            os.waitpid(pid, 0)
        except ProcessLookupError:
            pass
    if master >= 0:
        os.close(master)
    shutil.rmtree(root)
