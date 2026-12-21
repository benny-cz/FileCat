#!/usr/bin/env python3
"""Development host broker for FileCat's account-only Flatpak guard protocol.

Systemd socket activation supplies fd 3. The service has fixed host paths and
never accepts a pathname, app ID or UID from a client. It is not installed by
any release package yet; see ADR-12 before proposing one.
"""

import argparse
import array
import ctypes
import errno
import fcntl
import os
import select
import socket
import stat
import struct
import sys
import time


SO_PEERPIDFD = 77  # Linux 6.5; request exactly sizeof(int).
TMPFS_MAGIC = 0x01021994
ADMISSION = "filecat-launch-v1.admission"
ACTIVE = "filecat-launch-v1.active"
ACCOUNT_DIRECTORY = "filecat-mutation-v1"
ACCOUNT = ".filecat-mutation-owner-v1.lock"
OPEN_DIRECTORY = os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW | os.O_CLOEXEC
OPEN_FILE = os.O_RDONLY | os.O_NONBLOCK | os.O_NOFOLLOW | os.O_CLOEXEC
ENTRY_NAMES = frozenset(("filecat", "filecat-tui"))
MANAGED_ENTRIES = frozenset(("filecat.dll", "filecat.terminal.dll"))
APPHOST_BINDINGS = (b"FileCat.dll\0", b"filecat-tui.dll\0")
IMAGE_LIMIT = 512 * 1024 * 1024  # Match FileCatProcessImage.ReadLimit.


class Refusal(Exception):
    pass


def tmpfs(fd: int) -> bool:
    # fstatfs starts with long f_type on the supported Linux x64 and arm64 ABIs.
    memory = ctypes.create_string_buffer(256)
    libc = ctypes.CDLL(None, use_errno=True)
    if libc.fstatfs(fd, memory) != 0:
        raise OSError(ctypes.get_errno(), "fstatfs failed")
    return ctypes.c_long.from_buffer(memory).value == TMPFS_MAGIC


def same_name(parent: int, leaf: str, held: int) -> bool:
    named = os.stat(leaf, dir_fd=parent, follow_symlinks=False)
    opened = os.fstat(held)
    return (named.st_dev, named.st_ino) == (opened.st_dev, opened.st_ino)


def open_directory(path: str, uid: int, mode: int | None, sticky_ok: bool = False) -> int:
    fd = os.open(path, OPEN_DIRECTORY)
    facts = os.fstat(fd)
    named = os.stat(path, follow_symlinks=False)
    if not stat.S_ISDIR(facts.st_mode) or facts.st_uid != uid or not tmpfs(fd) or (
        facts.st_dev, facts.st_ino
    ) != (named.st_dev, named.st_ino):
        os.close(fd)
        raise Refusal("The runtime directory is not a trusted tmpfs directory.")
    permissions = stat.S_IMODE(facts.st_mode)
    if mode is not None and permissions != mode or (
        mode is None and permissions & 0o022 and not (sticky_ok and permissions & stat.S_ISVTX)
    ):
        os.close(fd)
        raise Refusal(f"The fixed runtime directory {path} has unsafe mode {permissions:o}.")
    return fd


def open_named_file(parent: int, leaf: str, uid: int, mode: int) -> int:
    fd = os.open(leaf, OPEN_FILE, dir_fd=parent)
    facts = os.fstat(fd)
    if not stat.S_ISREG(facts.st_mode) or facts.st_nlink != 1 or facts.st_uid != uid or (
        stat.S_IMODE(facts.st_mode) != mode or not tmpfs(fd) or not same_name(parent, leaf, fd)
    ):
        os.close(fd)
        raise Refusal("A guard endpoint has unsafe ownership or binding.")
    return fd


