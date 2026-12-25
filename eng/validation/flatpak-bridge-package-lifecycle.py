#!/usr/bin/env python3
"""Installs, updates, switches off and removes the Flatpak's launch service while FileCats hold its locks.

    FILECAT_DISPOSABLE_MACHINE=1 python3 -B eng/validation/flatpak-bridge-package-lifecycle.py \
        --account NAME [--client PROBE] OLDER NEWER

Run as root on a Linux machine for tests, booted with systemd and without the package. OLDER and NEWER are two versions of
filecat-flatpak-bridge, as .deb (eng/flatpak-bridge/package-host.sh) or .rpm (eng/fedora/build-rpms.sh). NAME is an ordinary
account. PROBE is a self-contained eng/validation/FlatpakClientProbe: with it, FileCat's own client also keeps its locks
while the package is removed and installed again. The package is removed at the end.
"""

import argparse
import fcntl
import hashlib
import json
import os
import pwd
import select
import shutil
import signal
import socket
import stat
import subprocess
import time


NAME = "filecat-flatpak-bridge"
SOCKET_UNIT, SERVICE_UNIT = "filecat-account-bridge.socket", "filecat-account-bridge.service"
SOCKET = "/run/filecat/bridge-v1.sock"
ADMISSION = "/run/lock/filecat-launch-v1.admission"
ACTIVE = "/run/lock/filecat-launch-v1.active"
PROBE = os.path.join(os.path.dirname(os.path.abspath(__file__)), "flatpak-bridge-installed-probe.py")
# What Debian's helper records about the unit; purging the package takes it away.
HELPER_STATE = "/var/lib/systemd/deb-systemd-helper-enabled"
CHILDREN = []


def check(condition, message):
    if not condition:
        raise RuntimeError(message)


def run(*command, expected=0):
    result = subprocess.run(command, text=True, capture_output=True, timeout=120)
    if expected is not None and result.returncode != expected:
        raise RuntimeError(f"{' '.join(command)}: exit {result.returncode}; {result.stdout} {result.stderr}")
    return result.stdout.strip() if expected is not None else result.returncode


class Deb:
    @staticmethod
    def install(package):
        run("dpkg", "-i", package)

    @staticmethod
    def remove():
        run("dpkg", "-r", NAME)

    @staticmethod
    def purge():
        run("dpkg", "--purge", NAME)
        left = [name for _, _, names in os.walk(HELPER_STATE) for name in names if "filecat-account-bridge" in name]
        check(not left, f"Purging the package left {left}.")

    @staticmethod
    def version():
        result = subprocess.run(["dpkg-query", "-W", "-f=${db:Status-Status} ${Version}", NAME], text=True, capture_output=True)
        status, _, version = result.stdout.partition(" ")
        return version if status == "installed" else None

    @staticmethod
    def version_of(package):
        return run("dpkg-deb", "--field", package, "Version")


class Rpm:
    FORMAT = "%{VERSION}-%{RELEASE}"

    @staticmethod
    def install(package):
        run("rpm", "-U", "--oldpackage", package)

    @staticmethod
    def remove():
        run("rpm", "-e", NAME)

    @staticmethod
    def purge():
        check(Rpm.version() is None, "The package is still installed.")

    @staticmethod
    def version():
        result = subprocess.run(["rpm", "-q", "--qf", Rpm.FORMAT, NAME], text=True, capture_output=True)
        return result.stdout if result.returncode == 0 else None

    @staticmethod
    def version_of(package):
        return run("rpm", "-qp", "--qf", Rpm.FORMAT, package)


def state(unit, question="is-active"):
    return subprocess.run(["systemctl", question, unit], text=True, capture_output=True, timeout=30).stdout.strip()


def service_process():
    return int(run("systemctl", "show", "--property=MainPID", "--value", SERVICE_UNIT))


def busy(path):
    descriptor = os.open(path, os.O_RDONLY | os.O_NONBLOCK | os.O_NOFOLLOW)
    try:
        fcntl.flock(descriptor, fcntl.LOCK_EX | fcntl.LOCK_NB)
        return False
    except BlockingIOError:
        return True
    finally:
        os.close(descriptor)


def identity(path, uid, mode):
    facts = os.stat(path, follow_symlinks=False)
    check(stat.S_ISREG(facts.st_mode) and facts.st_uid == uid and stat.S_IMODE(facts.st_mode) == mode,
          f"{path} does not have its owner and mode.")
    return facts.st_dev, facts.st_ino


