"""A Markdown renderer for the subset that FileCat's website documents use.

Blocks: ATX and setext headings (with GitHub-style ids), paragraphs, fenced and indented code blocks, bullet and
numbered lists with nesting, GitHub tables, block quotes and thematic breaks. Inline: emphasis, code spans, links,
images, autolinks, backslash escapes, entity references and hard line breaks. HTML comments are dropped; any other
HTML is shown as text. All text is escaped. A paragraph that is only ``{{name}}`` is replaced by the caller's HTML for
that directive.

Standard library only; the website builder and its tests import it.
"""
from __future__ import annotations

from dataclasses import dataclass, field
import html
from html.parser import HTMLParser
import re
import unicodedata
from urllib.parse import urlsplit

__all__ = ["Document", "MarkdownError", "find_leaks", "render", "slugify"]


class MarkdownError(ValueError):
    """The text cannot be rendered safely (an unterminated comment, an unknown directive, a refused image)."""


@dataclass
class Document:
    html: str
    title: str | None
    ids: list[str] = field(default_factory=list)
    directives_used: set[str] = field(default_factory=set)


_ASCII_PUNCT = frozenset("!\"#$%&'()*+,-./:;<=>?@[\\]^_`{|}~")
_RE_ATX = re.compile(r"^ {0,3}(#{1,6})(?:[ \t]+(.*?))?(?:[ \t]+#+)?[ \t]*$")
_RE_HR = re.compile(r"^ {0,3}(?:(?:\*[ \t]*){3,}|(?:-[ \t]*){3,}|(?:_[ \t]*){3,})$")
_RE_FENCE = re.compile(r"^( {0,3})(`{3,}|~{3,})(.*)$")
_RE_FENCE_CLOSE = re.compile(r"^ {0,3}(`{3,}|~{3,})[ \t]*$")
_RE_BULLET = re.compile(r"^( {0,3})([-+*])( +|$)")
_RE_ORDERED = re.compile(r"^( {0,3})([0-9]{1,9})([.)])( +|$)")
_RE_QUOTE = re.compile(r"^ {0,3}>")
_RE_SETEXT = re.compile(r"^ {0,3}(=+|-+)[ \t]*$")
_RE_COMMENT_START = re.compile(r"^ {0,3}<!--")
_RE_DELIM_CELL = re.compile(r"^:?-+:?$")
_RE_DIRECTIVE = re.compile(r"\{\{([a-z][a-z0-9-]*)\}\}")
_RE_ENTITY = re.compile(r"&(?:#[0-9]{1,7}|#[xX][0-9a-fA-F]{1,6}|[A-Za-z][A-Za-z0-9]{1,31});")
_RE_AUTOLINK = re.compile(r"<([A-Za-z][A-Za-z0-9+.\-]{1,31}:[^<>\x00-\x20]*)>")
_RE_EMAIL_AUTOLINK = re.compile(
    r"<([A-Za-z0-9.!#$%&'*+/=?^_`{|}~\-]+@[A-Za-z0-9](?:[A-Za-z0-9\-]{0,61}[A-Za-z0-9])?"
    r"(?:\.[A-Za-z0-9](?:[A-Za-z0-9\-]{0,61}[A-Za-z0-9])?)*)>")


def _text(s: str) -> str:
    return s.replace("&", "&amp;").replace("<", "&lt;").replace(">", "&gt;")


def _attr(s: str) -> str:
    return html.escape(s, quote=True)


def slugify(text: str) -> str:
    """GitHub's heading id: lower case, punctuation removed, spaces to hyphens."""
    s = text.strip().lower()
    s = "".join(ch for ch in s if ch in " -_" or unicodedata.category(ch)[0] in "LNM")
    return s.replace(" ", "-")


# ---------------------------------------------------------------------------------------------------------- blocks


def _expand_leading_tabs(line: str) -> str:
    lead = line[: len(line) - len(line.lstrip(" \t"))]
    if "\t" not in lead:
        return line
    col = 0
    for ch in lead:
        col = col + 1 if ch == " " else col + 4 - col % 4
    return " " * col + line[len(lead):]


