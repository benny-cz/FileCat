"""Contrast and color-distance math over FileCat's desktop ThemePalette values (review aid, read-only)."""
import itertools
import math
import re
import sys

# The report contains "ΔE"; without this, a redirected run on Windows fails with UnicodeEncodeError (review round 4).
if hasattr(sys.stdout, "reconfigure"):
    sys.stdout.reconfigure(encoding="utf-8")

SRC = sys.argv[1] if len(sys.argv) > 1 else r"E:\FileCat\src\FileCat.App\Services\ThemeManager.cs"
FIELDS = ["Window", "Panel", "PanelInactive", "Header", "Text", "TextMuted", "TextDim",
          "TextDirectory", "TextArchive", "TextExecutable", "TextLink",
          "TextMarked", "MarkedBackground", "FocusBackground", "FocusText", "FocusBorder", "FocusInactiveBorder",
          "ActiveAccent", "TargetAccent", "GridLine", "HeaderText",
          "KeyBarBackground", "KeyBarKey", "KeyBarLabel", "StatusBackground",
          "Warning", "Error", "Success", "Progress",
          "Card", "Border", "Backdrop",
          "FolderIcon", "FileIcon", "ArchiveIcon", "DriveIcon", "ExecIcon", "ImageIcon", "CodeIcon",
          "ChangedByte", "SearchHit"]


def parse(path):
    text = open(path, encoding="utf-8").read()
    themes = {}
    for m in re.finditer(r'public static readonly ThemePalette (\w+) = new\("(\w+)", (true|false),(.*?)\)\s*\{(.*?)\};', text, re.S):
        values = re.findall(r'"(#[0-9A-Fa-f]{6,8})"', m.group(4))
        if len(values) != len(FIELDS):
            raise SystemExit(f"{m.group(2)}: {len(values)} colors, expected {len(FIELDS)}")
        theme = dict(zip(FIELDS, values))
        theme["IsDark"] = m.group(3) == "true"
        for extra in ("TextCompressed", "TextEncrypted"):
            e = re.search(extra + r' = "(#[0-9A-Fa-f]{6,8})"', m.group(5))
            if e:
                theme[extra] = e.group(1)
        themes[m.group(2)] = theme
    return themes


def rgba(h):
    h = h.lstrip("#")
    if len(h) == 8:  # Avalonia: AARRGGBB
        return int(h[2:4], 16), int(h[4:6], 16), int(h[6:8], 16), int(h[0:2], 16) / 255
    return int(h[0:2], 16), int(h[2:4], 16), int(h[4:6], 16), 1.0


def over(fg, bg):
    r, g, b, a = rgba(fg) if isinstance(fg, str) else fg
    R, G, B, _ = rgba(bg) if isinstance(bg, str) else bg
    return (round(r * a + R * (1 - a)), round(g * a + G * (1 - a)), round(b * a + B * (1 - a)), 1.0)


def lum(c):
    def ch(v):
        v /= 255
        return v / 12.92 if v <= 0.03928 else ((v + 0.055) / 1.055) ** 2.4
    r, g, b = c[:3]
    return 0.2126 * ch(r) + 0.7152 * ch(g) + 0.0722 * ch(b)


def contrast(a, b):
    la, lb = lum(a), lum(b)
    return (max(la, lb) + 0.05) / (min(la, lb) + 0.05)


def oklab(c):
    def lin(v):
        v /= 255
        return v / 12.92 if v <= 0.04045 else ((v + 0.055) / 1.055) ** 2.4
    r, g, b = (lin(v) for v in c[:3])
    l = 0.4122214708 * r + 0.5363325363 * g + 0.0514459929 * b
    m = 0.2119034982 * r + 0.6806995451 * g + 0.1073969566 * b
    s = 0.0883024619 * r + 0.2817188376 * g + 0.6299787005 * b
    l, m, s = (math.copysign(abs(v) ** (1 / 3), v) for v in (l, m, s))
    return (0.2104542553 * l + 0.7936177850 * m - 0.0040720468 * s,
            1.9779984951 * l - 2.4285922050 * m + 0.4505937099 * s,
            0.0259040371 * l + 0.7827717662 * m - 0.8086757660 * s)


