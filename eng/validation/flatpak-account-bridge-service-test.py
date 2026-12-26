#!/usr/bin/env python3
"""Exercise the Flatpak host service on a private /run fixture: its locks, its refusals and its limits."""

import argparse
import array
import fcntl
import json
import os
import pwd
import select
import shutil
import socket
import stat
import subprocess
import sys
import tempfile
import threading
import time


BRIDGE = os.path.realpath(os.path.join(os.path.dirname(__file__), "..", "flatpak-bridge",
                                       "filecat-account-bridge.py"))
UNIT = os.path.join(os.path.dirname(BRIDGE), "filecat-account-bridge.service")
HELLO = b"B\x01"
VERSION, GUARD, BUSY, OTHER_FILECAT, CENSUS, ACCOUNT, CROWDED, KERNEL, FAILED = range(1, 10)


def receive_file(connection: socket.socket) -> int:
    data, controls, _, _ = connection.recvmsg(1, socket.CMSG_SPACE(array.array("i").itemsize))
    files = [array.array("i", raw) for level, kind, raw in controls
             if level == socket.SOL_SOCKET and kind == socket.SCM_RIGHTS]
    if data != b"F" or len(files) != 1 or len(files[0]) != 1:
        raise RuntimeError(f"Expected one broker descriptor; got {data!r}.")
    return files[0][0]


def client(address: str, uid: int, gid: int, reports: int, controls: int) -> None:
    os.setgroups([])
    os.setgid(gid)
    os.setuid(uid)
    with socket.socket(socket.AF_UNIX, socket.SOCK_STREAM) as connection:
        connection.settimeout(10)
        connection.connect(address)
        connection.sendall(HELLO)
        active = receive_file(connection)
        account = -1
        try:
            if fcntl.fcntl(active, fcntl.F_GETFL) & os.O_ACCMODE:
                raise RuntimeError("The machine descriptor is writable.")
            fcntl.flock(active, fcntl.LOCK_SH | fcntl.LOCK_NB)
            connection.sendall(b"L")
            if connection.recv(1) != b"G":
                raise RuntimeError("Machine admission was not granted.")
            account = receive_file(connection)
            if fcntl.fcntl(account, fcntl.F_GETFL) & os.O_ACCMODE:
                raise RuntimeError("The account descriptor is writable.")
            try:
                fcntl.flock(account, fcntl.LOCK_EX | fcntl.LOCK_NB)
            except BlockingIOError:
                os.write(reports, b"W")
            else:
                raise RuntimeError("The broker did not use the preheld native account endpoint.")
            if os.read(controls, 1) != b"G":
                raise RuntimeError("Missing native account release control.")
            fcntl.flock(account, fcntl.LOCK_EX | fcntl.LOCK_NB)
            connection.sendall(b"A")
            if connection.recv(1) != b"S":
                raise RuntimeError("Startup account claim was not granted.")
            os.write(reports, b"I")
            if os.read(controls, 1) != b"R":
                raise RuntimeError("Missing startup release control.")
            fcntl.flock(account, fcntl.LOCK_UN)
            os.write(reports, b"R")
            if os.read(controls, 1) != b"M":
                raise RuntimeError("Missing mutation control.")
            fcntl.flock(account, fcntl.LOCK_EX | fcntl.LOCK_NB)
            os.write(reports, b"M")
            if os.read(controls, 1) != b"X":
                raise RuntimeError("Missing exit control.")
        finally:
            if account >= 0:
                os.close(account)
            os.close(active)


def ready(fd: int, expected: bytes) -> None:
    readable, _, _ = select.select([fd], [], [], 12)
    if not readable or os.read(fd, 1) != expected:
        raise RuntimeError("The ordinary client did not reach its expected lock phase.")


def exclusive_busy(path: str) -> bool:
    fd = os.open(path, os.O_RDONLY | os.O_NONBLOCK | os.O_NOFOLLOW)
    try:
        try:
            fcntl.flock(fd, fcntl.LOCK_EX | fcntl.LOCK_NB)
            fcntl.flock(fd, fcntl.LOCK_UN)
            return False
        except BlockingIOError:
            return True
    finally:
        os.close(fd)