def _indent(line: str) -> int:
    return len(line) - len(line.lstrip(" "))


def _blank(line: str) -> bool:
    return not line.strip()


def _strip_indent(line: str, k: int) -> str:
    n = min(k, _indent(line))
    return line[n:]


def _fence_open(line: str):
    m = _RE_FENCE.match(line)
    if not m:
        return None
    if m.group(2)[0] == "`" and "`" in m.group(3):
        return None
    return m


def _list_marker(line: str):
    m = _RE_BULLET.match(line)
    ordered = False
    if m:
        lead, marker, spaces = m.group(1), m.group(2), m.group(3)
        char, number = marker, None
    else:
        m = _RE_ORDERED.match(line)
        if not m:
            return None
        ordered = True
        lead, digits, delim, spaces = m.group(1), m.group(2), m.group(3), m.group(4)
        marker, char, number = digits + delim, delim, int(digits)
    end = len(lead) + len(marker)
    rest = line[end:]
    if not rest.strip():
        width, first = end + 1, ""
    elif len(spaces) > 4:
        width, first = end + 1, line[end + 1:]
    else:
        width, first = end + len(spaces), line[end + len(spaces):]
    return {"ordered": ordered, "char": char, "number": number, "width": width, "first": first,
            "empty": not rest.strip()}


def _is_delim_row(line: str) -> bool:
    if "|" not in line:
        return False
    cells = _split_row(line)
    return bool(cells) and all(_RE_DELIM_CELL.match(c) for c in cells)


def _split_row(line: str) -> list[str]:
    s = line.strip()
    if s.startswith("|"):
        s = s[1:]
    if s.endswith("|") and not s.endswith("\\|"):
        s = s[:-1]
    cells, cur, k = [], [], 0
    while k < len(s):
        ch = s[k]
        if ch == "\\" and k + 1 < len(s) and s[k + 1] == "|":
            cur.append("|")  # GitHub: an escaped pipe is a pipe in the cell, also inside a code span
            k += 2
            continue
        if ch == "|":
            cells.append("".join(cur).strip())
            cur = []
        else:
            cur.append(ch)
        k += 1
    cells.append("".join(cur).strip())
    return cells


def _align(cell: str) -> str | None:
    left, right = cell.startswith(":"), cell.endswith(":")
    if left and right:
        return "center"
    if right:
        return "right"
    if left:
        return "left"
    return None


def _starts_block(line: str) -> bool:
    return bool(_RE_ATX.match(line) or _fence_open(line) or _RE_HR.match(line) or _RE_QUOTE.match(line)
                or _RE_COMMENT_START.match(line) or _list_marker(line))


def _interrupts_paragraph(line: str) -> bool:
    if _RE_ATX.match(line) or _fence_open(line) or _RE_HR.match(line) or _RE_QUOTE.match(line):
        return True
    if _RE_COMMENT_START.match(line):
        return True
    lm = _list_marker(line)
    if lm and not lm["empty"] and (not lm["ordered"] or lm["number"] == 1):
        return True
    return False


def _parse_blocks(lines: list[str]) -> list[dict]:
    lines = list(lines)
    nodes: list[dict] = []
    i, n = 0, len(lines)
    pending_blank = False
    while i < n:
        if _blank(lines[i]):
            pending_blank = True
            i += 1
            continue
        node, i = _parse_block(lines, i)
        if node is not None:
            node["blank_before"] = pending_blank and bool(nodes)
            nodes.append(node)
            pending_blank = False
    return nodes


