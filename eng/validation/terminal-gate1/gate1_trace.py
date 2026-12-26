#!/usr/bin/env python3
"""Terminal gate 1: mixed-version launch-order traces of FileCat 1.0.0 against the 1.1.0 candidate on one test device.

Runs on the disposable Ubuntu VM as the ordinary account (sudo -n only for device checks, hashes, the device ACL, the
1.0.0 root census, mount attempts, FileCat 1.0.0 run as root in the legacy-root runs, and strace in the strace runs).
Every FileCat it starts gets a private HOME, TMPDIR and XDG folders under the run folder (runs named "...-same-profile"
give FileCat 1.0.0 the candidate's own); the 1.1.0 candidate is the release-test-only hooks build (FILECAT_TEST_HOOKS),
whose checkpoints pause it so that FileCat 1.0.0 can be started at that moment. The 1.0.0 side is the real 1.0.0 payload
(its apphost, its GUI under a private Xvfb display, its root census helper) and its own census code run from its
FileCat.dll by legacy-census. Every run waits until no GitLab job, dotnet process or FileCat it did not start runs on the
VM, and a run that one disturbs at any moment is void and runs again.

usage: gate1_trace.py --work DIR --device /dev/X --kind loop|stick [--serial S] --out DIR [--runs a,b,...] [--hosts desktop,tui]
Only the device named, after its identity check, is ever read; nothing writes to it.
"""
import argparse
import datetime
import errno
import hashlib
import json
import os
import pty
import re
import select
import signal
import shutil
import struct
import subprocess
import sys
import termios
import fcntl
import threading
import time

ARGS = None
LOG = None
MAX_STICK = 64 * 1024 ** 3


def log(event, **facts):
    facts["event"] = event
    facts["t"] = time.strftime("%H:%M:%S")
    line = json.dumps(facts, sort_keys=True)
    print(line, flush=True)
    LOG.write(line + "\n")
    LOG.flush()


def run(args, sudo=False, input=None, timeout=120, env=None):
    if sudo:
        args = ["sudo", "-n"] + args
    p = subprocess.run(args, capture_output=True, text=True, input=input, timeout=timeout, env=env)
    return p.returncode, p.stdout, p.stderr


# ---------------------------------------------------------------- the device: identity before every raw read ----------

def check_device():
    dev = ARGS.device
    if ARGS.kind == "loop":
        rc, out, _ = run(["losetup", "--noheadings", "--output", "BACK-FILE", dev])
        back = out.strip()
        if rc != 0 or not back.startswith(os.path.join(ARGS.work, "media") + "/"):
            raise SystemExit(f"refusing {dev}: not the trace's own loop device ({back!r})")
        return {"device": dev, "kind": "loop", "back": back}
    rc, out, _ = run(["lsblk", "-dnbo", "SIZE,SERIAL,TRAN,MODEL,RM", dev])
    fields = out.split(None, 4)
    if rc != 0 or len(fields) < 4:
        raise SystemExit(f"refusing {dev}: lsblk does not describe it")
    size, serial, tran = int(fields[0]), fields[1], fields[2]
    rc, props, _ = run(["udevadm", "info", "--query=property", "--name", dev])
    short = dict(l.split("=", 1) for l in props.splitlines() if "=" in l).get("ID_SERIAL_SHORT", "")
    if serial != ARGS.serial or short != ARGS.serial or tran != "usb" or not (0 < size < MAX_STICK):
        raise SystemExit(f"refusing {dev}: serial {serial}/{short}, transport {tran}, size {size}")
    return {"device": dev, "kind": "stick", "serial": serial, "size": size, "model": fields[3].strip() if len(fields) > 3 else ""}


def device_hash():
    facts = check_device()
    rc, out, err = run(["sha256sum", ARGS.device], sudo=True, timeout=3600)
    if rc != 0:
        raise SystemExit("hash failed: " + err)
    return facts, out.split()[0]


def partitions():
    rc, out, _ = run(["lsblk", "-lnpo", "NAME,TYPE", ARGS.device])
    return [l.split()[0] for l in out.splitlines() if l.split()[1:] == ["part"]]


def release_probe_mount(part, point, via):
    """An NTFS FUSE mount can still be settling when the first unmount is requested."""
    for attempt in range(1, 13):
        command = (["umount", point] if via == "mount" else
                   ["udisksctl", "unmount", "--no-user-interaction", "-b", part])
        rc, _, err = run(command, sudo=True)
        if via == "mount":
            mounted = run(["mountpoint", "-q", point])[0] == 0
        else:
            mounted = bool(run(["findmnt", "-rn", "-S", part, "-o", "TARGET"])[1].strip())
        if not mounted:
            return attempt
        time.sleep(0.5)
    raise SystemExit(f"the gate's read-only {via} probe left {part} mounted: {err.strip()[:160]} (last rc {rc})")