def de_ok(a, b):
    A, B = oklab(a), oklab(b)
    return math.dist(A, B)


def hexs(c):
    return "#%02X%02X%02X" % c[:3]


themes = parse(SRC)
order = ["Classic", "ClassicDark", "HighContrast", "Cyberpunk", "Psychedelic", "Steampunk", "DosCommander", "Terminal"]

print("## Proposed terminal roles: contrast per theme (flattened over Window)\n")
pairs = [
    ("body text", "Text", "Panel"),
    ("secondary text", "TextMuted", "Panel"),
    ("path and header", "HeaderText", "Panel"),
    ("cursor bar", "FocusText", "FocusBackground"),
    ("marked name", "TextMarked", "Panel"),
    ("marked row", "TextMarked", "MarkedBackground"),
    ("key chip key", "KeyBarKey", "KeyBarBackground"),
    ("key chip label", "KeyBarLabel", "KeyBarBackground"),
    ("status text", "Text", "StatusBackground"),
    ("warning", "Warning", "Panel"),
    ("error", "Error", "Panel"),
    ("success", "Success", "Panel"),
    ("folder name", "TextDirectory", "Panel"),
    ("archive name", "TextArchive", "Panel"),
    ("program name", "TextExecutable", "Panel"),
    ("link name", "TextLink", "Panel"),
]
header = "| Role (fg / bg) | " + " | ".join(order) + " |"
print(header)
print("|" + "---|" * (len(order) + 1))
for label, fg, bg in pairs:
    row = []
    for name in order:
        t = themes[name]
        base = over(t["Panel"], t["Window"])
        bgc = over(t[bg], base) if bg != "Panel" else base
        fgc = over(t[fg], bgc)
        v = contrast(fgc, bgc)
        row.append(("**%.1f**" % v) if v < 4.5 else "%.1f" % v)
    print(f"| {label} (`{fg}` / `{bg}`) | " + " | ".join(row) + " |")

print("\n## Distinctness (state must differ from body): contrast of backgrounds against Panel, and OKLab distance of marked vs body text\n")
print("| Check | " + " | ".join(order) + " |")
print("|" + "---|" * (len(order) + 1))
for label, a, b, kind in [("cursor bar bg vs Panel", "FocusBackground", "Panel", "c"),
                          ("header bg vs Panel", "Header", "Panel", "c"),
                          ("marked bg vs Panel", "MarkedBackground", "Panel", "c"),
                          ("marked vs body text (ΔE OKLab)", "TextMarked", "Text", "e"),
                          ("folder vs body text (ΔE OKLab)", "TextDirectory", "Text", "e")]:
    row = []
    for name in order:
        t = themes[name]
        base = over(t["Panel"], t["Window"])
        A = over(t[a], base) if a != "Panel" else base
        B = over(t[b], base) if b != "Panel" else base
        v = contrast(A, B) if kind == "c" else de_ok(A, B)
        row.append("%.2f" % v)
    print(f"| {label} | " + " | ".join(row) + " |")

print("\n## Title text on ActiveAccent: FocusText / HeaderText / best of black-white\n")
for name in order:
    t = themes[name]
    base = over(t["Panel"], t["Window"])
    acc = over(t["ActiveAccent"], base)
    ft = contrast(over(t["FocusText"], acc), acc)
    ht = contrast(over(t["HeaderText"], acc), acc)
    bw = max(contrast((0, 0, 0, 1), acc), contrast((255, 255, 255, 1), acc))
    print(f"- {name}: FocusText {ft:.2f}, HeaderText {ht:.2f}, black/white {bw:.2f}")

