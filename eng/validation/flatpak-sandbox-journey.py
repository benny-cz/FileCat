#!/usr/bin/env python3
"""FileCat in a sandbox laid out as Flatpak lays it out, without building a Flatpak.

Run as root on a disposable x86-64 Linux desktop VM:

    flatpak-sandbox-journey.py UID APP_FOLDER WORK_FOLDER HARNESS

APP_FOLDER holds a FileCat built with -p:FileCatFlatpak=true, WORK_FOLDER is a new folder of the account UID for pictures
and logs, and HARNESS is the FileCat.CoreCrashHarness program, which reads and saves a password. All three have to be
where the sandbox shows them: in the home folders, /opt, /srv or /mnt. It needs Xvfb, xdotool, ImageMagick, bubblewrap,
xdg-dbus-proxy, xdg-desktop-portal with its GTK backend, GNOME Keyring and Python's GObject bindings.

Bubblewrap makes the folders, the marker, the user and process namespaces, the filtered session bus and the seccomp filter
that Flatpak makes, with the system's own /usr as the runtime. FileCat's host service, the portals, the keyring and the
accessibility bus are the real ones; the program that opens files only records what it gets. The display, the session bus,
the home folder and the launch locks are private to the run. What only a real Flatpak has (its repository, its runtime,
the sandbox for WebKit's pages) is not checked here.
"""

import json
import os
import pwd
import re
import shutil
import signal
import socket
import struct
import subprocess
import sys
import tempfile
import time
import zipfile

REPOSITORY = os.path.realpath(os.path.join(os.path.dirname(__file__), "..", ".."))
SERVICE = os.path.join(REPOSITORY, "eng/flatpak-bridge/filecat-account-bridge.py")
APP_ID = "eu.filecat.FileCat"
DISPLAY = "77"
# Flatpak's flatpak-exports.c: what --filesystem=host leaves out of "/".
NOT_THE_HOSTS = {"lib", "lib32", "lib64", "bin", "sbin", "usr", "boot", "efi", "root", "tmp", "etc", "app", "run", "proc", "sys", "dev", "var"}


def say(*what):
    print(time.strftime("%H:%M:%S"), *what, flush=True)


# ---- As root: the host service, then the account's session ----------------------------------------------------------

def as_root(uid, arguments):
    account = pwd.getpwuid(uid)
    app, work = os.path.realpath(arguments[0]), os.path.realpath(arguments[1])
    root = tempfile.mkdtemp(prefix="fc-bridge-test-", dir="/run")
    service = None
    try:
        os.chmod(root, 0o755)
        for name in ("machine", "users"):
            os.mkdir(os.path.join(root, name), 0o755)
        for leaf in ("filecat-launch-v1.admission", "filecat-launch-v1.active"):
            os.close(os.open(os.path.join(root, "machine", leaf), os.O_CREAT | os.O_EXCL | os.O_RDONLY, 0o644))
            os.chmod(os.path.join(root, "machine", leaf), 0o644)
        for private in (os.path.join(root, "users", str(uid)), os.path.join(root, "rt")):
            os.mkdir(private, 0o700)
            os.chown(private, uid, account.pw_gid)
        listener = socket.socket(socket.AF_UNIX, socket.SOCK_STREAM)
        address = os.path.join(root, "bridge.sock")
        listener.bind(address)
        os.chmod(address, 0o666)
        listener.setsockopt(socket.SOL_SOCKET, socket.SO_PASSCRED, 1)  # as the socket unit sets it
        listener.listen(8)
        log = open(os.path.join(root, "service.log"), "wb")
        service = subprocess.Popen([sys.executable, "-B", SERVICE, "--fixture-root", root, "--fixture-listen-fd", str(listener.fileno()), "--serve"],
                                   pass_fds=(listener.fileno(),), stdout=log, stderr=log)
        listener.close()
        environment = {"PATH": "/usr/sbin:/usr/bin:/sbin:/bin", "HOME": account.pw_dir, "USER": account.pw_name, "LOGNAME": account.pw_name, "LANG": "C.UTF-8"}
        status = subprocess.run(["runuser", "-u", account.pw_name, "--", sys.executable, "-B", os.path.realpath(__file__), "--session", root, app, work, os.path.realpath(arguments[2])],
                                env=environment).returncode
        service.send_signal(signal.SIGTERM)
        service.wait(10)
        with open(os.path.join(root, "service.log"), encoding="utf-8") as text:
            print("-- host service\n" + text.read()[-1500:].rstrip())
        return status
    finally:
        if service is not None and service.poll() is None:
            service.kill()
            service.wait()
        shutil.rmtree(root, ignore_errors=True)


