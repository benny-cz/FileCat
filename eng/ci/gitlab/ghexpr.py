"""GitHub Actions expressions for running FileCat's GitHub workflows on GitLab (standard library only).

Implements the expression language of GitHub Actions as FileCat's workflows use it: literals, context property
access (case-insensitive, '-' allowed in names, '*' object filters), the operators ! < <= > >= == != && || and the
functions contains, startsWith, endsWith, format, join, toJSON, fromJSON, hashFiles, success, always, cancelled
and failure, with GitHub's coercion and truthiness rules. Also: `${{ }}` template interpolation, `if:` evaluation
with the implicit success() and translation of ref/event conditions to GitLab `rules:if` syntax.
"""
import glob
import hashlib
import json
import math
import os
import re

__all__ = ["ExprError", "parse", "evaluate", "interpolate", "evaluate_if", "to_str", "truthy", "gitlab_rule"]


class ExprError(Exception):
    pass


# ---------------------------------------------------------------------------- tokenizer
_TOKEN = re.compile(r"""
    (?P<ws>\s+)
  | (?P<num>0x[0-9a-fA-F]+|[-+]?(?:\d+\.?\d*|\.\d+)(?:[eE][-+]?\d+)?)
  | (?P<str>'(?:[^']|'')*')
  | (?P<op>&&|\|\||==|!=|<=|>=|[!<>()\[\],.*])
  | (?P<id>[A-Za-z_][A-Za-z0-9_-]*)
""", re.VERBOSE)


def _tokens(text):
    pos, out = 0, []
    while pos < len(text):
        m = _TOKEN.match(text, pos)
        if not m:
            raise ExprError(f"unexpected character {text[pos]!r} at {pos} in {text!r}")
        pos = m.end()
        kind = m.lastgroup
        if kind == "ws":
            continue
        out.append((kind, m.group(kind)))
    out.append(("end", None))
    return out


# ---------------------------------------------------------------------------- parser (AST as tuples)
# ('lit', value) ('ctx', name) ('prop', obj, name) ('idx', obj, expr) ('star', obj) ('not', e)
# ('bin', op, a, b) ('call', name, [args])
class _Parser:
    def __init__(self, text):
        self.text = text
        self.t = _tokens(text)
        self.i = 0

    def peek(self):
        return self.t[self.i]

    def take(self, kind=None, value=None):
        tok = self.t[self.i]
        if (kind and tok[0] != kind) or (value is not None and tok[1] != value):
            raise ExprError(f"expected {value or kind} but found {tok[1]!r} in {self.text!r}")
        self.i += 1
        return tok

    def parse(self):
        e = self.or_()
        self.take("end")
        return e

    def or_(self):
        e = self.and_()
        while self.peek() == ("op", "||"):
            self.take()
            e = ("bin", "||", e, self.and_())
        return e

    def and_(self):
        e = self.eq()
        while self.peek() == ("op", "&&"):
            self.take()
            e = ("bin", "&&", e, self.eq())
        return e

    def eq(self):
        e = self.cmp()
        while self.peek()[0] == "op" and self.peek()[1] in ("==", "!="):
            op = self.take()[1]
            e = ("bin", op, e, self.cmp())
        return e

    def cmp(self):
        e = self.unary()
        while self.peek()[0] == "op" and self.peek()[1] in ("<", "<=", ">", ">="):
            op = self.take()[1]
            e = ("bin", op, e, self.unary())
        return e

    def unary(self):
        if self.peek() == ("op", "!"):
            self.take()
            return ("not", self.unary())
        return self.postfix(self.primary())

    def primary(self):
        kind, val = self.peek()
        if kind == "op" and val == "(":
            self.take()
            e = self.or_()
            self.take("op", ")")
            return e
        if kind == "num":
            self.take()
            return ("lit", int(val, 16) if val.lower().startswith("0x") else float(val))
        if kind == "str":
            self.take()
            return ("lit", val[1:-1].replace("''", "'"))
        if kind == "id":
            self.take()
            low = val.lower()
            if low in ("true", "false"):
                return ("lit", low == "true")
            if low == "null":
                return ("lit", None)
            if self.peek() == ("op", "("):
                self.take()
                args = []
                if self.peek() != ("op", ")"):
                    args.append(self.or_())
                    while self.peek() == ("op", ","):
                        self.take()
                        args.append(self.or_())
                self.take("op", ")")
                return ("call", low, args)
            return ("ctx", low)
        raise ExprError(f"unexpected {val!r} in {self.text!r}")

    def postfix(self, e):
        while True:
            kind, val = self.peek()
            if kind == "op" and val == ".":
                self.take()
                kind2, val2 = self.peek()
                if kind2 == "op" and val2 == "*":
                    self.take()
                    e = ("star", e)
                else:
                    e = ("prop", e, self.take("id")[1])
            elif kind == "op" and val == "[":
                self.take()
                if self.peek() == ("op", "*"):
                    self.take()
                    self.take("op", "]")
                    e = ("star", e)
                else:
                    idx = self.or_()
                    self.take("op", "]")
                    e = ("idx", e, idx)
            else:
                return e


