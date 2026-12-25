#!/usr/bin/env python3
"""Drive the private copy prototype from an 80x24 OpenSSH client.

Run on Linux with paramiko and pyte available, using the separate
FileCat.Terminal.PrivateHost executable. This harness passes --fixture; an
installed or human-check executable intentionally refuses that test-only flag.
The ephemeral listener accepts one key over loopback and runs one fixed argv
on a real controlling PTY.
"""
import argparse
from collections import deque
import errno
import fcntl
import hashlib
import json
import os
from pathlib import Path
import random
import math
import select
import signal
import socket
import stat
import struct
import subprocess
import tempfile
import termios
import threading
import time
import traceback
import unicodedata

import paramiko
import pyte


KEY = {
    "down": b"\x1b[B", "up": b"\x1b[A", "enter": b"\r", "esc": b"\x1b",
    "f2": b"\x1bOQ", "f3": b"\x1bOR", "f4": b"\x1bOS", "f5": b"\x1b[15~",
    "f6": b"\x1b[17~", "f8": b"\x1b[19~", "f9": b"\x1b[20~", "f10": b"\x1b[21~",
    "f7": b"\x1b[18~", "mark": b" ", "operations": b"\x1b[24~", "clear": b"\x15",
}


def resize(fd, cols, rows):
    fcntl.ioctl(fd, termios.TIOCSWINSZ, struct.pack("HHHH", rows, cols, 0, 0))


class FixtureServer(paramiko.ServerInterface):
    def __init__(self, client_key):
        self.client_key = client_key
        self.tty = None
        self.command = threading.Event()
        self.size = (80, 24)

    def get_allowed_auths(self, username):
        return "publickey"

    def check_auth_publickey(self, username, key):
        if username == "filecat-fixture" and key == self.client_key:
            return paramiko.AUTH_SUCCESSFUL
        return paramiko.AUTH_FAILED

    def check_channel_request(self, kind, chanid):
        return paramiko.OPEN_SUCCEEDED if kind == "session" else paramiko.OPEN_FAILED_ADMINISTRATIVELY_PROHIBITED

    def check_channel_pty_request(self, channel, term, width, height, pixelwidth, pixelheight, modes):
        if term != b"xterm-256color":
            return False
        self.size = (width, height)
        return True

    def check_channel_window_change_request(self, channel, width, height, pixelwidth, pixelheight):
        self.size = (width, height)
        if self.tty is not None:
            resize(self.tty, *self.size)
        return True

    def check_channel_exec_request(self, channel, command):
        if command != b"filecat-terminal-copy-fixture":
            return False
        self.command.set()
        return True


class SshPty:
    def __init__(self, argv, auth, fixture, extra_env=None, rtt_ms=0):
        self.argv = argv
        self.fixture = fixture
        self.extra_env = extra_env or {}
        self.host_key, self.client_key = auth
        self.listener = socket.socket()
        self.listener.bind(("127.0.0.1", 0))
        self.listener.listen(1)
        self.listener.settimeout(10)
        self.server_port = self.listener.getsockname()[1]
        self.rtt_ms = rtt_ms
        self.proxy_listener = None
        self.proxy_worker = None
        if rtt_ms:
            self.proxy_listener = socket.socket()
            self.proxy_listener.bind(("127.0.0.1", 0))
            self.proxy_listener.listen(1)
            self.proxy_listener.settimeout(10)
            self.port = self.proxy_listener.getsockname()[1]
            self.proxy_worker = threading.Thread(target=self.proxy, name="delayed SSH relay", daemon=True)
        else:
            self.port = self.server_port
        self.started = threading.Event()
        self.disconnected = threading.Event()
        self.process = None
        self.error = None
        self.transcript = bytearray()
        self.screen = pyte.Screen(80, 24)
        self.terminal = pyte.ByteStream(self.screen)
        self.worker = threading.Thread(target=self.serve, name="private fixture ssh", daemon=True)

    def __enter__(self):
        self.worker.start()
        if self.proxy_worker is not None:
            self.proxy_worker.start()
        known_hosts = self.fixture / "known-hosts"
        known_hosts.write_text(f"[127.0.0.1]:{self.port} {self.host_key.get_name()} {self.host_key.get_base64()}\n")
        key_path = self.fixture / "client-key"
        self.client_key.write_private_key_file(str(key_path))
        self.client_master, self.client_slave = os.openpty()
        resize(self.client_slave, 80, 24)
        self.original_modes = termios.tcgetattr(self.client_slave)
        self.client = subprocess.Popen(
            ["setsid", "--ctty", "ssh", "-F", "/dev/null", "-tt", "-e", "none",
             "-o", "BatchMode=yes", "-o", "IdentitiesOnly=yes", "-o", "StrictHostKeyChecking=yes",
             "-o", f"UserKnownHostsFile={known_hosts}", "-o", "LogLevel=ERROR",
             "-i", str(key_path), "-p", str(self.port), "filecat-fixture@127.0.0.1",
             "filecat-terminal-copy-fixture"], stdin=self.client_slave, stdout=self.client_slave,
            stderr=self.client_slave, env=self.environment())
        return self

    def proxy(self):
        """Delay each direction of the SSH byte stream without touching host networking."""
        client = upstream = None
        try:
            client, _ = self.proxy_listener.accept()
            upstream = socket.create_connection(("127.0.0.1", self.server_port), timeout=10)
            client.setblocking(False)
            upstream.setblocking(False)
            delay = self.rtt_ms / 2000

            def relay(source, target):
                pending = deque()
                eof = False
                try:
                    while not eof or pending:
                        now = time.monotonic()
                        ready = pending and pending[0][0] <= now
                        timeout = max(0, pending[0][0] - now) if pending and not ready else 0.1
                        readable, writable, _ = select.select(
                            [] if eof else [source], [target] if ready else [], [], timeout)
                        if readable:
                            chunk = source.recv(65536)
                            if chunk:
                                pending.append((time.monotonic() + delay, memoryview(chunk)))
                            else:
                                eof = True
                        if writable:
                            deadline, data = pending[0]
                            sent = target.send(data)
                            if sent == 0:
                                raise ConnectionError("the delayed SSH peer closed")
                            if sent == len(data):
                                pending.popleft()
                            else:
                                pending[0] = (deadline, data[sent:])
                except (OSError, EOFError):
                    pass
                finally:
                    try:
                        target.shutdown(socket.SHUT_WR)
                    except OSError:
                        pass

            outward = threading.Thread(target=relay, args=(upstream, client), daemon=True)
            outward.start()
            relay(client, upstream)
            outward.join(timeout=3)
        except Exception as error:
            if self.process is None:
                self.error = error
        finally:
            if client is not None:
                client.close()
            if upstream is not None:
                upstream.close()
            self.proxy_listener.close()

    def environment(self):
        env = os.environ.copy()
        for key in ("DISPLAY", "WAYLAND_DISPLAY", "DBUS_SESSION_BUS_ADDRESS"):
            env.pop(key, None)
        env.update(TERM="xterm-256color", FILECAT_UI_LANGUAGE="en")
        env.update(self.extra_env)
        return env

    def serve(self):
        terminal_master = None
        transport = None
        try:
            connection, _ = self.listener.accept()
            transport = paramiko.Transport(connection)
            transport.add_server_key(self.host_key)
            server = FixtureServer(self.client_key)
            transport.start_server(server=server)
            channel = transport.accept(10)
            if channel is None or not server.command.wait(10):
                raise RuntimeError("The SSH client did not request the fixed fixture command")
            terminal_master, slave = os.openpty()
            server.tty = terminal_master
            resize(slave, *server.size)
            try:
                self.process = subprocess.Popen(["setsid", "--ctty", *self.argv], stdin=slave, stdout=slave,
                                                stderr=slave, env=self.environment(), cwd=self.fixture)
            finally:
                os.close(slave)
            self.started.set()
            while transport.is_active() and not channel.closed and not self.disconnected.is_set():
                readable, _, _ = select.select([terminal_master, channel], [], [], 0.1)
                if terminal_master in readable:
                    try:
                        chunk = os.read(terminal_master, 65536)
                    except OSError as error:
                        if error.errno != errno.EIO:
                            raise
                        break
                    if not chunk:
                        break
                    channel.sendall(chunk)
                if channel in readable and channel.recv_ready():
                    chunk = channel.recv(8192)
                    if not chunk:
                        break
                    os.write(terminal_master, chunk)
            if transport.is_active() and not channel.closed and not self.disconnected.is_set():
                # The PTY can close between the child's final close and waitpid observing its exit.
                status = self.process.wait(timeout=5)
                channel.send_exit_status(status if status >= 0 else 128 - status)
                channel.shutdown_write()
                deadline = time.monotonic() + 2
                while transport.is_active() and not channel.closed and time.monotonic() < deadline:
                    time.sleep(0.02)
            channel.close()
        except (OSError, EOFError) as error:
            if self.process is None:
                self.error = error
        except Exception as error:
            self.error = error
        finally:
            if terminal_master is not None:
                os.close(terminal_master)
            if transport is not None:
                transport.close()
            self.listener.close()

    def pump(self, timeout=0.1):
        if self.error is not None:
            raise RuntimeError("SSH fixture failed") from self.error
        if not select.select([self.client_master], [], [], timeout)[0]:
            return
        data = os.read(self.client_master, 65536)
        self.transcript.extend(data)
        self.terminal.feed(data)
        if b"\x1b[6n" in data:
            os.write(self.client_master, b"\x1b[1;1R")

    @property
    def text(self):
        return "\n".join(line.rstrip() for line in self.screen.display)

    def cells(self):
        return [[(cell.data, cell.fg, cell.bg, cell.bold, cell.reverse)
                 for cell in (self.screen.buffer[y][x] for x in range(self.screen.columns))]
                for y in range(self.screen.lines)]

    def wait(self, expected, message=None, timeout=12):
        predicate = expected if callable(expected) else lambda: expected in self.text
        until = time.monotonic() + timeout
        while time.monotonic() < until:
            self.pump()
            if predicate():
                return
        raise AssertionError(f"{message or expected!r} did not arrive\n{self.text}\n{bytes(self.transcript[-500:])!r}")

    def send(self, *keys):
        for key in keys:
            if isinstance(key, str):
                if key in ("up", "down") and self.transcript.rfind(b"\x1b[?1h") > self.transcript.rfind(b"\x1b[?1l"):
                    key = b"\x1bOA" if key == "up" else b"\x1bOB"
                else:
                    key = KEY[key]
            os.write(self.client_master, key)

    def paste(self, text):
        self.send(b"\x1b[200~", text.encode(), b"\x1b[201~")

    def set_size(self, cols, rows):
        self.screen.resize(rows, cols)
        resize(self.client_slave, cols, rows)

    def quit(self):
        self.send("f10")
        self.wait(lambda: self.client.poll() is not None or "Quit FileCat" in self.text, "quit or drain choice")
        if self.client.poll() is None:
            self.send(b"w")
        self.wait(lambda: self.client.poll() is not None, "OpenSSH client exit")
        # A dropped channel exit-status can leave OpenSSH at 255 in the loopback bridge.
        # Check the app's exit status directly and separately verify restored client terminal modes.
        assert self.process.wait(timeout=5) == 0, self.process.returncode
        assert self.client.returncode in (0, 255), self.client.returncode
        assert termios.tcgetattr(self.client_slave) == self.original_modes, "client TTY modes changed"

    def __exit__(self, *_):
        if self.client.poll() is None:
            self.client.terminate()
        self.client.wait(timeout=5)
        self.worker.join(timeout=3)
        if self.proxy_worker is not None:
            self.proxy_worker.join(timeout=3)
        if self.process is not None and self.process.poll() is None:
            self.process.send_signal(signal.SIGKILL)
            self.process.wait(timeout=5)
        os.close(self.client_slave)
        os.close(self.client_master)