def mount_attempts(where):
    """A read-only mount of each partition (a claim like any mount; read-only so that a failed claim could not write)."""
    point = os.path.join(ARGS.work, "mnt-attempt")
    os.makedirs(point, exist_ok=True)
    results = []
    for part in partitions():
        check_device()
        rc, _, err = run(["mount", "-o", "ro", part, point], sudo=True)
        results.append({"partition": part, "mount_rc": rc, "stderr": err.strip()[:160]})
        if rc == 0:
            results[-1]["mount_cleanup_attempts"] = release_probe_mount(part, point, "mount")
        rc, out, err = run(["udisksctl", "mount", "--no-user-interaction", "-o", "ro", "-b", part], sudo=True)
        results[-1]["udisksctl_rc"] = rc
        results[-1]["udisksctl"] = (out + err).strip()[:200]
        if rc == 0:
            results[-1]["udisksctl_cleanup_attempts"] = release_probe_mount(part, point, "udisksctl")
    # udisksctl (as root) makes /media/root for its mount point; an empty one goes again (rmdir refuses a full one).
    run(["rmdir", "/media/root"], sudo=True)
    log("mount-attempts", where=where, results=results)
    return results


# ---------------------------------------------------------------- processes this trace starts (and only those) -------

class Started:
    def __init__(self, name, popen=None, pid=None, fd=None):
        self.name, self.popen, self.pid, self.fd = name, popen, pid or (popen.pid if popen else None), fd
        STARTED.append(self)

    def alive(self):
        if self.popen is not None:
            return self.popen.poll() is None
        try:
            done, _ = os.waitpid(self.pid, os.WNOHANG)
            return done == 0
        except ChildProcessError:
            return False

    def stop(self):
        for sig in (signal.SIGTERM, signal.SIGKILL):
            if not self.alive():
                break
            try:
                os.killpg(self.pid, sig)
            except ProcessLookupError:
                break
            for _ in range(50):
                if not self.alive():
                    break
                time.sleep(0.1)
        if self.popen is not None:
            try:
                self.popen.wait(timeout=5)
            except subprocess.TimeoutExpired:
                pass
        if self.fd is not None:
            try:
                os.close(self.fd)
            except OSError:
                pass


def private_env(run_dir, who, display=None, extra=None):
    home = os.path.join(run_dir, who + "-home")
    env = {"PATH": "/usr/local/bin:/usr/bin:/bin", "LANG": "C.UTF-8", "HOME": home,
           "TMPDIR": os.path.join(run_dir, who + "-tmp"), "XDG_RUNTIME_DIR": os.path.join(run_dir, who + "-run"),
           "XDG_CONFIG_HOME": os.path.join(home, ".config"), "XDG_DATA_HOME": os.path.join(home, ".local", "share"),
           "XDG_CACHE_HOME": os.path.join(home, ".cache"), "DOTNET_CLI_TELEMETRY_OPTOUT": "1",
           "FILECAT_UI_LANGUAGE": "en"}
    for key in ("HOME", "TMPDIR", "XDG_RUNTIME_DIR"):
        os.makedirs(env[key], mode=0o700, exist_ok=True)
    if display:
        env["DISPLAY"] = display
    env.update(extra or {})
    return env


def start_xvfb(number):
    p = subprocess.Popen(["Xvfb", f":{number}", "-screen", "0", "1280x1024x24", "-nolisten", "tcp"],
                         stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, start_new_session=True)
    for _ in range(50):
        if os.path.exists(f"/tmp/.X11-unix/X{number}"):
            break
        time.sleep(0.1)
    return Started(f"Xvfb:{number}", p)


# Runs named "...-same-profile": FileCat 1.0.0 runs with the 1.1 candidate's own HOME, TMPDIR and XDG folders (the plan's
# "same profiles/data roots"), instead of its own.
SHARED_PROFILE = False


def legacy_who():
    return "candidate" if SHARED_PROFILE else "legacy"


def start_legacy(run_dir, display):
    env = private_env(run_dir, legacy_who(), display)
    out = open(os.path.join(run_dir, "legacy.out"), "w")
    p = subprocess.Popen([os.path.join(ARGS.work, "legacy", "FileCat-1.0.0", "FileCat")], env=env, cwd=env["HOME"],
                         stdout=out, stderr=subprocess.STDOUT, stdin=subprocess.DEVNULL, start_new_session=True)
    time.sleep(6)  # its startup writes (profile, instance lock and pipe) under its private HOME and TMPDIR
    log("legacy-started", pid=p.pid, alive=p.poll() is None)
    return Started("FileCat 1.0.0", p)


class RootStarted(Started):
    """A process started as root through sudo: stopped through sudo too (sudo may run it on a pty of its own)."""

    def __init__(self, name, popen, program):
        super().__init__(name, popen)
        self.program = program

    def stop(self):
        for sig in ("TERM", "KILL"):
            if not self.alive():
                break
            run(["kill", f"-{sig}", "--", f"-{self.pid}"], sudo=True)
            for _ in range(50):
                if not self.alive():
                    break
                time.sleep(0.1)
        # Only this run's own program path (the trace's own command line never names it).
        run(["pkill", "-KILL", "-f", "^" + re.escape(self.program)], sudo=True)
        try:
            self.popen.wait(timeout=5)
        except subprocess.TimeoutExpired:
            pass