_CACHE = {}


def parse(text):
    if text not in _CACHE:
        _CACHE[text] = _Parser(text).parse()
    return _CACHE[text]


# ---------------------------------------------------------------------------- values
class _Filtered(list):
    """Result of an object filter (`.*`): property access maps over the items."""


def _get(obj, name):
    if isinstance(obj, _Filtered):
        out = _Filtered()
        for item in obj:
            v = _get(item, name)
            if v is not None:
                out.append(v)
        return out
    if isinstance(obj, dict):
        if name in obj:
            return obj[name]
        low = str(name).lower()
        for k, v in obj.items():
            if str(k).lower() == low:
                return v
        return None
    if isinstance(obj, list) and isinstance(name, (int, float)) and not isinstance(name, bool):
        i = int(name)
        return obj[i] if 0 <= i < len(obj) else None
    return None


def _num(v):
    if v is None:
        return 0.0
    if isinstance(v, bool):
        return 1.0 if v else 0.0
    if isinstance(v, (int, float)):
        return float(v)
    if isinstance(v, str):
        s = v.strip()
        if s == "":
            return 0.0
        try:
            return float(int(s, 16)) if s.lower().startswith("0x") else float(s)
        except ValueError:
            return math.nan
    return math.nan


def truthy(v):
    if v is None or v is False:
        return False
    if isinstance(v, (int, float)) and not isinstance(v, bool):
        return not (v == 0 or math.isnan(v))
    if isinstance(v, str):
        return v != ""
    return True


def _equal(a, b):
    if isinstance(a, (dict, list)) or isinstance(b, (dict, list)):
        return a is b
    if type(a) is type(b) or (isinstance(a, (int, float)) and isinstance(b, (int, float)) and not isinstance(a, bool) and not isinstance(b, bool)):
        if isinstance(a, str):
            return a.lower() == b.lower()
        if isinstance(a, (int, float)) and not isinstance(a, bool):
            return float(a) == float(b)
        return a == b
    x, y = _num(a), _num(b)
    return (not math.isnan(x)) and (not math.isnan(y)) and x == y


def _compare(a, b):
    if isinstance(a, str) and isinstance(b, str):
        x, y = a.lower(), b.lower()
        return (x > y) - (x < y)
    x, y = _num(a), _num(b)
    if math.isnan(x) or math.isnan(y):
        return None
    return (x > y) - (x < y)


def to_str(v):
    if v is None:
        return ""
    if v is True:
        return "true"
    if v is False:
        return "false"
    if isinstance(v, float):
        if math.isnan(v):
            return "NaN"
        if v == int(v) and abs(v) < 1e15:
            return str(int(v))
        return repr(v)
    if isinstance(v, int):
        return str(v)
    if isinstance(v, (dict, list)):
        return json.dumps(v, indent=2)
    return str(v)


# ---------------------------------------------------------------------------- evaluation
def evaluate(node_or_text, ctx, status=None):
    """Evaluate an expression. ctx: dict of contexts (lower-case names). status: dict with keys
    'success', 'failure', 'cancelled' (booleans) for the status functions; workspace: ctx['__workspace__']."""
    node = parse(node_or_text) if isinstance(node_or_text, str) else node_or_text
    st = status or {"success": True, "failure": False, "cancelled": False}
    return _ev(node, ctx, st)