class LocalPty(SshPty):
    """Use the same client screen and keys with the app directly on its controlling PTY."""
    def __init__(self, argv, auth, fixture, extra_env=None, rtt_ms=0):
        if rtt_ms:
            raise ValueError("a local PTY has no SSH round-trip delay")
        self.argv = argv
        self.fixture = fixture
        self.extra_env = extra_env or {}
        self.error = None
        self.transcript = bytearray()
        self.screen = pyte.Screen(80, 24)
        self.terminal = pyte.ByteStream(self.screen)
        self.process = None

    def __enter__(self):
        self.client_master, self.client_slave = os.openpty()
        resize(self.client_slave, 80, 24)
        self.original_modes = termios.tcgetattr(self.client_slave)
        self.process = subprocess.Popen(
            ["setsid", "--ctty", *self.argv], stdin=self.client_slave, stdout=self.client_slave,
            stderr=self.client_slave, env=self.environment(), cwd=self.fixture)
        return self

    def pump(self, timeout=0.1):
        try:
            super().pump(timeout)
        except OSError as error:
            if error.errno != errno.EIO or self.process.poll() is None:
                raise

    def quit(self):
        self.send("f10")
        self.wait(lambda: self.process.poll() is not None or "Quit FileCat" in self.text,
                  "quit or drain choice")
        if self.process.poll() is None:
            self.send(b"w")
        self.wait(lambda: self.process.poll() is not None, "local PTY exit")
        assert self.process.returncode == 0, self.process.returncode
        assert termios.tcgetattr(self.client_slave) == self.original_modes, "local TTY modes changed"

    def __exit__(self, *_):
        if self.process.poll() is None:
            self.process.terminate()
        try:
            self.process.wait(timeout=5)
        except subprocess.TimeoutExpired:
            self.process.kill()
            self.process.wait(timeout=5)
        os.close(self.client_slave)
        os.close(self.client_master)


def read_journal(path):
    records = []
    for line in path.read_bytes().splitlines():
        _, payload = line.split(b" ", 1)
        records.append(json.loads(payload))
    return records


def journal(root):
    files = list((root / "journals").glob("job-*.fcj"))
    assert len(files) == 1, files
    return read_journal(files[0])


def anonymous_receipt_arrived(root):
    files = list((root / "journals").glob("job-*.fcj"))
    if len(files) != 1:
        return False
    try:
        return any(record["t"] == "copy-anonymous" for record in read_journal(files[0]))
    except (ValueError, KeyError):
        return False


def direct_receipt_arrived(root):
    files = list((root / "journals").glob("job-*.fcj"))
    if len(files) != 1:
        return False
    try:
        return any(record["t"] == "copy-artifact" for record in read_journal(files[0]))
    except (ValueError, KeyError):
        return False


def finished(root, state):
    files = list((root / "journals").glob("job-*.fcj"))
    return len(files) == 1 and f'"state":"{state}"'.encode() in files[0].read_bytes()


def review(tty, source="a.bin"):
    displayed = unicodedata.normalize("NFC", source)
    tty.wait(displayed, timeout=30)
    panel = tty.cells()
    tty.send("down")
    tty.wait(">  " + displayed)
    tty.send("mark", "f5")
    tty.wait("Copy 1 item")
    tty.wait("F8 Start")
    return panel


def wait_and_check(tty, root, state):
    tty.wait(lambda: finished(root, state), f"journal end {state}")
    records = journal(root)
    assert records[0]["t"] == "begin"
    assert records[-1]["t"] == "end" and records[-1]["state"] == state
    return records


def load_inventory(pid):
    maps = Path(f"/proc/{pid}/maps")
    return sorted({line.split()[-1].rsplit("/", 1)[-1] for line in maps.read_text().splitlines()
                   if line.split()[-1].startswith("/")})


