#!/usr/bin/env python3
"""pages.py <characters.json> <signal file>

Shows a page with two red corners, then every character alone in its cell, plain and bold. The next page follows when the signal
file has as many bytes as pages were shown.
"""
import json
import os
import sys
import time

ROWS, COLUMNS = 24, 19  # characters on a page, four cells apart
signal = sys.argv[2]
shown = 0


def page(text):
    global shown
    sys.stdout.write("\x1b[8l\x1b[?25l\x1b[2J" + text)
    sys.stdout.flush()
    shown += 1
    while not os.path.exists(signal) or os.path.getsize(signal) < shown:
        time.sleep(0.05)


if __name__ == "__main__":
    with open(sys.argv[1]) as f:
        characters = json.load(f)
    page("\x1b[38;2;255;0;0m\x1b[1;1H\u2588\x1b[24;80H\u2588\x1b[0m")
    for bold in (False, True):
        for first in range(0, len(characters), ROWS * COLUMNS):
            text = "\x1b[1m" if bold else "\x1b[0m"
            for i, character in enumerate(characters[first:first + ROWS * COLUMNS]):
                text += f"\x1b[{i // COLUMNS + 1};{i % COLUMNS * 4 + 2}H{character}"
            page(text + "\x1b[0m")