def _parse_block(lines: list[str], i: int):
    n = len(lines)
    line = lines[i]

    if _indent(line) >= 4:
        body, j, last = [], i, i
        while j < n:
            if _blank(lines[j]):
                body.append("")
            elif _indent(lines[j]) >= 4:
                body.append(lines[j][4:])
                last = j
            else:
                break
            j += 1
        body = body[: last - i + 1]
        return {"kind": "code", "info": "", "text": "\n".join(body)}, last + 1

    if _RE_COMMENT_START.match(line):
        rest = line[line.index("<!--") + 4:]
        j = i
        while "-->" not in rest:
            j += 1
            if j >= n:
                raise MarkdownError("an HTML comment is not closed")
            rest = lines[j]
        tail = rest[rest.index("-->") + 3:]
        if tail.strip():
            lines[j] = tail.lstrip(" ")
            return None, j
        return None, j + 1

    fence = _fence_open(line)
    if fence:
        indent, mark, info = len(fence.group(1)), fence.group(2), fence.group(3).strip()
        body, j, closed = [], i + 1, False
        while j < n:
            close = _RE_FENCE_CLOSE.match(lines[j])
            if close and close.group(1)[0] == mark[0] and len(close.group(1)) >= len(mark):
                closed = True
                break
            body.append(_strip_indent(lines[j], indent))
            j += 1
        return {"kind": "code", "info": info, "text": "\n".join(body)}, (j + 1 if closed else j)

    atx = _RE_ATX.match(line)
    if atx:
        return {"kind": "heading", "level": len(atx.group(1)), "text": (atx.group(2) or "").strip()}, i + 1

    if _RE_HR.match(line):
        return {"kind": "hr"}, i + 1

    if _RE_QUOTE.match(line):
        body, j = [], i
        while j < n:
            current = lines[j]
            if _RE_QUOTE.match(current):
                s = current.lstrip(" ")[1:]
                body.append(s[1:] if s.startswith(" ") else s)
            elif not _blank(current) and body and not _blank(body[-1]) and not _starts_block(current):
                body.append(current)
            else:
                break
            j += 1
        return {"kind": "quote", "children": _parse_blocks(body)}, j

    if _list_marker(line):
        return _parse_list(lines, i)

    if "|" in line and i + 1 < n and _is_delim_row(lines[i + 1]):
        head, delims = _split_row(line), _split_row(lines[i + 1])
        if len(head) == len(delims):
            rows, j = [], i + 2
            while j < n and not _blank(lines[j]) and not _starts_block(lines[j]):
                cells = _split_row(lines[j])
                rows.append((cells + [""] * len(head))[: len(head)])
                j += 1
            return {"kind": "table", "head": head, "aligns": [_align(d) for d in delims], "rows": rows}, j

    body, j = [line], i + 1
    while j < n:
        current = lines[j]
        if _blank(current):
            break
        setext = _RE_SETEXT.match(current)
        if setext:
            level = 1 if setext.group(1)[0] == "=" else 2
            return {"kind": "heading", "level": level, "text": "\n".join(s.strip() for s in body)}, j + 1
        if _interrupts_paragraph(current):
            break
        if "|" in current and j + 1 < n and _is_delim_row(lines[j + 1]):
            break
        body.append(current)
        j += 1
    text = "\n".join(s.lstrip(" ") for s in body).rstrip()
    return {"kind": "para", "text": text}, j


def _open_fence_in(body: list[str]) -> bool:
    mark = None
    for line in body:
        if mark is None:
            fence = _fence_open(line)
            if fence:
                mark = fence.group(2)
        else:
            close = _RE_FENCE_CLOSE.match(line)
            if close and close.group(1)[0] == mark[0] and len(close.group(1)) >= len(mark):
                mark = None
    return mark is not None


def _lazy_continuation(body: list[str], line: str) -> bool:
    if not body or _blank(body[-1]) or _starts_block(line) or _open_fence_in(body):
        return False
    last = body[-1]
    return not (_RE_ATX.match(last) or _RE_HR.match(last) or _RE_FENCE_CLOSE.match(last))


