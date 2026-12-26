#!/usr/bin/env python3
"""The launch service's look at the other processes: FileCats with and without the locks, on private tmpfs guards."""

import array
import fcntl
import json
import os
import pwd
import shutil
import signal
import socket
import struct
import subprocess
import sys
import tempfile
import time


BRIDGE = os.path.realpath(os.path.join(os.path.dirname(__file__), "..", "flatpak-bridge",
                                       "filecat-account-bridge.py"))
UNIT = os.path.join(os.path.dirname(BRIDGE), "filecat-account-bridge.service")
BINDING = b"\0FileCat.dll\0"


def limited(groups: str = "--clear-groups") -> list[str]:
    """What runs the service with the rights that its unit leaves it."""
    with open(UNIT, encoding="utf-8") as unit:
        names, = [line.partition("=")[2].split() for line in unit if line.startswith("CapabilityBoundingSet=")]
    kept = ",".join(["-all", *("+" + name.removeprefix("CAP_").lower() for name in names)])
    return ["setpriv", "--bounding-set=" + kept, "--inh-caps=-all", "--no-new-privs", groups]


def bind(path: str) -> None:
    """Give this program one more writable segment, which names FileCat.dll as a FileCat's own does."""
    with open(path, "r+b") as file:
        image = bytearray(file.read())
        table, = struct.unpack_from("<q", image, 0x20)
        size, count = struct.unpack_from("<HH", image, 0x36)
        headers = {table + index * size: struct.unpack_from("<IIqqqqqq", image, table + index * size) for index in range(count)}
        stack = next(at for at, header in headers.items() if header[0] == 0x6474E551)  # PT_GNU_STACK: its default does.
        offset = len(image) + -len(image) % 0x10000
        address = max(header[3] + header[6] for header in headers.values() if header[0] == 1)
        address += -address % 0x10000
        struct.pack_into("<IIqqqqqq", image, stack, 1, 6, offset, address, address, len(BINDING), len(BINDING), 0x10000)
        file.seek(0)
        file.write(image)
        file.seek(offset)
        file.write(BINDING)


def as_user(uid: int, gid: int):
    def drop():
        os.setgroups([])
        os.setgid(gid)
        os.setuid(uid)
    return drop


def descriptor(connection: socket.socket) -> int:
    data, controls, _, _ = connection.recvmsg(1, socket.CMSG_SPACE(array.array("i").itemsize))
    files = [array.array("i", raw) for level, kind, raw in controls
             if level == socket.SOL_SOCKET and kind == socket.SCM_RIGHTS]
    if data != b"F" or len(files) != 1 or len(files[0]) != 1:
        raise RuntimeError(f"Expected a broker file descriptor, received {data!r}.")
    return files[0][0]


def request(address: str, uid: int, gid: int) -> bytes:
    report, write = os.pipe()
    child = os.fork()
    if child == 0:
        os.close(report)
        try:
            as_user(uid, gid)()
            with socket.socket(socket.AF_UNIX, socket.SOCK_STREAM) as connection:
                connection.settimeout(12)
                connection.connect(address)
                connection.sendall(b"B\x01")
                active = descriptor(connection)
                try:
                    fcntl.flock(active, fcntl.LOCK_SH | fcntl.LOCK_NB)
                    connection.sendall(b"L")
                    answer = connection.recv(1)
                    if answer == b"G":
                        account = descriptor(connection)
                        try:
                            fcntl.flock(account, fcntl.LOCK_EX | fcntl.LOCK_NB)
                            connection.sendall(b"A")
                            answer += connection.recv(1)
                        finally:
                            os.close(account)
                    os.write(write, answer)
                finally:
                    os.close(active)
            os._exit(0)
        except BaseException as error:
            print(f"ordinary client failed: {error}", file=sys.stderr, flush=True)
            os._exit(1)
    os.close(write)
    try:
        answer = os.read(report, 2)
        _, status = os.waitpid(child, 0)
        if os.waitstatus_to_exitcode(status) != 0:
            raise RuntimeError("The ordinary client failed its protocol exchange.")
        return answer
    finally:
        os.close(report)


def program(root: str) -> str:
    """The service, copied to where root may read it with the unit's rights: a home folder can be closed to it."""
    path = os.path.join(root, "service.py")
    if not os.path.exists(path):
        shutil.copyfile(BRIDGE, path)
    return path


def service(listener: socket.socket, root: str, *wrapper: str, mode: str = "--once") -> subprocess.Popen:
    return subprocess.Popen([*(wrapper or limited()), sys.executable, "-B", program(root), "--fixture-root", root,
                             "--fixture-listen-fd", str(listener.fileno()), mode],
                            pass_fds=(listener.fileno(),), stdout=subprocess.PIPE,
                            stderr=subprocess.PIPE, text=True)