print("\n## Chart category fills (72% panel + 28% hue) per theme: min pairwise contrast and min OKLab ΔE\n")
hues = {"text": "#007D9C", "code": "#3973CF", "image": "#9361B8", "audio": "#218B77", "video": "#6265B2",
        "archive": "#A17A16", "executable": "#788330", "document": "#626F9B", "other": "#888B90"}
for name in order:
    t = themes[name]
    panel = over(t["Panel"], t["Window"])
    fills = {k: tuple(round(panel[i] * .72 + rgba(h)[i] * .28) for i in range(3)) + (1.0,) for k, h in hues.items()}
    pc = min(contrast(fills[a], fills[b]) for a, b in itertools.combinations(fills, 2))
    pe = min((de_ok(fills[a], fills[b]), a, b) for a, b in itertools.combinations(fills, 2))
    vs_panel = [contrast(f, panel) for f in fills.values()]
    print(f"- {name}: panel {hexs(panel)}; fills " + ", ".join(f"{k} {hexs(v)}" for k, v in fills.items()) +
          f"; min pairwise contrast {pc:.2f}; min ΔE {pe[0]:.3f} ({pe[1]}/{pe[2]}); vs panel {min(vs_panel):.2f}-{max(vs_panel):.2f}")
raw = {k: rgba(h) for k, h in hues.items()}
pe = min((de_ok(raw[a], raw[b]), a, b) for a, b in itertools.combinations(raw, 2))
pl = min((contrast(raw[a], raw[b]), a, b) for a, b in itertools.combinations(raw, 2))
print(f"\nBase hues alone: min OKLab ΔE {pe[0]:.3f} ({pe[1]}/{pe[2]}); min luminance contrast {pl[0]:.2f} ({pl[1]}/{pl[2]})")

print("\n## More roles: OnColor text on accent-like backgrounds, and non-text contrast against the page\n")
print("| Check | " + " | ".join(order) + " |")
print("|" + "---|" * (len(order) + 1))
def oncolor(bg):
    return max(contrast((0, 0, 0, 1), bg), contrast((255, 255, 255, 1), bg))
for label, token, kind in [("title on ActiveAccent (black/white)", "ActiveAccent", "on"),
                           ("title on TargetAccent (black/white)", "TargetAccent", "on"),
                           ("search hit bg (black/white text)", "SearchHit", "on"),
                           ("changed byte bg (black/white text)", "ChangedByte", "on"),
                           ("error chip: black/white on Error", "Error", "on"),
                           ("Progress vs page (non-text, >= 3)", "Progress", "page"),
                           ("GridLine vs page (non-text)", "GridLine", "page"),
                           ("FocusBorder vs page (non-text)", "FocusBorder", "page")]:
    row = []
    for name in order:
        t = themes[name]
        base = over(t["Panel"], t["Window"])
        c = over(t[token], base)
        v = oncolor(c) if kind == "on" else contrast(c, base)
        row.append(("**%.2f**" % v) if (kind == "on" and v < 4.5) or (kind == "page" and v < 3) else "%.2f" % v)
    print(f"| {label} | " + " | ".join(row) + " |")

# --------------------------------------------------------------------------------------------------------------------
# Revision 6 (review rounds 4 and 5): how the section 3.3 candidates resolve, chroma nudges, prominence, the 16-color
# reference palettes and 256-color pages.
GATE_TEXT, GATE_NONTEXT, GATE_ROW, GATE_STATE, GATE_TYPE, APART_RATIO = 4.5, 3.0, 1.365, 0.105, 0.084, 1.5
FLAT_CHROME = {"Terminal"}  # ThemePalette.UseFlatChrome: the desktop's file cursor is ActiveAccent with Window text


def apart(a, b):
    """Secondary text, and path and location, against body text: OKLab distance 0.105, or 1.5:1 between the two."""
    return de_ok(a, b) >= GATE_STATE or contrast(a, b) >= APART_RATIO


