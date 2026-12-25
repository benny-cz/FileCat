"""Live M-65 check in a real VTE terminal (in a window on a private X display, such as Xvfb).

Usage: DISPLAY=:47 python3 vte-m65-check.py <filecat-tui.dll>
Runs the private host on a throwaway fixture inside a Vte.Terminal and moves the focus down the list. After each move the
terminal's own cursor, and the caret of VTE's accessible text (what Orca reads when the caret moves), must rest on the
row of the focused item, the one the detail line names. Prints one line per check and exits 0 when all pass.
"""
import os
import shutil
import sys
import tempfile
import warnings

import gi

gi.require_version("Gtk", "3.0")
gi.require_version("Vte", "2.91")
gi.require_version("Atk", "1.0")
from gi.repository import Atk, GLib, Gtk, Vte  # noqa: E402

HOST = sys.argv[1]
COLS, ROWS = 100, 30
ESC = chr(27)
NAMES = ["alpha.txt", "bravo.txt", "charlie.txt", "delta.txt", "echo.txt"]

root = tempfile.mkdtemp(prefix="filecat-terminal-vte-", dir="/tmp")
os.chmod(root, 0o700)
home = tempfile.mkdtemp(prefix="fc-vte-home-", dir="/tmp")
src, dst = os.path.join(root, "src"), os.path.join(root, "dst")
os.mkdir(src)
os.mkdir(dst)
for name in NAMES:
    with open(os.path.join(src, name), "w", encoding="utf-8") as handle:
        handle.write(name)

results, failed = [], []


def check(name, ok, detail=""):
    results.append(("PASS " if ok else "FAIL ") + name + ("" if ok else " :: " + detail))
    if not ok:
        failed.append(name)


window = Gtk.Window()
terminal = Vte.Terminal()
terminal.set_size(COLS, ROWS)
window.add(terminal)
window.show_all()
dotnet = os.path.expanduser("~/.dotnet/dotnet")
environment = [f"HOME={home}", "TERM=xterm-256color", "COLORTERM=truecolor", "VTE_VERSION=7600", "LANG=C.UTF-8",
               f"DOTNET_ROOT={os.path.expanduser('~/.dotnet')}", "PATH=/usr/bin:/bin", "SHELL=/bin/sh",
               "FILECAT_UI_LANGUAGE=en"]
terminal.spawn_async(Vte.PtyFlags.DEFAULT, None, [dotnet, HOST, "--fixture", root], environment, GLib.SpawnFlags.DEFAULT,
                     None, None, -1, None, None)


def screen():
    return (terminal.get_text_format(Vte.Format.TEXT) or "").split("\n")


def focused_name(rows):
    for name in NAMES:
        if any('"' + name + '"' in row for row in rows):
            return name
    return None


def caret_line():
    accessible = terminal.get_accessible()
    offset = accessible.get_caret_offset()
    # What Orca reads at a caret move: the accessible text's line at the caret. VTE implements the older ATK call only.
    with warnings.catch_warnings():
        warnings.simplefilter("ignore", DeprecationWarning)
        line = accessible.get_text_at_offset(offset, Atk.TextBoundary.LINE_START)
    return line[0] if isinstance(line, tuple) else line


state = {"phase": "wait", "waited": 0, "moves": 0, "seen": set()}


def tick():
    state["waited"] += 100
    rows = screen()
    if state["phase"] == "wait":
        if any("echo.txt" in row for row in rows):
            terminal.feed_child((ESC + "[H").encode())
            state["phase"], state["waited"] = "move", 0
        elif state["waited"] > 40000:
            check("the listing is drawn", False, "\n".join(rows))
            Gtk.main_quit()
        return True
    if state["phase"] == "move":
        if state["waited"] < 600:
            return True
        name = focused_name(rows)
        column, row = terminal.get_cursor_position()
        # The cursor's row is counted from the start of the scrollback: read that row itself.
        on_row = terminal.get_text_range_format(Vte.Format.TEXT, row, 0, row, COLS - 1)[0] or ""
        if name is not None and '"' + name + '"' not in on_row:
            check(f"the cursor rests on the focused row ({name})", name in on_row, f"cursor row {row}: {on_row!r}")
            caret = caret_line()
            check(f"the accessible caret reads the focused row ({name})", name in caret, repr(caret))
            state["seen"].add(name)
        state["moves"] += 1
        if state["moves"] >= len(NAMES) + 1:
            check("the focus moved through every name", set(NAMES) <= state["seen"], repr(sorted(state["seen"])))
            terminal.feed_child((ESC + "[21~").encode())
            state["phase"], state["waited"] = "quit", 0
            return True
        terminal.feed_child((ESC + "[B").encode())
        state["waited"] = 0
        return True
    if state["waited"] > 3000:
        Gtk.main_quit()
        return False
    return True


GLib.timeout_add(100, tick)
Gtk.main()
for line in results:
    print(line)
shutil.rmtree(root, ignore_errors=True)
shutil.rmtree(home, ignore_errors=True)
sys.exit(1 if failed or not results else 0)