def latency_smoke(command, auth, output, rtt_ms=0, warm_samples=100, local_pty=False):
    with tempfile.TemporaryDirectory(prefix="filecat-terminal-", dir="/tmp") as fixture:
        root = Path(fixture)
        src, dst = root / "src", root / "dst"
        src.mkdir()
        dst.mkdir()
        (src / "a.bin").write_bytes(b"A\0a")
        for i in range(99_999):
            (src / f"z{i:06d}.bin").touch()
        driver = LocalPty if local_pty else SshPty
        with driver([*command, "--fixture", fixture], auth, root, rtt_ms=rtt_ms) as tty:
            tty.wait("z000000.bin")
            tty.wait("100,000 items", timeout=60)
            tty.send("down")
            tty.wait(">  a.bin")
            tty.send("mark")
            tty.wait("1 marked")
            tty.send(b"\x1bOH", "down")
            tty.wait(">* a.bin")
            navigation, review, ready = [], [], []
            bytes_before = len(tty.transcript)
            for _ in range(warm_samples + 1):
                start = time.perf_counter_ns()
                tty.send("down")
                tty.wait(">  z000000.bin")
                navigation.append(time.perf_counter_ns() - start)
                tty.send("up")
                tty.wait(">* a.bin")
                start = time.perf_counter_ns()
                tty.send("f5")
                tty.wait("Copy 1 item")
                review.append(time.perf_counter_ns() - start)
                tty.wait("F8 Start")
                ready.append(time.perf_counter_ns() - start)
                tty.send("esc")
                tty.wait("F5 Copy")
            proc_status = Path(f"/proc/{tty.process.pid}/status").read_text()
            peak = next(line for line in proc_status.splitlines() if line.startswith("VmHWM:")).split()[1]
            def p95(values):
                return round(sorted(values)[math.ceil(len(values) * 0.95) - 1] / 1e6, 2)
            def ms(value):
                return round(value / 1e6, 2)
            evidence = {
                "transport": "local Linux PTY" if local_pty else "loopback OpenSSH over a Linux PTY",
                "configuredRoundTripDelayMs": rtt_ms,
                "delayMethod": "bidirectional SSH byte-stream relay" if rtt_ms else "none",
                "columns": 80, "rows": 24,
                "entries": 100_000, "marks": 1, "warmSamples": warm_samples,
                "coldNavigationMs": ms(navigation[0]), "coldFirstReviewMs": ms(review[0]),
                "coldReadyMs": ms(ready[0]),
                "navigationP95Ms": p95(navigation[1:]), "reviewP95Ms": p95(review[1:]),
                "readyP95Ms": p95(ready[1:]),
                "sessionOutputBytes": len(tty.transcript) - bytes_before, "processPeakRssKiB": int(peak),
            }
            tty.quit()
        assert not list(dst.iterdir()) and not list((root / "journals").iterdir())
        (output / "latency-smoke.json").write_text(json.dumps(evidence, indent=2))


def identity_prepare_scale(command, auth, output, warm_samples, rtt_ms=0, local_pty=False):
    """Time the real, identity-bound 10k-root review as rendered to an SSH client."""
    with tempfile.TemporaryDirectory(prefix="filecat-terminal-identity-scale-", dir="/tmp") as fixture:
        root = Path(fixture)
        src, dst = root / "src", root / "dst"
        src.mkdir()
        dst.mkdir()
        for i in range(10_000):
            (src / f"f{i:05d}.bin").touch()
        driver = LocalPty if local_pty else SshPty
        with driver([*command, "--fixture", fixture], auth, root, rtt_ms=rtt_ms) as tty:
            tty.wait("f00000.bin", timeout=60)
            # End cannot show this row until the real provider has enumerated and sorted every root.
            deadline = time.monotonic() + 60
            while "f09999.bin" not in tty.text and time.monotonic() < deadline:
                tty.send(b"\x1bOF")
                tty.pump(0.2)
            tty.wait("f09999.bin", timeout=2)
            tty.send(b"\x1bOH")
            tty.wait(">  ../")
            tty.send(b"\x01")
            tty.wait("10,000 marked", timeout=60)
            first_reviews, ready_reviews = [], []
            for _ in range(warm_samples + 1):
                began = time.perf_counter_ns()
                tty.send("f5")
                tty.wait("Copy 10,000 items", timeout=30)
                first_reviews.append(time.perf_counter_ns() - began)
                tty.wait("F8 Start", timeout=30)
                ready_reviews.append(time.perf_counter_ns() - began)
                assert "Mapping 1 of 10,000" in tty.text
                assert str(src / "f00000.bin") in tty.text
                assert str(dst / "f00000.bin") in tty.text
                tty.send("esc")
                tty.wait("F5 Copy")
                assert not list(dst.iterdir())
                assert not list((root / "journals").iterdir())
            proc_status = Path(f"/proc/{tty.process.pid}/status").read_text()
            peak = int(next(line for line in proc_status.splitlines()
                            if line.startswith("VmHWM:")).split()[1])
            tty.quit()
        assert not list((root / "scratch").iterdir()), "listing scratch survived clean exit"
        def ms(value):
            return round(value / 1e6, 2)
        def p95(values):
            return ms(sorted(values)[math.ceil(len(values) * 0.95) - 1])
        evidence = {
            "transport": "local Linux PTY" if local_pty else "loopback OpenSSH over a Linux PTY",
            "configuredRoundTripDelayMs": rtt_ms,
            "delayMethod": "bidirectional SSH byte-stream relay" if rtt_ms else "none",
            "columns": 80, "rows": 24,
            "filesystem": subprocess.check_output(["stat", "-f", "-c", "%T", fixture], text=True).strip(),
            "actualEntries": 10_000, "markedRoots": 10_000, "warmSamples": warm_samples,
            "coldFirstReviewMs": ms(first_reviews[0]), "coldReadyMs": ms(ready_reviews[0]),
            "warmFirstReviewP95Ms": p95(first_reviews[1:]),
            "warmReadyP95Ms": p95(ready_reviews[1:]),
            "worstFirstReviewMs": ms(max(first_reviews)), "worstReadyMs": ms(max(ready_reviews)),
            "processPeakRssKiB": peak, "destinationAndJournalStayedEmpty": True,
            "scratchRemovedAfterExit": True,
        }
        (output / "identity-prepare-10k.json").write_text(json.dumps(evidence, indent=2))


def no_pty(command, output):
    with tempfile.TemporaryDirectory(prefix="filecat-terminal-", dir="/tmp") as fixture:
        root = Path(fixture)
        (root / "src").mkdir()
        (root / "dst").mkdir()
        version = subprocess.run([*command, "--version"], stdin=subprocess.DEVNULL, capture_output=True, check=True)
        result = subprocess.run([*command, "--fixture", fixture], stdin=subprocess.DEVNULL, capture_output=True)
        assert result.returncode == 2 and b"requires an interactive terminal" in result.stderr, result
        assert sorted(path.name for path in root.iterdir()) == ["dst", "src"]
        (output / "no-pty.txt").write_bytes(version.stdout + result.stderr)


