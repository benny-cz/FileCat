#!/usr/bin/env python3
"""drive.py <out folder> <language> <as-is|implicit> <step>...

GNOME Terminal with filecat-tui in it. A step is "<name>=<keys of xdotool, with commas>" or "<name>@<columns>x<rows>", another
size. After each step, when filecat-tui has been quiet for a second, the screen is photographed.
"""
import json
import os
import shutil
import subprocess
import sys
import time

out, language, mode, steps = sys.argv[1], sys.argv[2], sys.argv[3], sys.argv[4:]
here = os.path.dirname(os.path.abspath(__file__))
os.makedirs(out)
log, home = os.path.join(out, "written.log"), os.path.join(out, "home")
os.makedirs(home)
# filecat-tui opens a fixture only under this name.
fixture = f"/tmp/filecat-terminal-gate-{os.path.basename(os.path.dirname(out))}-{os.path.basename(out)}"
os.makedirs(fixture, 0o700)
for folder in ("src", "dst"):
    os.makedirs(os.path.join(fixture, folder))
os.makedirs(os.path.join(fixture, "src", "ספרים 2025"))
for i, name in enumerate(["alpha01.txt", "דוח 2026.pdf", "abc אבג 12.txt", "Документ 7.txt", "文件 3.txt", "notes07.txt", "תמונות.zip"]):
    with open(os.path.join(fixture, "src", name), "w") as f:
        f.write("x" * (i * 1234 + 5))

# The control stands for a terminal that is not known. Otherwise filecat-tui has to recognize the terminal.
asked = ["FILECAT_RTL=reorder"] if mode == "implicit" else []
time.sleep(4)  # The server of the window before has to be gone.
terminal = subprocess.Popen(["gnome-terminal", "--wait", "--hide-menubar", "--geometry=80x24+0+0", "--", "env", *asked, "HOME=" + home,
                             "python3", os.path.join(here, "relay.py"), log, mode, os.path.join(here, "tui", "filecat-tui"),
                             "--ui-language", language, "--fixture", fixture])


def wait_until_quiet(seconds=1.2, limit=40):
    end, last, since = time.time() + limit, -1, time.time()
    while time.time() < end:
        now = os.path.getsize(log) if os.path.exists(log) else -1
        if now != last:
            last, since = now, time.time()
        elif now > 2000 and time.time() - since > seconds:
            return
        time.sleep(0.1)
    raise SystemExit("filecat-tui was not quiet")


taken = []


def photograph(name):
    wait_until_quiet()
    at = time.time()
    subprocess.run(["import", "-window", "root", os.path.join(out, name + ".png")], check=True)
    taken.append({"name": name, "t": at})


photograph("start")
window = subprocess.run(["xdotool", "search", "--class", "gnome-terminal"], capture_output=True, text=True).stdout.split()[-1]
subprocess.run(["xdotool", "windowfocus", window])
for step in steps:
    if "@" in step:
        name, size = step.split("@")
        subprocess.run(["xdotool", "windowsize", "--usehints", window, *size.split("x")], check=True)
    else:
        name, keys = step.split("=", 1)
        for key in keys.split(","):
            subprocess.run(["xdotool", "key", "--clearmodifiers", key], check=True)
            time.sleep(0.25)
    photograph(name)
with open(os.path.join(out, "steps.json"), "w") as f:
    json.dump(taken, f)
subprocess.run(["pkill", "-f", "--", fixture])
terminal.wait(20)
shutil.rmtree(fixture, ignore_errors=True)
print(f"{os.path.basename(out)}: {len(taken)} pictures")
