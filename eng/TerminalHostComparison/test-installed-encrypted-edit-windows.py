"""Exercise the Windows console archive writer in a private, uncompressed worktree ConPTY.

    FILECAT_PYTE_PATH=<pyte folder> python test-installed-encrypted-edit-windows.py \
      <built filecat-tui.exe> fixtures/EncryptedEdit.7z

The public fixture has a synthetic password. All files, journals and child TEMP
state stay under .tmp/packaging/windows-archive-pty-temp in this worktree.
"""
import argparse
import glob
import hashlib
import json
import os
from pathlib import Path
import shutil
import stat
import subprocess
import sys
import tempfile
import time

if os.environ.get("FILECAT_PYTE_PATH"):
    sys.path.insert(0, os.environ["FILECAT_PYTE_PATH"])
from conpty import ConPty  # noqa: E402

parser = argparse.ArgumentParser()
parser.add_argument("command", type=Path)
parser.add_argument("fixture", type=Path)
parser.add_argument("--expect-worker-refusal", action="store_true",
                    help="Check the safe F4 refusal when this Windows host cannot launch an AppContainer worker.")
args = parser.parse_args()
if os.name != "nt":
    parser.error("This lane needs a Windows ConPTY.")
worktree = Path(__file__).resolve().parents[2]
parent = worktree / ".tmp" / "packaging" / "windows-archive-pty-temp"
if not parent.is_dir() or parent.is_symlink() or parent.resolve() != parent or not parent.is_relative_to(worktree):
    parser.error("Create an ordinary worktree-local archive test folder first.")
if parent.stat().st_file_attributes & stat.FILE_ATTRIBUTE_COMPRESSED:
    parser.error("The archive test folder must be uncompressed NTFS; run compact /u on that folder.")
command = args.command.resolve(strict=True)
fixture = args.fixture.resolve(strict=True)
if command.suffix.lower() != ".exe" or not command.is_file():
    parser.error("Expected the Windows console apphost.")
fixture_digest = "0986cea8be657b1806ea6b494de81a217693cf6cfab7f827112e14f6d28818d3"
if hashlib.sha256(fixture.read_bytes()).hexdigest() != fixture_digest:
    parser.error("The encrypted fixture differs from the reviewed public vector.")

root = Path(tempfile.mkdtemp(prefix="filecat-archive-win-", dir=parent))
data, left, right = (root / name for name in ("data", "left", "right"))
for folder in (data, left, right):
    folder.mkdir()
archive = left / "encrypted.7z"
shutil.copyfile(fixture, archive)
before = hashlib.sha256(archive.read_bytes()).hexdigest()
editor = root / "editor.ps1"
editor.write_text('param([string]$target)\n'
                  '[IO.File]::WriteAllText($target, "encrypted archive F4 after`n", '
                  '[Text.UTF8Encoding]::new($false))\n', encoding="utf-8")
powershell = Path(os.environ["SystemRoot"]) / "System32" / "WindowsPowerShell" / "v1.0" / "powershell.exe"
env = dict(os.environ, FILECAT_UI_LANGUAGE="en")
env.pop("NO_COLOR", None)
env.update(TEMP=str(root), TMP=str(root), TMPDIR=str(root),
           VISUAL=f'"{powershell}" -NoProfile -ExecutionPolicy Bypass -File "{editor}"',
           COLORTERM="truecolor")
tty = ConPty([str(command), "--data", str(data), "--left", str(left), "--right", str(right)],
             cols=60, rows=18, env=env)
password = " Public browsing é 🔐 "
passed = False


def send(value, settle=0.25):
    tty.send(value, settle)


def expect(fragment, seconds=30):
    assert tty.wait(fragment, seconds), f"Missing {fragment!r}"


def journals():
    result = []
    for path in glob.glob(str(data / "**" / "job-*.fcj"), recursive=True):
        with open(path, encoding="utf-8") as source:
            result.append([json.loads(line.partition(" ")[2]) for line in source if line.strip()])
    return result


def unchanged():
    return hashlib.sha256(archive.read_bytes()).hexdigest() == before and not journals()


def unlock():
    expect("Password >")
    send("\x1b[200~" + password + "\x1b[201~")
    assert password not in tty.text(), "The password appeared on the screen."
    send("\r")


def paths(stage, archive_hash):
    expect("F3 Paths")
    time.sleep(1.0)
    send("\x1bOR")
    expect("PRIVATE ARCHIVE / PATHS")
    assert "Enter cannot commit" in tty.text(), "The evidence page does not warn that it is read only."
    # These are scrollable evidence pages; the archive path is longer than 60 columns.
    seen = []
    for key in ("\x1b[H", "\x1b[6~", "\x1b[6~", "\x1bOF"):
        send(key)
        seen.append("".join(line.rstrip() for line in tty.screen.display))
    evidence = "".join(seen)
    assert str(archive) in evidence, "The full physical archive path was not inspectable."
    assert "BASE MEMBER SHA-256" in evidence, "The member baseline was not inspectable."
    if archive_hash:
        assert "REVIEWED ARCHIVE SHA-256" in evidence, "The reviewed archive hash was not inspectable."
    send("\r")
    assert "PRIVATE ARCHIVE / PATHS" in tty.text() and not journals(), "Enter from details submitted a job."
    send("\x1b")
    expect(stage)