def from_oklab(L, a, b):
    l_, m_, s_ = L + 0.3963377774 * a + 0.2158037573 * b, L - 0.1055613458 * a - 0.0638541728 * b, L - 0.0894841775 * a - 1.2914855480 * b
    l, m, s = l_ ** 3, m_ ** 3, s_ ** 3
    lin = (4.0767416621 * l - 3.3077115913 * m + 0.2309699292 * s,
           -1.2684380046 * l + 2.6097574011 * m - 0.3413193965 * s,
           -0.0041960863 * l - 0.7034186147 * m + 1.7076147010 * s)
    if any(v < -1e-9 or v > 1 + 1e-9 for v in lin):
        return None  # outside the sRGB gamut

    def enc(v):
        v = min(max(v, 0.0), 1.0)
        return 12.92 * v if v <= 0.0031308 else 1.055 * v ** (1 / 2.4) - 0.055
    return tuple(round(enc(v) * 255) for v in lin) + (1.0,)


def nudge(color, body, page, gate):
    """Raise OKLCh chroma at constant lightness and hue until the color is `gate` away from body text and still passes the
    text gate on the page. Returns (color, nudged) or (None, False) for achromatic colors or when the gamut ends first."""
    if de_ok(color, body) >= gate:
        return color, False
    L, a, b = oklab(color)
    chroma = math.hypot(a, b)
    if chroma < 0.02:
        return None, False  # no hue to keep
    hue = math.atan2(b, a)
    c = chroma
    while c < 0.4:
        c += 0.002
        candidate = from_oklab(L, c * math.cos(hue), c * math.sin(hue))
        if candidate is None:
            return None, False
        if de_ok(candidate, body) >= gate and contrast(candidate, page) >= GATE_TEXT:
            return candidate, True
    return None, False


def oncolor_text(bg):
    """ThemeManager.OnColor: white where it reaches 4.5:1 (as Windows puts it on accents), otherwise the better of the two."""
    black, white = (0, 0, 0, 1), (255, 255, 255, 1)
    return white if contrast(white, bg) >= 4.5 or contrast(white, bg) >= contrast(black, bg) else black


print("\n## Resolution of the section 3.3 candidates (applied gates; revision 6 rules)\n")
print("| Role | " + " | ".join(order) + " |")
print("|" + "---|" * (len(order) + 1))
rows = {}


def put(label, value):
    rows.setdefault(label, []).append(value)


