#!/usr/bin/python3
"""Host service of FileCat's Flatpak: hands a sandboxed FileCat its launch locks.

Systemd socket activation supplies fd 3. The service has fixed host paths and
never accepts a pathname, app ID or UID from a client. README.md describes the
protocol and its limits.
"""

import argparse
import array
import contextlib
import ctypes
import enum
import errno
import fcntl
import os
import select
import socket
import stat
import struct
import sys
import termios
import threading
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
IMAGE_LIMIT = 512 * 1024 * 1024  # FileCatProcessImage.ReadLimit
SEGMENT_LIMIT = 64 * 1024 * 1024  # FileCatProcessImage.ElfDataSegmentLimit
IMAGE_BLOCK = 1024 * 1024

# What the journal's line about /proc ends with. The administrator's README (host-readme.txt) says what to do.
HIDDEN = "(hidepid)"

# The client names the protocol it speaks in its first message. FlatpakBridgeGuard.cs has the same numbers.
PROTOCOL_OLDEST = PROTOCOL_NEWEST = 1


class Reason(enum.IntEnum):
    """Why a request was refused. FileCat turns the number into its advice; the journal has the details."""

    VERSION = 1
    GUARD = 2
    BUSY = 3
    OTHER_FILECAT = 4
    CENSUS = 5
    ACCOUNT = 6
    CROWDED = 7
    KERNEL = 8
    FAILED = 9


# Requests at a time, in all and of one account. Each has a thread of its own, so a client that says nothing keeps only
# itself waiting. There is room for every FileCat that starts at one moment: one turned away here runs without a lock, and
# the others would refuse to start beside it.
REQUEST_LIMIT, ACCOUNT_LIMIT = 128, 32
# Of those, how many look at the other processes at a time. That is the costly part, and each of them has a lock by then.
LOOK_LIMIT, ACCOUNT_LOOK_LIMIT = 16, 4
# Seconds. A client answers at once, except while it waits for its own account's file changes (up to ten seconds there).
# Nobody else can start while a client holds up the machine admission, so that answer has the shortest limit.
HELLO_TIME, PERMIT_TIME, CLAIM_TIME, ADMISSION_TIME = 5.0, 3.0, 15.0, 5.0
# One look at the other processes, and how long a FileCat without the locks is looked at again before a start is refused
# for it: one that starts at the same moment takes them a little later (LaunchAdmission.InstalledCensusGrace).
CENSUS_TIME, CENSUS_GRACE = 5.0, 3.0
# No look begins later than this: the client waits 20 seconds for its answer.
TURN_TIME = 12.0


class Refusal(Exception):
    def __init__(self, message: str, reason: Reason = Reason.FAILED):
        super().__init__(message)
        self.reason = reason


class Places:
    """Room for so many at a time, in all and of each account."""

    def __init__(self, limit: int, account_limit: int):
        self._limit, self._account_limit = limit, account_limit
        self._changed = threading.Condition()
        self._accounts: dict[int, int] = {}

    def enter(self, uid: int, wait: float = 0.0) -> bool:
        with self._changed:
            if not self._changed.wait_for(lambda: self._accounts.get(uid, 0) < self._account_limit and (
                sum(self._accounts.values()) < self._limit
            ), max(0.0, wait)):
                return False
            self._accounts[uid] = self._accounts.get(uid, 0) + 1
            return True

    def leave(self, uid: int) -> None:
        with self._changed:
            self._accounts[uid] -= 1
            if self._accounts[uid] == 0:
                del self._accounts[uid]
            self._changed.notify_all()


REQUESTS, LOOKS = Places(REQUEST_LIMIT, ACCOUNT_LIMIT), Places(LOOK_LIMIT, ACCOUNT_LOOK_LIMIT)


class refusing:
    """Any failure inside the block refuses the request for this reason, unless it has a better one."""

    def __init__(self, reason: Reason):
        self.reason = reason

    def __enter__(self):
        return self

    def __exit__(self, kind, error, trace) -> bool:
        if isinstance(error, Refusal):
            if error.reason == Reason.FAILED:
                error.reason = self.reason
        elif isinstance(error, OSError):
            raise Refusal(str(error), self.reason) from error
        return False