def _parse_list(lines: list[str], i: int):
    n = len(lines)
    first = _list_marker(lines[i])
    ordered, char = first["ordered"], first["char"]
    items: list[list[dict]] = []
    loose = False
    while i < n:
        marker = _list_marker(lines[i])
        if not marker or marker["ordered"] != ordered or marker["char"] != char or _RE_HR.match(lines[i]):
            break
        width = marker["width"]
        body, j = [marker["first"]], i + 1
        while j < n:
            current = lines[j]
            if _blank(current):
                body.append("")
            elif _indent(current) >= width:
                body.append(current[width:])
            elif _lazy_continuation(body, current):
                body.append(current.lstrip(" "))
            else:
                break
            j += 1
        trailing = 0
        while body and _blank(body[-1]):
            body.pop()
            trailing += 1
        end = j - trailing
        children = _parse_blocks(body)
        if any(child.get("blank_before") for child in children[1:]):
            loose = True
        items.append(children)
        k = end
        while k < n and _blank(lines[k]):
            k += 1
        if k > end:
            following = _list_marker(lines[k]) if k < n else None
            if following and following["ordered"] == ordered and following["char"] == char \
                    and not _RE_HR.match(lines[k]):
                loose = True
                i = k
                continue
            i = end
            break
        i = end
    return {"kind": "list", "ordered": ordered, "start": first["number"], "items": items, "loose": loose}, i


# ---------------------------------------------------------------------------------------------------------- inline


def _is_space(ch: str) -> bool:
    return ch == "" or ch.isspace()


def _is_punct(ch: str) -> bool:
    return ch != "" and (ch in _ASCII_PUNCT or unicodedata.category(ch)[0] in "PS")


