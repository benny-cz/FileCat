"""Exercise the local-state primitives on a mounted Linux state directory.

Run as an ordinary account: python3 linux-ecryptfs-state-probe.py /absolute/private/state-directory
This is a filesystem probe, not proof that FileCat safely admits the mount.
"""

import fcntl
import os
import pathlib
import subprocess
import sys
import uuid


root = pathlib.Path(sys.argv[1])
if not root.is_absolute():
    raise SystemExit("The state directory must be absolute")
root.mkdir(parents=True, exist_ok=True, mode=0o700)
if root.is_symlink() or root.stat().st_uid != os.geteuid() or root.stat().st_mode & 0o077:
    raise SystemExit("The state directory must be an owned private directory, not a link")
prefix = ".filecat-qa-probe-" + uuid.uuid4().hex
lock_path = root / (prefix + ".lock")
temp_path = root / (prefix + ".tmp")
target_path = root / (prefix + ".state")
lock = os.open(lock_path, os.O_RDWR | os.O_CREAT | os.O_EXCL | os.O_CLOEXEC | os.O_NOFOLLOW, 0o600)
try:
    fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
    child = subprocess.run(
        [
            sys.executable,
            "-c",
            "import fcntl, os, sys; f=os.open(sys.argv[1], os.O_RDWR|os.O_NOFOLLOW); fcntl.flock(f, fcntl.LOCK_EX|fcntl.LOCK_NB)",
            str(lock_path),
        ],
        capture_output=True,
        text=True,
    )
    if child.returncode == 0 or "BlockingIOError" not in child.stderr:
        raise RuntimeError("Another process did not refuse the held flock")
    print("second_process_lock_refused=true")

    fd = os.open(temp_path, os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_CLOEXEC | os.O_NOFOLLOW, 0o600)
    try:
        os.write(fd, b"FILECAT-QA-ECRYPTFS-SENTINEL-20261215")
        os.fsync(fd)
    finally:
        os.close(fd)
    os.replace(temp_path, target_path)
    directory = os.open(root, os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW)
    try:
        os.fsync(directory)
        print("directory_fsync=ok")
    finally:
        os.close(directory)
    if target_path.read_bytes() != b"FILECAT-QA-ECRYPTFS-SENTINEL-20261215":
        raise RuntimeError("The published file did not match")
    print("replace_readback=ok")
finally:
    os.close(lock)
    for path in (temp_path, target_path, lock_path):
        path.unlink(missing_ok=True)