@contextlib.contextmanager
def acting_as(uid: int, gid: int):
    """This thread reaches files as the account does until the block ends: with its file system UID and GID.

    The kernel checks them for files and for /proc/<pid>/exe, and takes root's rights over files away meanwhile. The
    thread's other identities stay root's, and other threads keep all of theirs.
    """
    libc = ctypes.CDLL(None, use_errno=True)
    libc.setfsuid.argtypes = libc.setfsgid.argtypes = [ctypes.c_uint]
    libc.setfsuid.restype = libc.setfsgid.restype = ctypes.c_int

    def change(to_uid: int, to_gid: int) -> bool:
        # Neither call reports a failure; a second one tells what the first one left.
        libc.setfsgid(to_gid)
        libc.setfsuid(to_uid)
        return libc.setfsgid(to_gid) == to_gid and libc.setfsuid(to_uid) == to_uid

    try:
        if not change(uid, gid):
            raise Refusal(f"The service could not act as account {uid}.")
        yield
    finally:
        if not change(0, 0):
            os._exit(1)  # Never go on with a thread that is not root's again. systemd starts the service anew.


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


@contextlib.contextmanager
def kept_unless_refused(fd: int):
    """Closes this descriptor if the block fails, in whatever way: an account can also rename its files at any moment, so that
    a look at the name finds nothing."""
    try:
        yield fd
    except BaseException:
        os.close(fd)
        raise


def open_directory(path: str, uid: int, mode: int | None, sticky_ok: bool = False) -> int:
    with kept_unless_refused(os.open(path, OPEN_DIRECTORY)) as fd:
        facts = os.fstat(fd)
        named = os.stat(path, follow_symlinks=False)
        if not stat.S_ISDIR(facts.st_mode) or facts.st_uid != uid or not tmpfs(fd) or (
            facts.st_dev, facts.st_ino
        ) != (named.st_dev, named.st_ino):
            raise Refusal("The runtime directory is not a trusted tmpfs directory.")
        permissions = stat.S_IMODE(facts.st_mode)
        if mode is not None and permissions != mode or (
            mode is None and permissions & 0o022 and not (sticky_ok and permissions & stat.S_ISVTX)
        ):
            raise Refusal(f"The fixed runtime directory {path} has unsafe mode {permissions:o}.")
        return fd


def open_named_file(parent: int, leaf: str, uid: int, mode: int) -> int:
    unsafe = f"The lock file {leaf} has unsafe ownership or binding."  # host-readme.txt has this text too.
    try:
        fd = os.open(leaf, OPEN_FILE, dir_fd=parent)
    except OSError as error:
        if error.errno in (errno.ELOOP, errno.EACCES, errno.ENXIO):  # A link, another account's closed file, a socket.
            raise Refusal(unsafe) from error
        raise
    with kept_unless_refused(fd):
        facts = os.fstat(fd)
        if not stat.S_ISREG(facts.st_mode) or facts.st_nlink != 1 or facts.st_uid != uid or (
            stat.S_IMODE(facts.st_mode) != mode or not tmpfs(fd) or not same_name(parent, leaf, fd)
        ):
            raise Refusal(unsafe)
        return fd


def account_file(users: int, uid: int) -> tuple[int, int, int]:
    """The account's lock, created where it is missing. The caller acts as the account, so that whatever the account puts in
    the way meanwhile, nothing but its own files can be created, opened or change hands."""
    user_leaf = str(uid)
    with kept_unless_refused(os.open(user_leaf, OPEN_DIRECTORY, dir_fd=users)) as user:
        facts = os.fstat(user)
        if not stat.S_ISDIR(facts.st_mode) or facts.st_uid != uid or stat.S_IMODE(facts.st_mode) != 0o700 or (
            not tmpfs(user) or not same_name(users, user_leaf, user)
        ):
            raise Refusal("The account runtime directory is missing or unsafe.")
        with contextlib.suppress(FileExistsError):
            os.mkdir(ACCOUNT_DIRECTORY, 0o700, dir_fd=user)
        with kept_unless_refused(os.open(ACCOUNT_DIRECTORY, OPEN_DIRECTORY, dir_fd=user)) as directory:
            facts = os.fstat(directory)
            if not stat.S_ISDIR(facts.st_mode) or facts.st_uid != uid or stat.S_IMODE(facts.st_mode) != 0o700 or (
                not tmpfs(directory) or not same_name(user, ACCOUNT_DIRECTORY, directory)
            ):
                raise Refusal("The account lock directory is unsafe.")
            with contextlib.suppress(FileExistsError):
                os.close(os.open(ACCOUNT, OPEN_FILE | os.O_CREAT | os.O_EXCL, 0o600, dir_fd=directory))
            return user, directory, open_named_file(directory, ACCOUNT, uid, 0o600)