def _ev(n, ctx, st):
    kind = n[0]
    if kind == "lit":
        return n[1]
    if kind == "ctx":
        name = n[1]
        if name not in ctx:
            raise ExprError(f"unknown context {name!r}")
        return ctx[name]
    if kind == "prop":
        return _get(_ev(n[1], ctx, st), n[2])
    if kind == "idx":
        obj = _ev(n[1], ctx, st)
        key = _ev(n[2], ctx, st)
        if isinstance(obj, list) and not isinstance(key, str):
            return _get(obj, key)
        return _get(obj, to_str(key))
    if kind == "star":
        obj = _ev(n[1], ctx, st)
        if isinstance(obj, dict):
            return _Filtered(obj.values())
        if isinstance(obj, list):
            return _Filtered(obj)
        return _Filtered()
    if kind == "not":
        return not truthy(_ev(n[1], ctx, st))
    if kind == "bin":
        op = n[1]
        if op == "&&":
            a = _ev(n[2], ctx, st)
            return a if not truthy(a) else _ev(n[3], ctx, st)
        if op == "||":
            a = _ev(n[2], ctx, st)
            return a if truthy(a) else _ev(n[3], ctx, st)
        a, b = _ev(n[2], ctx, st), _ev(n[3], ctx, st)
        if op == "==":
            return _equal(a, b)
        if op == "!=":
            return not _equal(a, b)
        c = _compare(a, b)
        if c is None:
            return False
        return {"<": c < 0, "<=": c <= 0, ">": c > 0, ">=": c >= 0}[op]
    if kind == "call":
        return _call(n[1], [(_ev(a, ctx, st) if n[1] != "hashfiles" else _ev(a, ctx, st)) for a in n[2]], ctx, st)
    raise ExprError(f"bad node {n!r}")


def _call(name, args, ctx, st):
    if name == "success":
        return bool(st.get("success"))
    if name == "failure":
        return bool(st.get("failure"))
    if name == "cancelled":
        return bool(st.get("cancelled"))
    if name == "always":
        return True
    if name in ("startswith", "endswith"):
        a, b = to_str(args[0]).lower(), to_str(args[1]).lower()
        return a.startswith(b) if name == "startswith" else a.endswith(b)
    if name == "contains":
        hay, needle = args[0], args[1]
        if isinstance(hay, list):
            return any(_equal(x, needle) for x in hay)
        return to_str(needle).lower() in to_str(hay).lower()
    if name == "format":
        fmt = to_str(args[0])
        vals = [to_str(a) for a in args[1:]]

        def rep(m):
            if m.group(0) == "{{":
                return "{"
            if m.group(0) == "}}":
                return "}"
            i = int(m.group(1))
            if i >= len(vals):
                raise ExprError(f"format index {i} out of range")
            return vals[i]
        return re.sub(r"\{\{|\}\}|\{(\d+)\}", rep, fmt)
    if name == "join":
        seq = args[0]
        sep = to_str(args[1]) if len(args) > 1 else ","
        if isinstance(seq, list):
            return sep.join(to_str(x) for x in seq)
        return to_str(seq)
    if name == "tojson":
        return json.dumps(args[0], indent=2)
    if name == "fromjson":
        return json.loads(to_str(args[0]))
    if name == "hashfiles":
        ws = ctx.get("__workspace__") or os.getcwd()
        files = set()
        for pat in args:
            for p in glob.glob(os.path.join(ws, to_str(pat)), recursive=True):
                if os.path.isfile(p):
                    files.add(os.path.abspath(p))
        if not files:
            return ""
        outer = hashlib.sha256()
        for p in sorted(files):
            with open(p, "rb") as f:
                outer.update(hashlib.sha256(f.read()).digest())
        return outer.hexdigest()
    raise ExprError(f"unsupported function {name}()")


_TEMPLATE = re.compile(r"\$\{\{(.*?)\}\}", re.S)