for name in order:
    t = themes[name]
    base = over(t["Panel"], t["Window"])

    def get(key):
        return over(t[key], base)

    body = get("Text")
    # Cursor bar: the desktop's list focus when its fill reaches 3:1, else FocusBorder (the desktop's focus outline color).
    if name in FLAT_CHROME:
        first, first_text, first_name = get("ActiveAccent"), get("Window"), "ActiveAccent + Window"
    else:
        first, first_text, first_name = get("FocusBackground"), get("FocusText"), "FocusBackground + FocusText"
    if contrast(first, base) >= GATE_NONTEXT and contrast(first_text, first) >= GATE_TEXT:
        cursor, cursor_text, cursor_name = first, first_text, first_name
    else:
        cursor = get("FocusBorder")
        cursor_text = oncolor_text(cursor)
        cursor_name = "FocusBorder + OnColor"
    put("cursor bar", f"{cursor_name} ({contrast(cursor, base):.2f}; text {contrast(cursor_text, cursor):.1f})")
    put("TextMarked on the cursor bar", f"{contrast(over(t['TextMarked'], cursor), cursor):.2f}")
    # Titles: text-only labels and rules.
    active = get("ActiveAccent")
    put("active title label", f"ActiveAccent ({contrast(active, base):.2f})" if contrast(active, base) >= GATE_TEXT else "Text, bold")
    # Roles drawn only in the target panel are measured on its own page, PanelInactive.
    inactive = over(t["PanelInactive"], t["Window"])
    target = over(t["TargetAccent"], inactive)
    label = "TargetAccent" if contrast(target, inactive) >= GATE_TEXT else "Text"
    rule = "TargetAccent" if contrast(target, inactive) >= GATE_NONTEXT else "Text"
    put("target title label / rule (on PanelInactive)", f"{label} / {rule} ({contrast(target, inactive):.2f})")
    marker = over(t["FocusInactiveBorder"], inactive)
    put("inactive cursor marker (on PanelInactive)",
        f"FocusInactiveBorder ({contrast(marker, inactive):.2f})" if contrast(marker, inactive) >= GATE_NONTEXT else f"TextMuted ({contrast(marker, inactive):.2f})")
    # Secondary, path.
    secondary = next((k for k in ["TextMuted", "TextDim"] if contrast(get(k), base) >= GATE_TEXT and apart(get(k), body)), "Text")
    put("secondary", secondary)
    header = get("HeaderText")
    put("path and location", "HeaderText" if contrast(header, base) >= GATE_TEXT and apart(header, body) else "Text (no attribute)")
    # Marks: each candidate is nudged before the next is tried.
    mark = None
    marked_bg = get("MarkedBackground")
    marked_text = over(t["TextMarked"], marked_bg)
    if (contrast(marked_bg, base) >= GATE_ROW and de_ok(marked_bg, cursor) >= GATE_STATE
            and contrast(marked_text, marked_bg) >= GATE_TEXT):
        mark = ("TextMarked on MarkedBackground", marked_text)
    for key in ([] if mark else ["TextMarked", "Warning", "Progress"]):
        color = get(key)
        if contrast(color, base) < GATE_TEXT:
            continue
        nudged, moved = nudge(color, body, base, GATE_STATE)
        if nudged is not None:
            mark = (key + (" nudged " + hexs(nudged) if moved else ""), nudged)
            break
    put("marked", mark[0] if mark else "Text, bold, `*`")
    mark_color = mark[1] if mark else body
    # Warnings and errors (state gate, nudged).
    warn, warn_moved = nudge(get("Warning"), body, base, GATE_STATE) if contrast(get("Warning"), base) >= GATE_TEXT else (None, False)
    put("warning", ("Warning" + (" nudged " + hexs(warn) if warn_moved else "")) if warn is not None else "Text, bold")
    err, err_moved = nudge(get("Error"), body, base, GATE_STATE) if contrast(get("Error"), base) >= GATE_TEXT else (None, False)
    error_text = err is not None and de_ok(err, mark_color) >= GATE_STATE and (warn is None or de_ok(err, warn) >= GATE_STATE)
    put("error", ("text" + (" (nudged " + hexs(err) + ")" if err_moved else "")) if error_text else "chip")
    succ, succ_moved = nudge(get("Success"), body, base, GATE_STATE) if contrast(get("Success"), base) >= GATE_TEXT else (None, False)
    put("success", ("Success" + (" nudged " + hexs(succ) if succ_moved else "")) if succ is not None else "Text")
    # File types (file-type gate, nudged).
    # State before decoration: a file-type color within the state distance of the resolved warning or error color yields.
    state_colors = [c for c in (warn, err if error_text else None) if c is not None]
    for keys, label_ in [(("TextDirectory", "FolderIcon"), "folders"), (("TextLink",), "links"), (("TextArchive",), "archives"),
                         (("TextExecutable",), "programs"), (("TextCompressed",), "compressed"), (("TextEncrypted",), "encrypted")]:
        result = "marker only"
        for key in keys:  # folders: TextDirectory, then the desktop's FolderIcon color
            color = get(key)
            if contrast(color, base) < GATE_TEXT:
                continue
            nudged, moved = nudge(color, body, base, GATE_TYPE)
            if nudged is None:
                continue
            if any(de_ok(nudged, s) < GATE_STATE for s in state_colors):
                result = f"marker only ({key} yields to the warning color)"
                continue
            result = key if not moved else f"{key} nudged {hexs(nudged)}"
            break
        put(label_, result)
    # Prominence: other full-width row fills against the cursor bar's contrast with the page.
    status = get("StatusBackground")
    put("status or prompt row vs page", f"{contrast(status, base):.2f}")
    marked_row = contrast(marked_bg, base) >= GATE_ROW and de_ok(marked_bg, cursor) >= GATE_STATE
    put("marked row background", f"{'yes' if marked_row else 'no'} ({contrast(marked_bg, base):.2f})")
    # Warning and error rows under the cursor.
    for key, resolved in (("Warning", warn), ("Error", err)):
        bar = resolved if resolved is not None else get(key)
        ok = contrast(bar, base) >= GATE_NONTEXT and de_ok(bar, cursor) >= GATE_STATE and contrast(oncolor_text(bar), bar) >= GATE_TEXT
        put(f"cursor on a {key.lower()} row", f"{key} bar" + (" (nudged)" if resolved is not None and resolved != get(key) else "")
            if ok else "cursor bar, bold, state tag")
    # Search hits and changed bytes against the cursor bar and each other.
    hit, changed = get("SearchHit"), get("ChangedByte")
    put("search hit vs cursor / changed byte (ΔE)", f"{de_ok(hit, cursor):.3f} / {de_ok(hit, changed):.3f}")
    put("changed byte vs cursor (ΔE)", f"{de_ok(changed, cursor):.3f}")
    put("search hit bg vs page", f"{contrast(hit, base):.2f}" + ("" if contrast(hit, base) >= GATE_ROW else " (reverse)"))
    put("changed byte bg vs page", f"{contrast(changed, base):.2f}" + ("" if contrast(changed, base) >= GATE_ROW else " (bold, `*`)"))
    if de_ok(hit, cursor) < GATE_STATE:
        put("hex search hit", "reverse" if de_ok(body, cursor) >= GATE_STATE else f"bold and underline (reverse is {de_ok(body, cursor):.4f} from the cursor)")
    else:
        put("hex search hit", "SearchHit")
    grid = get("GridLine")
    put("separator", "GridLine" if contrast(grid, base) >= GATE_NONTEXT else secondary)  # else the resolved secondary color
    if name in FLAT_CHROME:
        put("flat-chrome key chip (Window on KeyBarKey)", f"{contrast(get('Window'), get('KeyBarKey')):.2f}")
    else:
        put("flat-chrome key chip (Window on KeyBarKey)", "-")