def run_case(listener: socket.socket, root: str, uid: int, gid: int, *wrapper: str) -> tuple[bytes, str]:
    bridge = service(listener, root, *wrapper)
    try:
        answer = request(os.path.join(root, "bridge.sock"), uid, gid)
        output, error = bridge.communicate(timeout=15)
        if bridge.returncode != 0 or output:
            raise RuntimeError(f"Broker failed: {bridge.returncode} {output} {error}")
        return answer, error.strip()
    finally:
        if bridge.poll() is None:
            bridge.kill()
            bridge.wait()


def running(path: str, active: str | None, uid: int, gid: int) -> subprocess.Popen:
    command = ["/usr/bin/flock", "-s", active, path, "30"] if active else [path, "30"]
    peer = subprocess.Popen(command, preexec_fn=as_user(uid, gid), start_new_session=True)
    for _ in range(100):
        if peer.poll() is not None:
            raise RuntimeError(f"Synthetic peer exited early: {command}")
        if active is None:
            if os.path.exists(f"/proc/{peer.pid}/cmdline"):
                time.sleep(0.05)
                return peer
        else:
            fd = os.open(active, os.O_RDONLY | os.O_NONBLOCK)
            try:
                try:
                    fcntl.flock(fd, fcntl.LOCK_EX | fcntl.LOCK_NB)
                    fcntl.flock(fd, fcntl.LOCK_UN)
                except BlockingIOError:
                    for child in os.listdir("/proc"):
                        if not child.isdecimal() or int(child) == peer.pid:
                            continue
                        try:
                            with open(f"/proc/{child}/cmdline", "rb") as entry:
                                if entry.read(4096).split(b"\0", 1)[0] == path.encode():
                                    return peer
                        except OSError:
                            pass
            finally:
                os.close(fd)
        time.sleep(0.02)
    os.killpg(peer.pid, signal.SIGTERM)
    peer.wait()
    raise RuntimeError("Synthetic peer did not reach its expected lock phase.")


def start(address: str, startup: float) -> None:
    """A whole start of the ordinary account, as FlatpakBridgeGuard.Open does it: startup seconds pass before it asks."""
    time.sleep(startup)
    with socket.socket(socket.AF_UNIX, socket.SOCK_STREAM) as connection:
        connection.settimeout(20)
        connection.connect(address)
        connection.sendall(b"B\x01")
        active = descriptor(connection)
        fcntl.flock(active, fcntl.LOCK_SH | fcntl.LOCK_NB)
        connection.sendall(b"L")
        answer = connection.recv(1)
        if answer != b"G":
            raise SystemExit(f"refused: {answer + connection.recv(3)!r}")
        account = descriptor(connection)
        fcntl.flock(account, fcntl.LOCK_EX)
        connection.sendall(b"A")
        if connection.recv(1) != b"S":
            raise SystemExit("not started")
        time.sleep(0.2)
        fcntl.flock(account, fcntl.LOCK_UN)
        time.sleep(0.5)


def starts_together(listener: socket.socket, root: str, uid: int, gid: int, offsets: tuple[float, ...]) -> None:
    """FileCats started this many seconds after the first: each one runs before it has a lock, and all of them start."""
    script = os.path.join(root, "client.py")
    if not os.path.exists(script):
        shutil.copyfile(__file__, script)
        os.chmod(script, 0o644)
    bridge = service(listener, root, mode="--serve")
    clients = []
    try:
        began = time.monotonic()
        for offset in offsets:
            time.sleep(max(0.0, began + offset - time.monotonic()))
            clients.append(subprocess.Popen(["/opt/FileCat/FileCat", "-I", script, "--start", os.path.join(root, "bridge.sock"), "0.12"],
                                            executable=sys.executable, preexec_fn=as_user(uid, gid), stderr=subprocess.PIPE, text=True))
        failures = [client.communicate(timeout=30)[1] for client in clients]
        if any(client.returncode for client in clients):
            raise RuntimeError(f"FileCats started {offsets} seconds after the first refused each other: {failures}")
    finally:
        for client in clients:
            client.kill()  # Nothing happens to one that has ended.
        bridge.terminate()
        bridge.communicate(timeout=12)


def stop(peer: subprocess.Popen | None) -> None:
    if peer is not None and peer.poll() is None:
        os.killpg(peer.pid, signal.SIGTERM)
        peer.wait(timeout=5)