def start_legacy_root(run_dir, display, renamed=None):
    """FileCat 1.0.0 as root (another account, elevated), optionally a renamed copy of its payload."""
    payload = os.path.join(ARGS.work, "legacy", "FileCat-1.0.0")
    program = os.path.join(payload, "FileCat")
    if renamed:
        copy = os.path.join(run_dir, "legacy-renamed")
        shutil.copytree(payload, copy, symlinks=True)
        program = os.path.join(copy, renamed)
        os.rename(os.path.join(copy, "FileCat"), program)
    home = os.path.join(run_dir, "legacy-root-home")
    os.makedirs(home, mode=0o700, exist_ok=True)
    out = open(os.path.join(run_dir, "legacy-root.out"), "w")
    p = subprocess.Popen(["sudo", "-n", "env", f"HOME={home}", f"TMPDIR={home}", f"DISPLAY={display}",
                          "PATH=/usr/local/bin:/usr/bin:/bin", "LANG=C.UTF-8", program],
                         stdout=out, stderr=subprocess.STDOUT, stdin=subprocess.DEVNULL, start_new_session=True)
    time.sleep(8)
    log("legacy-root-started", pid=p.pid, program=os.path.basename(program), alive=p.poll() is None)
    return RootStarted("FileCat 1.0.0 as root", p, program)


def trace_env(trace, root_census=True):
    extra = {"FILECAT_TRACE_DIR": trace, "FILECAT_TRACE_DEVICE": ARGS.device}
    if root_census:
        extra["FILECAT_TRACE_ROOT_CENSUS"] = "sudo"
    return extra


def start_desktop(run_dir, display, trace, root_census=True, scan=True):
    extra = trace_env(trace, root_census)
    if not scan:
        extra.pop("FILECAT_TRACE_DEVICE")
    env = private_env(run_dir, "candidate", display, extra)
    out = open(os.path.join(run_dir, "candidate.out"), "w")
    p = subprocess.Popen([os.path.join(ARGS.work, "candidate", "desktop-hooks", "FileCat")], env=env, cwd=env["HOME"],
                         stdout=out, stderr=subprocess.STDOUT, stdin=subprocess.DEVNULL, start_new_session=True)
    log("candidate-started", host="desktop", pid=p.pid)
    return Started("FileCat 1.1 desktop", p)


class Tui(Started):
    def __init__(self, pid, fd, path):
        super().__init__("filecat-tui 1.1", pid=pid, fd=fd)
        self.out = open(path, "wb")
        self.buffer = bytearray()
        self.lock = threading.Lock()
        threading.Thread(target=self._read, daemon=True).start()

    def _read(self):
        while True:
            try:
                ready, _, _ = select.select([self.fd], [], [], 0.5)
                if not ready:
                    if not self.alive():
                        return
                    continue
                data = os.read(self.fd, 65536)
            except OSError:
                return
            if not data:
                return
            with self.lock:
                self.buffer.extend(data)
            self.out.write(data)
            self.out.flush()

    def text(self):
        with self.lock:
            raw = bytes(self.buffer).decode("utf-8", "replace")
        return re.sub(r"\x1b\[[0-9;?<=>]*[ -/]*[@-~]|\x1b[()][0-9A-Za-z]|\x1b[=>78]|\x1b\][^\x07]*\x07", "", raw)

    def send(self, data):
        os.write(self.fd, data)


def start_tui(run_dir, trace, root_census=True, scan=True):
    extra = trace_env(trace, root_census)
    if not scan:
        extra.pop("FILECAT_TRACE_DEVICE")
    env = private_env(run_dir, "candidate", None, dict(extra, TERM="xterm-256color", COLUMNS="100", LINES="30"))
    data = os.path.join(run_dir, "candidate-data")
    os.makedirs(data, mode=0o700, exist_ok=True)
    left = os.path.join(run_dir, "left")
    os.makedirs(left, exist_ok=True)
    pid, fd = pty.fork()
    if pid == 0:
        os.chdir(env["HOME"])
        program = os.path.join(ARGS.work, "candidate", "tui-hooks", "filecat-tui")
        os.execve(program, [program, "--data", data, "--left", "/dev", "--right", left], env)
    fcntl.ioctl(fd, termios.TIOCSWINSZ, struct.pack("HHHH", 30, 100, 0, 0))
    tui = Tui(pid, fd, os.path.join(run_dir, "candidate.pty"))
    log("candidate-started", host="tui", pid=pid)
    return tui


# ---------------------------------------------------------------- checkpoints and observations ------------------------

def wait_file(path, timeout):
    end = time.time() + timeout
    while time.time() < end:
        if os.path.exists(path):
            return True
        time.sleep(0.05)
    return False


def events(trace):
    path = os.path.join(trace, "events.log")
    return open(path, encoding="utf-8", errors="replace").read().splitlines() if os.path.exists(path) else []


def wait_event(trace, pattern, timeout):
    end = time.time() + timeout
    while time.time() < end:
        for line in events(trace):
            if re.search(pattern, line):
                return line
        time.sleep(0.1)
    return None


def legacy_census(where):
    """FileCat 1.0.0's own census, as its device scan takes it (the real FileCat.dll, run by legacy-census)."""
    rc, out, err = run([os.path.join(ARGS.work, "harness", "legacy-census"),
                        os.path.join(ARGS.work, "legacy", "FileCat-1.0.0"), "decide"], timeout=120)
    lines = out.splitlines()
    verdict = next((l for l in lines if l.startswith("decide ")), "")
    matches = [l for l in lines if l.endswith(": match")]
    log("legacy-census", where=where, rc=rc, verdict=verdict, matches=matches, unknown=len([l for l in lines if l.startswith("diagnostic") and not l.endswith(": match")]))
    return verdict, matches


