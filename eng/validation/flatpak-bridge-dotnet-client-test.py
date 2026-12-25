#!/usr/bin/env python3
"""Private host-broker test of FileCat.Core's real Flatpak .NET admission client."""

import fcntl
import os
import pwd
import shutil
import signal
import socket
import stat
import subprocess
import sys
import tempfile
import time


ROOT = os.path.realpath(os.path.join(os.path.dirname(__file__), "..", ".."))
BROKER = os.path.join(ROOT, "eng/flatpak-bridge/filecat-account-bridge.py")
PROBE = os.path.join(ROOT, "eng/validation/FlatpakClientProbe/bin/Debug/net10.0/FileCat.FlatpakBridgeProbe.dll")
DOTNET = os.environ.get("DOTNET") or shutil.which("dotnet") or "/usr/local/bin/dotnet"
CHILDREN = []


def busy(path):
    descriptor = os.open(path, os.O_RDONLY | os.O_NONBLOCK | os.O_NOFOLLOW)
    try:
        try:
            fcntl.flock(descriptor, fcntl.LOCK_EX | fcntl.LOCK_NB)
            return False
        except BlockingIOError:
            return True
    finally:
        os.close(descriptor)


def check(condition, message):
    if not condition:
        raise RuntimeError(message)


def make_tree(root, uid, gid):
    os.chmod(root, 0o755)
    machine = os.path.join(root, "machine")
    users = os.path.join(root, "users")
    os.mkdir(machine, 0o755)
    os.mkdir(users, 0o755)
    user = os.path.join(users, str(uid))
    os.mkdir(user, 0o700)
    os.chown(user, uid, gid)
    directory = os.path.join(user, "filecat-mutation-v1")
    os.mkdir(directory, 0o700)
    os.chown(directory, uid, gid)
    account = os.path.join(directory, ".filecat-mutation-owner-v1.lock")
    descriptor = os.open(account, os.O_RDONLY | os.O_CREAT | os.O_EXCL, 0o600)
    os.fchown(descriptor, uid, gid)
    os.close(descriptor)
    for leaf in ("filecat-launch-v1.admission", "filecat-launch-v1.active"):
        descriptor = os.open(os.path.join(machine, leaf), os.O_RDONLY | os.O_CREAT | os.O_EXCL, 0o644)
        os.close(descriptor)
    return account, os.path.join(machine, "filecat-launch-v1.active"), os.path.join(machine, "filecat-launch-v1.admission")


def broker(listener, root):
    process = subprocess.Popen([sys.executable, "-B", BROKER, "--fixture-root", root,
                                "--fixture-listen-fd", str(listener.fileno()), "--once"],
                               pass_fds=(listener.fileno(),), stdout=subprocess.PIPE,
                               stderr=subprocess.PIPE, text=True, start_new_session=True)
    CHILDREN.append(process)
    return process


def client(user, socket_path, action):
    process = subprocess.Popen(["runuser", "-u", user, "--", DOTNET, PROBE,
                                socket_path, action], stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                               stderr=subprocess.PIPE, text=True, bufsize=1, start_new_session=True)
    CHILDREN.append(process)
    return process


def finish(service, peer, expected):
    output, error = peer.communicate(timeout=18)
    service_output, service_error = service.communicate(timeout=18)
    check(peer.returncode == 0 and expected in output,
          f".NET client failed: code={peer.returncode} stdout={output!r} stderr={error!r}")
    check(service.returncode == 0 and service_output == "" and "grant completed" in service_error,
          f"broker failed: code={service.returncode} stdout={service_output!r} stderr={service_error!r}")
    return output