def receive_message(connection: socket.socket, length: int, peer: tuple[int, int, int]) -> bytes:
    data, controls, flags, _ = connection.recvmsg(length, socket.CMSG_SPACE(struct.calcsize("3i")))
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
    if credentials != [peer] or unexpected or flags & socket.MSG_CTRUNC:
        raise Refusal("The peer request or kernel credentials changed.")
    return data


def receive_checked(connection: socket.socket, expected: bytes, peer: tuple[int, int, int], limit: float) -> None:
    connection.settimeout(limit)
    if receive_message(connection, 1, peer) != expected:
        raise Refusal("The peer request or kernel credentials changed.")


def receive_hello(connection: socket.socket, peer: tuple[int, int, int]) -> None:
    connection.settimeout(HELLO_TIME)
    data = receive_message(connection, 2, peer)
    if len(data) != 2 or data[:1] != b"B":
        raise Refusal("The peer did not speak this protocol.", Reason.VERSION)
    if not PROTOCOL_OLDEST <= data[1] <= PROTOCOL_NEWEST:
        raise Refusal(f"The peer speaks protocol {data[1]}.", Reason.VERSION)


def refuse(connection: socket.socket, reason: Reason) -> None:
    try:
        connection.settimeout(1.0)
        connection.sendall(bytes((ord("D"), reason, PROTOCOL_OLDEST, PROTOCOL_NEWEST)))
    except OSError:
        pass


def send_file(connection: socket.socket, fd: int) -> None:
    connection.sendmsg([b"F"], [(socket.SOL_SOCKET, socket.SCM_RIGHTS, array.array("i", [fd]))])


def unread(connection: socket.socket) -> bool:
    """Whether the client has yet to read something that was sent to it."""
    return struct.unpack("i", fcntl.ioctl(connection.fileno(), termios.TIOCOUTQ, bytes(4)))[0] > 0


def wait_until_read(connection: socket.socket) -> None:
    """Until the client has read all that was sent to it, or is gone."""
    # It may have sent its own end of the connection: unread here, that would stay open without the client. So nothing more
    # is let in, and all that has come is thrown away. The kernel closes the descriptors in it.
    connection.shutdown(socket.SHUT_RD)
    with contextlib.suppress(OSError):
        while connection.recv(4096):
            pass
    pause = 0.005
    while unread(connection):
        time.sleep(pause)
        pause = min(2 * pause, 1.0)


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
                raise Refusal("Host process census exceeded its time budget.", Reason.CENSUS)
            fields = line.split()
            if len(fields) >= 6 and fields[1] != "->" and fields[5] == identity:
                try:
                    pid = int(fields[4])
                except ValueError:
                    continue
                if pid > 0:
                    holders.add(pid)
    return holders


def writable_segments(fd: int, size: int) -> list[tuple[int, int]] | None:
    """Where a 64-bit little-endian ELF program has its writable loaded segments; None for any other file.

    A .NET program keeps the name of its entry in one, a few kilobytes long. What follows the loaded image is not the program:
    an AppImage has its files there, FileCat.dll among them. The rule of FileCatProcessImage.IsFileCatElfAppHost.
    """
    header = os.pread(fd, 64, 0)
    if len(header) != 64 or header[:6] != b"\x7fELF\x02\x01":
        return None
    table, = struct.unpack_from("<q", header, 0x20)
    entry, entries = struct.unpack_from("<HH", header, 0x36)
    # Linux runs no program with entries of another length.
    if entry != 56 or not 0 < entries <= 512 or not 64 <= table <= size - entry * entries:
        return None
    headers = os.pread(fd, entry * entries, table)
    if len(headers) != entry * entries:
        return None
    segments, budget = [], SEGMENT_LIMIT
    for index in range(entries):
        kind, flags, offset, _, _, length = struct.unpack_from("<IIqqqq", headers, index * entry)
        if kind != 1 or not flags & 2 or length == 0:  # PT_LOAD with PF_W
            continue
        if offset < 0 or not 0 < length <= budget or offset > size - length:
            return None
        budget -= length
        segments.append((offset, length))
    return segments