def legacy_root_census(where):
    """FileCat 1.0.0's root census helper, the real 1.0.0 apphost as root, for a stand-in 1.0.0 scanner process."""
    stand_in = subprocess.Popen(["sleep", "60"], start_new_session=True)
    nonce = hashlib.sha256(os.urandom(16)).hexdigest()[:32].upper()
    try:
        rc, out, err = run([os.path.join(ARGS.work, "legacy", "FileCat-1.0.0", "FileCat"),
                            "--filecat-recovery-process-census", str(stand_in.pid), nonce], sudo=True, timeout=120)
    finally:
        stand_in.kill()
        stand_in.wait()
    log("legacy-root-census", where=where, rc=rc, reply=out.strip().replace(nonce, "<nonce>"))
    return out.strip()


def candidate_files(run_dir):
    found = []
    for who in ("candidate-home", "candidate-tmp", "candidate-run", "candidate-data"):
        base = os.path.join(run_dir, who)
        for root, dirs, files in os.walk(base):
            for name in dirs + files:
                found.append(os.path.relpath(os.path.join(root, name), run_dir))
    return sorted(found)


# ---------------------------------------------------------------- the runs ---------------------------------------------

STARTED = []


def foreign_filecat(pid, comm, args):
    """
    A FileCat this trace did not start (another session on the VM, an installed package): its program is not under the
    trace's own folder. Our own processes (the candidates, FileCat 1.0.0, renamed copies, the census harness) all are.
    """
    names = ("FileCat", "filecat-tui", "filecat", "FileCat.Termina")
    if comm not in names and "filecat" not in args.lower():
        return False
    # An exited process not yet reaped (this trace's own refused second host, for one) runs nothing.
    if "<defunct>" in args:
        return False
    try:
        exe = os.readlink(f"/proc/{pid}/exe")
    except OSError:
        exe = args.split(" ", 1)[0] if args else ""
    if exe.startswith(ARGS.work + "/") or exe.startswith(os.path.join(ARGS.out, "")):
        return False
    # Tools that only name FileCat paths (this trace's sudo, strace, tar, ssh shells) are not FileCat.
    if comm in names:
        return True
    return exe.endswith(("/filecat-tui", "/FileCat")) or "/usr/lib/filecat" in exe or "/opt/filecat" in exe


def ci_busy():
    """
    A GitLab job on this VM (a process below the gitlab-runner service), any dotnet or testhost process (a census finds
    those as FileCat), or a FileCat this trace did not start (another session's, or an installed package's). The runner
    account's own desktop-session services (systemd --user, pipewire) are not a job.
    """
    table = subprocess.run(["ps", "-eo", "pid=,ppid=,comm=,args="], capture_output=True, text=True).stdout.splitlines()
    procs = {}
    for line in table:
        parts = line.split(None, 3)
        if len(parts) >= 3:
            procs[int(parts[0])] = (int(parts[1]), parts[2], parts[3] if len(parts) > 3 else "")
    runners = {pid for pid, (_, comm, args) in procs.items() if comm == "gitlab-runner" and " run " in f" {args} "}
    busy = []
    for pid, (ppid, comm, args) in procs.items():
        if comm in ("dotnet", "testhost"):
            busy.append(args[:120])
            continue
        if foreign_filecat(pid, comm, args):
            busy.append("foreign FileCat: " + args[:120])
            continue
        seen, parent = 0, ppid
        while parent > 1 and seen < 64:
            if parent in runners:
                busy.append(args[:120])
                break
            parent = procs.get(parent, (0, "", ""))[0]
            seen += 1
    return busy


def wait_for_quiet_vm():
    waited = 0
    while ci_busy():
        if waited == 0:
            log("vm-busy", processes=ci_busy()[:5])
        time.sleep(30)
        waited += 30
        if waited > 4 * 3600:
            raise SystemExit("the VM stayed busy")
    if waited:
        log("vm-quiet", waited_seconds=waited)


class Watch:
    """
    Samples the VM four times a second while a run lasts: a GitLab job, a dotnet process or a FileCat this trace did not
    start, seen at any moment of the run (a census may have found it), makes the run void.
    """

    def __init__(self):
        self.seen = []
        self.stopped = threading.Event()
        self.thread = threading.Thread(target=self.loop, daemon=True)
        self.thread.start()

    def loop(self):
        while not self.stopped.is_set():
            busy = ci_busy()
            if busy and not self.seen:
                self.seen = busy[:5]
            self.stopped.wait(0.25)

    def end(self):
        self.stopped.set()
        self.thread.join(5)
        return self.seen


WATCH = None


def begin(name, host):
    global WATCH
    STARTED.clear()
    wait_for_quiet_vm()
    WATCH = Watch()
    # The trace account reads the checked device directly, as a disk-group member would (CI chowns its loop device);
    # udev can drop the ACL on a change event, so it is given again, after the identity check, before every run.
    check_device()
    run(["setfacl", "-m", f"u:{os.environ.get('USER', 'benny')}:r", ARGS.device], sudo=True)
    if SHARED_PROFILE:
        name += "-same-profile"
    run_dir = os.path.join(ARGS.out, f"{host}-{name}")
    shutil.rmtree(run_dir, ignore_errors=True)
    trace = os.path.join(run_dir, "trace")
    os.makedirs(trace, mode=0o700)
    log("run", run=name, host=host, dir=run_dir)
    return run_dir, trace


