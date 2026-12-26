#!/usr/bin/env python3
"""Private Linux probe for an account-only Flatpak guard broker.

This is a protocol fixture, not an installed service or a FileCat client.
Run as root with --uid set to an ordinary account. It creates only a private
directory on /run and removes it. No app ID or .flatpak-info is trusted: any
process of the account can request the two read-only guard descriptors.
"""

import argparse
import array
import errno
import fcntl
import json
import os
import pwd
import select
import socket
import stat
import struct
import sys
import tempfile
import time


SO_PEERPIDFD = 77  # Linux 6.5; use exactly four output bytes to avoid a lost descriptor.
ACTIVE = "filecat-launch-v1.active"
ADMISSION = "filecat-launch-v1.admission"
ACCOUNT = ".filecat-mutation-owner-v1.lock"


def lock_entries(path: str) -> list[tuple[int, str]]:
    info = os.stat(path, follow_symlinks=False)
    identity = f"{os.major(info.st_dev):02x}:{os.minor(info.st_dev):02x}:{info.st_ino}"
    matches = []
    with open("/proc/locks", encoding="ascii") as entries:
        for line in entries:
            fields = line.split()
            if len(fields) >= 6 and fields[1] == "FLOCK" and fields[5] == identity:
                matches.append((int(fields[4]), line.strip()))
    return matches


def exclusive_is_busy(path: str) -> bool:
    fd = os.open(path, os.O_RDONLY | os.O_CLOEXEC | os.O_NOFOLLOW)
    try:
        try:
            fcntl.flock(fd, fcntl.LOCK_EX | fcntl.LOCK_NB)
            fcntl.flock(fd, fcntl.LOCK_UN)
            return False
        except OSError as error:
            if error.errno not in (errno.EAGAIN, errno.EWOULDBLOCK):
                raise
            return True
    finally:
        os.close(fd)


def receive_checked(connection: socket.socket, expected: bytes, pid: int, uid: int, gid: int) -> None:
    data, controls, flags, _ = connection.recvmsg(1, socket.CMSG_SPACE(struct.calcsize("3i")))
    credentials = []
    unexpected = False
    for level, kind, raw in controls:
        if level == socket.SOL_SOCKET and kind == socket.SCM_CREDENTIALS:
            credentials.append(struct.unpack("3i", raw))
        else:
            unexpected = True
            if level == socket.SOL_SOCKET and kind == socket.SCM_RIGHTS:
                leaked = array.array("i")
                leaked.frombytes(raw[:len(raw) - len(raw) % leaked.itemsize])
                for descriptor in leaked:
                    os.close(descriptor)
    if data != expected or credentials != [(pid, uid, gid)] or unexpected or flags & socket.MSG_CTRUNC:
        raise RuntimeError("The request or per-message kernel credentials changed.")


def receive_descriptor(connection: socket.socket) -> int:
    data, controls, _, _ = connection.recvmsg(1, socket.CMSG_SPACE(array.array("i").itemsize))
    descriptors = [array.array("i", raw) for level, kind, raw in controls
                   if level == socket.SOL_SOCKET and kind == socket.SCM_RIGHTS]
    if data != b"F" or len(descriptors) != 1 or len(descriptors[0]) != 1:
        raise RuntimeError("The broker did not transfer exactly one descriptor.")
    return descriptors[0][0]


def receiver(address: str) -> None:
    with socket.socket(socket.AF_UNIX, socket.SOCK_STREAM) as connection:
        connection.connect(address)
        connection.sendall(b"B")
        active = receive_descriptor(connection)
        account = -1
        try:
            if (fcntl.fcntl(active, fcntl.F_GETFL) & os.O_ACCMODE) != os.O_RDONLY:
                raise RuntimeError("The broker transferred a writable machine descriptor.")
            fcntl.flock(active, fcntl.LOCK_SH | fcntl.LOCK_NB)
            owner = os.fstat(active).st_uid
            connection.sendall(b"L" + owner.to_bytes(4, "big"))
            if connection.recv(1) != b"G":
                raise RuntimeError("The broker did not complete machine admission.")
            account = receive_descriptor(connection)
            if (fcntl.fcntl(account, fcntl.F_GETFL) & os.O_ACCMODE) != os.O_RDONLY:
                raise RuntimeError("The broker transferred a writable account descriptor.")
            fcntl.flock(account, fcntl.LOCK_EX | fcntl.LOCK_NB)
            connection.sendall(b"A")
            if connection.recv(1) != b"S":
                raise RuntimeError("The broker did not complete the startup account claim.")
            fcntl.flock(account, fcntl.LOCK_UN)
            connection.sendall(b"R")
            if connection.recv(1) != b"M":
                raise RuntimeError("Missing mutation hold command.")
            fcntl.flock(account, fcntl.LOCK_EX | fcntl.LOCK_NB)
            connection.sendall(b"H")
            if connection.recv(1) != b"X":
                raise RuntimeError("Missing final release command.")
        finally:
            # Do not explicitly unlock: the last descriptor close must release each claim.
            if account >= 0:
                os.close(account)
            os.close(active)