# ---- As the account: a private display, home and session bus -------------------------------------------------------

def session(root, app, work, harness):
    home = os.path.join(work, "home")
    for folder in (work, home, *(os.path.join(home, name) for name in (".config/xdg-desktop-portal", ".local/share/applications", "Documents", "sub"))):
        os.makedirs(folder, exist_ok=True)
    recorder = os.path.join(work, "record.py")
    with open(recorder, "w", encoding="utf-8") as text:
        text.write(f"import json, sys\nwith open({os.path.join(work, 'opened.log')!r}, 'a', encoding='utf-8') as log: log.write(json.dumps(sys.argv[1:]) + '\\n')\n")
    types = ("text/plain", "inode/directory", "x-scheme-handler/https")
    with open(os.path.join(home, ".local/share/applications/filecat-recorder.desktop"), "w", encoding="utf-8") as text:
        text.write(f"[Desktop Entry]\nType=Application\nName=Recorder\nExec={sys.executable} {recorder} %U\nMimeType={';'.join(types)};\n")
    with open(os.path.join(home, ".config/mimeapps.list"), "w", encoding="utf-8") as text:
        text.write("".join(f"[{group}]\n" + "".join(f"{kind}=filecat-recorder.desktop\n" for kind in types) for group in ("Default Applications", "Added Associations")))
    with open(os.path.join(home, ".config/xdg-desktop-portal/portals.conf"), "w", encoding="utf-8") as text:
        text.write("[preferred]\ndefault=gtk\norg.freedesktop.impl.portal.Secret=gnome-keyring\n")
    with open(os.path.join(home, ".config/user-dirs.dirs"), "w", encoding="utf-8") as text:
        text.write('XDG_DOCUMENTS_DIR="$HOME/Documents"\n')
    environment = dict(os.environ, HOME=home, XDG_RUNTIME_DIR=os.path.join(root, "rt"), DISPLAY=":" + DISPLAY, XDG_CURRENT_DESKTOP="FileCatTest",
                       GTK_A11Y="none", LC_ALL="C.UTF-8")
    for name in ("WAYLAND_DISPLAY", "DBUS_SESSION_BUS_ADDRESS", "XDG_DATA_HOME", "XDG_CONFIG_HOME", "XDG_CACHE_HOME"):
        environment.pop(name, None)
    display = subprocess.Popen(["Xvfb", ":" + DISPLAY, "-screen", "0", "1280x800x24", "-nolisten", "tcp"], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    try:
        time.sleep(1)
        # The dbus-daemon of dbus-run-session listens in the private runtime folder.
        return subprocess.run(["dbus-run-session", "--", sys.executable, "-B", os.path.realpath(__file__), "--journey", root, app, work, harness],
                              env=environment, cwd=home).returncode
    finally:
        display.terminate()
        display.wait(10)


# ---- The sandbox ----------------------------------------------------------------------------------------------------

def seccomp_filter():
    """Flatpak's blocklist (flatpak-run.c, setup_seccomp) for x86-64, as classic BPF."""
    eperm, enosys = 1, 38
    simple = {103: eperm, 134: eperm, 163: eperm, 179: eperm, 248: eperm, 249: eperm, 250: eperm, 279: eperm, 237: eperm, 239: eperm, 238: eperm, 256: eperm,
              272: eperm, 308: eperm, 165: eperm, 166: eperm, 155: eperm, 161: eperm, 435: enosys, 428: enosys, 429: enosys, 430: enosys, 431: enosys, 432: enosys,
              433: enosys, 442: enosys, 298: eperm, 101: eperm}
    load, jump, back = 0x20, 0x15, 0x06  # LD|W|ABS, JMP|JEQ|K, RET|K
    errno = lambda number: 0x00050000 | number
    code = [(load, 0, 0, 4), (jump, 1, 0, 0xC000003E), (back, 0, 0, 0x80000000), (load, 0, 0, 0)]
    for number, error in simple.items():
        code += [(jump, 0, 1, number), (back, 0, 0, errno(error))]
    # clone with CLONE_NEWUSER; ioctl TIOCSTI and TIOCLINUX; personality other than PER_LINUX; other socket families.
    code += [(jump, 0, 4, 56), (load, 0, 0, 16), (0x54, 0, 0, 0x10000000), (jump, 1, 0, 0), (back, 0, 0, errno(eperm)), (load, 0, 0, 0)]
    code += [(jump, 0, 4, 16), (load, 0, 0, 24), (jump, 1, 0, 0x5412), (jump, 0, 1, 0x541C), (back, 0, 0, errno(eperm)), (load, 0, 0, 0)]
    code += [(jump, 0, 3, 135), (load, 0, 0, 16), (jump, 1, 0, 0), (back, 0, 0, errno(eperm)), (load, 0, 0, 0)]
    code += [(jump, 0, 6, 41), (load, 0, 0, 16), (jump, 4, 0, 1), (jump, 3, 0, 2), (jump, 2, 0, 10), (jump, 1, 0, 16), (back, 0, 0, errno(97))]
    code += [(back, 0, 0, 0x7FFF0000)]
    return b"".join(struct.pack("=HBBI", *instruction) for instruction in code)


class Sandbox:
    def __init__(self, root, app, work):
        self.root, self.app, self.work, self.extra = root, app, work, []
        self.home, self.runtime = os.environ["HOME"], os.environ["XDG_RUNTIME_DIR"]
        self.own = os.path.join(self.home, ".var/app", APP_ID)
        # In place of Flatpak's flatpak-spawn, a program that never answers: FileCat asks it whether pages get a sandbox.
        self.programs = os.path.join(work, "programs")
        os.makedirs(self.programs, exist_ok=True)
        with open(os.path.join(self.programs, "flatpak-spawn"), "w", encoding="ascii") as script:
            script.write("#!/bin/sh\nexec sleep 60\n")
        os.chmod(script.name, 0o755)
        for name in ("data", "config", "cache/tmp", ".local/state"):
            os.makedirs(os.path.join(self.own, name), exist_ok=True)
        self.shared = os.path.join(self.runtime, "app", APP_ID)
        os.makedirs(self.shared, mode=0o700, exist_ok=True)
        os.makedirs(os.path.join(self.runtime, "at-spi"), mode=0o700, exist_ok=True)  # --filesystem=xdg-run/at-spi:create
        self.marker = os.path.join(work, "flatpak-info")
        with open(self.marker, "w", encoding="utf-8") as text:
            text.write(f"[Application]\nname={APP_ID}\nruntime=runtime/org.gnome.Platform/x86_64/test\n\n"
                       f"[Instance]\ninstance-id=4242\ninstance-path={self.own}\napp-path={app}\nruntime-path=/usr\nflatpak-version=1.16.0\nsession-bus-proxy=true\n\n"
                       "[Context]\nshared=network;ipc;\nsockets=x11;ssh-auth;\nfilesystems=host;\n")
        os.makedirs(os.path.join(self.runtime, ".flatpak/4242"), exist_ok=True)
        shutil.copy(self.marker, os.path.join(self.runtime, ".flatpak/4242/info"))
        with open(os.path.join(work, "passwd"), "w", encoding="utf-8") as text:
            account = pwd.getpwuid(os.getuid())
            text.write(f"{account.pw_name}:x:{account.pw_uid}:{account.pw_gid}::{self.home}:/bin/sh\nnfsnobody:x:65534:65534:Unmapped user:/:/sbin/nologin\n")
        with open(os.path.join(work, "group"), "w", encoding="utf-8") as text:
            text.write(f"{account.pw_name}:x:{account.pw_gid}:{account.pw_name}\nnfsnobody:x:65534:\n")
        restricted = "/proc/sys/kernel/apparmor_restrict_unprivileged_userns"
        # Ubuntu gives Flatpak's own bubblewrap a profile that may make user namespaces; this is the same one.
        self.prefix = ["aa-exec", "-p", "flatpak", "--"] if os.path.exists(restricted) and open(restricted).read().strip() == "1" else []
        self.bus = self._proxy()

    def _proxy(self):
        """The filtered session bus, whose proxy the portal recognizes by its marker, as Flatpak starts it."""
        path = os.path.join(self.runtime, ".dbus-proxy", "session")
        os.makedirs(os.path.dirname(path), mode=0o700, exist_ok=True)
        layout = []
        for name in sorted(os.listdir("/")):
            full = "/" + name
            if os.path.islink(full): layout += ["--symlink", os.readlink(full), full]
            elif os.path.isdir(full): layout += ["--bind", full, full]
        reading, writing = os.pipe()
        self.proxy = subprocess.Popen([*self.prefix, "bwrap", *layout, "--ro-bind", self.marker, "/.flatpak-info", "--die-with-parent", "--",
                                       "xdg-dbus-proxy", f"--fd={writing}", os.environ["DBUS_SESSION_BUS_ADDRESS"], path, "--filter",
                                       f"--own={APP_ID}.*", "--talk=org.freedesktop.portal.*", "--talk=org.a11y.Bus"], pass_fds=(writing,))
        os.close(writing)
        assert os.read(reading, 1) == b"x", "xdg-dbus-proxy did not start"
        self._keep = reading  # the proxy ends when this is closed
        return path

    def command(self, *command, bridge=True):
        uid = os.getuid()
        inside = f"/run/user/{uid}"
        arguments = [*self.prefix, "bwrap", "--unshare-pid", "--die-with-parent", "--new-session", "--proc", "/proc", "--dev", "/dev", "--bind", "/dev/shm", "/dev/shm",
                     "--ro-bind", "/usr", "/usr", "--ro-bind", self.app, "/app/bin", "--ro-bind", "/etc", "/etc",
                     "--ro-bind", os.path.join(self.work, "passwd"), "/etc/passwd", "--ro-bind", os.path.join(self.work, "group"), "/etc/group",
                     "--ro-bind", self.marker, "/.flatpak-info", "--tmpfs", "/tmp", "--dir", "/var", "--symlink", "../run", "/var/run"]
        for name in ("bin", "sbin", "lib", "lib32", "lib64"):
            if os.path.exists("/usr/" + name): arguments += ["--symlink", "usr/" + name, "/" + name]
        for name in ("block", "bus", "class", "dev", "devices"):
            arguments += ["--ro-bind-try", "/sys/" + name, "/sys/" + name]
        # --filesystem=host: every folder of "/" that is not the sandbox's own, and removable media.
        for name in sorted(os.listdir("/")):
            full = "/" + name
            if name in NOT_THE_HOSTS: continue
            if os.path.islink(full): arguments += ["--symlink", os.readlink(full), full]
            elif os.path.isdir(full): arguments += ["--bind-try", full, full]
        arguments += ["--bind-try", "/run/media", "/run/media", "--bind", self.own, self.own]
        for inner, outer in (("/var/cache", "cache"), ("/var/data", "data"), ("/var/config", "config"), ("/var/tmp", "cache/tmp")):
            arguments += ["--bind", os.path.join(self.own, outer), inner]
        arguments += ["--perms", "0700", "--dir", inside, "--bind", self.shared, f"{inside}/app/{APP_ID}",
                      "--ro-bind", f"/tmp/.X11-unix/X{DISPLAY}", f"/tmp/.X11-unix/X{DISPLAY}", "--bind", self.bus, "/run/flatpak/bus",
                      "--symlink", "/run/flatpak/bus", inside + "/bus", "--ro-bind", self.marker, inside + "/flatpak-info",
                      "--ro-bind-try", "/usr/share/icons", "/run/host/share/icons", "--ro-bind-try", "/usr/share/fonts", "/run/host/fonts",
                      "--ro-bind-try", os.path.join(self.home, ".local/share/icons"), "/run/host/user-share/icons",
                      "--bind", os.path.join(self.runtime, "at-spi"), os.path.join(self.runtime, "at-spi")]
        if bridge:  # --filesystem=/run/filecat/bridge-v1.sock
            arguments += ["--bind", os.path.join(self.root, "bridge.sock"), "/run/filecat/bridge-v1.sock"]
        if os.path.isdir(os.path.join(self.runtime, "doc/by-app", APP_ID)):
            arguments += ["--bind", os.path.join(self.runtime, "doc/by-app", APP_ID), inside + "/doc"]
        arguments += self.extra
        variables = {"HOME": self.home, "USER": os.environ["USER"], "LOGNAME": os.environ["USER"], "PATH": self.programs + ":/app/bin:/usr/bin", "LC_ALL": "C.UTF-8", "FILECAT_UI_LANGUAGE": "en",
                     "XDG_DATA_HOME": self.own + "/data", "XDG_CONFIG_HOME": self.own + "/config", "XDG_CACHE_HOME": self.own + "/cache", "XDG_STATE_HOME": self.own + "/.local/state",
                     "XDG_RUNTIME_DIR": inside, "XDG_DATA_DIRS": "/app/share:/usr/share:/usr/share/runtime/share:/run/host/user-share:/run/host/share",
                     "XDG_CONFIG_DIRS": "/app/etc/xdg:/etc/xdg", "FLATPAK_ID": APP_ID, "container": "flatpak", "DISPLAY": ":" + DISPLAY,
                     "XDG_CURRENT_DESKTOP": os.environ["XDG_CURRENT_DESKTOP"], "DBUS_SESSION_BUS_ADDRESS": "unix:path=/run/flatpak/bus"}
        arguments.append("--clearenv")
        for name, value in variables.items(): arguments += ["--setenv", name, value]
        # A build that is not self-contained finds .NET in the account's real home folder.
        dotnet = os.path.join(pwd.getpwuid(uid).pw_dir, ".dotnet")
        if os.path.isdir(dotnet): arguments += ["--setenv", "DOTNET_ROOT", dotnet]
        reading, writing = os.pipe()
        os.write(writing, seccomp_filter())
        os.close(writing)
        return [*arguments, "--seccomp", str(reading), "--", *command], reading

    def start(self, *command, bridge=True, **options):
        arguments, seccomp = self.command(*command, bridge=bridge)
        process = subprocess.Popen(arguments, pass_fds=(seccomp,), **options)
        os.close(seccomp)
        return process


# ---- FileCat itself, read and driven from outside through AT-SPI and the keyboard ------------------------------------

class Desktop:
    def __init__(self, box):
        import gi
        gi.require_version("Atspi", "2.0")
        gi.require_version("Gio", "2.0")
        from gi.repository import Atspi, Gio, GLib
        self.atspi, self.glib, self.box, self.shots = Atspi, GLib, box, 0
        self.bus = Gio.bus_get_sync(Gio.BusType.SESSION)
        for name in ("IsEnabled", "ScreenReaderEnabled"):
            self.bus.call_sync("org.a11y.Bus", "/org/a11y/bus", "org.freedesktop.DBus.Properties", "Set",
                               GLib.Variant("(ssv)", ("org.a11y.Status", name, GLib.Variant("b", True))), None, 0, 20000, None)
        # The file manager, which only notes what it is asked to show.
        self.shown = []
        node = Gio.DBusNodeInfo.new_for_xml("<node><interface name='org.freedesktop.FileManager1'><method name='ShowItems'>"
                                            "<arg type='as' direction='in'/><arg type='s' direction='in'/></method></interface></node>")

        def called(connection, sender, path, group, method, parameters, invocation):
            self.shown += parameters.unpack()[0]
            invocation.return_value(None)
        self.bus.register_object("/org/freedesktop/FileManager1", node.interfaces[0], called, None, None)
        Gio.bus_own_name_on_connection(self.bus, "org.freedesktop.FileManager1", Gio.BusNameOwnerFlags.NONE, None, None)

    def pump(self, seconds):
        end = time.monotonic() + seconds
        while time.monotonic() < end:
            while self.glib.MainContext.default().iteration(False):
                pass
            time.sleep(0.02)

    def shot(self, name):
        self.shots += 1
        subprocess.run(["import", "-window", "root", f"{self.box.work}/{self.shots:02d}-{name}.png"], check=False, stderr=subprocess.DEVNULL)

    def wait(self, check, what, seconds=30):
        end = time.monotonic() + seconds
        while time.monotonic() < end:
            self.pump(0.2)
            try:
                value = check()
            except self.glib.Error:
                value = None
            if value:
                return value
        raise AssertionError("timed out waiting for " + what)

    def windows(self, *search):
        return subprocess.run(["xdotool", "search", *search], capture_output=True, text=True).stdout.split()

    def focus(self, name="FileCat"):
        subprocess.run(["xdotool", "windowfocus", self.windows("--onlyvisible", "--name", name)[-1]], check=True)
        self.pump(0.4)

    def key(self, *keys):
        for name in keys:
            subprocess.run(["xdotool", "key", "--clearmodifiers", name], check=True)
            self.pump(0.3)

    def type(self, text):
        subprocess.run(["xdotool", "type", "--delay", "25", text], check=True)
        self.pump(0.5)

    def visible(self):
        """Every showing element of the newest FileCat, as AT-SPI has it."""
        desktop = self.atspi.get_desktop(0)
        applications = [desktop.get_child_at_index(i) for i in range(desktop.get_child_count())]
        applications = [node for node in applications if node is not None and "FileCat" in (node.get_name() or "")]
        pending = applications[-1:]
        while pending:
            node = pending.pop()
            try:
                if node.get_state_set().contains(self.atspi.StateType.SHOWING):
                    yield node
                pending += [child for child in (node.get_child_at_index(i) for i in range(min(node.get_child_count(), 400) - 1, -1, -1)) if child is not None]
            except self.glib.Error:
                pass

    def find(self, text, role=None):
        for node in self.visible():
            try:
                if (role is None or node.get_role_name() == role) and text in (node.get_name() or ""):
                    return node
            except self.glib.Error:
                pass
        return None

    def click(self, text, role="list item"):
        place = self.wait(lambda: self.find(text, role), f'"{text}"').get_extents(self.atspi.CoordType.SCREEN)
        subprocess.run(["xdotool", "mousemove", str(place.x + min(60, place.width // 2)), str(place.y + place.height // 2), "click", "1"], check=True)
        self.pump(0.6)

    def command(self, words):
        """Runs the first command that the command search finds."""
        self.key("ctrl+shift+p")
        self.type(words)
        self.pump(0.5)
        self.key("Return")
        self.pump(1)


def journey(root, app, work, harness):
    box = Sandbox(root, app, work)
    subprocess.run(["gnome-keyring-daemon", "--unlock", "--components=secrets"], input=b"keyring word", stdout=subprocess.DEVNULL, check=True)
    desktop = Desktop(box)
    sub, other = box.home + "/sub", work + "/other"
    os.makedirs(other, exist_ok=True)
    for name, text in (("note.txt", "a note"), ("gone.txt", "for the trash"), ("moved.txt", "over there"), ("page.md", "# Title\n")):
        with open(f"{sub}/{name}", "w", encoding="utf-8") as file:
            file.write(text)
    subprocess.run(["convert", "-size", "320x200", "gradient:red-blue", sub + "/picture.png"], check=True)
    with zipfile.ZipFile(sub + "/pack.zip", "w") as pack:
        pack.writestr("inside.txt", "from the archive")
    # A second mount of the same volume: the sandbox binds each folder of the system's root by itself.
    box.extra = ["--bind", other, "/fc-other"]
    log = open(work + "/app.log", "ab")
    failed = []

    def opened():
        try:
            with open(work + "/opened.log", encoding="utf-8") as text:
                return [argument for line in text for argument in json.loads(line)]
        except OSError:
            return []

    def start(*arguments):
        process = box.start("/app/bin/FileCat", *arguments, stdin=subprocess.DEVNULL, stdout=log, stderr=log)
        desktop.wait(lambda: process.poll() is not None or desktop.windows("--onlyvisible", "--name", "FileCat"), "FileCat's window", 60)
        assert process.poll() is None, f"FileCat ended with {process.returncode}"
        desktop.focus()
        desktop.wait(lambda: desktop.find("note.txt", "list item"), "the listing")
        return process

    def step(name, action):
        try:
            action()
            say("PASS", name)
        except (AssertionError, OSError, subprocess.SubprocessError, IndexError) as error:
            failed.append(name)
            desktop.shot("failed")
            say("FAIL", name + ":", error, "| showing:", [node.get_name() for node in desktop.visible() if node.get_name()][-25:])

    def without_the_service():
        process = box.start("/app/bin/FileCat", bridge=False, stdin=subprocess.DEVNULL, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True)
        desktop.wait(lambda: desktop.windows("--onlyvisible", "--name", "FileCat startup"), "its message")
        desktop.shot("without-the-service")
        desktop.focus("FileCat startup")
        desktop.key("Return")
        output = process.communicate(timeout=20)[0]
        assert process.returncode == 1 and "Install the filecat-flatpak-bridge package" in output, output
        assert not os.listdir(box.own + "/data"), "it wrote a profile"
    step("without the host service it says what to install and writes nothing", without_the_service)

    first = start("--left", sub, "--right", "/fc-other")
    desktop.shot("started")
    say("PASS", "it starts through the host service, and AT-SPI reads its panels")

    def second_start():
        second = box.start("/app/bin/FileCat", "/usr", stdin=subprocess.DEVNULL, stdout=log, stderr=log)
        assert second.wait(40) == 0
        desktop.wait(lambda: desktop.find("FileCat's Flatpak has a /usr of its own"), "the note")
        desktop.shot("usr")
        desktop.focus()
        desktop.key("ctrl+w")
    step("a second start opens /usr in the first window, which says that it is not the system's", second_start)

    def drives():
        desktop.click("Computer", "push button")
        rows = desktop.wait(lambda: [node.get_name() for node in desktop.visible() if node.get_role_name() == "list item" and node.get_name().startswith("/")], "the drives")
        desktop.shot("computer")
        desktop.key("alt+Left")
        desktop.wait(lambda: desktop.find("note.txt", "list item"), "the listing")
        assert any(name.startswith("/home") or name.startswith("/,") for name in rows), rows
        assert not any(re.match(r"/(app|usr|etc|run/(host|flatpak)|tmp|dev|proc|sys|var)\b", name) for name in rows), rows
    step("Computer lists the system's volumes, not the sandbox's own", drives)

    def trash():
        desktop.click("gone.txt")
        desktop.key("Delete", "Return")
        desktop.wait(lambda: not os.path.exists(sub + "/gone.txt"), "the item to go")
        trashed = box.home + "/.local/share/Trash"
        assert os.path.exists(trashed + "/files/gone.txt") and os.path.exists(trashed + "/info/gone.txt.trashinfo"), "it is not in the desktop's trash"
        desktop.click("Undo", "push button")
        desktop.click("Run these inverse actions", "push button")
        desktop.wait(lambda: os.path.exists(sub + "/gone.txt"), "the item to come back")
        desktop.pump(1)
    step("Delete uses the desktop's trash, and Undo brings the item back", trash)

    def move():
        desktop.focus()
        desktop.click("moved.txt")
        desktop.key("F6")
        desktop.pump(1)
        desktop.key("Return")
        desktop.wait(lambda: os.path.exists(other + "/moved.txt") and not os.path.exists(sub + "/moved.txt"), "the move")
        desktop.pump(1)
        desktop.click("moved.txt")  # now in the right panel, which shows only a part of a volume
        desktop.key("Delete")
        desktop.wait(lambda: desktop.find("ermanently"), "the question about deleting for good")
        desktop.shot("no-trash")
        desktop.key("Escape")
        desktop.click("note.txt")
    step("a move crosses two mounts of one volume, and where no trash is, Delete says so", move)

    def attributes():
        desktop.click("page.md")
        desktop.command("change attributes and times")
        desktop.wait(lambda: desktop.find("Permissions cannot be changed in FileCat's Flatpak"), "the reason")
        desktop.shot("attributes")
        desktop.click("Modified", "entry")
        desktop.key("ctrl+a")
        desktop.type("2020-01-02 03:04:05")
        desktop.click("Apply", "push button")
        desktop.wait(lambda: time.strftime("%Y-%m-%d %H:%M:%S", time.localtime(os.stat(sub + "/page.md").st_mtime)) == "2020-01-02 03:04:05", "the new time")
        desktop.pump(1)
        desktop.key("Escape")
    step("a file's time changes, and its permissions say why they cannot", attributes)

    def open_file():
        desktop.click("note.txt")
        desktop.key("Return")
        desktop.wait(lambda: desktop.windows("--onlyvisible", "--name", "Open With"), "the desktop's window")
        desktop.shot("open")
        desktop.focus("Open With")
        desktop.key("Return")
        desktop.wait(lambda: sub + "/note.txt" in opened(), "the program")
        desktop.focus()
    step("a file opens in the program chosen in the desktop's window", open_file)

    def reveal():
        desktop.click("note.txt")
        desktop.command("reveal in file manager")
        desktop.wait(lambda: "file://" + sub + "/note.txt" in desktop.shown, "the file manager")
    step("an item shows in the file manager", reveal)

    def archives():
        desktop.click("pack.zip")
        desktop.key("Return")
        desktop.click("inside.txt")
        desktop.key("F5")
        desktop.pump(1)
        desktop.key("Return")
        desktop.wait(lambda: os.path.exists(other + "/inside.txt"), "the extracted file")
        desktop.pump(1)
        desktop.key("BackSpace")
        desktop.click("note.txt")
        desktop.command("pack into archive")
        desktop.pump(1)
        desktop.key("Return")
        desktop.wait(lambda: os.path.exists(other + "/note.zip"), "the new archive")
        with zipfile.ZipFile(other + "/note.zip") as made:
            assert made.read("note.txt") == b"a note"
        desktop.pump(1)
    step("a file comes out of an archive, and a ZIP is made", archives)

    def views():
        reason = "gave WebKitGTK no sandbox for its pages"
        desktop.focus()
        desktop.click("page.md")
        asked = time.monotonic()
        desktop.key("F3")
        # FileCat waits ten seconds for flatpak-spawn. The viewer, the first of this run, opens and answers meanwhile.
        desktop.wait(lambda: len(desktop.windows("--onlyvisible", "--name", "page.md")) > 0, "the viewer", 6)
        desktop.focus("page.md")
        desktop.key("F7")
        desktop.wait(lambda: desktop.find("Find in file"), "the viewer's Find", 6)
        assert not desktop.find(reason) and time.monotonic() - asked < 9, "the viewer waited"
        desktop.shot("page-to-come")
        desktop.wait(lambda: desktop.find(reason), "the reason for no page")
        desktop.shot("page")
        desktop.key("Escape", "Escape")
        desktop.pump(1)
        desktop.focus()
        desktop.click("picture.png")
        desktop.key("F3")
        desktop.wait(lambda: desktop.find("320 \u00d7 200 pixels"), "the picture's size")
        desktop.shot("picture")
        desktop.key("Escape")
        desktop.pump(1)
    step("a viewer does not wait to know that a page gets no sandbox, and the picture worker shows a picture", views)

    def passwords():
        import gi
        gi.require_version("Secret", "1")
        from gi.repository import Secret

        def secret(*steps, answer=None):
            """What the steps print, and whether the keyring's prompt came up."""
            process = box.start(harness, "--desktop-portal", "secret", *steps, stdin=subprocess.DEVNULL, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, text=True)
            asked, end = False, time.monotonic() + 60
            while process.poll() is None and time.monotonic() < end:
                desktop.pump(0.3)
                if not asked and desktop.windows("--onlyvisible", "--class", "gcr-prompter"):
                    asked = True
                    desktop.pump(1.5)
                    if answer is None:
                        desktop.key("Escape")
                    else:
                        desktop.type(answer)
                        desktop.key("Return")
            if process.poll() is None:
                process.kill()
            return process.communicate()[0].splitlines()[:-1], asked

        def lock():
            service = Secret.Service.get_sync(Secret.ServiceFlags.NONE, None)
            service.lock_sync([Secret.Collection.for_alias_sync(service, "default", Secret.CollectionFlags.NONE, None)], None)

        def expect(what, asked, *lines):
            assert what[1] == asked and len(what[0]) == len(lines) and all(have.startswith(want) for have, want in zip(what[0], lines)), what
        unasked = "locked: FileCat's Flatpak cannot tell"
        expect(secret("kept", "read-quietly", "first word", "read", "read-quietly"), False, "True", unasked, "first word", "first word")
        expect(secret("read"), False, "first word")
        lock()
        expect(secret("kept", "read-quietly"), False, "True", unasked)
        expect(secret("read"), True, "locked: The desktop keyring stayed locked")
        expect(secret("read", "read-quietly", answer="keyring word"), True, "first word", "first word")
        expect(secret("read", "forget", "read"), False, "first word", "(nothing saved)")
    step("saved passwords: the keyring asks only when one is needed, and once", passwords)

    def killed():
        first.kill()
        first.wait()
        desktop.wait(lambda: not desktop.windows("--onlyvisible", "--name", "FileCat"), "its window to go")
        again = start("--left", sub, "--right", "/fc-other")
        again.terminate()
        again.wait(20)
    step("it starts again after it was killed", killed)
    say(f"{len(failed)} failed")
    return 1 if failed else 0


if __name__ == "__main__":
    if sys.argv[1:2] == ["--session"]:
        raise SystemExit(session(*sys.argv[2:]))
    if sys.argv[1:2] == ["--journey"]:
        raise SystemExit(journey(*sys.argv[2:]))
    if os.geteuid() != 0 or len(sys.argv) != 5 or not sys.argv[1].isdecimal():
        raise SystemExit(__doc__)
    raise SystemExit(as_root(int(sys.argv[1]), sys.argv[2:]))