def viewer_case(command, auth, output):
    with tempfile.TemporaryDirectory(prefix="filecat-terminal-", dir="/tmp") as fixture:
        root = Path(fixture)
        src, dst = root / "src", root / "dst"
        src.mkdir()
        dst.mkdir()
        original = b"original bytes\n\x1b[31mcontrol\nlast line\nlong " + b"x" * 100 + b"right-tail"
        path = src / "note.txt"
        path.write_bytes(original)
        with SshPty([*command, "--fixture", fixture], auth, root) as tty:
            tty.wait("note.txt")
            tty.send("down")
            tty.wait(">  note.txt")
            tty.send("f3")
            tty.wait("READ-ONLY VIEW")
            tty.wait("original bytes")
            tty.wait("\\u{1B}")
            assert "right-tail" not in tty.text
            for _ in range(6):
                tty.send(b"\x1bOC")
            tty.wait("right-tail")
            tty.wait("pan +96")
            for _ in range(6):
                tty.send(b"\x1bOD")
            tty.wait("original bytes")
            text_screen = tty.text
            tty.send(b"/")
            tty.wait("Find text >")
            tty.send(b"right-tail", "enter")
            tty.wait("Found at 0x")
            tty.wait("right-tail")
            search_screen = tty.text
            tty.send(b"\x1b[5~")
            tty.wait("original bytes")
            tty.send(b"g")
            tty.wait("Go to line / @byte / 0xhex >")
            tty.send(b"3", "enter")
            tty.wait("Line 3 at byte")
            tty.wait("last line")
            goto_screen = tty.text
            tty.send(b"\x1b[5~")
            tty.wait("original bytes")
            tty.send(b"\t")
            tty.wait("[HEX]")
            tty.wait("6F 72 69 67 69 6E 61 6C")
            hex_screen = tty.text
            tty.send(b"\t")
            tty.wait("[TEXT]")
            before = path.stat()
            with path.open("r+b") as content:
                content.write(b"changed!")
            os.utime(path, ns=(before.st_atime_ns, before.st_mtime_ns))
            current = b"changed!" + original[8:]
            tty.wait("Held file changed externally")
            tty.wait("changed! bytes")
            moved = src / "moved.txt"
            path.rename(moved)
            path.write_bytes(b"replacement")
            tty.wait("The name changed or is unavailable")
            tty.send(b"r")
            tty.wait("The name changed")
            assert "changed! bytes" in tty.text and "replacement" not in tty.text
            renamed_screen = tty.text
            tty.send("esc")
            tty.wait("F3 View")
            tty.quit()
        assert moved.read_bytes() == current and path.read_bytes() == b"replacement"
        assert not list(dst.iterdir())
        (output / "viewer-text.txt").write_text(text_screen)
        (output / "viewer-search.txt").write_text(search_screen)
        (output / "viewer-goto.txt").write_text(goto_screen)
        (output / "viewer-hex.txt").write_text(hex_screen)
        (output / "viewer-renamed.txt").write_text(renamed_screen)
        (output / "viewer-evidence.json").write_text(json.dumps({
            "originalSha256": hashlib.sha256(original).hexdigest(),
            "heldFinalSha256": hashlib.sha256(current).hexdigest(),
            "heldNameChanged": True,
            "destinationUnchanged": True,
            "sshExitCode": tty.client.returncode,
            "fixtureProcessExitCode": tty.process.returncode,
        }, indent=2))


def panel_find_case(command, auth, output):
    with tempfile.TemporaryDirectory(prefix="filecat-terminal-", dir="/tmp") as fixture:
        root = Path(fixture)
        src, dst = root / "src", root / "dst"
        src.mkdir()
        dst.mkdir()
        (src / "a.bin").write_bytes(b"A")
        (src / "b.bin").write_bytes(b"B")
        with SshPty([*command, "--fixture", fixture], auth, root) as tty:
            tty.wait("b.bin")
            tty.send(b"s")
            tty.wait("Find name >")
            tty.send(b"bin", "enter")
            tty.wait('Found "a.bin"')
            tty.wait(">  a.bin")
            tty.send(b"n")
            tty.wait('Found "b.bin"')
            tty.wait(">  b.bin")
            tty.send(b"p")
            tty.wait('Found "a.bin"')
            tty.wait(">  a.bin")
            tty.send(b"s")
            tty.wait("Find name >")
            tty.send(b"absent", "enter")
            tty.wait("No visible name contains")
            assert ">  a.bin" in tty.text
            (output / "panel-find.txt").write_text(tty.text)
            tty.quit()
        assert (src / "a.bin").read_bytes() == b"A" and (src / "b.bin").read_bytes() == b"B"
        assert not list(dst.iterdir()) and not list((root / "journals").iterdir())


def location_case(command, auth, output):
    with tempfile.TemporaryDirectory(prefix="filecat-terminal-", dir="/tmp") as fixture:
        root = Path(fixture)
        src, dst = root / "src", root / "dst"
        (src / "nested").mkdir(parents=True)
        dst.mkdir()
        (src / "a.bin").write_bytes(b"A")
        (src / "nested" / "leaf.txt").write_bytes(b"leaf")
        with SshPty([*command, "--fixture", fixture], auth, root) as tty:
            tty.wait("a.bin")
            tty.send(b"\x0c")
            tty.wait("Location >")
            tty.send("clear", b"nested", "enter")
            tty.wait("leaf.txt")
            tty.wait("Opened")
            tty.send(b"\x0c")
            tty.wait("Location >")
            tty.send("clear", b"../../etc", "enter")
            tty.wait("Location unchanged:")
            assert "leaf.txt" in tty.text
            tty.send(b"\x0c")
            tty.wait("Location >")
            tty.send("clear", b"..", "enter")
            tty.wait("a.bin")
            (output / "location.txt").write_text(tty.text)
            tty.quit()
        assert (src / "a.bin").read_bytes() == b"A"
        assert (src / "nested" / "leaf.txt").read_bytes() == b"leaf"
        assert not list(dst.iterdir()) and not list((root / "journals").iterdir())


def tmux_detach(command, auth, output):
    with tempfile.TemporaryDirectory(prefix="filecat-terminal-", dir="/tmp") as fixture:
        root = Path(fixture)
        src, dst = root / "src", root / "dst"
        src.mkdir()
        dst.mkdir()
        (src / "a.bin").write_bytes(b"A\0a")
        (dst / "a.bin").write_bytes(b"OLD")
        tmux = ["tmux", "-S", str(root / "tmux.sock"), "-f", "/dev/null"]
        def pane_pid():
            return subprocess.check_output([*tmux, "display-message", "-t", "filecat:0.0", "-p", "#{pane_pid}"])
        try:
            argv = [*tmux, "new-session", "-s", "filecat", "-x", "80", "-y", "24", *command, "--fixture", fixture]
            with SshPty(argv, auth, root) as tty:
                review(tty)
                tty.send("f8")
                tty.wait("decision pending")
                job_id = journal(root)[0]["id"]
                pid = pane_pid()
                tty.send(b"\x02", b"d")
                tty.wait(lambda: tty.client.poll() is not None, "SSH client detached from tmux")
                assert tty.client.returncode == 0
                assert (dst / "a.bin").read_bytes() == b"OLD"
            with SshPty([*tmux, "attach-session", "-t", "filecat"], auth, root) as reattached:
                reattached.wait("decision pending")
                assert pane_pid() == pid and journal(root)[0]["id"] == job_id
                reattached.send("operations")
                reattached.wait("Waiting for your decision")
                reattached.send("enter")
                reattached.wait("Default: Skip")
                reattached.send("enter")
                records = wait_and_check(reattached, root, "CompletedWithIssues")
                assert (dst / "a.bin").read_bytes() == b"OLD"
                assert not any(step.get("outcome") == "Committed" for step in records)
                (output / "tmux-detach-evidence.json").write_text(json.dumps({
                    "samePanePid": int(pid), "sameJournalId": job_id, "journal": records,
                }, indent=2))
                reattached.quit()
        finally:
            if (root / "tmux.sock").exists():
                subprocess.run([*tmux, "kill-server"], capture_output=True)


