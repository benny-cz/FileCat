#!/usr/bin/env python3
"""Disposable terminal FTP/FTPS check through an owned loopback server and real PTY."""
import fcntl
import glob
import hashlib
import os
import pty
import select
import shutil
import struct
import subprocess
import sys
import tempfile
import termios
import threading
import time

import pyte
from pyftpdlib.authorizers import DummyAuthorizer
from pyftpdlib.handlers import FTPHandler, TLS_FTPHandler
from pyftpdlib.servers import FTPServer

binary, mode = sys.argv[1:3]
assert mode in ("ftp", "ftpes")
root = tempfile.mkdtemp(prefix="filecat-real-ftp-", dir="/tmp")
os.chmod(root, 0o700)
home, data, source, download, server_root = (os.path.join(root, name)
    for name in ("home", "data", "source", "download", "server"))
for path in (home, data, source, download, server_root):
    os.mkdir(path, 0o700)
with open(os.path.join(source, "a.bin"), "wb") as handle:
    handle.write(b"A\x00a")

fingerprint = None
if mode == "ftpes":
    cert, key = os.path.join(root, "cert.pem"), os.path.join(root, "key.pem")
    subprocess.run(["openssl", "req", "-x509", "-newkey", "rsa:2048", "-nodes", "-days", "1",
        "-subj", "/CN=127.0.0.1", "-keyout", key, "-out", cert],
        check=True, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    der = subprocess.check_output(["openssl", "x509", "-in", cert, "-outform", "DER"])
    fingerprint = hashlib.sha256(der).hexdigest().upper()

authorizer = DummyAuthorizer()
authorizer.add_user("tester", "secret-pass", server_root, perm="elradfmwMT")
handler = TLS_FTPHandler if mode == "ftpes" else FTPHandler
handler.authorizer = authorizer
if mode == "ftpes":
    handler.certfile = cert
    handler.keyfile = key
    handler.tls_control_required = True
    handler.tls_data_required = True
server = FTPServer(("127.0.0.1", 0), handler)
port = server.socket.getsockname()[1]
server_thread = threading.Thread(target=lambda: server.serve_forever(timeout=0.1, blocking=True,
    handle_exit=False), name="filecat-owned-ftp", daemon=True)
server_thread.start()

screen = pyte.Screen(80, 24)
stream = pyte.ByteStream(screen)
pid, master = pty.fork()
if pid == 0:
    env = {"HOME": home, "XDG_CONFIG_HOME": os.path.join(home, ".config"),
        "XDG_DATA_HOME": os.path.join(home, ".local", "share"), "TERM": "xterm-256color",
        "LANG": "C.UTF-8", "PATH": "/usr/bin:/bin", "FILECAT_UI_LANGUAGE": "en"}
    os.execve(binary, [binary, "--left", source, "--right", download, "--data", data], env)
fcntl.ioctl(master, termios.TIOCSWINSZ, struct.pack("HHHH", 24, 80, 0, 0))

def pump(seconds):
    deadline = time.monotonic() + seconds
    while time.monotonic() < deadline:
        ready, _, _ = select.select([master], [], [], 0.05)
        if ready:
            try: chunk = os.read(master, 65536)
            except OSError: return
            if not chunk: return
            if b"\x1b[6n" in chunk: os.write(master, b"\x1b[1;1R")
            stream.feed(chunk)

def frame(): return "\n".join(screen.display)
def wait(value, seconds=20):
    deadline = time.monotonic() + seconds
    while time.monotonic() < deadline:
        pump(0.1)
        if value in frame(): return True
    print("TIMEOUT", value, "\n" + frame(), flush=True)
    return False
def send(value):
    os.write(master, value)
    pump(0.2)
def check(name, passed):
    print(("PASS " if passed else "FAIL ") + name, flush=True)
    if not passed:
        print("FAILURE FRAME\n" + frame(), flush=True)
        for path in glob.glob(os.path.join(data, "local", "journal", "job-*.fcj")):
            print("JOURNAL", os.path.basename(path), open(path).read()[-4000:], flush=True)
        raise RuntimeError(name)
def bytes_at(path):
    try:
        with open(path, "rb") as handle: return handle.read()
    except FileNotFoundError: return None
def wait_bytes(path, wanted, seconds=25):
    deadline = time.monotonic() + seconds
    while time.monotonic() < deadline:
        pump(0.1)
        if bytes_at(path) == wanted: return True
    return False

try:
    check("panels", wait("ACTIVE") and wait("a.bin"))
    send(b"\t")
    send(b"\x0c")  # Ctrl+L
    check("location field", wait("Location >"))
    send(b"\x15")  # Ctrl+U
    send(f"{mode}://tester@127.0.0.1:{port}/".encode())
    send(b"\r")
    if mode == "ftp":
        check("plain FTP consent", wait("Type PLAIN"))
        send(b"PLAIN")
        send(b"\r")
    check("masked password prompt", wait("Remote password"))
    send(b"secret-pass")
    check("password stays masked", "secret-pass" not in frame())
    send(b"\r")
    if mode == "ftpes":
        check("certificate question", wait("TLS certificate"))
        check("independent certificate fingerprint", fingerprint[:32] in frame())
        send(b"r")  # Remember this independently checked test certificate in private test data.
    check("real server listed", wait("ACTIVE R", 30))
    send(b"\t")
    send(b"\x1bOF")  # End focuses local a.bin.
    check("local source focused", ">  a.bin" in frame())
    send(b"\x1b[15~")  # F5 upload
    check("upload review ready", wait("Enter/F8 Start", 25))
    send(b"\x1b[19~")  # F8
    check("upload exact bytes", wait_bytes(os.path.join(server_root, "a.bin"), b"A\x00a"))
    send(b"\x1b[24~")  # F12
    check("upload completed in Operations", wait("Completed", 20))
    send(b"\x1b")

    # Use a second empty local folder so the download has no name conflict.
    send(b"\x0c")
    check("download location field", wait("Location >"))
    send(b"\x15")
    send(download.encode())
    send(b"\r")
    check("download folder opened", wait("ACTIVE L [1:download]", 20))
    send(b"\t")
    check("uploaded remote row appears", wait("a.bin", 20))
    send(b"\x1bOH"); send(b"\x1bOB")
    check("remote source focused", ">  a.bin" in frame())
    send(b"\x1b[15~")
    check("download review ready", wait("Enter/F8 Start", 25))
    send(b"\x1b[19~")
    check("download exact bytes", wait_bytes(os.path.join(download, "a.bin"), b"A\x00a"))
    send(b"\x1b[24~")
    check("download completed in Operations", wait("Completed", 20))
    journals = glob.glob(os.path.join(data, "local", "journal", "job-*.fcj"))
    check("two completed transfer journals", len(journals) == 2 and all(
        '"state":"Completed"' in open(path).read() for path in journals))
    send(b"\x1b")
    send(b"\x1b[21~")  # F10
    deadline = time.monotonic() + 15
    status = None
    while time.monotonic() < deadline:
        pump(0.1)
        done, status = os.waitpid(pid, os.WNOHANG)
        if done: break
    check("exit 0", status is not None and os.WIFEXITED(status) and os.WEXITSTATUS(status) == 0)
    print("RESULT PASS", mode, flush=True)
finally:
    try: os.kill(pid, 15)
    except ProcessLookupError: pass
    try: os.waitpid(pid, os.WNOHANG)
    except ChildProcessError: pass
    try: os.close(master)
    except OSError: pass
    server.close_all()
    server_thread.join(timeout=5)
    shutil.rmtree(root)