class _InlineParser:
    def __init__(self, source: str):
        self.s = source
        self.pos = 0
        self.nodes: list[list] = []
        self.delims: list[dict] = []
        self.brackets: list[dict] = []
        self.buf: list[str] = []

    def flush(self):
        if self.buf:
            self.nodes.append(["text", "".join(self.buf)])
            self.buf = []

    def parse(self) -> list[list]:
        s, n = self.s, len(self.s)
        while self.pos < n:
            c = s[self.pos]
            if c == "\\":
                nxt = s[self.pos + 1] if self.pos + 1 < n else ""
                if nxt and nxt in _ASCII_PUNCT:
                    self.buf.append(nxt)
                    self.pos += 2
                elif nxt == "\n":
                    self.flush()
                    self.nodes.append(["br"])
                    self.pos += 2
                    self.skip_spaces()
                else:
                    self.buf.append("\\")
                    self.pos += 1
            elif c == "`":
                self.code_span()
            elif c == "<":
                self.angle()
            elif c == "&":
                m = _RE_ENTITY.match(s, self.pos)
                if m:
                    self.buf.append(html.unescape(m.group(0)))
                    self.pos = m.end()
                else:
                    self.buf.append("&")
                    self.pos += 1
            elif c == "!" and s.startswith("[", self.pos + 1):
                self.open_bracket(image=True)
            elif c == "[":
                self.open_bracket(image=False)
            elif c == "]":
                self.close_bracket()
            elif c in "*_":
                self.delimiter_run(c)
            elif c == "\n":
                text = "".join(self.buf)
                stripped = text.rstrip(" ")
                hard = len(text) - len(stripped) >= 2
                self.buf = [stripped] if stripped else []
                self.flush()
                self.nodes.append(["br"] if hard else ["softbreak"])
                self.pos += 1
                self.skip_spaces()
            else:
                self.buf.append(c)
                self.pos += 1
        self.flush()
        _process_emphasis(self.nodes, self.delims)
        return self.nodes

    def skip_spaces(self):
        while self.pos < len(self.s) and self.s[self.pos] == " ":
            self.pos += 1

    def code_span(self):
        s, n, start = self.s, len(self.s), self.pos
        k = start
        while k < n and s[k] == "`":
            k += 1
        run = k - start
        search, found = k, -1
        while True:
            idx = s.find("`", search)
            if idx < 0:
                break
            end = idx
            while end < n and s[end] == "`":
                end += 1
            if end - idx == run:
                found = idx
                break
            search = end
        if found < 0:
            self.buf.append("`" * run)
            self.pos = k
            return
        content = s[k:found].replace("\n", " ")
        if len(content) >= 2 and content[0] == " " and content[-1] == " " and content.strip(" "):
            content = content[1:-1]
        self.flush()
        self.nodes.append(["code", content])
        self.pos = found + run

    def angle(self):
        s = self.s
        if s.startswith("<!--", self.pos):
            end = s.find("-->", self.pos + 4)
            if end < 0:
                raise MarkdownError("an HTML comment is not closed")
            self.pos = end + 3
            return
        m = _RE_AUTOLINK.match(s, self.pos)
        if m:
            self.flush()
            self.nodes.append(["link", m.group(1), None, [["text", m.group(1)]]])
            self.pos = m.end()
            return
        m = _RE_EMAIL_AUTOLINK.match(s, self.pos)
        if m:
            self.flush()
            self.nodes.append(["link", "mailto:" + m.group(1), None, [["text", m.group(1)]]])
            self.pos = m.end()
            return
        self.buf.append("<")
        self.pos += 1

    def open_bracket(self, image: bool):
        self.flush()
        node = ["text", "![" if image else "["]
        self.nodes.append(node)
        self.brackets.append({"node": node, "image": image, "active": True, "delims": len(self.delims)})
        self.pos += 2 if image else 1

    def close_bracket(self):
        self.flush()
        if not self.brackets:
            self.nodes.append(["text", "]"])
            self.pos += 1
            return
        opener = self.brackets[-1]
        parsed = self.link_tail(self.pos + 1) if opener["active"] else None
        if parsed is None:
            self.brackets.pop()
            self.nodes.append(["text", "]"])
            self.pos += 1
            return
        dest, title, end = parsed
        idx = _index_of(self.nodes, opener["node"])
        children = self.nodes[idx + 1:]
        inner = self.delims[opener["delims"]:]
        _process_emphasis(children, inner)
        del self.delims[opener["delims"]:]
        if opener["image"]:
            node = ["image", dest, title, children]
        else:
            node = ["link", dest, title, children]
            for other in self.brackets[:-1]:
                if not other["image"]:
                    other["active"] = False
        self.nodes[idx:] = [node]
        self.brackets.pop()
        self.pos = end

    def link_tail(self, k: int):
        s, n = self.s, len(self.s)
        if k >= n or s[k] != "(":
            return None
        k = self._skip_ws(k + 1)
        out: list[str] = []
        if k < n and s[k] == "<":
            e = k + 1
            while e < n and s[e] not in "<>\n":
                if s[e] == "\\" and e + 1 < n and s[e + 1] in _ASCII_PUNCT:
                    out.append(s[e + 1])
                    e += 2
                    continue
                out.append(s[e])
                e += 1
            if e >= n or s[e] != ">":
                return None
            k = e + 1
        else:
            depth, e = 0, k
            while e < n:
                ch = s[e]
                if ch == "\\" and e + 1 < n and s[e + 1] in _ASCII_PUNCT:
                    out.append(s[e + 1])
                    e += 2
                    continue
                if ch.isspace() or ord(ch) < 0x20:
                    break
                if ch == "(":
                    depth += 1
                elif ch == ")":
                    if depth == 0:
                        break
                    depth -= 1
                out.append(ch)
                e += 1
            if depth:
                return None
            k = e
        dest = "".join(out)
        after = self._skip_ws(k)
        title = None
        if after < n and after > k and s[after] in "\"'(":
            close = ")" if s[after] == "(" else s[after]
            e, chars = after + 1, []
            while e < n and s[e] != close:
                if s[e] == "\\" and e + 1 < n and s[e + 1] in _ASCII_PUNCT:
                    chars.append(s[e + 1])
                    e += 2
                    continue
                chars.append(s[e])
                e += 1
            if e >= n:
                return None
            title = "".join(chars)
            after = self._skip_ws(e + 1)
        if after >= n or s[after] != ")":
            return None
        return dest, title, after + 1

    def _skip_ws(self, k: int) -> int:
        while k < len(self.s) and self.s[k] in " \t\n":
            k += 1
        return k

    def delimiter_run(self, c: str):
        s, n, start = self.s, len(self.s), self.pos
        k = start
        while k < n and s[k] == c:
            k += 1
        before = s[start - 1] if start > 0 else ""
        after = s[k] if k < n else ""
        left = not _is_space(after) and (not _is_punct(after) or _is_space(before) or _is_punct(before))
        right = not _is_space(before) and (not _is_punct(before) or _is_space(after) or _is_punct(after))
        if c == "*":
            can_open, can_close = left, right
        else:
            can_open = left and (not right or _is_punct(before))
            can_close = right and (not left or _is_punct(after))
        self.flush()
        node = ["text", c * (k - start)]
        self.nodes.append(node)
        self.delims.append({"node": node, "char": c, "count": k - start, "orig": k - start,
                            "open": can_open, "close": can_close})
        self.pos = k


