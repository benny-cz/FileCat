#!/usr/bin/env python3
"""Exercise the installed account-only host socket as one ordinary process."""

import array
import argparse
import fcntl
import json
import os
import socket
import stat
import sys


SOCKET = "/run/filecat/bridge-v1.sock"


def receive_descriptor(connection: socket.socket) -> int:
    data, controls, flags, _ = connection.recvmsg(1, socket.CMSG_SPACE(array.array("i").itemsize))
    descriptors = []
    for level, kind, raw in controls:
        if level == socket.SOL_SOCKET and kind == socket.SCM_RIGHTS:
            passed = array.array("i")
            passed.frombytes(raw[:len(raw) - len(raw) % passed.itemsize])
            descriptors.extend(passed)
    if data != b"F" or len(descriptors) != 1 or flags & (socket.MSG_CTRUNC | socket.MSG_TRUNC):
        for descriptor in descriptors:
            os.close(descriptor)
        raise RuntimeError(f"Expected one host guard descriptor, got {data!r} and {len(descriptors)} descriptors.")
    return descriptors[0]


def facts(fd: int) -> dict:
    opened = os.fstat(fd)
    if not stat.S_ISREG(opened.st_mode) or fcntl.fcntl(fd, fcntl.F_GETFL) & os.O_ACCMODE:
        raise RuntimeError("The host transferred a writable or non-regular descriptor.")
    return {"device": opened.st_dev, "inode": opened.st_ino, "owner": opened.st_uid,
            "mode": oct(stat.S_IMODE(opened.st_mode))}


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--hold", action="store_true", help="accept test controls while keeping the grants")
    parser.add_argument("--expect-account-busy", action="store_true", help="test an independent account lock")
    parser.add_argument("--expect-refusal", action="store_true", help="print the service's reason for refusing a start")
    args = parser.parse_args()
    if args.hold + args.expect_account_busy + args.expect_refusal > 1:
        parser.error("The hold, busy and refusal controls are separate routes.")
    if os.getuid() == 0 or os.getuid() != os.geteuid():
        raise RuntimeError("The installed probe needs one ordinary account identity.")
    with socket.socket(socket.AF_UNIX, socket.SOCK_STREAM) as connection:
        connection.settimeout(10)
        connection.connect(SOCKET)
        connection.sendall(b"B\x01")
        if args.expect_refusal:
            answer = connection.recv(4, socket.MSG_WAITALL)
            if len(answer) != 4 or answer[:1] != b"D":
                raise RuntimeError(f"The service did not refuse: {answer!r}")
            print(json.dumps({"reason": answer[1]}))
            return
        active = receive_descriptor(connection)
        account = -1
        try:
            machine = facts(active)
            fcntl.flock(active, fcntl.LOCK_SH | fcntl.LOCK_NB)
            connection.sendall(b"L")
            if connection.recv(1) != b"G":
                raise RuntimeError("The host did not release machine admission.")
            account = receive_descriptor(connection)
            owner = facts(account)
            try:
                fcntl.flock(account, fcntl.LOCK_EX | fcntl.LOCK_NB)
            except BlockingIOError:
                if not args.expect_account_busy:
                    raise
                print(json.dumps({"account_busy": True, "uid": os.getuid(), "pid": os.getpid()}, sort_keys=True))
                return
            if args.expect_account_busy:
                raise RuntimeError("The account claim should have been held by the first client.")
            connection.sendall(b"A")
            if connection.recv(1) != b"S":
                raise RuntimeError("The host did not approve startup.")
            print(json.dumps({"uid": os.getuid(), "pid": os.getpid(), "route": SOCKET,
                              "machine": machine, "account": owner}, sort_keys=True), flush=True)
            if args.hold:
                for command in sys.stdin:
                    if command == "release-account\n":
                        fcntl.flock(account, fcntl.LOCK_UN)
                        print("RELEASED", flush=True)
                    elif command == "claim-account\n":
                        try:
                            fcntl.flock(account, fcntl.LOCK_EX | fcntl.LOCK_NB)
                        except BlockingIOError:
                            print("BUSY", flush=True)
                        else:
                            print("CLAIMED", flush=True)
                    elif command == "exit\n":
                        return
                    else:
                        raise RuntimeError("Unknown installed-probe control.")
        finally:
            if account >= 0:
                os.close(account)
            os.close(active)


if __name__ == "__main__":
    main()
