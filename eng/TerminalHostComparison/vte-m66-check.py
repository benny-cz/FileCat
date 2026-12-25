"""Live M-66 check in a real VTE terminal (in a window on a private X display, such as Xvfb).

Usage: DISPLAY=:47 python3 vte-m66-check.py <filecat-tui.dll> wide|narrow
Runs the private host on a throwaway fixture inside a Vte.Terminal whose ambiguous width is set as asked, drives it with
keys, and reads what VTE itself holds (its text and cursor). Prints one line per check and exits 0 when all pass.
"""
import os
import shutil
import sys
import tempfile
import unicodedata

import gi

gi.require_version("Gtk", "3.0")
gi.require_version("Vte", "2.91")
from gi.repository import GLib, Gtk, Vte  # noqa: E402

HOST = sys.argv[1]
WIDE = sys.argv[2] == "wide"
COLS, ROWS = 100, 30
ESC = chr(27)
E_ACUTE, ALPHA, BETA, GAMMA = chr(0xE9), chr(0x3B1), chr(0x3B2), chr(0x3B3)
CAFE = "caf" + E_ACUTE + ".txt"
CONTENT = "Greek " + ALPHA + ", quotes " + chr(0x201C) + "x" + chr(0x201D) + ", circled " + chr(0x2460) + " and " + E_ACUTE + " end"
TYPED = E_ACUTE + chr(0x2460) + chr(0x2026)

root = tempfile.mkdtemp(prefix="filecat-terminal-vte-", dir="/tmp")
os.chmod(root, 0o700)
home = tempfile.mkdtemp(prefix="fc-vte-home-", dir="/tmp")
src, dst = os.path.join(root, "src"), os.path.join(root, "dst")
os.mkdir(src)
os.mkdir(dst)
for name in [CAFE, ALPHA + BETA + GAMMA + ".txt", chr(0x41F) + chr(0x440) + ".txt", "e" + chr(0x11B) + ".txt", "plain.txt"]:
    with open(os.path.join(src, name), "w", encoding="utf-8") as handle:
        handle.write("12345")
with open(os.path.join(src, "notes.txt"), "w", encoding="utf-8") as handle:
    handle.write(CONTENT + "\n")

results = []
failed = []


def check(name, ok, detail=""):
    results.append(("PASS " if ok else "FAIL ") + name + ("" if ok else " :: " + detail))
    if not ok:
        failed.append(name)


def cells(ch):
    """The cells VTE gives a character with this ambiguous width."""
    if unicodedata.combining(ch):
        return 0
    width = unicodedata.east_asian_width(ch)
    if width in ("W", "F"):
        return 2
    return 2 if width == "A" and WIDE else 1


window = Gtk.Window()
terminal = Vte.Terminal()
terminal.set_size(COLS, ROWS)
terminal.set_cjk_ambiguous_width(2 if WIDE else 1)
window.add(terminal)
window.show_all()

dotnet = os.path.expanduser("~/.dotnet/dotnet")
command = (f"'{dotnet}' '{HOST}' --fixture '{root}'; printf '%0150d' 0; printf '\\n'; sleep 60")
environment = [f"HOME={home}", "TERM=xterm-256color", "COLORTERM=truecolor", "VTE_VERSION=7600", "LANG=C.UTF-8",
               f"DOTNET_ROOT={os.path.expanduser('~/.dotnet')}", "PATH=/usr/bin:/bin", "SHELL=/bin/sh",
               "FILECAT_UI_LANGUAGE=en"]
terminal.spawn_async(Vte.PtyFlags.DEFAULT, None, ["/bin/sh", "-c", command], environment, GLib.SpawnFlags.DEFAULT,
                     None, None, -1, None, None)


def screen():
    text = terminal.get_text_format(Vte.Format.TEXT) or ""
    return text.split("\n")


def column_of(row, part):
    at = row.find(part)
    return -1 if at < 0 else sum(cells(ch) for ch in row[:at])


def feed(text):
    terminal.feed_child(text.encode("utf-8"))


steps = []
state = {"step": 0, "waited": 0, "focus_tries": 0, "cursor": None}


def step(timeout_ms=20000):
    def register(function):
        steps.append((function, timeout_ms))
        return function
    return register