def _index_of(nodes: list, node) -> int:
    for i, candidate in enumerate(nodes):
        if candidate is node:
            return i
    raise ValueError("node not found")


def _process_emphasis(nodes: list, delims: list[dict]):
    """CommonMark's emphasis algorithm over one list of sibling nodes."""
    i = 0
    while i < len(delims):
        closer = delims[i]
        if not closer["close"] or closer["count"] == 0:
            i += 1
            continue
        found = None
        for j in range(i - 1, -1, -1):
            opener = delims[j]
            if opener["char"] != closer["char"] or not opener["open"] or opener["count"] == 0:
                continue
            if (opener["close"] or closer["open"]) and (opener["orig"] + closer["orig"]) % 3 == 0 \
                    and not (opener["orig"] % 3 == 0 and closer["orig"] % 3 == 0):
                continue
            found = j
            break
        if found is None:
            i += 1
            continue
        opener = delims[found]
        use = 2 if opener["count"] >= 2 and closer["count"] >= 2 else 1
        opener["count"] -= use
        closer["count"] -= use
        opener["node"][1] = opener["char"] * opener["count"]
        closer["node"][1] = closer["char"] * closer["count"]
        a, b = _index_of(nodes, opener["node"]), _index_of(nodes, closer["node"])
        nodes[a + 1:b] = [["strong" if use == 2 else "em", nodes[a + 1:b]]]
        del delims[found + 1:i]
        i = found + 1
        if opener["count"] == 0:
            del delims[found]
            i -= 1
        if closer["count"] == 0:
            del delims[i]


def _plain(nodes: list) -> str:
    out = []
    for node in nodes:
        kind = node[0]
        if kind in ("text", "code"):
            out.append(node[1])
        elif kind in ("em", "strong"):
            out.append(_plain(node[1]))
        elif kind in ("link", "image"):
            out.append(_plain(node[3]))
        elif kind in ("br", "softbreak"):
            out.append(" ")
    return "".join(out)


# ---------------------------------------------------------------------------------------------------------- render


def _default_link(dest: str) -> str | None:
    scheme = urlsplit(dest).scheme.lower()
    return dest if scheme in ("", "http", "https", "mailto") else None