def interpolate(value, ctx, status=None):
    """Replace every ${{ expr }} in strings (recursively in lists/dicts)."""
    if isinstance(value, str):
        m = _TEMPLATE.fullmatch(value.strip()) if value.strip().startswith("${{") else None
        if m and value.strip().count("${{") == 1:
            # A value that is only an expression keeps its type when the caller wants it (callers convert with to_str).
            return to_str(evaluate(m.group(1).strip(), ctx, status))
        return _TEMPLATE.sub(lambda mm: to_str(evaluate(mm.group(1).strip(), ctx, status)), value)
    if isinstance(value, list):
        return [interpolate(v, ctx, status) for v in value]
    if isinstance(value, dict):
        return {k: interpolate(v, ctx, status) for k, v in value.items()}
    if value is True:
        return "true"
    if value is False:
        return "false"
    return value


_STATUS_FN = re.compile(r"\b(success|failure|always|cancelled)\s*\(", re.I)


def condition_text(cond):
    """The expression text of an `if:` value (with or without ${{ }}), with GitHub's implicit success()."""
    if cond is True or cond is None:
        return "success()"
    if cond is False:
        return "false"
    text = str(cond).strip()
    m = _TEMPLATE.fullmatch(text)
    if m:
        text = m.group(1).strip()
    if not _STATUS_FN.search(text):
        text = f"success() && ({text})"
    return text


def evaluate_if(cond, ctx, status):
    return truthy(evaluate(condition_text(cond), ctx, status))


# ---------------------------------------------------------------------------- GitLab rules translation
def _re_escape(s):
    return re.sub(r"([.^$*+?()\[\]{}|\\/])", r"\\\1", s)


def gitlab_rule(cond):
    """Translate a job-level `if:` that depends only on github.ref / github.event_name into a GitLab rules:if
    expression. Returns None when the condition needs run-time values (needs, steps, ...)."""
    if cond is None or cond is True:
        return None
    text = str(cond).strip()
    m = _TEMPLATE.fullmatch(text)
    if m:
        text = m.group(1).strip()
    try:
        node = parse(text)
    except ExprError:
        return None
    try:
        return _gl(node, False)
    except _Untranslatable:
        return None


class _Untranslatable(Exception):
    pass


_EVENTS = {"push": ('$CI_PIPELINE_SOURCE == "push"', '$CI_PIPELINE_SOURCE != "push"'),
           "pull_request": ('$CI_PIPELINE_SOURCE == "merge_request_event"', '$CI_PIPELINE_SOURCE != "merge_request_event"'),
           "workflow_dispatch": ('$CI_PIPELINE_SOURCE =~ /^(web|api|trigger)$/', '$CI_PIPELINE_SOURCE !~ /^(web|api|trigger)$/'),
           "schedule": ('$CI_PIPELINE_SOURCE == "schedule"', '$CI_PIPELINE_SOURCE != "schedule"')}


def _is_ctx(n, a, b):
    return n[0] == "prop" and n[1] == ("ctx", a) and n[2].lower() == b


def _gl(n, neg):
    kind = n[0]
    if kind == "not":
        return _gl(n[1], not neg)
    if kind == "bin" and n[1] in ("&&", "||"):
        op = n[1]
        if neg:
            op = "||" if op == "&&" else "&&"
        return f"({_gl(n[2], neg)} {op} {_gl(n[3], neg)})"
    if kind == "call" and n[1] == "startswith" and len(n[2]) == 2 and _is_ctx(n[2][0], "github", "ref") and n[2][1][0] == "lit":
        prefix = str(n[2][1][1])
        for p, var in (("refs/tags/", "$CI_COMMIT_TAG"), ("refs/heads/", "$CI_COMMIT_BRANCH")):
            if prefix.startswith(p):
                rx = "/^" + _re_escape(prefix[len(p):]) + "/"
                return f"{var} {'!~' if neg else '=~'} {rx}"
        raise _Untranslatable()
    if kind == "bin" and n[1] in ("==", "!=") and n[3][0] == "lit":
        eq = (n[1] == "==") != neg
        val = str(n[3][1])
        if _is_ctx(n[2], "github", "ref"):
            for p, var in (("refs/tags/", "$CI_COMMIT_TAG"), ("refs/heads/", "$CI_COMMIT_BRANCH")):
                if val.startswith(p):
                    return f'{var} {"==" if eq else "!="} "{val[len(p):]}"'
            raise _Untranslatable()
        if _is_ctx(n[2], "github", "event_name") and val in _EVENTS:
            return _EVENTS[val][0 if eq else 1]
    raise _Untranslatable()
