#!/usr/bin/env python3
"""templates.py <out folder> <run folder>...: photographs every character of the runs, alone in a cell of the same terminal."""
import json
import os
import subprocess
import sys
import time

here = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, here)
from grid import grids  # noqa: E402
from pages import COLUMNS, ROWS  # noqa: E402

out, runs = sys.argv[1], sys.argv[2:]
os.makedirs(out)
characters = sorted({data for run in runs for _, cells, _ in grids(run) for row in cells for data, _, _ in row if data.strip()})
with open(out + "/characters.json", "w") as f:
    json.dump(characters, f)
signal = out + "/signal"
pages = 1 + 2 * -(-len(characters) // (ROWS * COLUMNS))
time.sleep(4)  # The server of the window before has to be gone.
terminal = subprocess.Popen(["gnome-terminal", "--wait", "--hide-menubar", "--geometry=80x24+0+0", "--", "python3", here + "/pages.py",
                             out + "/characters.json", signal])
time.sleep(3)
for i in range(pages):
    time.sleep(0.8)
    subprocess.run(["import", "-window", "root", f"{out}/page{i}.png"], check=True)
    with open(signal, "ab") as f:
        f.write(b"x")
terminal.wait(20)
print(f"templates: {len(characters)} characters")