@step(40000)
def listing_drawn():
    rows = screen()
    expected = ("caf\\u{E9}.txt" if WIDE else CAFE)
    if not any(expected in row for row in rows):
        return False
    check("the probe's answer decides the names: " + expected, True)
    divider = "|" if WIDE else chr(0x2502)
    listed = [row for row in rows if ".txt" in row and divider in row]
    columns = {column_of(row, divider) for row in listed}
    check("the panel divider sits in one column on every listed row", len(columns) == 1 and len(listed) >= 5,
          repr(columns) + " " + repr(listed))
    # With autowrap off the terminal cuts at its margin, so a row that ran over would look whole: instead, every row that
    # holds an ambiguous character must end before the last column, the cell FileCat keeps blank for the toolkit's surplus.
    wide_rows = [row for row in rows if any(cells(ch) == 2 and unicodedata.east_asian_width(ch) == "A" for ch in row)]
    check("rows with wide ambiguous characters leave their last column blank",
          all(sum(cells(ch) for ch in row.rstrip()) <= COLS - 1 for row in wide_rows),
          repr([row for row in wide_rows if sum(cells(ch) for ch in row.rstrip()) > COLS - 1]))
    check("no startup reply opened Help", not any("KEY ATLAS" in row for row in rows))
    feed(ESC + "[H")
    return True


@step()
def detail_line_readable():
    rows = screen()
    if any('"' + CAFE + '"' in row for row in rows):
        check("the detail line reads the focused name: \"" + CAFE + "\"", True)
        return True
    state["focus_tries"] += 1
    if state["focus_tries"] > 8:
        check("the detail line reads the focused name", False, "\n".join(rows))
        return True
    feed(ESC + "[B")
    return False


@step()
def prompt_open():
    feed(chr(0x0C))
    feed(chr(0x15))
    return True


@step()
def prompt_typed():
    if state["cursor"] is None:
        if state["waited"] < 1000:
            return False
        state["cursor"] = terminal.get_cursor_position()[0]
        feed(TYPED)
        return False
    column = terminal.get_cursor_position()[0]
    expected = state["cursor"] + (6 if WIDE else 3)
    if column != expected and state["waited"] < 3000:
        return False
    check("typing " + repr(TYPED) + " leaves the cursor after the last character", column == expected,
          f"cursor at {column}, expected {expected}")
    feed(ESC)
    return True


@step()
def viewer_open():
    rows = screen()
    if any('"notes.txt"' in row for row in rows):
        feed(ESC + "[13~")
        return True
    if state["waited"] == 100:
        feed(ESC + "[H")
        return False
    if state["waited"] % 500 == 0:
        feed(ESC + "[B")
    return False


@step()
def viewer_shown():
    rows = screen()
    if not any("Greek" in row for row in rows):
        return False
    row = next(row for row in rows if "Greek" in row)
    check("the viewer shows the file's text as itself", CONTENT in row, repr(row))
    width = sum(cells(ch) for ch in row.rstrip())
    check("the viewer's row ends before the last column", width <= COLS - 1 if WIDE else width <= COLS, f"{width} cells: {row!r}")
    tail = row[row.find(" end") + 4:] if " end" in row else row
    check("nothing stray after the text", tail.strip() == "", repr(tail))
    feed(ESC)
    return True


@step()
def quit_host():
    feed(ESC + "[21~")
    return True


@step(30000)
def autowrap_restored():
    rows = screen()
    zeros = [row.strip() for row in rows if row.strip() and set(row.strip()) == {"0"}]
    if not zeros:
        return False
    # A wrapped line reads back as one line of 150, or as two rows; a line cut at the edge (autowrap off) as 100.
    check("after exit, autowrap is on: a 150-character line wraps onto a second row",
          [len(z) for z in zeros] in ([150], [COLS, 150 - COLS]), repr([len(z) for z in zeros]))
    return True


def tick():
    index = state["step"]
    if index >= len(steps):
        Gtk.main_quit()
        return False
    function, timeout = steps[index]
    state["waited"] += 100
    done = function()
    if not done and state["waited"] >= timeout:
        check(function.__name__ + " (timed out)", False, "\n".join(screen()))
        done = True
    if done:
        state["step"] += 1
        state["waited"] = 0
    return True


GLib.timeout_add(100, tick)
Gtk.main()
for line in results:
    print(line)
shutil.rmtree(root, ignore_errors=True)
shutil.rmtree(home, ignore_errors=True)
sys.exit(1 if failed else 0)
