#!/usr/bin/env python3
"""FileCat's start through a private copy of its Flatpak's host service, with a profile of its own, in a Linux VM.

This checks FileCat's own admission, without a Flatpak and without a display. Build FileCat.App with
-p:FileCatFlatpak=true first. The marker file it makes for the run only selects the route.
"""

import os
import pwd
import shutil
import socket
import subprocess
import sys
import tempfile


ROOT = os.path.realpath(os.path.join(os.path.dirname(__file__), "..", ".."))
APP = os.path.join(ROOT, "src/FileCat.App/bin/Debug/net10.0/FileCat.dll")
BROKER = os.path.join(ROOT, "eng/flatpak-bridge/filecat-account-bridge.py")
DOTNET = os.environ.get("DOTNET") or shutil.which("dotnet") or "/usr/local/bin/dotnet"
MARKER = "/.flatpak-info"
SOCKET_DIRECTORY = "/run/filecat"
SOCKET = os.path.join(SOCKET_DIRECTORY, "bridge-v1.sock")


def fail(message):
    raise RuntimeError(message)


def demote(uid, gid):
    os.setgroups([])
    os.setgid(gid)
    os.setuid(uid)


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
    descriptor = os.open(account, os.O_CREAT | os.O_EXCL | os.O_RDONLY, 0o600)
    os.fchown(descriptor, uid, gid)
    os.close(descriptor)
    for leaf in ("filecat-launch-v1.admission", "filecat-launch-v1.active"):
        descriptor = os.open(os.path.join(machine, leaf), os.O_CREAT | os.O_EXCL | os.O_RDONLY, 0o644)
        os.close(descriptor)
    profile = os.path.join(root, "profile")
    os.mkdir(profile, 0o700)
    os.chown(profile, uid, gid)
    return profile


def main(uid):
    if os.geteuid() != 0 or uid <= 0 or not os.path.isfile(APP):
        fail("Run as root with an ordinary UID after building FileCat.App with -p:FileCatFlatpak=true.")
    if os.path.lexists(MARKER) or os.path.lexists(SOCKET) or os.path.exists(SOCKET_DIRECTORY):
        fail("The temporary marker or bridge path already exists; refusing to replace it.")
    principal = pwd.getpwuid(uid)
    with tempfile.TemporaryDirectory(prefix="fc-bridge-test-", dir="/run") as root:
        profile = make_tree(root, uid, principal.pw_gid)
        address = os.path.join(root, "bridge.sock")
        with socket.socket(socket.AF_UNIX, socket.SOCK_STREAM) as listener:
            listener.bind(address)
            os.chmod(address, 0o666)
            # As the socket unit sets it (PassCredentials=yes).
            listener.setsockopt(socket.SOL_SOCKET, socket.SO_PASSCRED, 1)
            listener.listen(4)
            service = subprocess.Popen([sys.executable, "-B", BROKER, "--fixture-root", root,
                                        "--fixture-listen-fd", str(listener.fileno()), "--once"],
                                       pass_fds=(listener.fileno(),), stdout=subprocess.PIPE,
                                       stderr=subprocess.PIPE, text=True)
            try:
                os.mkdir(SOCKET_DIRECTORY, 0o755)
                os.symlink(address, SOCKET)
                with open(MARKER, "x", encoding="ascii") as marker:
                    marker.write("[Application]\nname=eu.filecat.FileCat\n")
                environment = os.environ.copy()
                environment.pop("DISPLAY", None)
                environment.pop("WAYLAND_DISPLAY", None)
                environment.update(HOME=profile, XDG_CONFIG_HOME=os.path.join(profile, "config"),
                                   XDG_DATA_HOME=os.path.join(profile, "data"),
                                   XDG_CACHE_HOME=os.path.join(profile, "cache"),
                                   DOTNET_CLI_HOME=profile, FILECAT_UI_LANGUAGE="en")
                app = subprocess.run([DOTNET, APP], env=environment,
                                     preexec_fn=lambda: demote(uid, principal.pw_gid),
                                     capture_output=True, text=True, timeout=25)
                service_output, service_error = service.communicate(timeout=10)
                if service.returncode != 0 or service_output or "grant completed" not in service_error:
                    fail(f"The product did not complete host admission: {service.returncode} {service_error!r}")
                if app.returncode != 1 or "could not open a window" not in app.stderr:
                    fail(f"The product did not reach the expected no-display exit: {app.returncode} {app.stderr!r}")
                os.unlink(SOCKET)
                refusal_profile = os.path.join(root, "refusal-profile")
                os.mkdir(refusal_profile, 0o700)
                os.chown(refusal_profile, uid, principal.pw_gid)
                environment.update(HOME=refusal_profile,
                                   XDG_CONFIG_HOME=os.path.join(refusal_profile, "config"),
                                   XDG_DATA_HOME=os.path.join(refusal_profile, "data"),
                                   XDG_CACHE_HOME=os.path.join(refusal_profile, "cache"),
                                   DOTNET_CLI_HOME=refusal_profile)
                refused = subprocess.run([DOTNET, APP], env=environment,
                                         preexec_fn=lambda: demote(uid, principal.pw_gid),
                                         capture_output=True, text=True, timeout=15)
                if refused.returncode != 1 or "No FileCat profile was opened" not in refused.stderr or \
                        "Install the filecat-flatpak-bridge package" not in refused.stderr:
                    fail(f"The product did not refuse missing provisioning: {refused.returncode} {refused.stderr!r}")
                if os.path.exists(os.path.join(refusal_profile, "config")) or os.path.exists(os.path.join(refusal_profile, "data")):
                    fail("A refused Flatpak product launch wrote profile state.")
                print("flatpak_product_client=broker_admitted,isolated_profile,no_display_exit,missing_socket_refusal passed")
            finally:
                if service.poll() is None:
                    service.terminate()
                    service.communicate(timeout=5)
                if os.path.lexists(MARKER):
                    os.unlink(MARKER)
                if os.path.lexists(SOCKET):
                    os.unlink(SOCKET)
                if os.path.isdir(SOCKET_DIRECTORY):
                    os.rmdir(SOCKET_DIRECTORY)


if __name__ == "__main__":
    if len(sys.argv) != 2 or not sys.argv[1].isdecimal():
        raise SystemExit("Usage: flatpak-bridge-app-startup-test.py UID")
    main(int(sys.argv[1]))
