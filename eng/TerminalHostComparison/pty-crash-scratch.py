#!/usr/bin/env python3
"""Kill a private million-row fixture, inspect its scratch, and clean only its own files."""
import argparse
import json
import os
from pathlib import Path
import re
import runpy
import signal
import stat
import tempfile

import paramiko

helpers = runpy.run_path(str(Path(__file__).with_name("pty-copy.py")))
LocalPty = helpers["LocalPty"]
PATTERN = re.compile(r"listing-(?:index-|run-)?[0-9a-f]{32}\.(?:idx|names|tmp)\Z")


def reviewed_cleanup(root):
    scratch = root / "scratch"
    assert root.parent == Path("/tmp") and root.name.startswith("filecat-terminal-crash-")
    assert stat.S_ISDIR(root.lstat().st_mode) and not root.is_symlink()
    assert stat.S_ISDIR(scratch.lstat().st_mode) and not scratch.is_symlink()
    sessions = list(scratch.iterdir())
    assert len(sessions) == 1, sessions
    session = sessions[0]
    assert re.fullmatch(r"[0-9a-f]{32}", session.name), session
    assert stat.S_ISDIR(session.lstat().st_mode) and not session.is_symlink()
    files = list(session.iterdir())
    assert files and all(PATTERN.fullmatch(p.name) and stat.S_ISREG(p.lstat().st_mode) and
                         not p.is_symlink() and p.stat().st_nlink == 1 for p in files), files
    total = sum(p.stat().st_size for p in files)
    names = sorted(p.name for p in files)
    for path in files:
        path.unlink()
    session.rmdir()
    assert not list(scratch.iterdir())
    return {"files": len(files), "bytes": total, "names": names}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--out", type=Path, required=True)
    parser.add_argument("command", nargs=argparse.REMAINDER)
    args = parser.parse_args()
    command = args.command[1:] if args.command[:1] == ["--"] else args.command
    if not command:
        parser.error("Supply the private-host executable command")
    auth = (paramiko.RSAKey.generate(2048), paramiko.RSAKey.generate(2048))
    args.out.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix="filecat-terminal-crash-", dir="/tmp") as fixture:
        root = Path(fixture)
        (root / "src").mkdir()
        (root / "dst").mkdir()
        with LocalPty([*command, "--fixture", fixture], auth, root,
                      extra_env={"FILECAT_PRIVATE_SCALE_COUNT": "1000000"}) as tty:
            tty.wait(lambda: tty.text.count("1,000,000 items") == 2, timeout=180)
            before = list((root / "scratch").rglob("*"))
            assert any(p.is_file() for p in before), before
            os.kill(tty.process.pid, signal.SIGKILL)
            assert tty.process.wait(timeout=5) == -signal.SIGKILL
        persisted = reviewed_cleanup(root)
        with LocalPty([*command, "--fixture", fixture], auth, root,
                      extra_env={"FILECAT_PRIVATE_SCALE_COUNT": "1000000"}) as tty:
            tty.wait(lambda: tty.text.count("1,000,000 items") == 2, timeout=180)
            tty.quit()
        assert not list((root / "scratch").rglob("*"))
        assert not list((root / "journals").iterdir())
        assert not list((root / "dst").iterdir())
        evidence = {
            "transport": "local Linux PTY", "rowsPerPanel": 1_000_000,
            "crashedWithSpilledStores": True, "exitSignal": "SIGKILL",
            "staleScratchInspectedBeforeRemoval": persisted,
            "cleanupRestrictedToPrivateFixture": True,
            "reopenedAndExitedNormally": True,
            "scratchDestinationAndJournalAtBaseline": True,
        }
        (args.out / "crash-cleanup.json").write_text(json.dumps(evidence, indent=2) + "\n")
        print(f"PASS reviewed crash cleanup: {persisted['files']} files, {persisted['bytes']:,} bytes", flush=True)


if __name__ == "__main__":
    main()
