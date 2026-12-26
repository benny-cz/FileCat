#!/usr/bin/env python3
"""Qualify the native Linux archive worker's parent-death and cgroup retirement on a disposable host.

Publish tests/FileCat.WorkerProbe self-contained for this host and extract it on a qualified ext4 filesystem. The
probe's parent deliberately exits without disposing its worker. This driver holds a pidfd for that worker, observes
its death and removes only the exact empty cgroup created by this run. No package or account profile is modified.
"""
import argparse
import json
import os
import pathlib
import select
import selectors
import signal
import subprocess
import sys
import time
import uuid

if os.environ.get("FILECAT_DISPOSABLE_MACHINE") != "1":
    sys.exit("Set FILECAT_DISPOSABLE_MACHINE=1 only on a disposable Linux host")
parser = argparse.ArgumentParser()
parser.add_argument("probe", help="absolute path to the self-contained FileCat.WorkerProbe apphost")
args = parser.parse_args()
probe = pathlib.Path(args.probe).resolve(strict=True)
if not probe.is_file() or not os.access(probe, os.X_OK):
    sys.exit("The self-contained worker probe must be executable")
uid = os.getuid()
if uid == 0:
    sys.exit("Run the worker probe as an ordinary user")
controller_root = pathlib.Path(f"/sys/fs/cgroup/user.slice/user-{uid}.slice/user@{uid}.service")
unit = "filecat-archive-parent-gate-" + uuid.uuid4().hex + ".service"
command = ["/usr/bin/systemd-run", "--user", "--pipe", "--wait", "--collect", "--unit=" + unit,
           str(probe), "archive-linux-parent"]
process = subprocess.Popen(command, stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE,
                           text=True, bufsize=1)
worker_pidfd = None
controller = None
removed = False
success = False


def read_fact_line():
    selector = selectors.DefaultSelector()
    selector.register(process.stdout, selectors.EVENT_READ)
    try:
        until = time.monotonic() + 30
        while time.monotonic() < until:
            for _, _ in selector.select(min(0.5, max(0, until - time.monotonic()))):
                line = process.stdout.readline().strip()
                if not line:
                    raise RuntimeError("The parent probe exited before reporting its worker: " + process.stderr.read()[:500])
                if line.startswith("{"):
                    return json.loads(line)
                print("SERVICE " + line, flush=True)
        raise TimeoutError("The parent probe did not report a worker within 30 seconds")
    finally:
        selector.close()


try:
    facts = read_fact_line()
    pid = facts.get("pid")
    path = facts.get("controller")
    if not isinstance(pid, int) or pid <= 1 or not isinstance(path, str):
        raise RuntimeError("The parent probe returned malformed worker facts")
    controller = pathlib.Path(path)
    if controller.parent != controller_root or not controller.name.startswith("filecat-archive-"):
        raise RuntimeError("The worker controller is outside the private delegated lane")
    uuid.UUID(controller.name[len("filecat-archive-"):])
    identity = controller.stat()
    worker_pidfd = os.pidfd_open(pid)
    members = (controller / "cgroup.procs").read_text().split()
    if members != [str(pid)]:
        raise RuntimeError("The fresh controller does not contain exactly the reported worker")
    if (controller / "memory.max").read_text().strip() != str(768 << 20):
        raise RuntimeError("The worker controller has no exact memory limit")
    print(f"WORKER_BEFORE pid={pid} cgroup={controller} members={members}", flush=True)

    process.stdin.write("die\n")
    process.stdin.flush()
    process.stdin.close()
    try:
        exit_code = process.wait(timeout=10)
    except subprocess.TimeoutExpired as error:
        raise RuntimeError("The deliberately exiting parent did not stop") from error
    print(f"PARENT_EXIT {exit_code}", flush=True)
    if exit_code != 90:
        raise RuntimeError("The parent did not exit at its deliberate death point: " + process.stderr.read()[:500])

    poll = select.poll()
    poll.register(worker_pidfd, select.POLLIN)
    if not poll.poll(5000):
        raise RuntimeError("The worker survived abrupt parent death")
    until = time.monotonic() + 5
    while time.monotonic() < until:
        if not (controller / "cgroup.procs").read_text().strip() and "populated 0" in (controller / "cgroup.events").read_text():
            break
        time.sleep(0.01)
    if (controller / "cgroup.procs").read_text().strip() or "populated 0" not in (controller / "cgroup.events").read_text():
        raise RuntimeError("The worker controller is still populated after parent death")
    current = controller.stat()
    if (current.st_dev, current.st_ino) != (identity.st_dev, identity.st_ino):
        raise RuntimeError("The worker controller identity changed; it must be retained for review")
    controller.rmdir()
    removed = True
    print("PASS parent death stopped the exact worker and its empty private cgroup was removed", flush=True)
    success = True
except Exception as error:
    print("FAIL " + str(error), file=sys.stderr, flush=True)
finally:
    if not success:
        subprocess.run(["/usr/bin/systemctl", "--user", "stop", unit], stdout=subprocess.DEVNULL,
                       stderr=subprocess.DEVNULL, check=False)
        if process.poll() is None:
            process.terminate()
            try:
                process.wait(timeout=5)
            except subprocess.TimeoutExpired:
                process.kill()
                process.wait()
        if worker_pidfd is not None:
            poll = select.poll()
            poll.register(worker_pidfd, select.POLLIN)
            if not poll.poll(1000):
                signal.pidfd_send_signal(worker_pidfd, signal.SIGKILL)
        if controller is not None and not removed:
            print("RETAINED_CONTROLLER " + str(controller), file=sys.stderr, flush=True)
    if worker_pidfd is not None:
        os.close(worker_pidfd)
    if process.stdin and not process.stdin.closed:
        process.stdin.close()
    if process.stdout:
        process.stdout.close()
    if process.stderr:
        process.stderr.close()
sys.exit(0 if success else 1)
