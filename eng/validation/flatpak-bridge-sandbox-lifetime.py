#!/usr/bin/env python3
"""Development-only two-descriptor Flatpak/client contention check in a disposable VM.

Run as root after installing the development host bridge, a tiny local
org.filecat.QABridgeProbe Flatpak built from flatpak-bridge-sandbox-probe.c,
and an ordinary uid-1000 fcqa account. This is not a FileCat client check.
"""

import argparse
import fcntl
import json
import os
import queue
import signal
import stat
import subprocess
import threading
from pathlib import Path


APP = "org.filecat.QABridgeProbe"
SOCKET = "/run/filecat/bridge-v1.sock"
ACTIVE = "/run/lock/filecat-launch-v1.active"
ADMISSION = "/run/lock/filecat-launch-v1.admission"
ACCOUNT = "/run/user/1000/filecat-mutation-v1/.filecat-mutation-owner-v1.lock"
SESSION = ["runuser", "-u", "fcqa", "--", "env", "-i", "HOME=/home/fcqa", "USER=fcqa",
           "LOGNAME=fcqa", "PATH=/usr/bin:/bin", "XDG_RUNTIME_DIR=/run/user/1000",
           "dbus-run-session", "--", "timeout", "40s", "flatpak", "run", "--system"]


def contender(path: str, busy: bool) -> None:
    descriptor = os.open(path, os.O_RDONLY | os.O_CLOEXEC | os.O_NOFOLLOW)
    try:
        facts = os.fstat(descriptor)
        if not stat.S_ISREG(facts.st_mode):
            raise RuntimeError(f"Not a regular guard: {path}")
        try:
            fcntl.flock(descriptor, fcntl.LOCK_EX | fcntl.LOCK_NB)
        except BlockingIOError:
            if not busy:
                raise RuntimeError(f"Native contender was unexpectedly blocked: {path}") from None
        else:
            if busy:
                raise RuntimeError(f"Native contender bypassed the Flatpak lock: {path}")
            fcntl.flock(descriptor, fcntl.LOCK_UN)
    finally:
        os.close(descriptor)


def holder(path: str, kind: str) -> int:
    facts = os.stat(path, follow_symlinks=False)
    identity = f"{os.major(facts.st_dev):02x}:{os.minor(facts.st_dev):02x}:{facts.st_ino}"
    matched = []
    for line in Path("/proc/locks").read_text(encoding="ascii").splitlines():
        fields = line.split()
        if len(fields) >= 6 and fields[1] == "FLOCK" and fields[3] == kind and fields[5] == identity:
            matched.append(int(fields[4]))
    if len(matched) != 1 or matched[0] <= 0:
        raise RuntimeError(f"Expected one host {kind} lock holder for {path}: {matched}")
    return matched[0]


def run_once(args: list[str], granted: bool) -> str:
    command = SESSION + ([f"--filesystem={SOCKET}"] if granted else []) + [APP] + args
    result = subprocess.run(command, capture_output=True, text=True, timeout=30, check=False)
    output = result.stdout + result.stderr
    if result.returncode:
        raise RuntimeError(f"Flatpak probe exited {result.returncode}: {output}")
    return output


def ensure_runtime() -> None:
    # Ubuntu Base has no desktop login. Keep this explicit synthetic tmpfs
    # directory separate from the stock-desktop logind qualification gate.
    root = Path("/run/user")
    if not root.is_dir() or os.stat(root).st_uid != 0:
        raise RuntimeError("The system runtime directory is not available.")
    user = root / "1000"
    user.mkdir(mode=0o700, exist_ok=True)
    facts = user.stat()
    if facts.st_uid == 0:
        os.chown(user, 1000, 1000)
    elif facts.st_uid != 1000:
        raise RuntimeError("The test runtime directory has an unexpected owner.")
    os.chmod(user, 0o700)