def limited() -> list[str]:
    """What runs the service with the rights that its unit leaves it."""
    with open(UNIT, encoding="utf-8") as unit:
        names, = [line.partition("=")[2].split() for line in unit if line.startswith("CapabilityBoundingSet=")]
    kept = ",".join(["-all", *("+" + name.removeprefix("CAP_").lower() for name in names)])
    return ["setpriv", "--bounding-set=" + kept, "--inh-caps=-all", "--no-new-privs", "--clear-groups"]


def program(root: str) -> str:
    """The service, copied to where root may read it with the unit's rights: a home folder can be closed to it."""
    path = os.path.join(root, "service.py")
    if not os.path.exists(path):
        shutil.copyfile(BRIDGE, path)
    return path


def launch(listener: socket.socket, root: str, once: bool = True) -> subprocess.Popen:
    return subprocess.Popen([*limited(), sys.executable, "-B", program(root), "--fixture-root", root,
                             "--fixture-listen-fd", str(listener.fileno()), "--once" if once else "--serve"],
                            pass_fds=(listener.fileno(),), stdout=subprocess.PIPE,
                            stderr=subprocess.PIPE, text=True)


def refusal(connection: socket.socket) -> int:
    """The reason in a whole refusal: D, the reason, and the oldest and newest protocol."""
    answer = b""
    while len(answer) < 4:
        more = connection.recv(4 - len(answer))
        if not more:
            break
        answer += more
    if len(answer) != 4 or answer[:1] != b"D" or answer[2:] != b"\x01\x01":
        raise RuntimeError(f"The service did not refuse with a reason and its protocols: {answer!r}")
    return answer[1]


def as_account(uid: int, gid: int, action) -> None:
    """Run action in a child process of the ordinary account; its failure is this process's."""
    child = os.fork()
    if child == 0:
        try:
            os.setgroups([])
            os.setgid(gid)
            os.setuid(uid)
            action()
            os._exit(0)
        except BaseException as error:
            print(f"client failed: {error!r}", file=sys.stderr, flush=True)
            os._exit(1)
    if os.waitstatus_to_exitcode(os.waitpid(child, 0)[1]) != 0:
        raise RuntimeError("A client of the service failed.")


def connected(address: str) -> socket.socket:
    connection = socket.socket(socket.AF_UNIX, socket.SOCK_STREAM)
    connection.settimeout(15)
    connection.connect(address)
    return connection


def admitted(address: str) -> tuple[socket.socket, int, int]:
    """A whole start, which keeps its connection and both locks."""
    connection = connected(address)
    connection.sendall(HELLO)
    active = receive_file(connection)
    fcntl.flock(active, fcntl.LOCK_SH | fcntl.LOCK_NB)
    connection.sendall(b"L")
    if connection.recv(1) != b"G":
        raise RuntimeError("Machine admission was not granted.")
    account = receive_file(connection)
    fcntl.flock(account, fcntl.LOCK_EX)
    connection.sendall(b"A")
    if connection.recv(1) != b"S":
        raise RuntimeError("Startup account claim was not granted.")
    return connection, active, account


def expect(actual, wanted, what: str) -> None:
    if actual != wanted:
        raise RuntimeError(f"{what}: {actual!r} instead of {wanted!r}.")