def holds_binding(fd: int, offset: int, length: int, deadline: float) -> bool:
    """Whether this part of the file names a FileCat entry, at its start or after a NUL or a slash."""
    previous, end = b"", offset + length
    while offset < end:
        if time.monotonic() > deadline:
            raise Refusal("Host process census exceeded its time budget.")
        block = os.pread(fd, min(IMAGE_BLOCK, end - offset), offset)
        if not block:
            break
        data = previous + block
        for binding in APPHOST_BINDINGS:
            start = 0
            while (found := data.find(binding, start)) >= 0:
                if found == 0 and not previous or found > 0 and data[found - 1] in b"\0/\\":
                    return True
                start = found + 1
        previous = data[-(max(map(len, APPHOST_BINDINGS)) + 1):]
        offset += len(block)
    return False


def apphost_binding(fd: int, deadline: float) -> bool | None:
    """Recognize a renamed FileCat by the entry its program is bound to, as FileCatProcessImage.IsFileCatAppHost does."""
    facts = os.fstat(fd)
    if not stat.S_ISREG(facts.st_mode):
        return None
    parts = writable_segments(fd, facts.st_size)
    if parts is None:
        if facts.st_size > IMAGE_LIMIT:
            return None
        parts = [(0, facts.st_size)]
    return any(holds_binding(fd, offset, length, deadline) for offset, length in parts)


def open_process_image(root: str) -> int:
    """/proc/<pid>/exe opens for its own account, and the service has no CAP_SYS_PTRACE to open it as root."""
    process = os.stat(root, follow_symlinks=False)
    with acting_as(process.st_uid, process.st_gid):
        return os.open(root + "/exe", os.O_RDONLY | os.O_NONBLOCK | os.O_CLOEXEC)


def host_processes(deadline: float, requester_pid: int, requester_uid: int,
                   images: dict[tuple[int, int], bool | None]) -> dict[int, tuple[int, str, bool]]:
    """Collect FileCat matches and their parents in the host PID namespace. What the programs are stays in images."""
    processes = {}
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
            if error.errno in (errno.EPERM, errno.EACCES):
                raise Refusal(f"/proc does not let the service look at process {pid} {HIDDEN}") from error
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
                    if key not in images:
                        images[key] = apphost_binding(image, deadline)
                    matched = images[key] is True
                except OSError as error:
                    if error.errno not in (errno.ENOENT, errno.ESRCH):
                        raise Refusal(f"Host process {pid} image inspection failed: {error}") from error
                finally:
                    os.close(image)
        processes[pid] = parent, name, matched
    if requester_pid not in processes:
        # Then other FileCats are missing from it too.
        raise Refusal(f"/proc does not show the service the process that asks {HIDDEN}")
    return processes


def unguarded_filecat(active: int, requester_pid: int, requester_uid: int) -> tuple[int, str] | None:
    """Mirror the paired native census before granting sandbox startup."""
    images = {}
    last_turn, found, give_up = time.monotonic() + TURN_TIME, None, None
    while True:
        wait = last_turn - time.monotonic()
        if wait < 0 or not LOOKS.enter(requester_uid, wait):
            # What an earlier look found is no answer: that FileCat may have its lock by now.
            earlier = f" An earlier look found process {found[0]} ({found[1]}) without a lock." if found else ""
            raise Refusal(
                f"Too many starts of account {requester_uid}, or of all, look at the other processes.{earlier}", Reason.CROWDED)
        try:
            began = time.monotonic()
            holders = lock_holders(active, began + CENSUS_TIME)
            found = unguarded_match(host_processes(began + CENSUS_TIME, requester_pid, requester_uid, images), holders)
        finally:
            LOOKS.leave(requester_uid)
        if found is None or give_up is not None and began >= give_up:
            return found
        give_up = give_up or time.monotonic() + CENSUS_GRACE  # Counted from here: the first look may have taken long itself.
        time.sleep(0.1)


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
    # Other starts hold it for a moment each; a scan of a disk holds it until it ends.
    deadline = time.monotonic() + ADMISSION_TIME
    while True:
        try:
            fcntl.flock(fd, fcntl.LOCK_EX | fcntl.LOCK_NB)
            return
        except BlockingIOError:
            if time.monotonic() >= deadline:
                raise Refusal("Machine admission is busy.", Reason.BUSY) from None
            time.sleep(0.02)