def run_case(name, command, auth, output):
    with tempfile.TemporaryDirectory(prefix="filecat-terminal-", dir="/tmp") as fixture:
        root = Path(fixture)
        src, dst = root / "src", root / "dst"
        src.mkdir()
        dst.mkdir()
        source = b"A\0a"
        if name in ("boundary", "readback"):
            source = random.Random(37).randbytes(1 << 20)
        if name in ("direct-source-inplace", "direct-cleanup", "direct-cleanup-resume", "direct-before-receipt"):
            source = random.Random(37).randbytes(768 << 10)
        if name == "nested-source-swap":
            source = random.Random(37).randbytes(768 << 10)
        if name in ("cancel-running", "anonymous-interrupted", "target-claim", "source-during-copy", "source-inplace", "nested-folder-swap", "pty-loss"):
            source = random.Random(37).randbytes(8 << 20)
        (src / "a.bin").write_bytes(source)
        unicode_name = "e\u0301 字.bin"
        if name == "unicode":
            (src / "a.bin").rename(src / unicode_name)
        if name in ("nested-folder", "nested-folder-swap", "nested-link", "nested-source-swap"):
            (src / "folder" / "inner").mkdir(parents=True)
            (src / "a.bin").rename(src / "folder" / "inner" / "a.bin")
            if name == "nested-link":
                (src / "folder" / "inner" / "link").symlink_to("a.bin")
        if name == "origin-mark":
            os.setxattr(src / "a.bin", "user.xdg.origin.url", b"https://example.test/filecat")
        if name in ("rename-hidden", "empty-hidden", "folder"):
            (src / "b.bin").write_bytes(b"B\0b")
        if name == "dense-capture":
            for i in range(80):
                (src / f"f{i:03}.bin").write_bytes(bytes([i]))
        if name in ("skip", "replace", "replace-refused", "keep-both", "interrupted", "decision-target-swap", "queued-target-swap"):
            (dst / "a.bin").write_bytes(b"OLD")
        barrier_env = {"FILECAT_COPY_AFTER_RECEIPT_BARRIER": str(root / "release-copy")}
        if name == "direct-before-receipt":
            barrier_env = {"FILECAT_COPY_BEFORE_RECEIPT_BARRIER": str(root / "release-create")}
        with SshPty([*command, "--fixture", fixture], auth, root,
                    extra_env=barrier_env if name in ("direct-cleanup", "direct-cleanup-resume", "direct-before-receipt") else None) as tty:
            try:
                if name in ("rename-hidden", "empty-hidden", "folder"):
                    tty.wait("b.bin")
                    tty.send("down")
                    tty.wait(">  a.bin")
                    if name != "empty-hidden":
                        tty.send("mark")
                    tty.send("down", "mark")
                    tty.wait("1 marked" if name == "empty-hidden" else "2 marked")
                    if name != "folder":
                        tty.send(b"/")
                        tty.wait("Filter >")
                        tty.send(b"a.bin", "enter")
                        tty.wait(lambda: "b.bin" not in tty.text and ">  " in tty.text)
                    tty.send("f5")
                    tty.wait("F8 Start")
                    assert ("Copy 1 item" if name == "empty-hidden" else "Copy 2 items") in tty.text
                elif name == "dense-capture":
                    tty.wait("a.bin")
                    tty.send(b"\x01")
                    tty.wait("81 marked")
                    tty.send("f5")
                    tty.wait("Copy 81 items")
                    tty.wait("F8 Start")
                    panel = tty.cells()
                else:
                    panel = review(tty, "folder" if name in ("nested-folder", "nested-folder-swap", "nested-link", "nested-source-swap") else
                                   unicode_name if name == "unicode" else "a.bin")
                initial = tty.text
                assert "Source" in initial and "Destination" in initial
                if name == "unicode":
                    assert "Source name scalars U+0065 U+0301" in initial
                if name == "small":
                    (output / "panels-cells.json").write_text(json.dumps(panel))
                    (output / "copy-cells.json").write_text(json.dumps(tty.cells()))
                native = load_inventory(tty.process.pid)
                if name == "cancel":
                    tty.send("clear")
                    tty.paste(str(dst / "never-created"))
                    tty.send("f2")
                    tty.wait("Create folder")
                    tty.send("esc")
                    tty.wait("F5 Copy")
                    assert not list(dst.iterdir()) and not list((root / "journals").iterdir())
                elif name == "dense-capture":
                    assert "81 items" in tty.text
                    tty.send("esc")
                    tty.wait("F5 Copy")
                    assert not list(dst.iterdir()) and not list((root / "journals").iterdir())
                elif name == "paste-control":
                    tty.send("clear")
                    tty.paste(str(dst / "literal") + "\x1b[19~\n")
                    tty.wait(r"\u{1B}[19~\u{A}")
                    assert not list(dst.iterdir()) and not list((root / "journals").iterdir())
                    tty.send("esc")
                    tty.wait("F5 Copy")
                elif name == "resize":
                    tty.set_size(45, 12)
                    tty.wait("Resize to at least 60 x 18")
                    tty.send("f8")
                    tty.wait("Copy approval paused.")
                    assert not list(dst.iterdir()) and not list((root / "journals").iterdir())
                    tty.set_size(80, 24)
                    tty.wait("Copy 1 item")
                    tty.wait("F8 Start")
                    tty.send("f8")
                    wait_and_check(tty, root, "Completed")
                    assert (dst / "a.bin").read_bytes() == source
                elif name == "source-swap":
                    incoming = src / "a.bin"
                    version = incoming.stat()
                    incoming.rename(src / "original")
                    incoming.write_bytes(b"NEW")
                    os.utime(incoming, ns=(version.st_atime_ns, version.st_mtime_ns))
                    tty.send("f8")
                    records = wait_and_check(tty, root, "Failed")
                    assert not any(record.get("outcome") == "Committed" for record in records)
                    assert (src / "original").read_bytes() == source and not list(dst.iterdir())
                elif name == "direct-before-receipt":
                    tty.send("f8")
                    tty.wait(lambda: (root / "release-create.ready").exists(),
                             "the test-only post-create, pre-receipt barrier")
                    assert (dst / "a.bin").stat().st_size == 0
                    assert not any(record["t"] == "copy-artifact" for record in journal(root))
                    tty.process.kill()
                    tty.wait(lambda: tty.client.poll() is not None, "client exit after unrecorded direct creation")
                    assert not any(record["t"] == "end" for record in journal(root))
                elif name in ("direct-cleanup", "direct-cleanup-resume"):
                    tty.send("f7")
                    tty.wait("F7 Rate 1 MiB/s")
                    tty.send("f8")
                    tty.wait(lambda: direct_receipt_arrived(root), "the direct copy's durable creation receipt")
                    tty.wait(lambda: (root / "release-copy.ready").exists(), "the test-only post-receipt barrier")
                    receipt = next(record for record in journal(root) if record["t"] == "copy-artifact")
                    assert receipt["v"] == 2 and receipt["length"] == len(source)
                    assert (dst / "a.bin").stat().st_size < len(source)
                    tty.process.kill()
                    tty.wait(lambda: tty.client.poll() is not None, "client exit after direct copy process death")
                    assert not any(record["t"] == "end" for record in journal(root))
                elif name == "direct-source-inplace":
                    tty.send("f7")
                    tty.wait("F7 Rate 1 MiB/s")
                    tty.send("f8")
                    tty.wait(lambda: direct_receipt_arrived(root), "the direct copy's durable creation receipt")
                    current = src / "a.bin"
                    before = current.stat()
                    with current.open("r+b") as changed:
                        changed.write(b"NEW")
                        changed.flush()
                        os.fsync(changed.fileno())
                    os.utime(current, ns=(before.st_atime_ns, before.st_mtime_ns))
                    tty.send("operations")
                    tty.wait(lambda: any(line.startswith("> ") and len(parts) == 4 and parts[2] == "Failed"
                                         for line in tty.text.splitlines() if (parts := line.split(maxsplit=3))),
                             "direct copy final state")
                    records = journal(root)
                    assert not any(record["t"] == "end" for record in records)
                    receipt = next(record for record in records if record["t"] == "copy-artifact")
                    assert receipt["v"] == 2 and len(receipt["birth"]) == 24 and receipt["length"] == len(source)
                    assert all(c in "0123456789ABCDEF" for c in receipt["birth"])
                    target = dst / "a.bin"
                    stat_result = target.stat()
                    device = (os.major(stat_result.st_dev) << 32) | os.minor(stat_result.st_dev)
                    assert receipt["identity"] == f"{device:016X}:{stat_result.st_ino:016X}" + "0" * 16
                    assert current.read_bytes() == b"NEW" + source[3:]
                elif name == "nested-source-swap":
                    tty.send("f7")
                    tty.wait("F7 Rate 1 MiB/s")
                    tty.send("f8")
                    tty.wait(lambda: direct_receipt_arrived(root), "the nested file's durable creation receipt")
                    old_folder = src / "folder"
                    retired = src / "retired"
                    before = old_folder.stat()
                    old_folder.rename(retired)
                    (old_folder / "inner").mkdir(parents=True)
                    (old_folder / "inner" / "a.bin").write_bytes(b"N" * len(source))
                    os.utime(old_folder, ns=(before.st_atime_ns, before.st_mtime_ns))
                    tty.send("operations")
                    tty.wait(lambda: any(line.startswith("> ") and len(parts) == 4 and parts[2] == "Failed"
                                         for line in tty.text.splitlines() if (parts := line.split(maxsplit=3))),
                             "nested source substitution refusal")
                    records = journal(root)
                    assert not any(record.get("outcome") == "Committed" or record["t"] == "end" for record in records)
                    assert (retired / "inner" / "a.bin").read_bytes() == source
                    assert (old_folder / "inner" / "a.bin").read_bytes() == b"N" * len(source)
                    copied = dst / "folder" / "inner" / "a.bin"
                    assert copied.exists() and source.startswith(copied.read_bytes())
                elif name == "queued-target-swap":
                    tty.send("f8")
                    tty.wait("decision pending")
                    tty.send("f5")
                    tty.wait("F8 Start")
                    tty.send("f9", "operations")
                    tty.wait("Waiting for your decision")
                    tty.wait("Queued")
                    original = dst.rename(root / "retired-dst")
                    dst.mkdir()
                    tty.send("enter")
                    tty.wait("Default: Skip")
                    tty.send("enter")
                    tty.wait(lambda: any(b'"state":"Failed"' in path.read_bytes()
                                         for path in (root / "journals").glob("job-*.fcj")),
                             "the queued job's failed journal end")
                    records = [read_journal(path) for path in (root / "journals").glob("job-*.fcj")]
                    assert len(records) == 2 and {record[-1].get("state") for record in records} == {"Failed", "CompletedWithIssues"}
                    assert not list(dst.iterdir()) and (original / "a.bin").read_bytes() == b"OLD"
                    assert not any(step.get("outcome") == "Committed" for record in records for step in record)
                elif name == "empty-hidden":
                    tty.send("f4")
                    tty.wait("Copy 0 items")
                    tty.wait("Start and Queue unavailable")
                    tty.send("f8", "f9", "esc")
                    tty.wait("F5 Copy")
                    assert not list(dst.iterdir()) and not list((root / "journals").iterdir())
                elif name in ("rename-hidden", "folder"):
                    target = dst / "label"
                    tty.send("clear")
                    tty.paste(str(target))
                    if name == "rename-hidden":
                        tty.send("f4")
                        tty.wait("Copy 1 item")
                        tty.wait("Choose Into folder or Use exact name")
                        tty.send("f3")
                    else:
                        tty.send("f2")
                        tty.wait("Create folder")
                    tty.wait("F8 Start")
                    tty.send("f8")
                    records = wait_and_check(tty, root, "Completed")
                    if name == "rename-hidden":
                        assert list(dst.iterdir()) == [target] and target.read_bytes() == source
                        assert records[0]["newName"] == "label" and records[0]["sourceCount"] == 1
                    else:
                        assert list(dst.iterdir()) == [target]
                        assert (target / "a.bin").read_bytes() == source and (target / "b.bin").read_bytes() == b"B\0b"
                        assert records[0]["newName"] is None and records[0]["sourceCount"] == 2
                elif name in ("cancel-running", "anonymous-interrupted", "target-claim", "source-during-copy", "source-inplace", "pty-loss"):
                    tty.send("f7")
                    tty.wait("F7 Rate 1 MiB/s")
                    tty.wait("F8 Start")
                    tty.send("f8")
                    tty.wait(lambda: anonymous_receipt_arrived(root),
                             "the unnamed copy's durable creation receipt")
                    assert not list(dst.iterdir()), "an unfinished copy became visible"
                    if name == "cancel-running":
                        tty.send("operations")
                        tty.wait("Operations")
                        tty.send(b"c")
                        tty.wait("Canceled")
                        records = journal(root)
                        assert not any(record.get("outcome") == "Committed" for record in records)
                        assert not list(dst.iterdir())
                    elif name == "target-claim":
                        (dst / "a.bin").write_bytes(b"SENTINEL")
                        tty.send("operations")
                        tty.wait("Waiting for your decision")
                        tty.send("enter")
                        tty.wait("Default: Skip")
                        tty.wait("R Retry")
                        tty.send("enter")
                        tty.wait("Operations")
                        records = wait_and_check(tty, root, "Failed")
                        assert (dst / "a.bin").read_bytes() == b"SENTINEL"
                        assert not any(record.get("outcome") == "Committed" for record in records)
                        assert records[-1]["t"] == "end"
                    elif name == "source-during-copy":
                        current = src / "a.bin"
                        before = current.stat()
                        current.rename(src / "original")
                        current.write_bytes(b"NEW" + bytes(len(source) - 3))
                        os.utime(current, ns=(before.st_atime_ns, before.st_mtime_ns))
                        tty.send("operations")
                        records = wait_and_check(tty, root, "Failed")
                        assert not any(record.get("outcome") == "Committed" for record in records)
                        assert not list(dst.iterdir())
                        assert (src / "original").read_bytes() == source
                    elif name == "source-inplace":
                        current = src / "a.bin"
                        before = current.stat()
                        with current.open("r+b") as changed:
                            changed.write(b"NEW")
                            changed.flush()
                            os.fsync(changed.fileno())
                        os.utime(current, ns=(before.st_atime_ns, before.st_mtime_ns))
                        tty.send("operations")
                        records = wait_and_check(tty, root, "Failed")
                        assert not any(record.get("outcome") == "Committed" for record in records)
                        assert not list(dst.iterdir())
                        assert current.read_bytes() == b"NEW" + source[3:]
                    elif name == "anonymous-interrupted":
                        tty.process.kill()
                        tty.wait(lambda: tty.client.poll() is not None, "client exit after the fixture process died")
                        assert not list(dst.iterdir())
                        assert not any(record["t"] == "end" for record in journal(root))
                    else:
                        started = time.monotonic()
                        tty.disconnected.set()
                        tty.client.kill()
                        tty.client.wait(timeout=5)
                        tty.worker.join(timeout=3)
                        assert not tty.worker.is_alive(), "the SSH bridge did not release its PTY"
                        try:
                            tty.wait(lambda: tty.process.poll() is not None, "fixture process exit after direct SSH loss")
                        except AssertionError:
                            descriptor = Path(f"/proc/{tty.process.pid}/fd/0")
                            (output / "pty-loss-observed.json").write_text(json.dumps({
                                "inputDescriptor": os.readlink(descriptor) if descriptor.is_symlink() else None,
                                "destinationNames": sorted(path.name for path in dst.iterdir()),
                                "journal": journal(root),
                            }, indent=2))
                            raise
                        assert time.monotonic() - started < 10
                        assert not list(dst.iterdir())
                        assert not any(record.get("outcome") == "Committed" for record in journal(root))
                        assert not list((root / "scratch").iterdir()), "the detached foreground left private scratch behind"
                elif name == "rename-literal":
                    target = dst / "literal\\ "
                    tty.send("clear")
                    tty.paste(str(target))
                    tty.wait("Choose Into folder or Use exact name")
                    tty.send("f3")
                    tty.wait("F8 Start")
                    tty.send("f8", "f8")
                    records = wait_and_check(tty, root, "Completed")
                    assert target.read_bytes() == source
                    assert records[0]["newName"] == target.name and records[0]["sourceCount"] == 1
                    assert any(record["t"] == "copy-anonymous" for record in records)
                    assert any(record.get("outcome") == "Committed" for record in records)
                elif name in ("skip", "replace", "replace-refused", "keep-both", "interrupted", "decision-target-swap"):
                    tty.send("f8")
                    tty.wait("decision pending")
                    tty.send("operations")
                    tty.wait("Waiting for your decision")
                    tty.send("enter")
                    tty.wait("Default: Skip")
                    decision = tty.text
                    assert "Incoming" in decision and "Existing" in decision
                    if name == "skip":
                        (output / "conflict-cells.json").write_text(json.dumps(tty.cells()))
                    if name == "interrupted":
                        tty.process.kill()
                        tty.wait(lambda: tty.client.poll() is not None, "client exit after the fixture process died")
                        assert (dst / "a.bin").read_bytes() == b"OLD"
                        assert not any(record["t"] in ("done", "end") for record in journal(root))
                    elif name == "decision-target-swap":
                        original = dst.rename(root / "retired-dst")
                        dst.mkdir()
                        (dst / "a.bin").write_bytes(b"SENTINEL")
                        tty.send(b"k")
                        records = wait_and_check(tty, root, "Failed")
                        assert (dst / "a.bin").read_bytes() == b"SENTINEL"
                        assert (original / "a.bin").read_bytes() == b"OLD"
                        assert sorted(path.name for path in dst.iterdir()) == ["a.bin"]
                        assert any("destination folder changed" in record.get("msg", "") for record in records)
                        assert not any(record.get("outcome") == "Committed" for record in records)
                    elif name == "replace-refused":
                        assert "R Replace" in decision
                        current = dst / "a.bin"
                        previous = current.stat()
                        current.rename(dst / "old-at-question.bin")
                        current.write_bytes(b"NEW")
                        os.utime(current, ns=(previous.st_atime_ns, previous.st_mtime_ns))
                        tty.send(b"r")
                        records = wait_and_check(tty, root, "CompletedWithIssues")
                        assert current.read_bytes() == b"NEW"
                        assert (dst / "old-at-question.bin").read_bytes() == b"OLD"
                        assert not any(record.get("outcome") == "Committed" for record in records)
                    else:
                        tty.send({"skip": "enter", "replace": b"r", "keep-both": b"k"}[name])
                        records = wait_and_check(tty, root, "CompletedWithIssues" if name == "skip" else "Completed")
                        assert (dst / "a.bin").read_bytes() == (source if name == "replace" else b"OLD")
                        if name == "skip":
                            assert not any(record.get("outcome") == "Committed" for record in records)
                        elif name == "keep-both":
                            assert (dst / "a (2).bin").read_bytes() == source
                        else:
                            receipt = next(record for record in records if record["t"] == "replacement-recovery")
                            retained = Path(receipt["path"])
                            assert retained.parent == dst and retained.read_bytes() == b"OLD"
                            assert sorted(path.name for path in dst.iterdir()) == sorted(["a.bin", retained.name])
                            assert any(record.get("outcome") == "Committed" for record in records)
                elif name == "nested-folder":
                    tty.send("f8")
                    records = wait_and_check(tty, root, "Completed")
                    assert (dst / "folder" / "inner" / "a.bin").read_bytes() == source
                    assert {record.get("path") for record in records if record["t"] == "copy-directory"} == {
                        str(dst / "folder"), str(dst / "folder" / "inner")}
                    for part in ("folder", "folder/inner"):
                        original, copied = (src / part).stat(), (dst / part).stat()
                        assert stat.S_IMODE(copied.st_mode) == stat.S_IMODE(original.st_mode)
                        assert abs(copied.st_mtime_ns - original.st_mtime_ns) < 1_000_000
                elif name == "nested-folder-swap":
                    tty.send("f7")
                    tty.wait("F7 Rate 1 MiB/s")
                    tty.send("f8")
                    tty.wait(lambda: anonymous_receipt_arrived(root), "unnamed nested file receipt")
                    inner = dst / "folder" / "inner"
                    retired = inner.rename(root / "retired-inner")
                    inner.mkdir()
                    (inner / "sentinel").write_bytes(b"SENTINEL")
                    tty.send("operations")
                    tty.wait(lambda: any(line.startswith("> ") and len(parts) == 4 and parts[2] == "Failed"
                                         for line in tty.text.splitlines() if (parts := line.split(maxsplit=3))),
                             "nested copy final state")
                    records = journal(root)
                    assert not any(record["t"] == "end" for record in records)
                    assert any(record.get("outcome") == "Uncertain" for record in records)
                    assert (inner / "sentinel").read_bytes() == b"SENTINEL"
                    assert not (inner / "a.bin").exists()
                    assert (retired / "a.bin").read_bytes() == source
                elif name == "nested-link":
                    tty.send("f8", "operations")
                    tty.wait(lambda: any(line.startswith("> ") and len(parts) == 4 and
                                         parts[2] in ("Failed", "CompletedWithIssues")
                                         for line in tty.text.splitlines() if (parts := line.split(maxsplit=3))),
                             "nested link copy final state")
                    assert not (dst / "folder" / "inner" / "link").is_symlink()
                    assert (dst / "folder" / "inner" / "a.bin").read_bytes() == source
                    assert (src / "folder" / "inner" / "link").readlink() == Path("a.bin")
                    assert not any(record["t"] == "end" for record in journal(root))
                elif name == "readback":
                    tty.send("f6")
                    tty.wait("Verification read back")
                    tty.send("f8")
                    records = wait_and_check(tty, root, "Completed")
                    assert (dst / "a.bin").read_bytes() == source
                    assert any(record["t"] == "copy-anonymous" for record in records)
                else:
                    tty.send("f8")
                    records = wait_and_check(tty, root, "Completed")
                    assert (dst / (unicode_name if name == "unicode" else "a.bin")).read_bytes() == source
                    expected = "copy-anonymous" if name == "boundary" else "fill"
                    assert any(record["t"] == expected for record in records), records
                    if name == "small":
                        receipt = next(record for record in records if record["t"] == "copy-artifact")
                        assert receipt["v"] == 2 and len(receipt["birth"]) == 24 and receipt["length"] == len(source)
                source_path = src / ("retired" if name == "nested-source-swap" else "folder") / "inner" / "a.bin" if name in ("nested-folder", "nested-folder-swap", "nested-link", "nested-source-swap") else (
                    src / ("original" if name in ("source-swap", "source-during-copy") else
                           unicode_name if name == "unicode" else "a.bin"))
                if name not in ("source-inplace", "direct-source-inplace"):
                    assert source_path.read_bytes() == source
                if name == "origin-mark":
                    assert os.getxattr(dst / "a.bin", "user.xdg.origin.url") == b"https://example.test/filecat"
                if name not in ("anonymous-interrupted", "cancel-running", "target-claim", "pty-loss"):
                    assert not list(dst.glob("*.tmp"))
                if name not in ("interrupted", "anonymous-interrupted", "direct-cleanup", "direct-cleanup-resume", "direct-before-receipt", "pty-loss"):
                    tty.quit()
            finally:
                (output / (name + ".vt")).write_bytes(tty.transcript)
                (output / (name + "-screen.txt")).write_text(tty.text)
        if name in ("interrupted", "anonymous-interrupted", "direct-source-inplace", "direct-cleanup", "direct-cleanup-resume", "direct-before-receipt"):
            retire_env = {"FILECAT_COPY_CLEANUP_AFTER_RETIRE_BARRIER": str(root / "release-retire")}
            with SshPty([*command, "--fixture", fixture], auth, root,
                        extra_env=retire_env if name == "direct-cleanup-resume" else None) as recovered:
                recovered.wait("F5 Copy")
                recovered.send("operations", b"i")
                recovered.wait("Unnamed copies closed on exit" if name == "anonymous-interrupted"
                               else "Unproven artifacts are retained")
                recovered.wait("used reviewed source and destination identities")
                if name == "anonymous-interrupted":
                    recovered.wait("Unnamed copy for")
                if name == "direct-source-inplace":
                    recovered.wait("Created " + str(dst / "a.bin"))
                    recovered.wait("Identity " + receipt["identity"])
                    recovered.wait("At inspection recorded object observed (read-only)")
                if name == "direct-before-receipt":
                    recovered.wait("Candidate direct-copy folder")
                    assert "Created " + str(dst / "a.bin") not in recovered.text
                    recovered.send(b"c")
                    recovered.pump()
                    assert "Delete incomplete copy artifact?" not in recovered.text
                    assert (dst / "a.bin").stat().st_size == 0
                    assert not any(record["t"] == "copy-cleanup-intent" for record in journal(root))
                if name in ("direct-cleanup", "direct-cleanup-resume"):
                    recovered.wait("Created " + str(dst / "a.bin"))
                    recovered.send(b"c")
                    recovered.wait("Delete incomplete copy artifact?")
                    recovered.wait("Press D to approve deletion")
                    recovered.send(b"d")
                    if name == "direct-cleanup-resume":
                        recovered.wait(lambda: (root / "release-retire.ready").exists(),
                                       "the test-only post-retirement barrier")
                        recovered.process.kill()
                        recovered.wait(lambda: recovered.client.poll() is not None,
                                       "client exit after cleanup process death")
                        assert not (dst / "a.bin").exists()
                        records = journal(root)
                        retained = Path(next(record["quarantine"] for record in records
                                             if record["t"] == "copy-cleanup-intent"))
                        assert retained.exists() and retained.stat().st_size < len(source)
                        assert not any(record["t"] == "copy-cleanup-result" for record in records)
                    else:
                        recovered.wait("The reviewed incomplete artifact was removed")
                        assert not (dst / "a.bin").exists()
                        assert (src / "a.bin").read_bytes() == source
                        records = journal(root)
                        assert any(record["t"] == "copy-cleanup-intent" for record in records)
                        assert any(record["t"] == "copy-cleanup-result" and record["outcome"] == "removed" for record in records)
                        assert not any(record["t"] == "end" for record in records)
                (output / (name + "-recovery.txt")).write_text(recovered.text)
                if name != "direct-cleanup-resume":
                    recovered.quit()
            if name == "direct-cleanup-resume":
                with SshPty([*command, "--fixture", fixture], auth, root) as resumed:
                    resumed.wait("F5 Copy")
                    resumed.send("operations", b"i")
                    resumed.wait("Cleanup interrupted; inspect retained path")
                    resumed.send(b"c")
                    resumed.wait("Finish interrupted copy cleanup?")
                    resumed.send(b"d")
                    resumed.wait("The retained incomplete artifact was removed")
                    assert not retained.exists() and not (dst / "a.bin").exists()
                    assert (src / "a.bin").read_bytes() == source
                    assert any(record["t"] == "copy-cleanup-result" and record["outcome"] == "removed"
                               for record in journal(root))
                    (output / (name + "-resumed.txt")).write_text(resumed.text)
                    resumed.quit()
            if name == "direct-source-inplace":
                target = dst / "a.bin"
                original = dst / "retained-original.bin"
                target.rename(original)
                target.write_bytes(b"OLD")
                with SshPty([*command, "--fixture", fixture], auth, root) as changed:
                    changed.wait("F5 Copy")
                    changed.send("operations", b"i")
                    changed.wait("At inspection a different object occupies that path")
                    (output / (name + "-substituted-recovery.txt")).write_text(changed.text)
                    changed.quit()
                assert target.read_bytes() == b"OLD"
                assert original.stat().st_ino == stat_result.st_ino
            if name == "interrupted":
                assert (dst / "a.bin").read_bytes() == b"OLD"
            elif name == "anonymous-interrupted":
                assert not list(dst.iterdir())
        (output / (name + "-review.txt")).write_text(initial)
        (output / (name + "-evidence.json")).write_text(json.dumps({
            "case": name, "sourceSha256": hashlib.sha256(source).hexdigest(),
            "paths": {str(path.relative_to(dst)): hashlib.sha256(path.read_bytes()).hexdigest()
                      for path in dst.rglob("*") if path.is_file()},
            "loaded": native,
            "sshExitCode": tty.client.returncode,
            "fixtureProcessExitCode": tty.process.returncode,
            "journals": [read_journal(path) for path in sorted((root / "journals").glob("job-*.fcj"))],
        }, indent=2))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--out", type=Path, required=True)
    parser.add_argument("--ctrl-j", action="store_true", help="Send classic Ctrl+J instead of F12 for Operations")
    parser.add_argument("--scale-samples", type=int, default=100,
                        help="Number of warm F5 reviews after one cold review for the real 10k-root case (default: 100)")
    parser.add_argument("--latency-samples", type=int, default=100,
                        help="Number of warm navigation and F5 samples after one cold sample for the 100k-entry case (default: 100)")
    parser.add_argument("--rtt-ms", type=int, default=0,
                        help="Add half this delay in each direction of the SSH relay for latency and identity-scale cases")
    parser.add_argument("--local-pty", action="store_true",
                        help="Run latency and identity-scale cases directly on a local controlling PTY")
    cases = ("small", "boundary", "readback", "unicode", "origin-mark", "rename-literal", "rename-hidden", "empty-hidden", "folder", "nested-folder", "nested-folder-swap", "nested-link", "cancel",
             "paste-control", "resize", "skip", "keep-both", "replace-refused", "decision-target-swap",
             "source-swap", "source-during-copy", "source-inplace", "direct-source-inplace", "direct-cleanup", "direct-cleanup-resume", "direct-before-receipt", "nested-source-swap", "queued-target-swap",
             "cancel-running", "interrupted", "anonymous-interrupted", "target-claim", "dense-capture", "pty-loss", "no-pty")
    parser.add_argument("--case", action="append", choices=(*cases, "replace", "latency-smoke", "identity-prepare-10k", "tmux-detach", "viewer", "panel-find", "location"))
    parser.add_argument("command", nargs=argparse.REMAINDER)
    args = parser.parse_args()
    command = args.command[1:] if args.command[:1] == ["--"] else args.command
    if not command:
        parser.error("Supply the absolute command following --")
    if args.scale_samples < 1 or args.latency_samples < 1:
        parser.error("--scale-samples and --latency-samples must be positive")
    if args.rtt_ms < 0:
        parser.error("--rtt-ms must be nonnegative")
    if args.local_pty and args.rtt_ms:
        parser.error("--local-pty cannot use an SSH round-trip delay")
    if args.ctrl_j:
        KEY["operations"] = bytes([10])
    args.out.mkdir(parents=True, exist_ok=True)
    auth = (paramiko.RSAKey.generate(2048), paramiko.RSAKey.generate(2048))
    failures = 0
    for name in args.case or cases:
        try:
            if name == "latency-smoke":
                latency_smoke(command, auth, args.out, args.rtt_ms, args.latency_samples, args.local_pty)
            elif name == "identity-prepare-10k":
                identity_prepare_scale(command, auth, args.out, args.scale_samples, args.rtt_ms, args.local_pty)
            elif name == "viewer":
                viewer_case(command, auth, args.out)
            elif name == "panel-find":
                panel_find_case(command, auth, args.out)
            elif name == "location":
                location_case(command, auth, args.out)
            elif name == "no-pty":
                no_pty(command, args.out)
            elif name == "tmux-detach":
                tmux_detach(command, auth, args.out)
            else:
                run_case(name, command, auth, args.out)
            print(f"PASS {name}", flush=True)
        except Exception:
            failures += 1
            print(f"FAIL {name}", flush=True)
            traceback.print_exc()
    if failures:
        raise SystemExit(1)


if __name__ == "__main__":
    main()