def account_file(users: int, uid: int, gid: int) -> tuple[int, int, int]:
    user_leaf = str(uid)
    user = os.open(user_leaf, OPEN_DIRECTORY, dir_fd=users)
    facts = os.fstat(user)
    if not stat.S_ISDIR(facts.st_mode) or facts.st_uid != uid or stat.S_IMODE(facts.st_mode) != 0o700 or (
        not tmpfs(user) or not same_name(users, user_leaf, user)
    ):
        os.close(user)
        raise Refusal("The account runtime directory is missing or unsafe.")
    try:
        try:
            os.mkdir(ACCOUNT_DIRECTORY, 0o700, dir_fd=user)
            os.chown(ACCOUNT_DIRECTORY, uid, gid, dir_fd=user, follow_symlinks=False)
        except FileExistsError:
            pass
        directory = os.open(ACCOUNT_DIRECTORY, OPEN_DIRECTORY, dir_fd=user)
        facts = os.fstat(directory)
        if not stat.S_ISDIR(facts.st_mode) or facts.st_uid != uid or stat.S_IMODE(facts.st_mode) != 0o700 or (
            not tmpfs(directory) or not same_name(user, ACCOUNT_DIRECTORY, directory)
        ):
            os.close(directory)
            raise Refusal("The account lock directory is unsafe.")
        try:
            try:
                created = os.open(ACCOUNT, OPEN_FILE | os.O_CREAT | os.O_EXCL, 0o600, dir_fd=directory)
                os.fchown(created, uid, gid)
                os.close(created)
            except FileExistsError:
                pass
            claim = open_named_file(directory, ACCOUNT, uid, 0o600)
            return user, directory, claim
        except BaseException:
            os.close(directory)
            raise
    except BaseException:
        os.close(user)
        raise


def receive_checked(connection: socket.socket, expected: bytes, peer: tuple[int, int, int]) -> None:
    data, controls, flags, _ = connection.recvmsg(1, socket.CMSG_SPACE(struct.calcsize("3i")))
    credentials = []
    unexpected = False
    for level, kind, raw in controls:
        if level == socket.SOL_SOCKET and kind == socket.SCM_CREDENTIALS:
            credentials.append(struct.unpack("3i", raw))
        else:
            unexpected = True
            if level == socket.SOL_SOCKET and kind == socket.SCM_RIGHTS:
                passed = array.array("i")
                passed.frombytes(raw[:len(raw) - len(raw) % passed.itemsize])
                for descriptor in passed:
                    os.close(descriptor)
    if data != expected or credentials != [peer] or unexpected or flags & socket.MSG_CTRUNC:
        raise Refusal("The peer request or kernel credentials changed.")


def send_file(connection: socket.socket, fd: int) -> None:
    connection.sendmsg([b"F"], [(socket.SOL_SOCKET, socket.SCM_RIGHTS, array.array("i", [fd]))])


def holds_lock(fd: int, pid: int, kind: str) -> bool:
    # Match the descriptor actually sent to this peer. In the account-owned
    # directory, a pathname can be replaced between two separate checks.
    facts = os.fstat(fd)
    identity = f"{os.major(facts.st_dev):02x}:{os.minor(facts.st_dev):02x}:{facts.st_ino}"
    with open("/proc/locks", encoding="ascii") as entries:
        for line in entries:
            fields = line.split()
            if len(fields) >= 6 and fields[1] == "FLOCK" and fields[3] == kind and (
                fields[5] == identity and fields[4] == str(pid)
            ):
                return True
    return False


def lock_holders(fd: int, deadline: float) -> set[int]:
    """Host-visible holders of this exact active inode, excluding lock waiters."""
    facts = os.fstat(fd)
    identity = f"{os.major(facts.st_dev):02x}:{os.minor(facts.st_dev):02x}:{facts.st_ino}"
    holders = set()
    with open("/proc/locks", encoding="ascii") as entries:
        for line in entries:
            if time.monotonic() > deadline:
                raise Refusal("Host process census exceeded its time budget.")
            fields = line.split()
            if len(fields) >= 6 and fields[1] != "->" and fields[5] == identity:
                try:
                    pid = int(fields[4])
                except ValueError:
                    continue
                if pid > 0:
                    holders.add(pid)
    return holders