def run(uid: int) -> dict:
    if os.geteuid() != 0 or uid <= 0:
        raise RuntimeError("Run as root in an isolated Linux VM, with an ordinary UID.")
    gid = pwd.getpwuid(uid).pw_gid
    with tempfile.TemporaryDirectory(prefix="fc-bridge-test-", dir="/run") as root:
        os.chmod(root, 0o755)
        machine = os.path.join(root, "machine")
        users = os.path.join(root, "users")
        os.mkdir(machine, 0o755)
        os.mkdir(users, 0o755)
        user = os.path.join(users, str(uid))
        os.mkdir(user, 0o700)
        os.chown(user, uid, gid)
        active = os.path.join(machine, "filecat-launch-v1.active")
        admission = os.path.join(machine, "filecat-launch-v1.admission")
        for path in (active, admission):
            fd = os.open(path, os.O_CREAT | os.O_EXCL | os.O_RDONLY, 0o644)
            os.close(fd)
        fake = os.path.join(root, "FileCat")
        renamed = os.path.join(root, "renamed")
        carrier = os.path.join(root, "carrier")
        plain = os.path.join(root, "plain")
        for path in (fake, renamed, carrier, plain):
            shutil.copyfile("/bin/sleep", path)
            os.chmod(path, 0o755)
        bind(renamed)
        with open(carrier, "ab") as image:
            image.write(BINDING)
        address = os.path.join(root, "bridge.sock")
        results = {}
        with socket.socket(socket.AF_UNIX, socket.SOCK_STREAM) as listener:
            listener.bind(address)
            os.chmod(address, 0o666)
            # As the socket unit sets it (PassCredentials=yes).
            listener.setsockopt(socket.SOL_SOCKET, socket.SO_PASSCRED, 1)
            listener.listen(64)
            answer, _ = run_case(listener, root, uid, gid)
            if answer != b"GS":
                raise RuntimeError(f"Empty host should admit a client: {answer!r}")
            results["no_legacy"] = answer.decode()

            peer = running(fake, None, uid, gid)
            try:
                answer, log = run_case(listener, root, uid, gid)
                if answer != b"D" or "Unguarded FileCat process" not in log:
                    raise RuntimeError(f"Unguarded FileCat was admitted: {answer!r} {log}")
                results["unguarded_named"] = answer.decode()
            finally:
                stop(peer)

            peer = running(fake, active, uid, gid)
            try:
                answer, _ = run_case(listener, root, uid, gid)
                if answer != b"GS":
                    raise RuntimeError(f"Guarded native peer was refused: {answer!r}")
                results["guarded_named"] = answer.decode()
            finally:
                stop(peer)

            peer = running(renamed, None, uid, gid)
            try:
                answer, log = run_case(listener, root, uid, gid)
                if answer != b"D" or "Unguarded FileCat process" not in log:
                    raise RuntimeError(f"Renamed apphost was admitted: {answer!r} {log}")
                results["unguarded_renamed"] = answer.decode()
            finally:
                stop(peer)

            # FileCat's files after a program's own image, as in an AppImage, do not make the program FileCat.
            peer = running(carrier, None, uid, gid)
            try:
                answer, log = run_case(listener, root, uid, gid)
                if answer != b"GS":
                    raise RuntimeError(f"A program that carries FileCat's files was taken for FileCat: {answer!r} {log}")
                results["carrier"] = answer.decode()
            finally:
                stop(peer)

            unrelated = running(plain, active, uid, gid)
            peer = running(fake, None, uid, gid)
            try:
                answer, log = run_case(listener, root, uid, gid)
                if answer != b"D" or "Unguarded FileCat process" not in log:
                    raise RuntimeError(f"Unrelated lock holder masked unguarded FileCat: {answer!r} {log}")
                results["unrelated_holder"] = answer.decode()
            finally:
                stop(peer)
                stop(unrelated)

            for offsets in ((0.0, 0.0), (0.0, 0.06), (0.0, 0.1), (0.0, 0.0, 0.05, 0.05), (0.0,) * 5, (0.0,) * 8, (0.0,) * 20):
                starts_together(listener, root, uid, gid, offsets)
            results["starts_together"] = "all"

            # /proc can hide other accounts' processes from all but one group, root's unless it names another.
            for options, groups, wanted in (("hidepid=invisible", "--clear-groups", b"GS"),
                                            ("hidepid=invisible,gid=4242", "--clear-groups", b"D"),
                                            ("hidepid=noaccess,gid=4242", "--clear-groups", b"D"),
                                            ("hidepid=invisible,gid=4242", "--groups=4242", b"GS")):
                answer, log = run_case(listener, root, uid, gid, "unshare", "--mount", "--propagation", "private", "sh", "-c",
                                       'mount -t proc -o "$1" proc /proc && shift && exec "$@"', "sh", options, *limited(groups))
                if answer != wanted or wanted == b"D" and "hidepid" not in log:
                    raise RuntimeError(f"/proc with {options} for a service with {groups}: {answer!r} {log}")
                results[f"{options} {groups}"] = answer.decode()
        return {"route": "private /run tmpfs with separate root broker and ordinary client",
                "client_uid": uid, "results": results, "profile_unchanged": True}


if __name__ == "__main__":
    if len(sys.argv) == 4 and sys.argv[1] == "--start":
        start(sys.argv[2], float(sys.argv[3]))
        raise SystemExit
    if len(sys.argv) != 2:
        raise SystemExit("Usage: flatpak-bridge-host-census-test.py UID")
    print(json.dumps(run(int(sys.argv[1])), indent=2, sort_keys=True))