def verified_file(path: str, expected_uid: int, expected_mode: int) -> int:
    # A hostile account can replace its lock leaf with a FIFO; never block while opening it.
    fd = os.open(path, os.O_RDONLY | os.O_NONBLOCK | os.O_CLOEXEC | os.O_NOFOLLOW)
    facts = os.fstat(fd)
    named = os.stat(path, follow_symlinks=False)
    if not stat.S_ISREG(facts.st_mode) or facts.st_nlink != 1 or facts.st_uid != expected_uid or (
        stat.S_IMODE(facts.st_mode) != expected_mode or (facts.st_dev, facts.st_ino) != (named.st_dev, named.st_ino)
    ):
        os.close(fd)
        raise RuntimeError("A guard file is not a stable, private expected endpoint.")
    return fd


def run(uid: int, namespaced: bool, bad_account_fifo: bool = False) -> dict:
    if os.geteuid() != 0:
        raise RuntimeError("The host-side prototype requires root.")
    if uid <= 0:
        raise RuntimeError("The broker probe only admits an ordinary account.")
    account = pwd.getpwuid(uid)
    with tempfile.TemporaryDirectory(prefix="fc-flatpak-account-", dir="/run") as temporary:
        os.chmod(temporary, 0o755)
        machine = os.path.join(temporary, "machine")
        users = os.path.join(temporary, "users")
        user_root = os.path.join(users, str(uid))
        account_root = os.path.join(user_root, "filecat-mutation-v1")
        os.mkdir(machine, 0o755)
        os.mkdir(users, 0o755)
        os.mkdir(user_root, 0o700)
        os.chown(user_root, uid, account.pw_gid)
        os.mkdir(account_root, 0o700)
        os.chown(account_root, uid, account.pw_gid)
        active_path = os.path.join(machine, ACTIVE)
        admission_path = os.path.join(machine, ADMISSION)
        account_path = os.path.join(account_root, ACCOUNT)
        os.close(os.open(active_path, os.O_CREAT | os.O_EXCL | os.O_RDONLY, 0o644))
        os.close(os.open(admission_path, os.O_CREAT | os.O_EXCL | os.O_RDONLY, 0o644))
        account_created = os.open(account_path, os.O_CREAT | os.O_EXCL | os.O_RDONLY, 0o600)
        os.fchown(account_created, uid, account.pw_gid)
        os.close(account_created)
        if bad_account_fifo:
            os.unlink(account_path)
            os.mkfifo(account_path, 0o600)
            os.chown(account_path, uid, account.pw_gid)
        address = os.path.join(temporary, "bridge.sock")
        with socket.socket(socket.AF_UNIX, socket.SOCK_STREAM) as listener:
            listener.bind(address)
            os.chmod(address, 0o666)
            listener.listen(1)
            child = os.fork()
            if child == 0:
                listener.close()
                os.setgroups([])
                os.setgid(account.pw_gid)
                os.setuid(uid)
                if namespaced:
                    os.execv("/usr/bin/unshare", ["unshare", "-Urp", "--fork", "--mount-proc", sys.executable,
                                                   os.path.realpath(__file__), "--receiver-socket", address])
                receiver(address)
                os._exit(0)
            connection = None
            active = admission = account_fd = pidfd = -1
            try:
                listener.settimeout(8)
                connection, _ = listener.accept()
                connection.settimeout(8)
                connection.setsockopt(socket.SOL_SOCKET, socket.SO_PASSCRED, 1)
                peer_pid, peer_uid, peer_gid = struct.unpack("3i", connection.getsockopt(socket.SOL_SOCKET,
                                                                                          socket.SO_PEERCRED, 12))
                pidfd = struct.unpack("i", connection.getsockopt(socket.SOL_SOCKET, SO_PEERPIDFD, 4))[0]
                poller = select.poll()
                poller.register(pidfd, select.POLLIN)
                if peer_uid != uid or peer_pid <= 0 or poller.poll(0):
                    raise RuntimeError("The peer is not the selected living ordinary account.")
                receive_checked(connection, b"B", peer_pid, peer_uid, peer_gid)
                admission = verified_file(admission_path, 0, 0o644)
                fcntl.flock(admission, fcntl.LOCK_EX | fcntl.LOCK_NB)
                if not exclusive_is_busy(admission_path):
                    raise RuntimeError("The native startup contender was not blocked during admission.")
                active = verified_file(active_path, 0, 0o644)
                # The machine permit is established under admission before the account claim is tried.
                connection.sendmsg([b"F"], [(socket.SOL_SOCKET, socket.SCM_RIGHTS, array.array("i", [active]))])
                receive_checked(connection, b"L", peer_pid, peer_uid, peer_gid)
                owner = int.from_bytes(connection.recv(4, socket.MSG_WAITALL), "big")
                active_holders = lock_entries(active_path)
                named_active = os.stat(active_path, follow_symlinks=False)
                held_active = os.fstat(active)
                if not any(pid == peer_pid for pid, _ in active_holders) or not exclusive_is_busy(active_path) or (
                    named_active.st_dev, named_active.st_ino
                ) != (held_active.st_dev, held_active.st_ino):
                    raise RuntimeError("The peer did not hold the exact active endpoint.")
                os.close(active)
                active = -1
                if not exclusive_is_busy(active_path):
                    raise RuntimeError("Closing the broker's machine descriptor released the client permit.")
                fcntl.flock(admission, fcntl.LOCK_UN)
                os.close(admission)
                admission = -1
                if exclusive_is_busy(admission_path):
                    raise RuntimeError("Native startup admission stayed blocked after the machine grant.")
                connection.sendall(b"G")

                # Account ownership is a separate, shorter claim. It must not extend admission.
                account_fd = verified_file(account_path, uid, 0o600)
                connection.sendmsg([b"F"], [(socket.SOL_SOCKET, socket.SCM_RIGHTS,
                                               array.array("i", [account_fd]))])
                receive_checked(connection, b"A", peer_pid, peer_uid, peer_gid)
                account_holders = lock_entries(account_path)
                named_account = os.stat(account_path, follow_symlinks=False)
                held_account = os.fstat(account_fd)
                if not any(pid == peer_pid for pid, _ in account_holders) or not exclusive_is_busy(account_path) or (
                    named_account.st_dev, named_account.st_ino
                ) != (held_account.st_dev, held_account.st_ino):
                    raise RuntimeError("The peer did not hold the exact account endpoint.")
                if exclusive_is_busy(admission_path):
                    raise RuntimeError("The account claim incorrectly retained machine admission.")
                os.close(account_fd)
                account_fd = -1
                if not exclusive_is_busy(active_path) or not exclusive_is_busy(account_path):
                    raise RuntimeError("Closing broker descriptors released a client claim.")
                connection.sendall(b"S")
                receive_checked(connection, b"R", peer_pid, peer_uid, peer_gid)
                if not exclusive_is_busy(active_path) or exclusive_is_busy(account_path):
                    raise RuntimeError("The startup account claim did not release independently.")
                connection.sendall(b"M")
                receive_checked(connection, b"H", peer_pid, peer_uid, peer_gid)
                if not exclusive_is_busy(account_path):
                    raise RuntimeError("The mutation account claim did not exclude a native contender.")
                connection.sendall(b"X")
                finished, status = os.waitpid(child, 0)
                child = -1
                if finished <= 0 or os.waitstatus_to_exitcode(status) != 0 or poller.poll(1000) == []:
                    raise RuntimeError("The receiver did not finish and release its process descriptor.")
                if exclusive_is_busy(active_path) or exclusive_is_busy(account_path):
                    raise RuntimeError("A claim survived after its final client descriptor closed.")
                return {
                    "host_uid": os.geteuid(), "peer_uid": peer_uid, "peer_pid": peer_pid,
                    "peer_gid": peer_gid, "peer_pidfd_used": True, "namespace_client": namespaced,
                    "client_observed_machine_owner": owner,
                    "active_holders": [line for _, line in active_holders],
                    "account_holders": [line for _, line in account_holders],
                    "holder_pid_matches_peer": True, "broker_close_kept_both_claims": True,
                    "admission_blocked_until_machine_grant": True,
                    "admission_free_during_account_claim": True,
                    "startup_release_kept_machine_claim": True,
                    "mutation_claim_excluded_contender": True,
                    "both_claims_released_after_exit": True,
                    "application_identity_checked": False,
                }
            finally:
                if connection is not None:
                    connection.close()
                for descriptor in (active, admission, account_fd, pidfd):
                    if descriptor >= 0:
                        os.close(descriptor)
                if child > 0:
                    try:
                        os.kill(child, 9)
                    except ProcessLookupError:
                        pass
                    os.waitpid(child, 0)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--uid", type=int, help="ordinary account's host UID")
    parser.add_argument("--namespace-client", action="store_true")
    parser.add_argument("--bad-account-fifo", action="store_true", help="negative endpoint fixture")
    parser.add_argument("--receiver-socket", help=argparse.SUPPRESS)
    args = parser.parse_args()
    if args.receiver_socket:
        receiver(args.receiver_socket)
    elif args.uid is None:
        parser.error("--uid is required")
    else:
        print(json.dumps(run(args.uid, args.namespace_client, args.bad_account_fifo), indent=2, sort_keys=True))