def release(trace, checkpoint):
    open(os.path.join(trace, checkpoint + ".go"), "w").close()


def start_candidate(host, run_dir, trace, display, root_census=True, scan=True):
    return start_desktop(run_dir, display, trace, root_census, scan) if host == "desktop" else start_tui(run_dir, trace, root_census, scan)


def consent(host, candidate, trace, answer):
    """Desktop: the before-consent checkpoint answers the question; terminal: the review page takes Enter or Esc."""
    if host == "desktop":
        with open(os.path.join(trace, "before-consent.answer"), "w") as f:
            f.write(answer + "\n")
        release(trace, "before-consent")
    else:
        release(trace, "before-consent")
        if wait_event(trace, r"review shown", 30) is None:
            return False
        time.sleep(0.6)  # the review guards its first 250 ms
        candidate.send(b"\r" if answer == "scan" else b"\x1b")
    return True


def stop_all(started):
    for s in reversed(started):
        s.stop()
    for s in reversed(STARTED):
        s.stop()
    STARTED.clear()


class Void(Exception):
    """A GitLab job (or a dotnet process) appeared during the run: its census answers say nothing about FileCat."""


def finish(host, run_dir, trace, started, verdict):
    seen = WATCH.end() if WATCH else []
    busy = ci_busy() or seen
    stop_all(started)
    if busy:
        log("void", host=host, run=os.path.basename(run_dir), processes=busy[:5])
        raise Void()
    facts, digest = device_hash()
    log("result", host=host, run=os.path.basename(run_dir), verdict=verdict, device_sha256=digest, baseline=digest == BASELINE,
        events=[l.split(" ", 2)[2] if l.count(" ") >= 2 else l for l in events(trace)][-40:])
    if digest != BASELINE:
        raise SystemExit("THE DEVICE CHANGED: stop and inspect")


def scanned(trace):
    line = wait_event(trace, r"scan outcome", 1)
    return bool(line and "Complete" in line)


def run_positive(host):
    """No FileCat 1.0.0 at first: the scan proceeds. While it holds the device: FileCat 1.0.0's census and root census see
    the 1.1 process; then FileCat 1.0.0 starts (a dormant writer starting later), and no mount of the device succeeds."""
    run_dir, trace = begin("positive-then-dormant-1.0.0", host)
    started = []
    legacy = None
    x = start_xvfb(91) if host == "desktop" else None
    if x: started.append(x)
    candidate = start_candidate(host, run_dir, trace, ":91")
    started.append(candidate)
    if wait_file(os.path.join(trace, "startup-before-write.ready"), 60): release(trace, "startup-before-write")
    if wait_file(os.path.join(trace, "before-consent.ready"), 120): consent(host, candidate, trace, "scan")
    for cp in ("after-consent", "before-open", "after-open"):
        if wait_file(os.path.join(trace, cp + ".ready"), 120): release(trace, cp)
    outcome = wait_event(trace, r"scan outcome", 180)
    if outcome:
        # The scan is open and holds the device: no mount can take it, and FileCat 1.0.0 sees the 1.1 process.
        mount_attempts("1.1 scan open, device held")
        legacy_census("1.1 scan open")
        legacy_root_census("1.1 scan open")
        xl = start_xvfb(92); started.append(xl)
        legacy = start_legacy(run_dir, ":92"); started.append(legacy)
        mount_attempts("1.0.0 started during the 1.1 scan")
        log("dormant-1.0.0", alive=legacy.alive(), files=sorted(os.listdir(os.path.join(run_dir, legacy_who() + "-home"))))
    verdict = ("not scanned" if not (outcome and "Complete" in outcome) else
               "scanned; 1.0.0 started later exited at once (one instance per profile)" if legacy is not None and not legacy.alive() else
               "scanned; 1.0.0 started later could not mount the device")
    finish(host, run_dir, trace, started, verdict)
    mount_attempts("after both exited")


def run_legacy_first(host):
    run_dir, trace = begin("legacy-first", host)
    started = []
    xl = start_xvfb(92); started.append(xl)
    legacy = start_legacy(run_dir, ":92"); started.append(legacy)
    x = start_xvfb(91) if host == "desktop" else None
    if x: started.append(x)
    before = set(candidate_files(run_dir))  # with a shared profile, 1.0.0's own entries are there already
    candidate = start_candidate(host, run_dir, trace, ":91")
    started.append(candidate)
    refused = wait_event(trace, r"startup refused", 30)
    time.sleep(1)
    files = sorted(set(candidate_files(run_dir)) - before)
    log("candidate-writes", host=host, run="legacy-first", files=files, alive=candidate.alive(), shared_profile=SHARED_PROFILE)
    finish(host, run_dir, trace, started, "refused at startup" if refused else "NOT refused")