def ensure_account_path() -> None:
    ensure_runtime()
    directory = Path(ACCOUNT).parent
    directory.mkdir(mode=0o700, exist_ok=True)
    facts = directory.stat()
    if facts.st_uid == 0:
        os.chown(directory, 1000, 1000)
    elif facts.st_uid != 1000:
        raise RuntimeError("The account guard directory has an unexpected owner.")
    os.chmod(directory, 0o700)
    try:
        descriptor = os.open(ACCOUNT, os.O_RDONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW, 0o600)
        os.fchown(descriptor, 1000, 1000)
    except FileExistsError:
        descriptor = os.open(ACCOUNT, os.O_RDONLY | os.O_NOFOLLOW)
    facts = os.fstat(descriptor)
    os.close(descriptor)
    if facts.st_uid != 1000 or stat.S_IMODE(facts.st_mode) != 0o600 or not stat.S_ISREG(facts.st_mode):
        raise RuntimeError("The account guard has unexpected ownership or mode.")


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--receipt", type=Path, required=True)
    args = parser.parse_args()
    if os.geteuid() != 0 or not Path(SOCKET).is_socket():
        raise RuntimeError("Run as root with the development host socket installed in a disposable VM.")
    ensure_runtime()
    negative = run_once(["--expect-denied"], granted=False)
    if "socket_grant=denied" not in negative:
        raise RuntimeError(f"Missing no-grant refusal: {negative}")

    ensure_runtime()
    process = subprocess.Popen(SESSION + [f"--filesystem={SOCKET}", APP, "--hold"],
                               stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                               stderr=subprocess.STDOUT, text=True, bufsize=1,
                               start_new_session=True)
    lines: queue.Queue[str] = queue.Queue()
    transcript: list[str] = []

    def read_output() -> None:
        assert process.stdout is not None
        for line in process.stdout:
            transcript.append(line)
            lines.put(line)

    reader = threading.Thread(target=read_output, daemon=True)
    reader.start()

    def await_line(marker: str) -> str:
        while True:
            try:
                line = lines.get(timeout=20)
            except queue.Empty:
                raise RuntimeError(f"Timed out waiting for {marker}: {''.join(transcript)}") from None
            if marker in line:
                return line.strip()

    def control(command: str, reply: str) -> None:
        assert process.stdin is not None
        process.stdin.write(command + "\n")
        process.stdin.flush()
        await_line(reply)

    try:
        approved = await_line("startup=approved")
        if "flatpak_id=org.filecat.QABridgeProbe" not in approved or "guard_visible=0" not in approved:
            raise RuntimeError(f"Unexpected sandbox identity or mount: {approved}")
        active_holder = holder(ACTIVE, "READ")
        account_holder = holder(ACCOUNT, "WRITE")
        if active_holder != account_holder:
            raise RuntimeError("Machine and account locks have different host holders.")
        contender(ACTIVE, busy=True)
        contender(ACCOUNT, busy=True)

        second = run_once(["--expect-account-busy"], granted=True)
        if "account=busy" not in second:
            raise RuntimeError(f"The second Flatpak did not see account contention: {second}")
        contender(ACTIVE, busy=True)
        contender(ACCOUNT, busy=True)

        subprocess.run(["systemctl", "stop", "filecat-account-bridge.service"], check=True, timeout=15)
        contender(ACTIVE, busy=True)
        contender(ACCOUNT, busy=True)

        control("release-account", "account=released")
        contender(ACCOUNT, busy=False)
        contender(ACTIVE, busy=True)
        control("claim-account", "account=claimed")
        contender(ACCOUNT, busy=True)
        assert process.stdin is not None
        process.stdin.write("exit\n")
        process.stdin.flush()
        process.stdin.close()
        if process.wait(timeout=15) != 0:
            raise RuntimeError(f"Held Flatpak failed on exit: {''.join(transcript)}")
        contender(ACTIVE, busy=False)
        contender(ACCOUNT, busy=False)

        ensure_account_path()
        native_account = os.open(ACCOUNT, os.O_RDONLY | os.O_NOFOLLOW)
        waiter = None
        try:
            fcntl.flock(native_account, fcntl.LOCK_EX | fcntl.LOCK_NB)
            waiter = subprocess.Popen(SESSION + [f"--filesystem={SOCKET}", APP, "--wait-account"],
                                      stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                                      text=True, bufsize=1, start_new_session=True)
            waiting: queue.Queue[str] = queue.Queue()
            wait_lines: list[str] = []

            def read_waiter() -> None:
                assert waiter is not None and waiter.stdout is not None
                for line in waiter.stdout:
                    wait_lines.append(line)
                    waiting.put(line)

            wait_thread = threading.Thread(target=read_waiter, daemon=True)
            wait_thread.start()
            while True:
                try:
                    line = waiting.get(timeout=20)
                except queue.Empty:
                    raise RuntimeError(f"Flatpak did not wait for native account owner: {''.join(wait_lines)}") from None
                if "account=waiting" in line:
                    break
            contender(ADMISSION, busy=False)
            contender(ACTIVE, busy=True)
            fcntl.flock(native_account, fcntl.LOCK_UN)
            waiter_exit = waiter.wait(timeout=15)
            wait_thread.join(timeout=2)
            if waiter_exit != 0 or not any("startup=approved" in line for line in wait_lines):
                raise RuntimeError(f"Flatpak did not proceed after native release: {''.join(wait_lines)}")
        finally:
            os.close(native_account)
            if waiter is not None and waiter.poll() is None:
                subprocess.run(["flatpak", "kill", APP], capture_output=True, timeout=10, check=False)
                os.killpg(waiter.pid, signal.SIGKILL)
                waiter.wait(timeout=10)
        contender(ACTIVE, busy=False)
        contender(ACCOUNT, busy=False)

        ensure_runtime()
        native_scan = os.open(ACTIVE, os.O_RDONLY | os.O_NOFOLLOW)
        try:
            fcntl.flock(native_scan, fcntl.LOCK_EX | fcntl.LOCK_NB)
            refused_scan = run_once(["--expect-machine-busy"], granted=True)
            if "machine=busy" not in refused_scan:
                raise RuntimeError(f"The native scan did not exclude Flatpak startup: {refused_scan}")
        finally:
            os.close(native_scan)
        contender(ACTIVE, busy=False)
        profile_absent = not any(Path(path).exists() for path in (
            "/home/fcqa/.config/FileCat", "/home/fcqa/.local/share/FileCat",
            "/home/fcqa/.var/app/org.filecat.FileCat"))
        if not profile_absent:
            raise RuntimeError("The tiny probe changed a FileCat profile root.")
        receipt = {
            "route": "disposable-ubuntu-24.04.5-wsl2-x86_64-installed-dev-host-package-real-flatpak-probe",
            "uid": 1000, "host_lock_holder_pid": active_holder,
            "sandbox_startup": approved, "socket_without_grant": "denied",
            "second_flatpak_account": "busy", "broker_stop_preserved_both_locks": True,
            "native_account_claim_after_release": "free", "native_machine_exclusive_while_idle": "busy",
            "native_claims_after_exit": "free", "filecat_profile_roots_untouched": True,
            "native_owner_before_flatpak": "Flatpak waited; machine admission was free",
            "native_scan_before_flatpak": "Flatpak machine permit was busy",
            "app_commit": subprocess.check_output(["flatpak", "info", "--show-commit", APP], text=True).strip(),
            "host_package": subprocess.check_output(["dpkg-query", "-W", "-f=${Version}",
                                                    "filecat-flatpak-bridge"], text=True).strip(),
        }
        args.receipt.parent.mkdir(parents=True, exist_ok=True)
        args.receipt.write_text(json.dumps(receipt, indent=2, sort_keys=True) + "\n", encoding="utf-8")
        print(json.dumps(receipt, sort_keys=True))
    finally:
        if process.poll() is None:
            subprocess.run(["flatpak", "kill", APP], capture_output=True, timeout=10, check=False)
            os.killpg(process.pid, signal.SIGKILL)
            process.wait(timeout=10)


if __name__ == "__main__":
    main()