def check_requests(address: str, admission: str, active: str) -> None:
    """The service as systemd runs it: many requests, each with a thread of its own."""

    def versions() -> None:
        for hello in (b"B\x00", b"B\x02", b"Bx", b"XY"):
            with connected(address) as connection:
                connection.sendall(hello)
                expect(refusal(connection), VERSION, f"The answer to {hello!r}")

    def silent_clients() -> None:
        # Clients that say nothing, up to the account's limit less one, hold up nobody else.
        silent = [connected(address) for _ in range(31)]
        started = time.monotonic()
        connection, machine, account = admitted(address)
        if time.monotonic() - started > 2.5:
            raise RuntimeError("Silent clients held up another start.")
        for descriptor in (account, machine):
            os.close(descriptor)
        connection.close()
        # The account's limit: the next request is refused at once, before or after its first message.
        silent.append(connected(address))
        time.sleep(0.3)
        with connected(address) as crowded:
            expect(refusal(crowded), CROWDED, "One request too many")
        for connection in silent:
            connection.close()
        time.sleep(0.5)
        connection, machine, account = admitted(address)
        for descriptor in (account, machine):
            os.close(descriptor)
        connection.close()

    def slow_permit() -> None:
        # A client that never takes the machine lock keeps admission for a few seconds only.
        with connected(address) as connection:
            connection.sendall(HELLO)
            os.close(receive_file(connection))
            started = time.monotonic()
            expect(refusal(connection), FAILED, "The answer to a client that stopped")
            if not 2 < time.monotonic() - started < 5:
                raise RuntimeError("Admission was held for the wrong time.")

    def together() -> None:
        # Starts at the same moment wait for each other and are all granted.
        failures = []

        def start() -> None:
            try:
                connection, machine, account = admitted(address)
                time.sleep(0.2)
                os.close(account)
                os.close(machine)
                connection.close()
            except BaseException as error:
                failures.append(repr(error))

        threads = [threading.Thread(target=start) for _ in range(8)]
        for thread in threads:
            thread.start()
        for thread in threads:
            thread.join()
        expect(failures, [], "Eight starts together")

    def busy() -> None:
        with connected(address) as connection:
            connection.sendall(HELLO)
            expect(refusal(connection), BUSY, "The answer while a scan holds admission")

    def lone_session() -> None:
        # A session that runs alone holds the active lock: the client sees that itself.
        with connected(address) as connection:
            connection.sendall(HELLO)
            machine = receive_file(connection)
            try:
                fcntl.flock(machine, fcntl.LOCK_SH | fcntl.LOCK_NB)
            except BlockingIOError:
                return
            raise RuntimeError("The machine lock was free beside a session that runs alone.")

    account = pwd.getpwuid(check_requests.uid)
    for action in (versions, silent_clients, slow_permit, together):
        as_account(account.pw_uid, account.pw_gid, action)
    held = os.open(admission, os.O_RDONLY)
    try:
        fcntl.flock(held, fcntl.LOCK_EX | fcntl.LOCK_NB)
        as_account(account.pw_uid, account.pw_gid, busy)
    finally:
        os.close(held)
    held = os.open(active, os.O_RDONLY)
    try:
        fcntl.flock(held, fcntl.LOCK_EX | fcntl.LOCK_NB)
        as_account(account.pw_uid, account.pw_gid, lone_session)
    finally:
        os.close(held)
    # A guard file that is not what the service expects: writable by all, a link, or one of another account's own.
    os.chmod(active, 0o666)
    try:
        as_account(account.pw_uid, account.pw_gid, lambda: unsafe_guard(address))
    finally:
        os.chmod(active, 0o644)
    kept = active + ".kept"
    os.rename(active, kept)
    try:
        os.symlink(kept, active)
        as_account(account.pw_uid, account.pw_gid, lambda: unsafe_guard(address))
        os.unlink(active)
        own = os.open(active, os.O_CREAT | os.O_EXCL | os.O_RDONLY, 0o600)
        os.fchown(own, account.pw_uid, account.pw_gid)
        os.close(own)
        as_account(account.pw_uid, account.pw_gid, lambda: unsafe_guard(address))
    finally:
        os.rename(kept, active)


def unsafe_guard(address: str) -> None:
    with connected(address) as connection:
        connection.sendall(HELLO)
        expect(refusal(connection), GUARD, "The answer with an unsafe guard file")


def finished(process: subprocess.Popen) -> str:
    stdout, stderr = process.communicate(timeout=12)
    if process.returncode != 0 or stdout:
        raise RuntimeError(f"The broker process did not finish cleanly: {process.returncode} {stdout} {stderr}")
    return stderr.strip()