class _Renderer:
    def __init__(self, resolve_link, resolve_image, directives):
        self.resolve_link = resolve_link or _default_link
        self.resolve_image = resolve_image
        self.directives = directives or {}
        self.used: set[str] = set()
        self.ids: list[str] = []
        self.counts: dict[str, int] = {}
        self.title: str | None = None
        self.images = 0

    def unique_id(self, base: str) -> str:
        base = base or "section"
        if base not in self.counts:
            self.counts[base] = 0
            slug = base
        else:
            while True:
                self.counts[base] += 1
                slug = f"{base}-{self.counts[base]}"
                if slug not in self.counts:
                    break
            self.counts[slug] = 0
        self.ids.append(slug)
        return slug

    def inline(self, nodes: list) -> str:
        out = []
        for node in nodes:
            kind = node[0]
            if kind == "text":
                out.append(_text(node[1]))
            elif kind == "code":
                out.append(f"<code>{_text(node[1])}</code>")
            elif kind == "em":
                out.append(f"<em>{self.inline(node[1])}</em>")
            elif kind == "strong":
                out.append(f"<strong>{self.inline(node[1])}</strong>")
            elif kind == "br":
                out.append("<br>\n")
            elif kind == "softbreak":
                out.append("\n")
            elif kind == "link":
                inner = self.inline(node[3])
                href = self.resolve_link(node[1])
                if href is None:
                    out.append(inner)
                else:
                    title = f' title="{_attr(node[2])}"' if node[2] else ""
                    out.append(f'<a href="{_attr(href)}"{title}>{inner}</a>')
            elif kind == "image":
                alt = _plain(node[3])
                if self.resolve_image is None:
                    raise MarkdownError(f"images are not allowed here: {node[1]}")
                attrs = self.resolve_image(node[1], alt)
                parts = [f'src="{_attr(attrs["src"])}"', f'alt="{_attr(alt)}"']
                for key in ("width", "height"):
                    if attrs.get(key):
                        parts.append(f'{key}="{int(attrs[key])}"')
                if node[2]:
                    parts.append(f'title="{_attr(node[2])}"')
                # The page's first picture loads at once; later ones (a gallery further down) when they come near the view.
                self.images += 1
                if self.images > 1:
                    parts.append('loading="lazy"')
                out.append(f"<img {' '.join(parts)}>")
        return "".join(out)

    def blocks(self, nodes: list[dict], tight: bool = False) -> str:
        parts = []
        for node in nodes:
            kind = node["kind"]
            if kind == "heading":
                inline = _InlineParser(node["text"]).parse()
                text = " ".join(_plain(inline).split())
                level = node["level"]
                if level == 1 and self.title is None:
                    self.title = text
                parts.append(f'<h{level} id="{_attr(self.unique_id(slugify(text)))}">{self.inline(inline)}</h{level}>')
            elif kind == "para":
                directive = _RE_DIRECTIVE.fullmatch(node["text"])
                if directive:
                    name = directive.group(1)
                    if name not in self.directives:
                        raise MarkdownError(f"unknown directive {{{{{name}}}}}")
                    self.used.add(name)
                    parts.append(self.directives[name])
                    continue
                inner = self.inline(_InlineParser(node["text"]).parse())
                parts.append(inner if tight else f"<p>{inner}</p>")
            elif kind == "code":
                info = node["info"].split()[0] if node["info"] else ""
                info = re.sub(r"[^A-Za-z0-9_+-]", "", info)
                cls = f' class="language-{info}"' if info else ""
                body = node["text"]
                parts.append(f"<pre><code{cls}>{_text(body)}{chr(10) if body else ''}</code></pre>")
            elif kind == "quote":
                parts.append(f"<blockquote>\n{self.blocks(node['children'])}\n</blockquote>")
            elif kind == "list":
                tag = "ol" if node["ordered"] else "ul"
                start = f' start="{node["start"]}"' if node["ordered"] and node["start"] != 1 else ""
                items = [f"<li>{self.blocks(item, tight=not node['loose'])}</li>" for item in node["items"]]
                parts.append(f"<{tag}{start}>\n" + "\n".join(items) + f"\n</{tag}>")
            elif kind == "table":
                parts.append(self.table(node))
            elif kind == "hr":
                parts.append("<hr>")
        return "\n".join(parts)

    def table(self, node: dict) -> str:
        def cell(tag: str, text: str, align: str | None) -> str:
            cls = f' class="{align}"' if align else ""
            return f"<{tag}{cls}>{self.inline(_InlineParser(text).parse())}</{tag}>"

        head = "".join(cell("th", text, node["aligns"][k]) for k, text in enumerate(node["head"]))
        rows = ["<tr>" + "".join(cell("td", text, node["aligns"][k]) for k, text in enumerate(row)) + "</tr>"
                for row in node["rows"]]
        body = f"\n<tbody>\n{chr(10).join(rows)}\n</tbody>" if rows else ""
        return f'<div class="table-wrap">\n<table>\n<thead>\n<tr>{head}</tr>\n</thead>{body}\n</table>\n</div>'