def run_checkpoint(host, checkpoint):
    """Start FileCat 1.0.0 while the candidate waits at checkpoint; the candidate must then refuse before reading."""
    run_dir, trace = begin("legacy-at-" + checkpoint, host)
    started = []
    x = start_xvfb(91) if host == "desktop" else None
    if x: started.append(x)
    candidate = start_candidate(host, run_dir, trace, ":91")
    started.append(candidate)
    order = ["startup-before-write", "before-consent", "after-consent", "before-open", "after-open"]
    legacy = None
    refusal_pattern = r"(alert|status) .*(does not scan|another FileCat|other FileCat|did not scan)"
    for cp in order:
        deadline = time.time() + 120
        while time.time() < deadline and not os.path.exists(os.path.join(trace, cp + ".ready")):
            if wait_event(trace, refusal_pattern, 0.2):
                break
        if not os.path.exists(os.path.join(trace, cp + ".ready")):
            break
        if cp == checkpoint:
            legacy_census("candidate at " + cp)
            xl = start_xvfb(92); started.append(xl)
            legacy = start_legacy(run_dir, ":92"); started.append(legacy)
        if cp == "before-consent":
            consent(host, candidate, trace, "scan")
        else:
            release(trace, cp)
    refusal = wait_event(trace, refusal_pattern, 40)
    time.sleep(2)
    opened = os.path.exists(os.path.join(trace, "after-open.ready"))
    read = scanned(trace)
    # 1.0.0 keeps one instance per profile: started in 1.1's own profile, it hands its launch to the running 1.1 and exits.
    exited = legacy is not None and not legacy.alive()
    verdict = ("refused before the device opened" if refusal and not opened and not read else
               "refused with the device held, before any read" if refusal and opened and not read else
               "scanned: 1.0.0 had exited at once (one instance per profile)" if read and exited else
               "SCANNED while 1.0.0 ran" if read else "no outcome")
    finish(host, run_dir, trace, started, verdict)


def run_uncertain(host):
    run_dir, trace = begin("uncertain-census", host)
    started = []
    x = start_xvfb(91) if host == "desktop" else None
    if x: started.append(x)
    candidate = start_candidate(host, run_dir, trace, ":91", root_census=False)
    started.append(candidate)
    if wait_file(os.path.join(trace, "startup-before-write.ready"), 60):
        release(trace, "startup-before-write")
    if host == "tui":
        # pkexec asks for an administrator's password on the terminal: nobody answers; Ctrl+C ends it.
        end = time.time() + 60
        while time.time() < end and "assword" not in candidate.text() and "AUTHENTICAT" not in candidate.text():
            time.sleep(0.2)
        log("pkexec-prompt", seen="assword" in candidate.text() or "AUTHENTICAT" in candidate.text())
        time.sleep(0.5)
        candidate.send(b"\x03")
    refusal = wait_event(trace, r"(alert|status) .*(does not scan|cannot tell)", 90)
    opened = os.path.exists(os.path.join(trace, "before-open.ready")) or os.path.exists(os.path.join(trace, "before-consent.ready"))
    finish(host, run_dir, trace, started, "refused before the question" if refusal and not opened else "NOT refused")


def run_second_host(host):
    """The other 1.1 host starts while this one holds the device: the machine guard refuses it before it writes."""
    other = "tui" if host == "desktop" else "desktop"
    run_dir, trace = begin("second-host", host)
    started = []
    x = start_xvfb(91); started.append(x)
    candidate = start_candidate(host, run_dir, trace, ":91")
    started.append(candidate)
    wait_file(os.path.join(trace, "startup-before-write.ready"), 60); release(trace, "startup-before-write")
    wait_file(os.path.join(trace, "before-consent.ready"), 120); consent(host, candidate, trace, "scan")
    for cp in ("after-consent", "before-open", "after-open"):
        if wait_file(os.path.join(trace, cp + ".ready"), 120): release(trace, cp)
    wait_event(trace, r"scan outcome", 120)
    second_dir = os.path.join(run_dir, "second")
    second_trace = os.path.join(second_dir, "trace")
    os.makedirs(second_trace, mode=0o700)
    second = start_candidate(other, second_dir, second_trace, ":91", scan=False)
    started.append(second)
    refused = wait_event(second_trace, r"startup refused", 30)
    time.sleep(1)
    log("second-host", first=host, second=other, refused=refused, files=candidate_files(second_dir))
    finish(host, run_dir, trace, started, "second host refused before writing" if refused else "second host NOT refused")


def run_legacy_root(host, renamed):
    """
    FileCat 1.0.0 running as root, under its own name or renamed: another account (this one cannot read root's program
    images) and elevation. Under its own name the paired census refuses the 1.1 start; renamed, the start goes ahead (the
    owner's accepted residual for launches), and the scan's strict census, completed by root, refuses before the question.
    """
    run_dir, trace = begin("legacy-root" + ("-renamed" if renamed else ""), host)
    started = []
    xl = start_xvfb(92); started.append(xl)
    legacy = start_legacy_root(run_dir, ":92", "nerd-old" if renamed else None); started.append(legacy)
    x = start_xvfb(91) if host == "desktop" else None
    if x: started.append(x)
    candidate = start_candidate(host, run_dir, trace, ":91")
    started.append(candidate)
    refused_start = wait_event(trace, r"startup refused", 25)
    verdict = "refused at startup" if refused_start else None
    if not refused_start:
        if wait_file(os.path.join(trace, "startup-before-write.ready"), 30):
            release(trace, "startup-before-write")
        refusal = wait_event(trace, r"(alert|status) .*(does not scan|another FileCat|other FileCat)", 90)
        asked = os.path.exists(os.path.join(trace, "before-consent.ready"))
        verdict = ("started; scan refused before the question" if refusal and not asked else
                   "started; scan NOT refused" if not refusal else "started; scan refused after the question")
    log("legacy-root", host=host, renamed=renamed, legacy_alive=legacy.alive(), files=candidate_files(run_dir) if refused_start else None)
    finish(host, run_dir, trace, started, verdict)
    run(["rm", "-rf", os.path.join(run_dir, "legacy-root-home"), os.path.join(run_dir, "legacy-renamed")], sudo=True)