def run(uid: int) -> dict:
    if os.geteuid() != 0 or uid <= 0:
        raise RuntimeError("Run this fixture as root for an ordinary account.")
    principal = pwd.getpwuid(uid)
    with tempfile.TemporaryDirectory(prefix="fc-bridge-test-", dir="/run") as root:
        os.chmod(root, 0o755)
        machine = os.path.join(root, "machine")
        users = os.path.join(root, "users")
        os.mkdir(machine, 0o755)
        os.mkdir(users, 0o755)
        user = os.path.join(users, str(uid))
        os.mkdir(user, 0o700)
        os.chown(user, uid, principal.pw_gid)
        account_directory = os.path.join(user, "filecat-mutation-v1")
        os.mkdir(account_directory, 0o700)
        os.chown(account_directory, uid, principal.pw_gid)
        account = os.path.join(account_directory, ".filecat-mutation-owner-v1.lock")
        created = os.open(account, os.O_CREAT | os.O_EXCL | os.O_RDONLY, 0o600)
        os.fchown(created, uid, principal.pw_gid)
        os.close(created)
        native_hold = os.open(account, os.O_RDONLY | os.O_NONBLOCK | os.O_NOFOLLOW)
        fcntl.flock(native_hold, fcntl.LOCK_EX | fcntl.LOCK_NB)
        active = os.path.join(machine, "filecat-launch-v1.active")
        admission = os.path.join(machine, "filecat-launch-v1.admission")
        for path in (active, admission):
            descriptor = os.open(path, os.O_CREAT | os.O_EXCL | os.O_RDONLY, 0o644)
            os.close(descriptor)
        address = os.path.join(root, "bridge.sock")
        with socket.socket(socket.AF_UNIX, socket.SOCK_STREAM) as listener:
            listener.bind(address)
            os.chmod(address, 0o666)
            # As the socket unit sets it (PassCredentials=yes).
            listener.setsockopt(socket.SOL_SOCKET, socket.SO_PASSCRED, 1)
            listener.listen(64)
            process = launch(listener, root)
            reports_read, reports_write = os.pipe()
            controls_read, controls_write = os.pipe()
            child = os.fork()
            if child == 0:
                listener.close()
                os.close(reports_read)
                os.close(controls_write)
                try:
                    client(address, uid, principal.pw_gid, reports_write, controls_read)
                    os._exit(0)
                except BaseException as error:
                    print(f"client failed: {error}", file=sys.stderr, flush=True)
                    os._exit(1)
            os.close(reports_write)
            os.close(controls_read)
            root_process = fifo_process = None
            fifo_child = fifo_read = fifo_write = -1
            try:
                ready(reports_read, b"W")
                if exclusive_busy(admission) or not exclusive_busy(active) or not exclusive_busy(account):
                    raise RuntimeError("Admission stayed held while the client waited on a native account claim.")
                fcntl.flock(native_hold, fcntl.LOCK_UN)
                os.close(native_hold)
                native_hold = -1
                os.write(controls_write, b"G")
                ready(reports_read, b"I")
                service_log = finished(process)
                facts = os.stat(account, follow_symlinks=False)
                if not stat.S_ISREG(facts.st_mode) or facts.st_uid != uid or stat.S_IMODE(facts.st_mode) != 0o600:
                    raise RuntimeError("The broker changed the native account lock.")
                if exclusive_busy(admission) or not exclusive_busy(active) or not exclusive_busy(account):
                    raise RuntimeError("The machine and startup account claims have wrong lifetimes.")
                os.write(controls_write, b"R")
                ready(reports_read, b"R")
                if not exclusive_busy(active) or exclusive_busy(account):
                    raise RuntimeError("The startup account claim did not release independently.")
                os.write(controls_write, b"M")
                ready(reports_read, b"M")
                if not exclusive_busy(active) or not exclusive_busy(account):
                    raise RuntimeError("The mutation claim did not exclude a native contender.")
                os.write(controls_write, b"X")
                completed, status = os.waitpid(child, 0)
                child = -1
                if completed <= 0 or os.waitstatus_to_exitcode(status) != 0 or exclusive_busy(active) or (
                    exclusive_busy(account) or os.path.exists(os.path.join(root, "profile"))
                ):
                    raise RuntimeError("The client did not release both claims or wrote a profile.")

                # The account-only model intentionally refuses root and does not issue it descriptors.
                root_process = launch(listener, root)
                with socket.socket(socket.AF_UNIX, socket.SOCK_STREAM) as root_peer:
                    root_peer.connect(address)
                    root_peer.sendall(HELLO)
                    expect(refusal(root_peer), FAILED, "The answer to root")
                root_log = finished(root_process)

                # A hostile account leaf must fail without blocking the service on a FIFO open.
                os.unlink(account)
                os.mkfifo(account, 0o600)
                os.chown(account, uid, principal.pw_gid)
                fifo_process = launch(listener, root)
                fifo_read, fifo_write = os.pipe()
                fifo_child = os.fork()
                if fifo_child == 0:
                    listener.close()
                    os.close(fifo_read)
                    os.setgroups([])
                    os.setgid(principal.pw_gid)
                    os.setuid(uid)
                    with socket.socket(socket.AF_UNIX, socket.SOCK_STREAM) as connection:
                        connection.connect(address)
                        connection.sendall(HELLO)
                        held = receive_file(connection)
                        fcntl.flock(held, fcntl.LOCK_SH | fcntl.LOCK_NB)
                        connection.sendall(b"L")
                        if connection.recv(1) != b"G" or refusal(connection) != ACCOUNT:
                            os._exit(1)
                        os.close(held)
                    os.write(fifo_write, b"D")
                    os._exit(0)
                os.close(fifo_write)
                fifo_write = -1
                ready(fifo_read, b"D")
                os.close(fifo_read)
                fifo_read = -1
                _, fifo_status = os.waitpid(fifo_child, 0)
                fifo_child = -1
                if os.waitstatus_to_exitcode(fifo_status) != 0:
                    raise RuntimeError("The FIFO refusal client did not exit cleanly.")
                fifo_log = finished(fifo_process)
                if exclusive_busy(active) or os.path.exists(os.path.join(root, "profile")):
                    raise RuntimeError("A refused FIFO request retained a machine claim or wrote a profile.")

                # From here on the service creates the account's folder and file itself.
                os.unlink(account)
                os.rmdir(account_directory)
                service_process = launch(listener, root, once=False)
                check_requests.uid = uid
                try:
                    check_requests(address, admission, active)
                    with open(f"/proc/{service_process.pid}/status", encoding="ascii") as status:
                        peak, = [line.split(":")[1].strip() for line in status if line.startswith("VmHWM:")]
                finally:
                    service_process.terminate()
                    requests_log = service_process.communicate(timeout=12)[1].strip()
                # The README explains this text.
                expect(requests_log.count("The lock file filecat-launch-v1.active has unsafe ownership or binding."), 3, "Unsafe guard files in the journal")
                created = [(facts.st_uid, facts.st_gid, stat.filemode(facts.st_mode)) for facts in
                           (os.stat(path, follow_symlinks=False) for path in (account_directory, account))]
                expect(created, [(uid, principal.pw_gid, "drwx------"), (uid, principal.pw_gid, "-rw-------")], "What the service created")
                return {
                    "requests": "versions, silent clients, limits, starts together, busy admission, a lone session, an unsafe guard file",
                    "requests_log": sorted(set(requests_log.splitlines())), "requests_memory_peak": peak,
                    "host_uid": 0, "client_uid": uid, "client_gid": principal.pw_gid,
                    "root": root, "route": "private /run tmpfs, separate broker process",
                    "read_only_descriptors": True, "account_lock_uid": facts.st_uid,
                    "account_lock_mode": oct(stat.S_IMODE(facts.st_mode)),
                    "admission_released_before_account_wait": True,
                    "machine_and_account_exclusion": True,
                    "mutation_reacquire": True, "claims_release_after_client_exit": True,
                    "root_refused": "grant refused" in root_log,
                    "fifo_refused": "grant refused" in fifo_log,
                    "profile_unchanged": True,
                    "service_log": service_log, "root_log": root_log, "fifo_log": fifo_log,
                }
            finally:
                for pid in (child, fifo_child):
                    if pid > 0:
                        try:
                            os.kill(pid, 9)
                        except ProcessLookupError:
                            pass
                        os.waitpid(pid, 0)
                for descriptor in (reports_read, controls_write, fifo_read, fifo_write):
                    if descriptor >= 0:
                        os.close(descriptor)
                if native_hold >= 0:
                    os.close(native_hold)
                for broker in (process, root_process, fifo_process):
                    if broker is None or broker.stderr.closed:
                        continue
                    broker.kill()  # Nothing happens to one that has ended.
                    log = broker.communicate()[1].strip()
                    if log:
                        print(f"service: {log}", file=sys.stderr, flush=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--uid", type=int, required=True)
    args = parser.parse_args()
    print(json.dumps(run(args.uid), indent=2, sort_keys=True))