def apphost_binding(fd: int, deadline: float) -> bool | None:
    """Recognize a renamed FileCat apphost by the same bounded binding as native."""
    facts = os.fstat(fd)
    if not stat.S_ISREG(facts.st_mode) or facts.st_size > IMAGE_LIMIT:
        return None
    previous = b""
    total = 0
    while total < IMAGE_LIMIT:
        if time.monotonic() > deadline:
            raise Refusal("Host process census exceeded its time budget.")
        block = os.read(fd, min(8192, IMAGE_LIMIT - total))
        if not block:
            return False
        data = previous + block
        for binding in APPHOST_BINDINGS:
            start = 0
            while True:
                offset = data.find(binding, start)
                if offset < 0:
                    break
                if offset == 0 and not previous or offset > 0 and data[offset - 1] in (0, 47, 92):
                    return True
                start = offset + 1
        previous = data[-(max(map(len, APPHOST_BINDINGS)) + 1):]
        total += len(block)
    return None if os.read(fd, 1) else False


def open_process_image(root: str) -> int:
    """Use the image owner's FSUID for proc's PTRACE_MODE_READ_FSCREDS check.

    The broker's small capability set does not include CAP_SYS_PTRACE. Its
    effective UID stays root for the service, but Linux checks the FSUID when
    opening /proc/<pid>/exe. Restore it before reading from the opened file.
    """
    process = os.stat(root, follow_symlinks=False)
    libc = ctypes.CDLL(None, use_errno=True)
    libc.setfsuid.argtypes = [ctypes.c_uint]
    libc.setfsuid.restype = ctypes.c_int
    libc.setfsgid.argtypes = [ctypes.c_uint]
    libc.setfsgid.restype = ctypes.c_int
    previous_uid = libc.setfsuid(process.st_uid)
    previous_gid = libc.setfsgid(process.st_gid)
    selected_uid = libc.setfsuid(process.st_uid)
    selected_gid = libc.setfsgid(process.st_gid)
    try:
        if previous_uid != 0 or previous_gid != 0:
            raise RuntimeError("The host bridge did not start with root filesystem credentials.")
        if selected_uid != process.st_uid or selected_gid != process.st_gid:
            raise Refusal("Host process image identity could not be selected.")
        return os.open(root + "/exe", os.O_RDONLY | os.O_NONBLOCK | os.O_CLOEXEC)
    finally:
        libc.setfsuid(previous_uid)
        libc.setfsgid(previous_gid)
        if libc.setfsuid(previous_uid) != previous_uid or libc.setfsgid(previous_gid) != previous_gid:
            raise RuntimeError("Host process image identity could not be restored.")


def host_processes(deadline: float, requester_uid: int) -> dict[int, tuple[int, str, bool]]:
    """Collect FileCat matches and their parents in the host PID namespace."""
    processes = {}
    image_cache = {}
    try:
        entries = [entry.name for entry in os.scandir("/proc") if entry.name.isdecimal()]
    except OSError as error:
        raise Refusal(f"Host process inventory is unavailable: {error}") from error
    for leaf in entries:
        if time.monotonic() > deadline:
            raise Refusal("Host process census exceeded its time budget.")
        pid = int(leaf)
        if pid == os.getpid():
            continue
        root = f"/proc/{leaf}"
        try:
            with open(root + "/stat", "rb") as entry:
                process_stat = entry.read(4097)
            start, end = process_stat.find(b"("), process_stat.rfind(b")")
            if len(process_stat) > 4096 or start < 0 or end <= start:
                raise Refusal(f"Host process {pid} has an unreadable stat record.")
            fields = process_stat[end + 1:].split()
            if len(fields) <= 6:
                raise Refusal(f"Host process {pid} has an incomplete stat record.")
            if fields[0] in (b"Z", b"X") or int(fields[6]) & 0x00200000:
                continue  # Exited process or kernel thread.
            parent = int(fields[1])
            name = process_stat[start + 1:end].decode("utf-8", "replace")
            with open(root + "/cmdline", "rb") as entry:
                arguments = [item.decode("utf-8", "replace") for item in entry.read(65536).split(b"\0") if item][:16]
        except ValueError as error:
            raise Refusal(f"Host process {pid} has an invalid stat record.") from error
        except OSError as error:
            if error.errno in (errno.ENOENT, errno.ESRCH):
                continue  # Process ended during the inventory.
            raise Refusal(f"Host process {pid} cannot be inspected: {error}") from error
        matched = name.casefold() in ENTRY_NAMES
        if arguments:
            program = os.path.basename(arguments[0]).casefold()
            matched |= program in ENTRY_NAMES or (
                program.startswith("dotnet") and any(
                    os.path.basename(item).casefold() in MANAGED_ENTRIES for item in arguments[1:5]
                )
            )
        try:
            owner = os.stat(root, follow_symlinks=False).st_uid
        except OSError as error:
            if error.errno in (errno.ENOENT, errno.ESRCH):
                continue
            raise Refusal(f"Host process {pid} owner is unavailable: {error}") from error
        if not matched and owner == requester_uid:
            try:
                image = open_process_image(root)
            except OSError:
                image = -1  # Same limit as native: unreadable image is judged by name and arguments.
            if image >= 0:
                try:
                    facts = os.fstat(image)
                    key = (facts.st_dev, facts.st_ino)
                    if key not in image_cache:
                        image_cache[key] = apphost_binding(image, deadline)
                    matched = image_cache[key] is True
                except OSError as error:
                    if error.errno not in (errno.ENOENT, errno.ESRCH):
                        raise Refusal(f"Host process {pid} image inspection failed: {error}") from error
                finally:
                    os.close(image)
        processes[pid] = parent, name, matched
    return processes


