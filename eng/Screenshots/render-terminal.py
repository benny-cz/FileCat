"""Render a captured terminal screen (capture-terminal.py's JSON cell grid) as a PNG terminal window.

    render-terminal.py SCREEN.json OUT.png --title TITLE [--font DejaVuSansMono.ttf --bold DejaVuSansMono-Bold.ttf]

Colors: GNOME Terminal's Tango palette on a dark background (the colors the capture told the program in its OSC 10 and
11 answers); bold text in one of the eight basic colors uses the bright variant, as xterm does. Box-drawing lines and
block and shade characters are drawn as shapes, so lines join from cell to cell; other characters come from the font.
"""
import argparse, json, unicodedata
from PIL import Image, ImageDraw, ImageFont

parser = argparse.ArgumentParser()
parser.add_argument('screen')
parser.add_argument('out')
parser.add_argument('--title', default='filecat-tui')
parser.add_argument('--font', default='DejaVuSansMono.ttf')
parser.add_argument('--bold', default='DejaVuSansMono-Bold.ttf')
parser.add_argument('--size', type=int, default=16)
args = parser.parse_args()

FG, BG = (0xD3, 0xD7, 0xCF), (0x1E, 0x1E, 0x1E)
BASIC = ['black', 'red', 'green', 'brown', 'blue', 'magenta', 'cyan', 'white']
TANGO = ['2E3436', 'CC0000', '4E9A06', 'C4A000', '3465A4', '75507B', '06989A', 'D3D7CF',
         '555753', 'EF2929', '8AE234', 'FCE94F', '729FCF', 'AD7FA8', '34E2E2', 'EEEEEC']


def rgb(hex6): return tuple(int(hex6[i:i + 2], 16) for i in (0, 2, 4))


def color(name, bold, default):
    if name == 'default': return default
    if name in BASIC: return rgb(TANGO[BASIC.index(name) + (8 if bold else 0)])
    if name.startswith('bright') and name[6:] in BASIC: return rgb(TANGO[8 + BASIC.index(name[6:])])
    if len(name) == 6: return rgb(name)
    raise SystemExit('unknown color ' + name)


screen = json.load(open(args.screen, encoding='utf-8'))
cols, rows = screen['cols'], screen['rows']
regular = ImageFont.truetype(args.font, args.size)
bold_font = ImageFont.truetype(args.bold, args.size)
cw = round(regular.getlength('M'))
ch = round(args.size * 1.25)
ascent, descent = regular.getmetrics()
baseline = (ch - (ascent + descent)) // 2 + ascent
PAD, TITLE, RADIUS = 14, 34, 10
width, height = cols * cw + 2 * PAD, rows * ch + 2 * PAD + TITLE

window = Image.new('RGBA', (width, height), (0, 0, 0, 0))
d = ImageDraw.Draw(window)
d.rounded_rectangle([0, 0, width - 1, height - 1], RADIUS, fill=BG + (255,), outline=(0x44, 0x44, 0x44, 255))
d.rounded_rectangle([0, 0, width - 1, TITLE + RADIUS], RADIUS, fill=(0x2C, 0x2C, 0x2C, 255))
d.rectangle([1, TITLE, width - 2, TITLE + RADIUS], fill=BG + (255,))
d.line([1, TITLE, width - 2, TITLE], fill=(0x3A, 0x3A, 0x3A, 255))
for i, dot in enumerate([(0xFF, 0x5F, 0x57), (0xFE, 0xBC, 0x2E), (0x28, 0xC8, 0x40)]):
    cx, cy = 20 + i * 20, TITLE // 2
    d.ellipse([cx - 6, cy - 6, cx + 6, cy + 6], fill=dot + (255,))
title_font = ImageFont.truetype(args.font, 13)
tw = d.textlength(args.title, font=title_font)
d.text(((width - tw) / 2, TITLE / 2), args.title, font=title_font, fill=(0xBB, 0xBB, 0xBB, 255), anchor='lm')

canvas = Image.new('RGB', (cols * cw, rows * ch), BG)
c = ImageDraw.Draw(canvas)

