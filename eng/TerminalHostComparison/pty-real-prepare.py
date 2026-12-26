#!/usr/bin/env python3
"""Measure F5 identity preparation for real local roots on an installed Linux host.

Run only on a disposable test machine with a provisioned FileCat launch guard.
The private /tmp fixture never starts or queues a job; it reviews and cancels.
FILECAT_PYTE_PATH may point to a private pyte install.
"""

import argparse
import fcntl
import math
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
import pyte  # noqa: E402

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("command", help="installed filecat-tui apphost")
parser.add_argument("--roots", type=int, default=10_000)
parser.add_argument("--samples", type=int, default=5)
args = parser.parse_args()
if args.roots < 1 or args.samples < 1:
    parser.error("roots and samples must be positive")
if os.environ.get("FILECAT_DISPOSABLE_MACHINE") != "1":
    parser.error("set FILECAT_DISPOSABLE_MACHINE=1 on the disposable machine")

root = Path(tempfile.mkdtemp(prefix="filecat-real-prepare-", dir="/tmp"))
os.chmod(root, 0o700)
home, data, left, right = (root / name for name in ("home", "data", "left", "right"))
for folder in (home, data, left, right):
    folder.mkdir(mode=0o700)

pid = None
master = None
reaped = False
try:
    for index in range(args.roots):
        (left / f"file-{index:05d}.txt").write_bytes(b"x")

    screen = pyte.Screen(80, 24)
    stream = pyte.ByteStream(screen)
    metrics = {"emitted": 0, "rss_peak_kib": 0}
    env = {
        "HOME": str(home), "XDG_CONFIG_HOME": str(home / ".config"),
        "XDG_DATA_HOME": str(home / ".local" / "share"),
        "TERM": "xterm-256color", "LANG": "C.UTF-8", "PATH": "/usr/bin:/bin", "FILECAT_UI_LANGUAGE": "en",
    }
    pid, master = pty.fork()
    if pid == 0:
        os.execve(args.command, [args.command, "--left", str(left), "--right", str(right),
                                 "--data", str(data)], env)
    fcntl.ioctl(master, termios.TIOCSWINSZ, struct.pack("HHHH", 24, 80, 0, 0))

    def text():
        return "\n".join(screen.display)

    def receive(seconds, allow_eof=False):
        count = 0
        ready, _, _ = select.select([master], [], [], seconds)
        if ready:
            try:
                chunk = os.read(master, 65536)
            except OSError as error:
                if allow_eof:
                    return 0
                raise AssertionError("PTY closed before the review finished") from error
            if not chunk:
                if allow_eof:
                    return 0
                raise AssertionError("PTY ended before the review finished")
            count = len(chunk)
            if b"\x1b[6n" in chunk:
                os.write(master, b"\x1b[1;1R")
            stream.feed(chunk)
        return count

    def wait(fragment, timeout=30):
        deadline = time.monotonic() + timeout
        while time.monotonic() < deadline:
            if fragment in text():
                return time.perf_counter()
            metrics["emitted"] += receive(min(0.02, max(0, deadline - time.monotonic())))
            try:
                for line in Path(f"/proc/{pid}/status").read_text().splitlines():
                    if line.startswith("VmRSS:"):
                        metrics["rss_peak_kib"] = max(metrics["rss_peak_kib"], int(line.split()[1]))
                        break
            except FileNotFoundError:
                pass
        raise AssertionError(f"Timed out waiting for {fragment!r}; screen:\n{text()}")

    def send(keys):
        started = time.perf_counter()
        os.write(master, keys)
        return started

    wait("ACTIVE", 120)
    wait("file-00000.txt", 120)
    send(b"+")
    wait("Mark files >")
    send(b"file-*")
    send(b"\r")
    wait(f"{args.roots:,} marked", 120)

    first_ms = []
    ready_ms = []
    for sample in range(args.samples):
        started = send(b"\x1b[15~")
        first = wait(f"Copy {args.roots:,} item" + ("" if args.roots == 1 else "s"), 30)
        prepared = wait("Enter/F8 Start", 90)
        view = text()
        assert "From" in view and "To" in view and "Esc Cancel" in view, view
        first_ms.append(round((first - started) * 1000, 2))
        ready_ms.append(round((prepared - started) * 1000, 2))
        send(b"\x1b")
        wait("F5 Copy")
        assert not list(right.iterdir()), "F5 cancellation wrote a target"
        assert not list(data.rglob("job-*.fcj")), "F5 cancellation wrote a journal"
        print(f"PASS sample {sample + 1}: first={first_ms[-1]} ms ready={ready_ms[-1]} ms; cancel left no target or journal", flush=True)

    send(b"\x1b[21~")
    deadline = time.monotonic() + 15
    while time.monotonic() < deadline:
        ended, status = os.waitpid(pid, os.WNOHANG)
        if ended:
            reaped = True
            assert os.waitstatus_to_exitcode(status) == 0, f"FileCat exit status {status}"
            break
        metrics["emitted"] += receive(0.02, allow_eof=True)
    else:
        raise AssertionError("FileCat did not exit after F10")
    assert not list(data.rglob("job-*.fcj")), "A journal appeared after exit"
    assert len(list(left.iterdir())) == args.roots, "A source disappeared"
    p95_ready = sorted(ready_ms)[math.ceil(len(ready_ms) * .95) - 1]
    print(f"MEASURE roots={args.roots} samples={args.samples} first_ms={first_ms} ready_ms={ready_ms} "
          f"p95_ready_ms={p95_ready} emitted_bytes={metrics['emitted']} peak_rss_kib={metrics['rss_peak_kib']}", flush=True)
    assert p95_ready <= 8_000, f"10k real-root preparation exceeded the 8 s target: {p95_ready} ms"
    print("RESULT PASS", flush=True)
finally:
    if pid is not None and not reaped:
        try:
            os.kill(pid, signal.SIGKILL)
        except ProcessLookupError:
            pass
        try:
            os.waitpid(pid, 0)
        except ChildProcessError:
            pass
    if master is not None:
        os.close(master)
    if root.parent == Path("/tmp") and root.name.startswith("filecat-real-prepare-") and not root.is_symlink():
        shutil.rmtree(root)