def unguarded_filecat(active: int, requester_uid: int) -> tuple[int, str] | None:
    """Mirror the paired native census before granting sandbox startup."""
    deadline = time.monotonic() + 5.0
    holders = lock_holders(active, deadline)
    processes = host_processes(deadline, requester_uid)
    return unguarded_match(processes, holders)


def unguarded_match(processes: dict[int, tuple[int, str, bool]],
                    holders: set[int]) -> tuple[int, str] | None:
    """A FileCat process needs its own or one of four ancestors' active lock."""
    for pid, (parent, name, matched) in processes.items():
        if not matched:
            continue
        ancestor = pid
        for _ in range(5):
            if ancestor in holders:
                break
            peer = processes.get(ancestor)
            if peer is None or peer[0] <= 1:
                return pid, name
            ancestor = peer[0]
        else:
            return pid, name
    return None


def acquire_admission(fd: int) -> None:
    deadline = time.monotonic() + 2.0
    while True:
        try:
            fcntl.flock(fd, fcntl.LOCK_EX | fcntl.LOCK_NB)
            return
        except BlockingIOError:
            if time.monotonic() >= deadline:
                raise Refusal("Machine admission is busy.") from None
            time.sleep(0.02)


def serve_peer(connection: socket.socket, machine_root: str, users_root: str) -> None:
    # The client may wait up to ten seconds on a native account operation after
    # machine admission is released. Leave room for the census and handshake.
    connection.settimeout(20)
    connection.setsockopt(socket.SOL_SOCKET, socket.SO_PASSCRED, 1)
    peer = struct.unpack("3i", connection.getsockopt(socket.SOL_SOCKET, socket.SO_PEERCRED, 12))
    pid, uid, gid = peer
    if uid <= 0 or pid <= 0:
        raise Refusal("Only a living ordinary account can request guard descriptors.")
    pidfd = struct.unpack("i", connection.getsockopt(socket.SOL_SOCKET, SO_PEERPIDFD, 4))[0]
    machine = users = admission = active = user = account_dir = account = -1
    try:
        poller = select.poll()
        poller.register(pidfd, select.POLLIN)
        receive_checked(connection, b"B", peer)
        if poller.poll(0):
            raise Refusal("The peer ended before admission.")
        machine = open_directory(machine_root, 0, None, sticky_ok=True)
        users = open_directory(users_root, 0, 0o755)
        admission = open_named_file(machine, ADMISSION, 0, 0o644)
        acquire_admission(admission)
        active = open_named_file(machine, ACTIVE, 0, 0o644)
        send_file(connection, active)
        receive_checked(connection, b"L", peer)
        if poller.poll(0) or not same_name(machine, ACTIVE, active) or not holds_lock(active, pid, "READ"):
            raise Refusal("The peer did not retain the exact shared machine permit.")
        legacy = unguarded_filecat(active, uid)
        if legacy is not None:
            raise Refusal(f"Unguarded FileCat process {legacy[0]} ({legacy[1]}) is already running.")
        os.close(active)
        active = -1
        fcntl.flock(admission, fcntl.LOCK_UN)
        os.close(admission)
        admission = -1
        connection.sendall(b"G")

        user, account_dir, account = account_file(users, uid, gid)
        send_file(connection, account)
        receive_checked(connection, b"A", peer)
        if poller.poll(0) or not same_name(account_dir, ACCOUNT, account) or not holds_lock(account, pid, "WRITE"):
            raise Refusal("The peer did not retain the exact account startup claim.")
        os.close(account)
        account = -1
        connection.sendall(b"S")
    finally:
        for descriptor in (account, account_dir, user, active, admission, users, machine, pidfd):
            if descriptor >= 0:
                os.close(descriptor)