def run_strace(host, legacy_at):
    """
    The desktop under strace (run by root, the desktop as this account): every open, read and close of the device. With
    legacy_at, FileCat 1.0.0 starts at that checkpoint and the scan must refuse; without, the scan proceeds.
    """
    if host != "desktop":
        return
    run_dir, trace = begin("strace" + (f"-legacy-at-{legacy_at}" if legacy_at else "-positive"), host)
    started = []
    x = start_xvfb(91); started.append(x)
    extra = trace_env(trace)
    env = private_env(run_dir, "candidate", ":91", extra)
    log_path = os.path.join(run_dir, "candidate.strace")
    partition = [p for p in partitions()]
    args = ["sudo", "-n", "strace", "-f", "--seccomp-bpf", "-qq", "-tt", "-u", os.environ.get("USER", "benny"),
            "-e", "trace=open,openat,read,pread64,readv,preadv,close", "-P", ARGS.device]
    for part in partition:
        args += ["-P", part]
    args += ["-o", log_path, "--", "env"] + [f"{k}={v}" for k, v in env.items()] + \
            [os.path.join(ARGS.work, "candidate", "desktop-hooks", "FileCat")]
    out = open(os.path.join(run_dir, "candidate.out"), "w")
    p = subprocess.Popen(args, stdout=out, stderr=subprocess.STDOUT, stdin=subprocess.DEVNULL, start_new_session=True)
    candidate = RootStarted("FileCat 1.1 desktop under strace", p, os.path.join(ARGS.work, "candidate", "desktop-hooks", "FileCat"))
    started.append(candidate)
    for cp in ["startup-before-write", "before-consent", "after-consent", "before-open", "after-open"]:
        if not wait_file(os.path.join(trace, cp + ".ready"), 120):
            break
        if cp == legacy_at:
            xl = start_xvfb(92); started.append(xl)
            start_legacy(run_dir, ":92")
        if cp == "before-consent":
            consent(host, candidate, trace, "scan")
        else:
            release(trace, cp)
    refusal = wait_event(trace, r"(alert|status) .*(does not scan|another FileCat|other FileCat|did not scan)", 40 if legacy_at else 5)
    wait_event(trace, r"scan outcome", 5 if legacy_at else 120)
    time.sleep(1)
    read = scanned(trace)
    verdict = ("refused with the device held, before any read" if refusal and not read else "scanned" if read else "no outcome")
    finish(host, run_dir, trace, started, verdict)
    run(["chmod", "a+r", log_path], sudo=True)
    lines = open(log_path, encoding="utf-8", errors="replace").read().splitlines() if os.path.exists(log_path) else []
    opens = [l for l in lines if "open" in l and ARGS.device in l]
    fds = set()
    for l in opens:
        m = re.search(r"= (\d+)$", l)
        if m:
            fds.add(m.group(1))
    reads = [l for l in lines if re.search(r"\b(read|pread64|readv|preadv)\((\d+)", l) and
             re.search(r"\b(?:read|pread64|readv|preadv)\((\d+)", l).group(1) in fds]
    closes = [l for l in lines if re.search(r"\bclose\((\d+)\)", l) and re.search(r"\bclose\((\d+)\)", l).group(1) in fds]
    # The checkpoint release that lets the scan go on after the device opened, in the VM's local time (strace's -tt clock).
    go = next((l.split(" ", 1)[0] for l in events(trace) if l.split(" ")[2:4] == ["after-open", "go"]), None)
    go_local = datetime.datetime.fromisoformat(go.replace("Z", "+00:00")).astimezone().strftime("%H:%M:%S.%f") if go else None
    def stamp(line):
        m = re.match(r"^\d+ +(\d\d:\d\d:\d\d\.\d+) ", line)
        return m.group(1) if m else None
    log("strace", host=host, legacy_at=legacy_at, opens=[re.sub(r"^\d+ +", "", o)[:200] for o in opens],
        reads=len(reads), first_read=(re.sub(r"^\d+ +", "", reads[0])[:160] if reads else None),
        closes=[re.sub(r"^\d+ +", "", c)[:80] for c in closes], after_open_go_local=go_local,
        first_read_after_go=(stamp(reads[0]) > go_local) if reads and go_local else None)


def run_classify(host):
    """FileCat 1.0.0's apphost classifier (its real code) on the 1.1 payloads: renamed copies and sidecar assemblies too."""
    if host != "desktop":
        return
    cand = os.path.join(ARGS.work, "candidate")
    renamed = os.path.join(ARGS.work, "renamed")
    shutil.rmtree(renamed, ignore_errors=True)
    os.makedirs(renamed)
    shutil.copy2(os.path.join(cand, "desktop", "FileCat"), os.path.join(renamed, "nerd-gui"))
    shutil.copy2(os.path.join(cand, "tui", "filecat-tui"), os.path.join(renamed, "nerd-tool"))
    files = [os.path.join(cand, "desktop", "FileCat"), os.path.join(cand, "tui", "filecat-tui"),
             os.path.join(renamed, "nerd-gui"), os.path.join(renamed, "nerd-tool"),
             os.path.join(cand, "desktop", "FileCat.dll"), os.path.join(cand, "tui", "FileCat.dll"),
             os.path.join(cand, "tui", "FileCat.Terminal.dll"), "/usr/bin/ls"]
    rc, out, err = run([os.path.join(ARGS.work, "harness", "legacy-census"), os.path.join(ARGS.work, "legacy", "FileCat-1.0.0"),
                        "image"] + files)
    log("legacy-classifier", rc=rc, results=[l.replace(ARGS.work, "~") for l in out.splitlines() if l.startswith("image ")])