for label, values in rows.items():
    print(f"| {label} | " + " | ".join(values) + " |")
print("\nNudged colors keep their OKLCh lightness and hue; 'marker only' and 'Text, bold' are the attribute fallbacks.")

# Reference terminal palettes for the 16-color tables: background, default foreground, ANSI indices 1-6 and 9-12.
REFERENCE = {
    "dark": {
        "Campbell": ("#0C0C0C", "#CCCCCC", {1: "#C50F1F", 2: "#13A10E", 3: "#C19C00", 4: "#0037DA", 5: "#881798", 6: "#3A96DD",
                                            9: "#E74856", 10: "#16C60C", 11: "#F9F1A5", 12: "#3B78FF"}),
        "legacy conhost": ("#000000", "#C0C0C0", {1: "#800000", 2: "#008000", 3: "#808000", 4: "#000080", 5: "#800080", 6: "#008080",
                                                  9: "#FF0000", 10: "#00FF00", 11: "#FFFF00", 12: "#0000FF"}),
        "Solarized Dark": ("#002B36", "#839496", {1: "#DC322F", 2: "#859900", 3: "#B58900", 4: "#268BD2", 5: "#D33682", 6: "#2AA198",
                                                  9: "#CB4B16", 10: "#586E75", 11: "#657B83", 12: "#839496"}),
        "Nord": ("#2E3440", "#D8DEE9", {1: "#BF616A", 2: "#A3BE8C", 3: "#EBCB8B", 4: "#81A1C1", 5: "#B48EAD", 6: "#88C0D0",
                                        9: "#BF616A", 10: "#A3BE8C", 11: "#EBCB8B", 12: "#81A1C1"}),
        "xterm reverse video": ("#000000", "#FFFFFF", {1: "#CD0000", 2: "#00CD00", 3: "#CDCD00", 4: "#0000EE", 5: "#CD00CD", 6: "#00CDCD",
                                                       9: "#FF0000", 10: "#00FF00", 11: "#FFFF00", 12: "#5C5CFF"}),
    },
    "light": {
        "xterm default": ("#FFFFFF", "#000000", {1: "#CD0000", 2: "#00CD00", 3: "#CDCD00", 4: "#0000EE", 5: "#CD00CD", 6: "#00CDCD",
                                                 9: "#FF0000", 10: "#00FF00", 11: "#FFFF00", 12: "#5C5CFF"}),
        "Solarized Light": ("#FDF6E3", "#657B83", {1: "#DC322F", 2: "#859900", 3: "#B58900", 4: "#268BD2", 5: "#D33682", 6: "#2AA198",
                                                   9: "#CB4B16", 10: "#586E75", 11: "#657B83", 12: "#839496"}),
    },
}
NAMES = {1: "red", 2: "green", 3: "yellow", 4: "blue", 5: "magenta", 6: "cyan", 9: "bright red", 10: "bright green", 11: "bright yellow", 12: "bright blue"}
print("\n## 16-color candidates on the reference palettes: contrast with the background / ΔE from the default foreground\n")
print("Criterion (section 3.5): at least 3:1 and at least ΔE 0.105; **bold** fails. Indices 9-12 are what xterm, Windows "
      "Terminal and conhost draw for bold text in colors 1-4.\n")