def render(text: str, *, resolve_link=None, resolve_image=None, directives=None) -> Document:
    """Renders Markdown text to an HTML fragment.

    resolve_link(dest) returns the href to use, or None to show the link's text without a link.
    resolve_image(src, alt) returns {"src", "width", "height"} or raises MarkdownError.
    directives maps a name to trusted HTML that replaces a paragraph consisting only of {{name}}.
    """
    text = text.replace("\r\n", "\n").replace("\r", "\n")
    if text.startswith(chr(0xFEFF)):
        text = text[1:]
    lines = [_expand_leading_tabs(line) for line in text.split("\n")]
    renderer = _Renderer(resolve_link, resolve_image, directives)
    body = renderer.blocks(_parse_blocks(lines))
    return Document(html=body, title=renderer.title, ids=list(renderer.ids), directives_used=set(renderer.used))


# ---------------------------------------------------------------------------------------------------------- leaks

_LEAK_PATTERNS = (
    ("**", "unrendered strong emphasis"),
    ("](", "an unrendered link"),
    ("![", "an unrendered image"),
    ("|---", "an unrendered table"),
    ("---|", "an unrendered table"),
    ("|:--", "an unrendered table"),
    ("```", "an unrendered code fence"),
    ("~~~", "an unrendered code fence"),
    ("<!--", "an HTML comment"),
    ("-->", "an HTML comment"),
    ("{{", "an unreplaced directive"),
)


class _VisibleText(HTMLParser):
    """Collects the text outside <pre>, <code> and <script>/<style>, one string per block-level element."""

    _SKIP = {"pre", "code", "script", "style"}
    _BLOCK = {"p", "li", "td", "th", "h1", "h2", "h3", "h4", "h5", "h6", "blockquote", "div", "dd", "dt"}

    def __init__(self):
        super().__init__(convert_charrefs=True)
        self.skip = 0
        self.chunks: list[str] = []
        self.current: list[str] = []

    def handle_starttag(self, tag, attrs):
        if tag in self._SKIP:
            self.skip += 1
        elif tag in self._BLOCK:
            self._end_chunk()

    def handle_endtag(self, tag):
        if tag in self._SKIP:
            self.skip = max(0, self.skip - 1)
        elif tag in self._BLOCK:
            self._end_chunk()

    def handle_data(self, data):
        if not self.skip:
            self.current.append(data)

    def _end_chunk(self):
        if self.current:
            self.chunks.append("".join(self.current))
            self.current = []

    def close(self):
        super().close()
        self._end_chunk()


def find_leaks(fragment: str) -> list[str]:
    """Returns descriptions of raw Markdown left in the visible text of rendered HTML (code excluded)."""
    parser = _VisibleText()
    parser.feed(fragment)
    parser.close()
    found = []
    for chunk in parser.chunks:
        for pattern, what in _LEAK_PATTERNS:
            if pattern in chunk:
                found.append(f"{what}: {chunk.strip()[:120]!r}")
        for line in chunk.split("\n"):
            stripped = line.strip()
            if re.match(r"^#{1,6} ", stripped):
                found.append(f"an unrendered heading: {stripped[:120]!r}")
            elif re.match(r"^[-*+] \S", stripped) and line.startswith(("-", "*", "+")):
                found.append(f"an unrendered list item: {stripped[:120]!r}")
            elif stripped.startswith("> "):
                found.append(f"an unrendered block quote: {stripped[:120]!r}")
    return found