def peer_of(connection: socket.socket) -> tuple[int, int, int]:
    return struct.unpack("3i", connection.getsockopt(socket.SOL_SOCKET, socket.SO_PEERCRED, 12))


def serve_peer(connection: socket.socket, machine_root: str, users_root: str) -> None:
    peer = peer_of(connection)
    pid, uid, gid = peer
    if uid <= 0 or pid <= 0:
        raise Refusal("Only a living ordinary account can request guard descriptors.")
    with refusing(Reason.KERNEL):
        pidfd = struct.unpack("i", connection.getsockopt(socket.SOL_SOCKET, SO_PEERPIDFD, 4))[0]
    machine = users = admission = active = user = account_dir = account = -1
    try:
        poller = select.poll()
        poller.register(pidfd, select.POLLIN)
        receive_hello(connection, peer)
        if poller.poll(0):
            raise Refusal("The peer ended before admission.")
        with refusing(Reason.GUARD):
            machine = open_directory(machine_root, 0, None, sticky_ok=True)
            admission = open_named_file(machine, ADMISSION, 0, 0o644)
            active = open_named_file(machine, ACTIVE, 0, 0o644)
        with refusing(Reason.ACCOUNT):
            users = open_directory(users_root, 0, 0o755)
        acquire_admission(admission)
        send_file(connection, active)
        receive_checked(connection, b"L", peer, PERMIT_TIME)
        if poller.poll(0) or not same_name(machine, ACTIVE, active) or not holds_lock(active, pid, "READ"):
            raise Refusal("The peer did not retain the exact shared machine permit.")
        # The peer's shared lock keeps a scan out from here on. Others can start meanwhile: one that starts at this moment
        # needs admission to take the lock that this start looks for.
        fcntl.flock(admission, fcntl.LOCK_UN)
        os.close(admission)
        admission = -1
        with refusing(Reason.CENSUS):
            try:
                legacy = unguarded_filecat(active, pid, uid)
            except Refusal:
                if poller.poll(0):  # Then it is missing from the list of processes for no other reason.
                    raise Refusal("The peer ended before the look at the other processes did.") from None
                raise
        if legacy is not None:
            raise Refusal(f"Unguarded FileCat process {legacy[0]} ({legacy[1]}) is already running.", Reason.OTHER_FILECAT)
        os.close(active)
        active = -1
        connection.sendall(b"G")

        with refusing(Reason.ACCOUNT), acting_as(uid, gid):
            user, account_dir, account = account_file(users, uid)
        send_file(connection, account)
        receive_checked(connection, b"A", peer, CLAIM_TIME)
        with refusing(Reason.ACCOUNT), acting_as(uid, gid):
            unchanged = same_name(account_dir, ACCOUNT, account)
        if poller.poll(0) or not unchanged or not holds_lock(account, pid, "WRITE"):
            raise Refusal("The peer did not retain the exact account startup claim.")
        os.close(account)
        account = -1
        connection.sendall(b"S")
    finally:
        for descriptor in (account, account_dir, user, active, admission, users, machine, pidfd):
            if descriptor >= 0:
                os.close(descriptor)


def serve(connection: socket.socket, machine_root: str, users_root: str) -> None:
    with connection:
        try:
            serve_peer(connection, machine_root, users_root)
            print("grant completed for kernel account peer", file=sys.stderr, flush=True)
        except Exception as error:  # Whatever went wrong, the client gets an answer and the service goes on.
            print(f"grant refused: {error or type(error).__name__}", file=sys.stderr, flush=True)
            waits = unread(connection)
            refuse(connection, error.reason if isinstance(error, Refusal) else Reason.FAILED)
            if not waits:
                return
        # A descriptor on its way counts against root, also after this side has closed the connection. So the request keeps
        # its place until then, and an account has only so many of them on their way.
        wait_until_read(connection)