def main(uid):
    check(os.geteuid() == 0 and uid > 0, "Run as root with an ordinary --uid.")
    check(os.path.isfile(PROBE), f"Build the .NET probe first: {PROBE}")
    principal = pwd.getpwuid(uid)
    with tempfile.TemporaryDirectory(prefix="fc-bridge-test-", dir="/run") as root:
        account, active, admission = make_tree(root, uid, principal.pw_gid)
        address = os.path.join(root, "bridge.sock")
        with socket.socket(socket.AF_UNIX, socket.SOCK_STREAM) as listener:
            listener.bind(address)
            os.chmod(address, 0o666)
            # As the socket unit sets it (PassCredentials=yes).
            listener.setsockopt(socket.SOL_SOCKET, socket.SO_PASSCRED, 1)
            listener.listen(4)
            service = broker(listener, root)
            peer = client(principal.pw_name, address, "startup")
            startup = finish(service, peer, "work=released")
            check("startup=admitted" in startup and "work=verified" in startup,
                  "The .NET client did not verify both startup and work leases.")
            check(not busy(active) and not busy(account) and not busy(admission),
                  "The .NET client leaked a guard after retirement.")

            service = broker(listener, root)
            peer = client(principal.pw_name, address, "scan")
            scan = finish(service, peer, "scan=unavailable")
            check("startup=admitted" in scan, "The .NET scan refusal missed launch admission.")

            service = broker(listener, root)
            holder = client(principal.pw_name, address, "retire")
            check(holder.stdout.readline().strip() == "startup=admitted" and
                  holder.stdout.readline().strip() == "owner=disposed" and
                  holder.stdout.readline().strip() == "work=holding",
                  "The .NET holder did not enter its mutation lease.")
            service_output, service_error = service.communicate(timeout=10)
            check(service.returncode == 0 and not service_output and "grant completed" in service_error,
                  "The broker did not complete the first .NET client's admission.")
            check(busy(active) and busy(account) and not busy(admission),
                  "The .NET mutation did not exclude native machine and account contenders.")
            second_service = broker(listener, root)
            second = client(principal.pw_name, address, "startup")
            time.sleep(0.7)
            check(second.poll() is None and busy(active) and busy(account) and not busy(admission),
                  "A second .NET client bypassed the first client's account claim or held machine admission.")
            holder.stdin.write("\n")
            holder.stdin.flush()
            holder_output, holder_error = holder.communicate(timeout=10)
            check(holder.returncode == 0 and "work=retired" in holder_output and not holder_error,
                  f"The first .NET client did not retire: {holder_error!r}")
            second_output = finish(second_service, second, "work=released")
            check("startup=admitted" in second_output,
                  "The second .NET client did not proceed after the first retired.")
            check(not busy(active) and not busy(account), "Two .NET sessions leaked a guard.")

            native = os.open(account, os.O_RDONLY | os.O_NONBLOCK | os.O_NOFOLLOW)
            fcntl.flock(native, fcntl.LOCK_EX | fcntl.LOCK_NB)
            try:
                service = broker(listener, root)
                peer = client(principal.pw_name, address, "startup")
                time.sleep(0.7)
                check(peer.poll() is None and busy(active) and not busy(admission),
                      "The .NET client kept machine admission while waiting for the native account owner.")
                fcntl.flock(native, fcntl.LOCK_UN)
                waited = finish(service, peer, "work=released")
                check("startup=admitted" in waited, "The .NET client failed after the native account release.")
            finally:
                os.close(native)
            check(not busy(active) and not busy(account), "The .NET wait path leaked a guard.")
            check(stat.S_ISREG(os.stat(account).st_mode) and not os.path.exists(os.path.join(root, "profile")),
                  "A probe wrote a profile or altered the native account endpoint.")
            print("flatpak_dotnet_client=startup,work,scan_refusal,owner_disposal_hold,two_client_wait,native_account_wait,retirement passed")


if __name__ == "__main__":
    if len(sys.argv) != 2 or not sys.argv[1].isdecimal():
        raise SystemExit("Usage: flatpak-bridge-dotnet-client-test.py UID")
    try:
        main(int(sys.argv[1]))
    finally:
        for process in CHILDREN:
            if process.poll() is None:
                os.killpg(process.pid, signal.SIGTERM)
                try:
                    process.communicate(timeout=3)
                except subprocess.TimeoutExpired:
                    os.killpg(process.pid, signal.SIGKILL)
                    process.communicate(timeout=3)
