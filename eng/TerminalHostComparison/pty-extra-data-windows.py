"""Exercise the names-only NTFS stream view in a disposable Windows ConPTY.

Usage: FILECAT_PYTE_PATH=<pyte dir> python pty-extra-data-windows.py <human-check filecat-tui.exe> [--truecolor]
The app's --human-check guard and all files stay inside a private temporary fixture.
"""

import glob
import os
import shutil
import sys
import tempfile

if os.environ.get("FILECAT_PYTE_PATH"):
    sys.path.insert(0, os.environ["FILECAT_PYTE_PATH"])
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from conpty import ConPty  # noqa: E402


def check(label, result, tty):
    print(("PASS " if result else "FAIL ") + label)
    if not result:
        print(tty.text().encode("ascii", "backslashreplace").decode("ascii"))
        raise AssertionError(label)


def main():
    sys.stdout.reconfigure(encoding="utf-8")
    app = os.path.abspath(sys.argv[1])
    truecolor = "--truecolor" in sys.argv[2:]
    root = tempfile.mkdtemp(prefix="filecat-win-extra-")
    tty = None
    try:
        data, left, right = (os.path.join(root, name) for name in ("data", "left", "right"))
        for folder in (data, left, right):
            os.mkdir(folder)
        path = os.path.join(left, "notes.txt")
        with open(path, "wb") as stream:
            stream.write(b"original bytes\n")
        with open(path + ":filecat-check", "wb") as stream:
            stream.write(b"hello")
        env = dict(os.environ, FILECAT_UI_LANGUAGE="en")
        env.pop("NO_COLOR", None)
        if truecolor:
            env["COLORTERM"] = "truecolor"
        else:
            env.pop("COLORTERM", None)
        tty = ConPty([app, "--human-check", "--left", left, "--right", right,
                      "--data", data], cols=80, rows=24, env=env, cwd=root)
        check("panels and fixture ready", tty.wait("ACTIVE") and tty.wait("notes.txt"), tty)
        tty.send("\x1b[H")  # Home
        for _ in range(4):
            if ">  notes.txt" in tty.text():
                break
            tty.send("\x1b[B")
        check("file focused", ">  notes.txt" in tty.text(), tty)
        tty.send("a")
        check("Properties offers extra data", tty.wait("PROPERTIES / LOCAL ENTRY") and
              "H Extra data" in tty.text(), tty)
        tty.send("h")
        check("NTFS stream name, size and held scope", tty.wait(lambda screen:
              "EXTRA DATA / NAMES + SIZES" in screen and "filecat-check" in screen and
              "5 B" in screen and "held current item" in screen), tty)
        print("EXTRA DATA FRAME 80x24\n" + tty.text())
        tty.send("i")
        check("scope discloses names-only acquisition", tty.wait("No supplementary values were read"), tty)
        tty.send("\x1b")
        tty.send("\r")
        tty.resize(60, 18)
        check("narrow exact-name view keeps size", tty.wait(lambda screen:
              "Exact name" in screen and "filecat-check" in screen and "5 bytes" in screen), tty)
        print("EXTRA DATA FRAME 60x18\n" + tty.text())
        tty.send("\x1b")
        replacement = os.path.join(root, "fresh.txt")
        with open(replacement, "wb") as stream:
            stream.write(b"fresh bytes\n")
        os.replace(replacement, path)
        tty.send("r")
        check("refresh drops the replaced stream", tty.wait(lambda screen:
              "No extra items" in screen and "No extra data visible" in screen) and
              "filecat-check" not in tty.text(), tty)
        tty.send("\x1b")
        check("returns to Properties", tty.wait("PROPERTIES / LOCAL ENTRY"), tty)
        tty.send("\x1b")
        check("returns to panels", tty.wait("ACTIVE"), tty)
        tty.send("\x1b[21~")  # F10
        check("exits cleanly", tty.exit_code() == 0, tty)
        with open(path, "rb") as stream:
            check("replacement bytes unchanged", stream.read() == b"fresh bytes\n", tty)
        check("no transfer journal", not glob.glob(os.path.join(data, "**", "job-*.fcj"), recursive=True), tty)
        raw = bytes(tty.raw)
        check("terminal emitted color tones", b"\x1b[38;2;" in raw if truecolor else
              any(code in raw for code in (b"\x1b[31m", b"\x1b[33m", b"\x1b[94m")), tty)
        print("RESULT PASS")
    finally:
        if tty is not None:
            tty.close()
        shutil.rmtree(root)


if __name__ == "__main__":
    main()