def serve_apart(connection: socket.socket, machine_root: str, users_root: str) -> None:
    uid = peer_of(connection)[1]
    if not REQUESTS.enter(uid):
        print(f"grant refused: account {uid} or this service has too many requests", file=sys.stderr, flush=True)
        with connection:
            refuse(connection, Reason.CROWDED)
        return

    def run() -> None:
        try:
            serve(connection, machine_root, users_root)
        finally:
            REQUESTS.leave(uid)

    try:
        threading.Thread(target=run, daemon=True).start()
    except RuntimeError as error:  # No thread to be had.
        REQUESTS.leave(uid)
        print(f"grant refused: {error}", file=sys.stderr, flush=True)
        with connection:
            refuse(connection, Reason.CROWDED)


def listener_from_activation() -> socket.socket:
    if os.environ.get("LISTEN_FDS") != "1" or os.environ.get("LISTEN_PID") != str(os.getpid()):
        raise Refusal("Systemd must provide exactly one listening socket.")
    return socket.socket(fileno=3)


def check_listener(listener: socket.socket, path: str) -> None:
    if listener.family != socket.AF_UNIX or listener.type & socket.SOCK_STREAM != socket.SOCK_STREAM or (
        listener.getsockname() != path or listener.getsockopt(socket.SOL_SOCKET, socket.SO_ACCEPTCONN) != 1
    ):
        raise Refusal("The inherited listener is not the expected pathname Unix stream socket.")
    # Connections inherit this from the listener: since Linux 6.16 when they are made, so a client's first message has
    # its kernel credentials only if the socket unit set the option (PassCredentials=yes) before the client connected.
    if listener.getsockopt(socket.SOL_SOCKET, socket.SO_PASSCRED) != 1:
        raise Refusal("The inherited listener does not pass its peers' credentials.")
    facts = os.stat(path, follow_symlinks=False)
    if not stat.S_ISSOCK(facts.st_mode) or facts.st_uid != 0 or stat.S_IMODE(facts.st_mode) != 0o666:
        raise Refusal("The bridge socket has unexpected ownership or mode.")


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--fixture-root", help="private /run/fc-bridge-test-* directory, test only")
    parser.add_argument("--fixture-listen-fd", type=int, help="inherited test socket, test only")
    parser.add_argument("--once", action="store_true", help="serve one connection, test only")
    parser.add_argument("--serve", action="store_true", help="serve a fixture as the installed service serves, test only")
    args = parser.parse_args()
    if os.geteuid() != 0:
        raise Refusal("The host bridge must run as root.")
    if args.fixture_root:
        root = os.path.realpath(args.fixture_root)
        if not root.startswith("/run/fc-bridge-test-") or args.fixture_listen_fd is None or args.once == args.serve:
            raise Refusal("A fixture needs one private /run test root, an inherited socket, and --once or --serve.")
        fixture = open_directory(root, 0, 0o755)
        os.close(fixture)
        machine_root = os.path.join(root, "machine")
        users_root = os.path.join(root, "users")
        listener = socket.socket(fileno=args.fixture_listen_fd)
        socket_path = os.path.join(root, "bridge.sock")
    elif args.fixture_listen_fd is not None or args.once or args.serve:
        raise Refusal("Test arguments cannot alter the installed service.")
    else:
        machine_root, users_root = "/run/lock", "/run/user"
        listener = listener_from_activation()
        socket_path = "/run/filecat/bridge-v1.sock"
    check_listener(listener, socket_path)
    with listener:
        while True:
            connection = listener.accept()[0]
            if args.once:
                serve(connection, machine_root, users_root)
                return 0
            serve_apart(connection, machine_root, users_root)


if __name__ == "__main__":
    try:
        raise SystemExit(main())
    except (Refusal, OSError) as error:
        print(f"bridge could not start: {error}", file=sys.stderr)
        raise SystemExit(1)