print("| Palette (class) | default fg | " + " | ".join(f"{NAMES[i]} ({i})" for i in (1, 2, 3, 4, 5, 6, 9, 10, 11, 12)) + " |")
print("|---|---|" + "---|" * 10)
verdict = {}
for cls, palettes in REFERENCE.items():
    for pname, (bg, fg, idx) in palettes.items():
        b, f = rgba(bg), rgba(fg)
        cells = []
        for i in (1, 2, 3, 4, 5, 6, 9, 10, 11, 12):
            c = rgba(idx[i])
            ok = contrast(c, b) >= 3 and de_ok(c, f) >= GATE_STATE
            verdict.setdefault((cls, i), []).append(ok)
            text = f"{contrast(c, b):.2f} / {de_ok(c, f):.3f}"
            cells.append(text if ok else f"**{text}**")
        print(f"| {pname} ({cls}) | {contrast(f, b):.2f} | " + " | ".join(cells) + " |")
print()
for cls in ("dark", "light"):
    passing = [NAMES[i] for i in (1, 2, 3, 4, 5, 6, 9, 10, 11, 12) if all(verdict[(cls, i)])]
    print(f"- {cls} class: passes on every palette: {', '.join(passing) or 'none'}")
print(f"- Nord bright black (#4C566A) on its background: {contrast(rgba('#4C566A'), rgba('#2E3440')):.2f}:1")
print(f"- Windows Terminal Tango Light bright blue (#729FCF) on white: {contrast(rgba('#729FCF'), rgba('#FFFFFF')):.2f}:1")

# 256 colors: the nearest index 16-255 (OKLab) for each theme's page.
CUBE = [0, 95, 135, 175, 215, 255]
XTERM = {16 + 36 * r + 6 * g + b: (CUBE[r], CUBE[g], CUBE[b], 1.0) for r in range(6) for g in range(6) for b in range(6)}
XTERM.update({232 + i: (8 + 10 * i,) * 3 + (1.0,) for i in range(24)})
print("\n## 256 colors: each theme's page quantized to the nearest index 16-255 (OKLab)\n")
for name in order:
    t = themes[name]
    page = over(t["Panel"], t["Window"])
    index, color = min(XTERM.items(), key=lambda kv: de_ok(page, kv[1]))
    print(f"- {name}: {hexs(page)} -> {index} {hexs(color)} (ΔE {de_ok(page, color):.3f})")