def run_renamed(host):
    """A renamed copy of the 1.1 apphost, running: FileCat 1.0.0's census still finds it by its FileCat.dll binding."""
    run_dir, trace = begin("renamed-running", host)
    started = []
    payload = os.path.join(run_dir, "payload")
    source = os.path.join(ARGS.work, "candidate", "desktop" if host == "desktop" else "tui")
    shutil.copytree(source, payload, symlinks=True)
    program = os.path.join(payload, "nerd-gui" if host == "desktop" else "nerd-tool")
    os.rename(os.path.join(payload, "FileCat" if host == "desktop" else "filecat-tui"), program)
    if host == "desktop":
        x = start_xvfb(91); started.append(x)
        env = private_env(run_dir, "candidate", ":91")
        p = subprocess.Popen([program], env=env, cwd=env["HOME"], stdout=open(os.path.join(run_dir, "candidate.out"), "w"),
                             stderr=subprocess.STDOUT, stdin=subprocess.DEVNULL, start_new_session=True)
        renamed = Started("renamed 1.1 desktop", p)
    else:
        env = private_env(run_dir, "candidate", None, {"TERM": "xterm-256color"})
        data = os.path.join(run_dir, "candidate-data")
        os.makedirs(data, mode=0o700, exist_ok=True)
        pid, fd = pty.fork()
        if pid == 0:
            os.chdir(env["HOME"])
            os.execve(program, [program, "--data", data, "--left", env["HOME"], "--right", env["HOME"]], env)
        fcntl.ioctl(fd, termios.TIOCSWINSZ, struct.pack("HHHH", 30, 100, 0, 0))
        renamed = Tui(pid, fd, os.path.join(run_dir, "candidate.pty"))
    started.append(renamed)
    time.sleep(8)
    log("renamed-started", host=host, program=os.path.basename(program), pid=renamed.pid, alive=renamed.alive())
    verdict, matches = legacy_census("renamed 1.1 " + host + " running")
    finish(host, run_dir, trace, started, "1.0.0 sees the renamed copy" if any(f"pid={renamed.pid} " in m for m in matches)
           else "NOT seen")


def main():
    global ARGS, LOG, BASELINE
    parser = argparse.ArgumentParser()
    parser.add_argument("--work", required=True)
    parser.add_argument("--device", required=True)
    parser.add_argument("--kind", choices=["loop", "stick"], required=True)
    parser.add_argument("--serial", default="")
    parser.add_argument("--out", required=True)
    parser.add_argument("--runs", default="classify,positive,legacy-first,startup-before-write,before-consent,after-consent,"
                        "before-open,after-open,uncertain,second-host,renamed,legacy-root,legacy-root-renamed,strace-positive,"
                        "strace-legacy-after-open,legacy-first-same-profile,after-open-same-profile,positive-same-profile")
    parser.add_argument("--hosts", default="desktop,tui")
    ARGS = parser.parse_args()
    ARGS.work = os.path.abspath(ARGS.work)
    os.makedirs(ARGS.out, exist_ok=True)
    LOG = open(os.path.join(ARGS.out, "trace.jsonl"), "a")
    facts, BASELINE = device_hash()
    log("baseline", device=facts, sha256=BASELINE, partitions=partitions())
    busy = subprocess.run(["pgrep", "-u", "gitlab-runner", "-c"], capture_output=True, text=True).stdout.strip()
    log("vm", runner_processes=busy)
    def one(host, name):
        global SHARED_PROFILE
        SHARED_PROFILE = name.endswith("-same-profile")
        name = name.removesuffix("-same-profile")
        if name == "positive": run_positive(host)
        elif name == "legacy-first": run_legacy_first(host)
        elif name in ("startup-before-write", "before-consent", "after-consent", "before-open", "after-open"): run_checkpoint(host, name)
        elif name == "uncertain": run_uncertain(host)
        elif name == "second-host": run_second_host(host)
        elif name == "classify": run_classify(host)
        elif name == "renamed": run_renamed(host)
        elif name == "legacy-root": run_legacy_root(host, renamed=False)
        elif name == "legacy-root-renamed": run_legacy_root(host, renamed=True)
        elif name == "strace-positive": run_strace(host, None)
        elif name == "strace-legacy-after-open": run_strace(host, "after-open")
    try:
        for host in ARGS.hosts.split(","):
            for name in ARGS.runs.split(","):
                # A run that a CI job or another session's FileCat disturbed is void: it runs again once the VM is quiet.
                for attempt in range(20):
                    try:
                        one(host, name)
                        break
                    except Void:
                        stop_all([])
                        wait_for_quiet_vm()
    finally:
        stop_all([])
    facts, digest = device_hash()
    log("final", device=facts, sha256=digest, unchanged=digest == BASELINE)


if __name__ == "__main__":
    main()
