"""The cells that a program wrote, by the log of relay.py. pyte puts nothing in another order."""
import base64
import json

import pyte


def grids(folder):
    """The name of each picture, its cells (character, bold, underlined) and the place of a visible cursor."""
    with open(folder + "/steps.json") as f:
        steps = json.load(f)
    with open(folder + "/written.log") as f:
        entries = [json.loads(line) for line in f]
    screen = pyte.Screen(80, 24)
    stream = pyte.ByteStream(screen)
    at, result = 0, []
    for step in steps:
        while at < len(entries) and entries[at]["t"] <= step["t"]:
            entry = entries[at]
            at += 1
            if "size" in entry:
                screen.resize(*entry["size"])
            elif "out" in entry:
                stream.feed(base64.b64decode(entry["out"]))
        cells = [[(cell.data, cell.bold, cell.underscore) for cell in (screen.buffer[y][x] for x in range(screen.columns))]
                 for y in range(screen.lines)]
        result.append((step["name"], cells, None if screen.cursor.hidden else (screen.cursor.y, screen.cursor.x)))
    return result
