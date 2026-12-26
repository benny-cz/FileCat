#!/usr/bin/env python3
"""Probe a host-opened guard FD handed to an ordinary Linux process.

This is a process/lock primitive check for the proposed Flatpak admission bridge,
not a Flatpak or FileCat qualification test. Run as root with --uid set to the
ordinary account. Every endpoint is private to a temporary directory.
"""

import argparse
import array
import errno
import fcntl
import json
import os
import pwd
import socket
import stat
import sys
import tempfile
import time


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


def receiver(address: str, uid: int | None, gid: int | None) -> None:
    if uid is not None and gid is not None:
        os.setgroups([])
        os.setgid(gid)
        os.setuid(uid)
    with socket.socket(socket.AF_UNIX, socket.SOCK_STREAM) as client:
        client.connect(address)
        _, controls, _, _ = client.recvmsg(1, socket.CMSG_SPACE(array.array("i").itemsize))
        descriptors = [array.array("i", data) for level, kind, data in controls
                       if level == socket.SOL_SOCKET and kind == socket.SCM_RIGHTS]
        if len(descriptors) != 1 or len(descriptors[0]) != 1:
            raise RuntimeError("The host did not pass exactly one guard descriptor.")
        fd = descriptors[0][0]
        try:
            fcntl.flock(fd, fcntl.LOCK_SH | fcntl.LOCK_NB)
            client.sendall(b"L" + os.fstat(fd).st_uid.to_bytes(4, "big"))
            if client.recv(1) != b"X":
                raise RuntimeError("The host did not release the receiver.")
            # Closing the descriptor, without LOCK_UN, releases this process's hold.
        finally:
            os.close(fd)


def run(uid: int, namespace_client: bool) -> dict:
    if os.geteuid() != 0:
        raise RuntimeError("The host-opened root-owned endpoint probe must run as root.")
    account = pwd.getpwuid(uid)
    with tempfile.TemporaryDirectory(prefix="fc-flatpak-fd-") as temporary:
        os.chmod(temporary, 0o755)
        path = os.path.join(temporary, "active")
        address = os.path.join(temporary, "bridge.sock")
        fd = os.open(path, os.O_CREAT | os.O_EXCL | os.O_RDONLY | os.O_CLOEXEC | os.O_NOFOLLOW, 0o644)
        listener = socket.socket(socket.AF_UNIX, socket.SOCK_STREAM)
        child = -1
        connection = None
        try:
            facts = os.fstat(fd)
            if not stat.S_ISREG(facts.st_mode) or facts.st_uid != 0 or facts.st_mode & 0o022:
                raise RuntimeError("The prototype endpoint is not a trusted root-owned regular file.")
            listener.bind(address)
            os.chmod(address, 0o666)
            listener.listen(1)
            child = os.fork()
            if child == 0:
                listener.close()
                os.close(fd)
                if namespace_client:
                    os.setgroups([])
                    os.setgid(account.pw_gid)
                    os.setuid(uid)
                    os.execv("/usr/bin/unshare", ["unshare", "-Urp", "--fork", "--mount-proc",
                                                   sys.executable, os.path.realpath(__file__),
                                                   "--receiver-socket", address])
                receiver(address, uid, account.pw_gid)
                os._exit(0)
            listener.settimeout(5)
            connection, _ = listener.accept()
            raw = connection.getsockopt(socket.SOL_SOCKET, socket.SO_PEERCRED, 12)
            peer_pid = int.from_bytes(raw[0:4], "little", signed=True)
            peer_uid = int.from_bytes(raw[4:8], "little")
            peer_gid = int.from_bytes(raw[8:12], "little")
            if peer_uid != uid or peer_gid != account.pw_gid or peer_pid <= 0 or (
                not namespace_client and peer_pid != child
            ):
                raise RuntimeError("The kernel peer credentials differ from the expected receiver.")
            user_namespace = os.readlink(f"/proc/{peer_pid}/ns/user")
            pid_namespace = os.readlink(f"/proc/{peer_pid}/ns/pid")
            if namespace_client and (user_namespace == os.readlink("/proc/self/ns/user") or
                                     pid_namespace == os.readlink("/proc/self/ns/pid")):
                raise RuntimeError("The receiver did not enter separate user and PID namespaces.")
            connection.sendmsg([b"F"], [(socket.SOL_SOCKET, socket.SCM_RIGHTS, array.array("i", [fd]))])
            connection.settimeout(5)
            reply = connection.recv(5, socket.MSG_WAITALL)
            if len(reply) != 5 or reply[0:1] != b"L":
                raise RuntimeError("The receiver did not confirm a shared lock.")
            receiver_owner = int.from_bytes(reply[1:], "big")
            if namespace_client and receiver_owner != 65534:
                raise RuntimeError("The namespace did not reproduce the unmapped root owner.")
            entries = []
            for _ in range(50):
                entries = lock_entries(path)
                if entries:
                    break
                time.sleep(0.01)
            if not entries:
                raise RuntimeError("/proc/locks did not show the transferred endpoint's lock.")
            holder_pid_matches = any(pid == peer_pid for pid, _ in entries)
            if not namespace_client and not holder_pid_matches:
                raise RuntimeError("/proc/locks did not name the ordinary receiver as holder.")
            if not exclusive_is_busy(path):
                raise RuntimeError("A competing exclusive scan entered during the shared hold.")
            os.close(fd)
            fd = -1
            if not exclusive_is_busy(path):
                raise RuntimeError("Closing the host's descriptor released the receiver's hold.")
            connection.sendall(b"X")
            expected_child = child
            finished, status = os.waitpid(child, 0)
            child = -1
            if finished != expected_child or os.waitstatus_to_exitcode(status) != 0:
                raise RuntimeError("The receiver did not exit cleanly.")
            if exclusive_is_busy(path):
                raise RuntimeError("The exclusive scan remained blocked after the receiver exited.")
            return {
                "host_uid": os.geteuid(), "endpoint_owner": facts.st_uid,
                "peer_pid": peer_pid, "peer_uid": peer_uid, "peer_gid": peer_gid,
                "namespace_client": namespace_client, "receiver_observed_owner": receiver_owner,
                "receiver_user_namespace": user_namespace, "receiver_pid_namespace": pid_namespace,
                "holders_in_proc_locks": [line for _, line in entries],
                "holder_pid_matches_peer": holder_pid_matches,
                "exclusive_blocked_during_hold": True,
                "hold_survived_host_close": True, "exclusive_allowed_after_exit": True,
            }
        finally:
            if connection is not None:
                connection.close()
            listener.close()
            if fd >= 0:
                os.close(fd)
            if child > 0:
                try:
                    os.kill(child, 9)
                except ProcessLookupError:
                    pass
                os.waitpid(child, 0)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--uid", type=int, help="ordinary receiver's host UID")
    parser.add_argument("--namespace-client", action="store_true", help="put the receiver in a remapped user and PID namespace")
    parser.add_argument("--receiver-socket", help=argparse.SUPPRESS)
    args = parser.parse_args()
    if args.receiver_socket:
        receiver(args.receiver_socket, None, None)
    elif args.uid is None:
        parser.error("--uid is required for the host probe")
    else:
        print(json.dumps(run(args.uid, args.namespace_client), indent=2, sort_keys=True))