LINE = {'LIGHT': 1, 'HEAVY': 2, 'DOUBLE': 3}


def box_arms(char):
    """(up, down, left, right) line weights for a box-drawing character, from its Unicode name; None if not a plain line."""
    name = unicodedata.name(char, '')
    if not name.startswith('BOX DRAWINGS ') or 'DASH' in name or 'DIAGONAL' in name: return None
    words = name[len('BOX DRAWINGS '):].split()
    arms = {'UP': 0, 'DOWN': 0, 'LEFT': 0, 'RIGHT': 0}
    weight = 1
    arc = 'ARC' in words
    for w in words:
        if w in LINE: weight = LINE[w]
        elif w == 'SINGLE': weight = 1
        elif w == 'HORIZONTAL': arms['LEFT'] = arms['RIGHT'] = weight
        elif w == 'VERTICAL': arms['UP'] = arms['DOWN'] = weight
        elif w in arms: arms[w] = weight
    # "LIGHT DOWN AND RIGHT": the weight word comes first and applies to both directions after it.
    if all(v == 0 for v in arms.values()): return None
    return arms['UP'], arms['DOWN'], arms['LEFT'], arms['RIGHT'], arc


def draw_box(x, y, arms, fill):
    up, down, left, right, _ = arms
    mx, my = x + cw // 2, y + ch // 2
    def stroke(weight, horizontal, a, b):
        if not weight: return
        widths = {1: [0], 2: [-1, 0, 1], 3: [-2, 2]}[weight]
        for off in widths:
            if horizontal: c.line([a, my + off, b, my + off], fill=fill)
            else: c.line([mx + off, a, mx + off, b], fill=fill)
    stroke(left, True, x, mx)
    stroke(right, True, mx, x + cw - 1)
    stroke(up, False, y, my)
    stroke(down, False, my, y + ch - 1)


def draw_block(x, y, char, fill, back):
    o = ord(char)
    if o == 0x2588: c.rectangle([x, y, x + cw - 1, y + ch - 1], fill=fill); return True
    if o in (0x2591, 0x2592, 0x2593):
        a = {0x2591: 0.25, 0x2592: 0.5, 0x2593: 0.75}[o]
        mix = tuple(round(back[i] * (1 - a) + fill[i] * a) for i in range(3))
        c.rectangle([x, y, x + cw - 1, y + ch - 1], fill=mix); return True
    if 0x2581 <= o <= 0x2587:  # lower n/8 blocks
        h = round(ch * (o - 0x2580) / 8); c.rectangle([x, y + ch - h, x + cw - 1, y + ch - 1], fill=fill); return True
    if 0x2589 <= o <= 0x258F:  # left n/8 blocks
        w = round(cw * (0x2590 - o) / 8); c.rectangle([x, y, x + w - 1, y + ch - 1], fill=fill); return True
    if o == 0x2580: c.rectangle([x, y, x + cw - 1, y + ch // 2 - 1], fill=fill); return True
    if o == 0x2590: c.rectangle([x + cw // 2, y, x + cw - 1, y + ch - 1], fill=fill); return True
    return False


for r, row in enumerate(screen['cells']):
    for col, (text, fg_name, bg_name, bold, italics, underscore, reverse) in enumerate(row):
        x, y = col * cw, r * ch
        fg = color(fg_name, bold, FG)
        bg = color(bg_name, False, BG)
        if reverse: fg, bg = bg, fg
        if bg != BG: c.rectangle([x, y, x + cw - 1, y + ch - 1], fill=bg)
        if not text or text == ' ':
            if underscore: c.line([x, y + baseline + 2, x + cw - 1, y + baseline + 2], fill=fg)
            continue
        char = text[0]
        arms = box_arms(char)
        if arms: draw_box(x, y, arms, fg)
        elif not draw_block(x, y, char, fg, bg):
            c.text((x, y + baseline), text, font=bold_font if bold else regular, fill=fg, anchor='ls')
        if underscore: c.line([x, y + baseline + 2, x + cw - 1, y + baseline + 2], fill=fg)

window.paste(canvas, (PAD, TITLE + PAD))
window.save(args.out, optimize=True)
print(args.out, window.size)