try:
    nonce = "a3c7c6bc-73de-4db0-8d4d-e79de728a410"
    for role in ("--archive-worker", "--archive-transform-worker", "--archive-verify-worker",
                 "--archive-worker-v2", "--archive-transform-worker-v2", "--archive-verify-worker-v2"):
        direct = subprocess.run([str(command), role, nonce, "0000000000000017", "--archive-cancellation-handle", "3"],
                                cwd=root, env=env, capture_output=True, timeout=10)
        assert direct.returncode == 65, f"{role} entered without a confined token: {direct.returncode}"
    print("PASS all six worker roles refused ordinary direct launch before terminal startup", flush=True)
    invalid = subprocess.run([str(command), "--archive-worker-v2", "not-a-nonce"],
                             cwd=root, env=env, capture_output=True, timeout=10)
    assert invalid.returncode == 64 and hashlib.sha256(archive.read_bytes()).hexdigest() == before
    print("PASS malformed worker argument refused before archive change", flush=True)
    expect("encrypted.7z")
    expect("ACTIVE")
    print("PASS Windows panels and encrypted archive listed", flush=True)
    send("\x1bOF")  # End
    send("\r")
    expect("UNLOCK ARCHIVE")
    print("PASS masked archive read requested a password", flush=True)
    unlock()
    expect("private.bin")
    print("PASS exact encrypted member listed", flush=True)
    send("\x1bOF")
    send("\x1bOS")  # F4
    expect("PRIVATE ARCHIVE EDIT")
    if args.expect_worker_refusal:
        expect("Direct edit was refused")
        assert unchanged() and not list(right.iterdir()), "Worker refusal changed an archive, journal or target."
        print("PASS unavailable worker refused before archive, journal or target write", flush=True)
        send("\x1b")
        expect("ACTIVE")
        send("\x1b[21~")
        assert tty.exit_code(15) == 0, "The console did not exit after a worker refusal."
        print("PASS clean exit after worker refusal", flush=True)
        print("RESULT PASS", flush=True)
        passed = True
        sys.exit(0)
    unlock()
    expect("Working copy: Unchanged")
    paths("Working copy: Unchanged", archive_hash=False)
    assert unchanged(), "Private preparation changed the archive or created a journal."
    print("PASS prepared private copy and inspectable paths without archive write", flush=True)
    send("\r")
    expect("Working copy: Modified", 35)
    assert unchanged(), "Editor changed the archive or created a journal."
    print("PASS foreground editor changed only the private working copy", flush=True)
    send("\r")
    unlock()
    expect("Enter Commit after review", 35)
    paths("Enter Commit after review", archive_hash=True)
    assert unchanged(), "Review changed the archive or created a journal."
    print("PASS complete Commit review kept physical archive and journal unchanged", flush=True)
    send("\r")
    expect("Commit the edit to the archive? Y commits it")
    assert unchanged(), "Commit confirmation changed the archive or created a journal."
    send("Y")
    end = time.monotonic() + 90
    while time.monotonic() < end:
        rows = journals()
        if len(rows) == 1 and rows[0] and rows[0][-1].get("t") == "end":
            break
        time.sleep(0.1)
    rows = journals()
    assert len(rows) == 1 and rows[0][-1].get("state") == "Completed", str(rows)[:500]
    assert hashlib.sha256(archive.read_bytes()).hexdigest() != before
    print("PASS confined Windows worker published one Completed archive update", flush=True)
    send("\x1b")
    expect("ACTIVE")
    send("\x1bOF")
    send("\x1bOR")
    expect("Refresh or reopen")
    expect("enter its password.")
    send("\x1b")
    expect("ACTIVE")
    send("\x7f")
    expect("encrypted.7z")
    send("\x1bOF")
    send("\r")
    expect("UNLOCK ARCHIVE")
    unlock()
    expect("private.bin")
    send("\x1bOF")
    send("\x1bOR")
    expect("encrypted archive F4 after", 30)
    print("PASS fresh-password F3 readback showed exact committed member bytes", flush=True)
    send("\x1b")
    expect("ACTIVE")
    send("\x1b[21~")
    assert tty.exit_code(15) == 0, "The Windows console did not exit cleanly."
    assert not list(right.iterdir()), "The opposite panel received an unexpected write."
    print("PASS clean exit and no target-side write", flush=True)
    print("RESULT PASS", flush=True)
    passed = True
except Exception as error:
    print("RESULT FAIL", repr(error), "SCREEN\n" + tty.text().encode("ascii", "backslashreplace").decode("ascii"), flush=True)
    print("JOURNALS", str(journals())[:1200], flush=True)
    raise
finally:
    tty.close()
    # The only recursively deleted path is a new fixture immediately below the verified worktree parent.
    assert root.parent == parent and root.resolve().is_relative_to(worktree)
    for attempt in range(20):
        try:
            shutil.rmtree(root)
            break
        except OSError:
            if attempt == 19:
                raise
            time.sleep(0.5)
    if not passed:
        print("Private fixture removed after failure.", flush=True)