class Client:
    """One client process of the ordinary account, which reports a line for each step."""

    def __init__(self, account, *command):
        self.pending = b""
        self.process = subprocess.Popen(["runuser", "-u", account.pw_name, "--", "env",
                                         "DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1", *command],
                                        stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE,
                                        start_new_session=True)
        CHILDREN.append(self.process)

    def line(self, seconds=15):
        deadline = time.monotonic() + seconds
        while b"\n" not in self.pending:
            remaining = deadline - time.monotonic()
            check(remaining > 0 and select.select([self.process.stdout], [], [], remaining)[0],
                  "The client did not reach its next step in time.")
            chunk = os.read(self.process.stdout.fileno(), 4096)
            check(chunk, "The client ended early: " + self.process.stderr.read().decode(errors="replace") if not chunk else "")
            self.pending += chunk
        line, self.pending = self.pending.split(b"\n", 1)
        return line.decode().strip()

    def tell(self, text, answer=None):
        self.process.stdin.write(text.encode() + b"\n")
        self.process.stdin.flush()
        if answer is not None:
            check(self.line() == answer, f"The client did not answer {text!r} with {answer!r}.")

    def end(self, seconds=20):
        output, error = self.process.communicate(timeout=seconds)
        check(self.process.returncode == 0 and not error, f"The client failed: {self.process.returncode} {error!r}")
        return (self.pending + output).decode()


