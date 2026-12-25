#!/usr/bin/env python3
"""judge.py <templates folder> <run folder>...: which character stands in each cell of each picture, and is it the written one?"""
import json
import os
import sys
import unicodedata

import numpy as np
from PIL import Image

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from grid import grids  # noqa: E402
from pages import COLUMNS, ROWS  # noqa: E402

SAME = 0.02  # how far a cell may be from the photograph of its character
CLEARER = 0.005  # how much nearer another character has to be

templates = sys.argv[1]
with open(templates + "/characters.json") as f:
    characters = json.load(f)


def load(path):
    return np.asarray(Image.open(path).convert("RGB")).astype(float)


# The size of a cell and where the text begins, from the two red corners.
corners = load(templates + "/page0.png")
red = (corners[:, :, 0] > 200) & (corners[:, :, 1] < 60) & (corners[:, :, 2] < 60)
ys, xs = np.nonzero(red)
left, top = xs.min(), ys.min()
width = next(i for i in range(1, 60) if not red[top, left + i])
height = next(i for i in range(1, 60) if not red[top + i, left])
assert (xs.max() + 1 - left, ys.max() + 1 - top) == (80 * width, 24 * height), "the two corners are not 80 x 24 cells apart"
print(f"cell: {width}x{height}")


def ink(picture, row, column, cells=1):
    """How much each point of a cell differs from the color of its background, from 0 to 1; None outside the picture."""
    box = picture[top + row * height:top + (row + 1) * height, left + column * width:left + (column + cells) * width]
    if box.shape[0] < height or box.shape[1] < cells * width:
        return None
    colors, counts = np.unique(box.reshape(-1, 3), axis=0, return_counts=True)
    away = np.sqrt(((box - colors[counts.argmax()]) ** 2).sum(axis=2))
    return away / away.max() if away.max() > 25 else np.zeros_like(away)


def cells_of(character):
    return 2 if unicodedata.east_asian_width(character[0]) in "WF" else 1


def without_line(shape):
    """A cell without its lowest fifth, where an underline stands."""
    shape = shape.copy()
    shape[int(height * 0.8):] = 0
    return shape


known, per_page = {}, ROWS * COLUMNS
for bold in (False, True):
    for first in range(0, len(characters), per_page):
        picture = load(f"{templates}/page{1 + first // per_page + -(-len(characters) // per_page) * bold}.png")
        for i, character in enumerate(characters[first:first + per_page]):
            known[(character, bold)] = ink(picture, i // COLUMNS, i % COLUMNS * 4 + 1, cells_of(character))


def faults_of(picture, cells, cursor):
    """The cells that do not show what was written there."""
    for y, row in enumerate(cells):
        for x, (data, bold, underlined) in enumerate(row):
            if data == "" or (y, x) == cursor:
                continue  # the second half of a wide character; the cursor covers its cell
            there = ink(picture, y, x, cells_of(data) if data.strip() else 1)
            if there is None:
                yield y, x, data, "outside the picture"
                continue
            if underlined:
                there = without_line(there)
            if not data.strip():
                # A letter may reach over the edge of its cell into an empty one. A letter in it is a fault.
                if not underlined and (there > 0.3).any(axis=0).sum() > width * 0.45:
                    yield y, x, " ", "something"
                continue

            def distance(character, strong):
                shape = known[(character, strong)]
                if shape.shape != there.shape:
                    return 9
                return np.abs(there - (without_line(shape) if underlined else shape)).mean()

            own = min(distance(data, bold), distance(data, not bold))
            if own < SAME:
                continue
            best, other = min((distance(character, strong), character) for character, strong in known)
            if other != data and best < own - CLEARER:
                yield y, x, data, f"{other} {best:.3f} against {own:.3f}"


total = wrong = 0
for run in sys.argv[2:]:
    for name, cells, cursor in grids(run):
        faults = list(faults_of(load(f"{run}/{name}.png"), cells, cursor))
        written = sum(bool(data.strip()) for row in cells for data, _, _ in row)
        total += sum(data != "" for row in cells for data, _, _ in row)
        wrong += len(faults)
        print(f"{os.path.basename(run)}/{name}: {len(cells[0])}x{len(cells)}, {written} characters, {len(faults)} cells show another one",
              *faults[:6], sep="\n    " if faults else "")
print("cells:", total, "wrong:", wrong)
