"""Check the real ordinary Windows terminal command path using a disposable ConPTY fixture.

Usage: python pty-local-commands-windows.py C:/path/to/filecat-tui.exe
Install the requirements in requirements-pty.txt, or point FILECAT_PYTE_PATH at them.
"""

import os
from pathlib import Path
import sys
import tempfile

if os.environ.get("FILECAT_PYTE_PATH"):
    sys.path.insert(0, os.environ["FILECAT_PYTE_PATH"])
from conpty import ConPty  # noqa: E402


def expect(terminal, text, timeout=20):
    if not terminal.wait(text, timeout):
        raise AssertionError(f"Expected {text!r}\n{terminal.text()}")


def check(executable, columns, rows):
    with tempfile.TemporaryDirectory(prefix="filecat-command-pty-") as directory:
        root = Path(directory)
        source, target, settings = (root / name for name in ("source", "target", "data"))
        for folder in (source, target, settings):
            folder.mkdir()
        name = "a%s b.txt"
        fixture = b"reviewed literal percent name\r\n"
        (source / name).write_bytes(fixture)
        panel_path = source.with_name("SOURCE") if columns == 80 and source.with_name("SOURCE").is_dir() else source
        command = [str(executable), "--left", str(panel_path), "--right", str(target), "--data", str(settings)]
        terminal = ConPty(command, cols=columns, rows=rows, env=dict(os.environ, FILECAT_UI_LANGUAGE="en"), cwd=str(root))
        try:
            # An installed, cold Windows image can spend over 20 seconds loading the first screen.
            expect(terminal, name, timeout=45)
            terminal.send("\x1b[F")
            terminal.send("!")
            expect(terminal, "Enter Review")
            terminal.send("type %f > reviewed.txt\r")
            expect(terminal, "Run reviewed command")
            assert not (source / "reviewed.txt").exists()
            terminal.send("r")
            expect(terminal, "Press a key to return")
            terminal.send("\x1b[")
            assert "Press a key to return" in terminal.text(), "The split sequence left the acknowledgement before its final byte."
            terminal.send("Ax")
            expect(terminal, "Command finished")
            assert (source / "reviewed.txt").read_bytes() == fixture
            assert not (target / "reviewed.txt").exists()
            assert "HEX /" not in terminal.text()
            terminal.send("\x1b[H")
            for _ in range(3):
                if f">  {name}" in terminal.text():
                    break
                terminal.send("\x1b[B")
            terminal.send(";")
            expect(terminal, "Enter Run")
            terminal.send("type %f > inline.txt\r")
            expect(terminal, "Command finished")
            assert (source / "inline.txt").read_bytes() == fixture
            terminal.send("\x1b[21~")
            assert terminal.exit_code() == 0
        finally:
            terminal.close()
    print(f"PASS {columns}x{rows}: reviewed command, whole-key return, inline execution and literal filename")


if __name__ == "__main__":
    if os.name != "nt":
        raise SystemExit("This fixture needs Windows ConPTY.")
    app = Path(sys.argv[1]).resolve(strict=True)
    for dimensions in ((60, 18), (80, 24)):
        check(app, *dimensions)