def run_lifecycle(args):
    check(os.geteuid() == 0 and os.environ.get("FILECAT_DISPOSABLE_MACHINE") == "1",
          "This installs and removes packages: run it as root on a machine for tests, with FILECAT_DISPOSABLE_MACHINE=1.")
    account = pwd.getpwnam(args.account)
    check(account.pw_uid > 0, "The account must be an ordinary one.")
    packages = Rpm if args.newer.endswith(".rpm") else Deb
    check(packages.version() is None, f"{NAME} is already installed.")
    check(state(SOCKET_UNIT) != "active", f"{SOCKET_UNIT} already runs.")
    older, newer = packages.version_of(args.older), packages.version_of(args.newer)
    check(older != newer, "The two packages have the same version.")
    runtime = f"/run/user/{account.pw_uid}"
    made_runtime = not os.path.isdir(runtime)
    if made_runtime:  # No session of this account has made it.
        os.mkdir(runtime, 0o700)
        os.chown(runtime, account.pw_uid, account.pw_gid)
    owner = f"{runtime}/filecat-mutation-v1/.filecat-mutation-owner-v1.lock"
    profile = os.path.join(account.pw_dir, ".config", "FileCat")
    had_profile = os.path.exists(profile)
    passed = []

    def guards():
        return identity(ADMISSION, 0, 0o644), identity(ACTIVE, 0, 0o644), identity(owner, account.pw_uid, 0o600)

    def locks_held(where):
        check(guards() == first_guards, f"{where} replaced a lock file that a client holds.")
        check(busy(ACTIVE) and busy(owner) and not busy(ADMISSION), f"{where} changed the client's locks.")

    def second_client():
        answer = json.loads(Client(account, "python3", "-B", PROBE, "--expect-account-busy").end())
        check(answer.get("account_busy") is True and answer.get("uid") == account.pw_uid,
              "A second client of the account got past the first one's lock.")

    try:
        packages.install(args.older)
        check(packages.version() == older and state(SOCKET_UNIT) == "active" and state(SOCKET_UNIT, "is-enabled") == "enabled",
              "The first installation did not turn the socket on.")
        run("systemd-analyze", "verify", "--man=no", SOCKET_UNIT, SERVICE_UNIT)
        check(state(SERVICE_UNIT) != "active", "The service runs before anyone needs it.")
        facts = os.stat(SOCKET)
        check(stat.S_ISSOCK(facts.st_mode) and facts.st_uid == 0 and stat.S_IMODE(facts.st_mode) == 0o666,
              "The socket does not have its owner and mode.")
        identity(ADMISSION, 0, 0o644), identity(ACTIVE, 0, 0o644)  # Made with the socket, before anyone asks.
        passed.append("a first installation turns the socket on")

        client = Client(account, "python3", "-B", PROBE, "--hold")
        first = json.loads(client.line())
        check(first["uid"] == account.pw_uid and first["route"] == SOCKET, "The client took another account or socket.")
        first_guards = guards()
        locks_held("The start")
        passed.append("a client starts and holds its locks")

        run("systemctl", "stop", SERVICE_UNIT)
        locks_held("Stopping the service")
        second_client()
        before = service_process()
        check(before > 0, "The service did not start with the second client.")
        packages.install(args.newer)
        check(packages.version() == newer and state(SOCKET_UNIT) == "active", "The update did not bring its socket back.")
        check(service_process() != before, "The update left the previous version of the service running.")
        locks_held("The update")
        second_client()
        passed.append("an update with the service running keeps the client's locks")

        with socket.socket(socket.AF_UNIX, socket.SOCK_STREAM) as peer:
            peer.settimeout(5)
            peer.connect(SOCKET)
            peer.sendall(b"B\x01")
            check(peer.recv(1) == b"D", "The service did not refuse root.")
        passed.append("root is refused")

        # Another account can take a lock file's name first where all may write to /run/lock. Each start gets its answer then.
        run("systemctl", "stop", SERVICE_UNIT)
        kept = ADMISSION + ".kept"
        os.rename(ADMISSION, kept)
        try:
            os.mkdir(ADMISSION)
            try:
                for _ in range(2):
                    answer = json.loads(Client(account, "python3", "-B", PROBE, "--expect-refusal").end())
                    check(answer == {"reason": 2}, f"The service answered {answer} without the machine's lock file.")
            finally:
                os.rmdir(ADMISSION)
        finally:
            os.rename(kept, ADMISSION)
        second_client()
        locks_held("Taking a lock file's name")
        passed.append("a start gets its answer when a lock file's name is taken")

        run("systemctl", "disable", "--now", SOCKET_UNIT)
        for package in (args.older, args.newer):
            packages.install(package)
            check(state(SOCKET_UNIT) != "active" and state(SOCKET_UNIT, "is-enabled") == "disabled",
                  "An update turned the socket on that the administrator had turned off.")
        run("systemctl", "enable", "--now", SOCKET_UNIT)
        second_client()
        locks_held("Turning the socket off and on")
        passed.append("an update leaves a disabled socket off")

        def removed(where):
            check(packages.version() is None and not os.path.exists(SOCKET) and state(SOCKET_UNIT, "is-enabled") != "enabled",
                  "Removing the package left its socket.")
            locks_held(where)

        if args.client:
            client.tell("exit")
            client.end()
            check(not busy(ACTIVE) and not busy(owner), "The client's end did not free its locks.")
            client = Client(account, args.client, SOCKET, "retire")
            for step in ("startup=admitted", "owner=disposed", "work=holding"):
                line = client.line()
                check(line == step, f"FileCat's client reported {line!r}, not {step!r}.")
            locks_held("FileCat's client")
            packages.remove()
            removed("Removing the package under FileCat's client")
            packages.install(args.newer)
            waiting = Client(account, args.client, SOCKET, "startup")
            time.sleep(1)
            check(waiting.process.poll() is None, "A second FileCat did not wait for the first one's work.")
            locks_held("Installing the package again")
            client.tell("")
            check("work=retired" in client.end(), "FileCat's client did not finish its work.")
            report = waiting.end()
            check("startup=admitted" in report and "work=released" in report, "The waiting FileCat did not start afterwards.")
            check(not busy(ACTIVE) and not busy(owner), "FileCat's clients left a lock behind.")
            passed.append("FileCat's own client keeps its locks while the package is removed and installed again")
            packages.remove()
        else:
            packages.remove()
            removed("Removing the package")
            client.tell("release-account", "RELEASED")
            check(busy(ACTIVE) and not busy(owner), "The account's lock was not free by itself.")
            client.tell("exit")
            client.end()
            check(not busy(ACTIVE), "The client's end did not free the machine's lock.")
            passed.append("removing the package keeps the client's locks until it ends")
        packages.purge()
        check(os.path.exists(profile) == had_profile, "A test client wrote a FileCat profile.")
        passed.append("nothing of the package is left")
    finally:
        for process in CHILDREN:
            if process.poll() is None:
                os.killpg(process.pid, signal.SIGTERM)
                try:
                    process.communicate(timeout=5)
                except subprocess.TimeoutExpired:
                    os.killpg(process.pid, signal.SIGKILL)
                    process.communicate()
        if packages.version() is not None:
            packages.remove()
        if packages is Deb:
            run("dpkg", "--purge", NAME, expected=None)
        if made_runtime:
            shutil.rmtree(runtime, ignore_errors=True)
    digest = {name: hashlib.sha256(open(name, "rb").read()).hexdigest() for name in (args.older, args.newer)}
    return {"passed": passed, "older": older, "newer": newer,
            "sha256": {os.path.basename(name): value for name, value in digest.items()}}


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--account", required=True)
    parser.add_argument("--client", help="a self-contained eng/validation/FlatpakClientProbe")
    parser.add_argument("older")
    parser.add_argument("newer")
    print(json.dumps(run_lifecycle(parser.parse_args()), indent=2))