# Both panel pages (review round 13): a role resolves once per theme, and a candidate must pass on Panel and on
# PanelInactive. This lists every main role whose outcome differs between the two pages.
print("\n## Both panel pages: roles whose outcome differs between Panel and PanelInactive\n")


def page_roles(t, page):
    def get(k):
        return over(t[k], page)
    body = get("Text")
    out = {"secondary": next((k for k in ["TextMuted", "TextDim"] if contrast(get(k), page) >= GATE_TEXT and apart(get(k), body)), "Text")}
    header = get("HeaderText")
    out["path"] = "HeaderText" if contrast(header, page) >= GATE_TEXT and apart(header, body) else "Text (no attribute)"
    out["marked row background"] = "passes" if contrast(get("MarkedBackground"), page) >= GATE_ROW else "fails"
    for k in ["TextMarked", "Warning", "Error", "Success", "TextDirectory", "TextLink", "TextArchive", "TextExecutable",
              "TextCompressed", "TextEncrypted"]:
        c = get(k)
        if contrast(c, page) < GATE_TEXT:
            out[k] = "fails the text gate"
            continue
        gate = GATE_TYPE if k not in ("TextMarked", "Warning", "Error", "Success") else GATE_STATE
        n, moved = nudge(c, body, page, gate)
        out[k] = "no color" if n is None else (hexs(n) if moved else "as is")
    return out


for name in order:
    t = themes[name]
    a = page_roles(t, over(t["Panel"], t["Window"]))
    b = page_roles(t, over(t["PanelInactive"], t["Window"]))
    diffs = [f"{k}: {a[k]} on Panel, {b[k]} on PanelInactive" for k in a if a[k] != b[k]]
    print(f"- {name}: " + ("; ".join(diffs) if diffs else "the same on both pages"))
print("\nRequiring a candidate to pass on both pages keeps the Panel outcome wherever the pages differ above.")

# Status and prompt rows (review round 18): roles drawn there must also pass the text gate on StatusBackground. A role
# that passes on the panel pages but not there takes its fallback on those rows only.
print("\n## Status and prompt rows: resolved roles below the text gate on StatusBackground\n")
for name in order:
    t = themes[name]
    page = over(t["Panel"], t["Window"])
    status = over(t["StatusBackground"], t["Window"])
    body = over(t["Text"], page)
    fails = []
    for k in ["TextMarked", "Warning", "Error", "Success", "ActiveAccent"]:
        c = over(t[k], page)
        if contrast(c, page) < GATE_TEXT:
            continue  # already a fallback on the panel pages
        resolved = c
        if k != "ActiveAccent":
            n, moved = nudge(c, body, page, GATE_STATE)
            if n is None:
                continue  # already a fallback on the panel pages
            resolved = n
        v = contrast(over(t[k], status) if resolved == c else resolved, status)
        if v < GATE_TEXT:
            fails.append(f"{k} {hexs(resolved)} at {v:.2f}:1 on {hexs(status)}")
    print(f"- {name}: " + ("; ".join(fails) if fails else "every role passes"))

# Dark-table errors in bright red (review round 20): bright red passes the 16-color criterion on every dark palette, and
# it must stay apart from yellow, which marks and warnings use there (the pairwise gate of section 3.3, 0.105).
print("\n## Dark table: bright red errors against the page and against yellow marks and warnings\n")
for name, (bg, fg, idx) in REFERENCE["dark"].items():
    red9, yellow3 = rgba(idx[9]), rgba(idx[3])
    print(f"- {name}: bright red {idx[9]} at {contrast(red9, rgba(bg)):.2f}:1, ΔE {de_ok(red9, yellow3):.3f} from yellow {idx[3]}")