def listener_from_activation() -> socket.socket:
    if os.environ.get("LISTEN_FDS") != "1" or os.environ.get("LISTEN_PID") != str(os.getpid()):
        raise Refusal("Systemd must provide exactly one listening socket.")
    return socket.socket(fileno=3)


def check_listener(listener: socket.socket, path: str) -> None:
    if listener.family != socket.AF_UNIX or listener.type & socket.SOCK_STREAM != socket.SOCK_STREAM or (
        listener.getsockname() != path or listener.getsockopt(socket.SOL_SOCKET, socket.SO_ACCEPTCONN) != 1
    ):
        raise Refusal("The inherited listener is not the expected pathname Unix stream socket.")
    facts = os.stat(path, follow_symlinks=False)
    if not stat.S_ISSOCK(facts.st_mode) or facts.st_uid != 0 or stat.S_IMODE(facts.st_mode) != 0o666:
        raise Refusal("The bridge socket has unexpected ownership or mode.")


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--fixture-root", help="private /run/fc-bridge-test-* directory, test only")
    parser.add_argument("--fixture-listen-fd", type=int, help="inherited test socket, test only")
    parser.add_argument("--once", action="store_true", help="serve one connection, test only")
    args = parser.parse_args()
    if os.geteuid() != 0:
        raise Refusal("The host bridge must run as root.")
    if args.fixture_root:
        root = os.path.realpath(args.fixture_root)
        if not root.startswith("/run/fc-bridge-test-") or args.fixture_listen_fd is None or not args.once:
            raise Refusal("A fixture needs one private /run test root, inherited socket and --once.")
        fixture = open_directory(root, 0, 0o755)
        os.close(fixture)
        machine_root = os.path.join(root, "machine")
        users_root = os.path.join(root, "users")
        listener = socket.socket(fileno=args.fixture_listen_fd)
        socket_path = os.path.join(root, "bridge.sock")
    elif args.fixture_listen_fd is not None or args.once:
        raise Refusal("Test arguments cannot alter the installed service.")
    else:
        machine_root, users_root = "/run/lock", "/run/user"
        listener = listener_from_activation()
        socket_path = "/run/filecat/bridge-v1.sock"
    check_listener(listener, socket_path)
    with listener:
        while True:
            with listener.accept()[0] as connection:
                try:
                    serve_peer(connection, machine_root, users_root)
                    print("grant completed for kernel account peer", file=sys.stderr, flush=True)
                except (Refusal, OSError, TimeoutError) as error:
                    print(f"grant refused: {error}", file=sys.stderr, flush=True)
                    try:
                        connection.sendall(b"D")
                    except OSError:
                        pass
            if args.once:
                return 0


if __name__ == "__main__":
    try:
        raise SystemExit(main())
    except (Refusal, OSError) as error:
        print(f"bridge could not start: {error}", file=sys.stderr)
        raise SystemExit(1)
