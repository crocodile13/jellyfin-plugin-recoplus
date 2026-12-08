"""Where the texts of the interface are written in the sources: every string literal of the C# and JavaScript code and
every text node and translated attribute of the HTML pages, outside comments, with its position and decoded value.

A small lexer, not a pattern search: C# interpolated strings hold code with strings of their own, JavaScript regular
expressions may hold quotes, and a comment that quotes a text is not a use of it. `tools/i18n.py` uses it to find the
keys that no code uses and, for the switch of the source language, to rewrite each use in place.
"""
from __future__ import annotations

import html
import re
from dataclasses import dataclass
from pathlib import Path

# attributes whose value is a key: those translateDom translates (configPage.html), and data-t (userPage.html)
ATTRS = ("title", "placeholder", "aria-label", "data-tpl", "data-t")


@dataclass(frozen=True)
class Lit:
    """One text in a source file: `raw` is src[start:end] (quotes included for a string literal)."""
    path: str
    start: int
    end: int
    kind: str      # "cs", "js", "text" (HTML text node), "attr" (HTML attribute value), "comment" (only when asked)
    quote: str     # quote character of a string literal or an attribute ('"' or "'"), "" for a text node
    value: str     # decoded text


JS_ESC = {"n": "\n", "t": "\t", "r": "\r", "b": "\b", "f": "\f", "v": "\v", "0": "\0"}


def _decode(body: str, verbatim: bool = False) -> str:
    if verbatim:
        return body.replace('""', '"')
    out, i = [], 0
    while i < len(body):
        c = body[i]
        if c == "\\" and i + 1 < len(body):
            n = body[i + 1]
            if n == "u" and re.fullmatch(r"[0-9a-fA-F]{4}", body[i + 2:i + 6] or ""):
                out.append(chr(int(body[i + 2:i + 6], 16)))
                i += 6
                continue
            out.append(JS_ESC.get(n, n))
            i += 2
            continue
        out.append(c)
        i += 1
    return "".join(out)


def _string(src: str, i: int, q: str) -> int:
    """End (exclusive) of the escaped string literal starting at src[i] == q."""
    j = i + 1
    while j < len(src):
        if src[j] == "\\":
            j += 2
            continue
        if src[j] == q:
            return j + 1
        if src[j] == "\n":
            raise ValueError(f"unterminated string at {i}")
        j += 1
    raise ValueError(f"unterminated string at {i}")


def scan_cs(src: str, path: str = "", start: int = 0, stop: int | None = None, out: list | None = None,
            comments: list | None = None) -> list[Lit]:
    """String literals of C# code src[start:stop] (regular, verbatim, interpolated with their nested code); its comments
    go to `comments` when given."""
    out = [] if out is None else out
    i, stop = start, len(src) if stop is None else stop
    while i < stop:
        c = src[i]
        if src.startswith("//", i):
            j = src.find("\n", i)
            j = stop if j < 0 else j
            _comment(comments, path, src, i, j)
            i = j
        elif src.startswith("/*", i):
            j = src.index("*/", i) + 2
            _comment(comments, path, src, i, j)
            i = j
        elif c == "'":
            i = _string(src, i, "'")                      # char literal: '"', '\''
        elif re.match(r'\$*"""', src[i:i + 8]):
            # raw string literal (C# 11): as many quotes close it as opened it, nothing escaped inside
            q = src.index('"', i)
            n = len(re.match(r'"+', src[q:]).group(0))
            j = src.index('"' * n, q + n) + n
            if src[i] != "$":
                out.append(Lit(path, i, j, "cs", '"', src[q + n:j - n]))
            i = j
        elif src.startswith('@"', i) or src.startswith('@$"', i) or src.startswith('$@"', i):
            q = src.index('"', i)
            j = q + 1
            while True:
                j = src.index('"', j)
                if src.startswith('""', j):
                    j += 2
                    continue
                break
            if "$" not in src[i:q]:
                out.append(Lit(path, i, j + 1, "cs", '"', _decode(src[q + 1:j], verbatim=True)))
            i = j + 1
        elif src.startswith('$"', i):
            i = _interpolated(src, i + 1, path, out)
        elif c == '"':
            j = _string(src, i, '"')
            out.append(Lit(path, i, j, "cs", '"', _decode(src[i + 1:j - 1])))
            i = j
        else:
            i += 1
    return out


def _interpolated(src: str, q: int, path: str, out: list) -> int:
    """Skips the interpolated string whose quote is src[q]; its {expressions} are scanned as code."""
    j = q + 1
    while True:
        c = src[j]
        if c == "\\":
            j += 2
        elif src.startswith("{{", j) or src.startswith("}}", j):
            j += 2
        elif c == "{":
            depth, k = 1, j + 1
            while depth:
                if src[k] == '"' or src.startswith('$"', k):
                    k = _interpolated(src, k + 1, path, out) if src[k] == "$" else _skip_cs_string(src, k, path, out)
                    continue
                depth += {"{": 1, "}": -1}.get(src[k], 0)
                k += 1
            j = k
        elif c == '"':
            return j + 1
        else:
            j += 1


def _skip_cs_string(src: str, k: int, path: str, out: list) -> int:
    j = _string(src, k, '"')
    out.append(Lit(path, k, j, "cs", '"', _decode(src[k + 1:j - 1])))
    return j


REGEX_BEFORE = set("(,=:[!&|?{};+-*%<>~^") | {""}


def scan_js(src: str, path: str = "", start: int = 0, stop: int | None = None, out: list | None = None,
            comments: list | None = None, regexes: list | None = None) -> list[Lit]:
    """String literals of JavaScript src[start:stop]; comments to `comments` and regular expressions (start, end) to
    `regexes` when given."""
    out = [] if out is None else out
    i, stop = start, len(src) if stop is None else stop
    prev = ""        # last significant character, to tell a regular expression from a division
    while i < stop:
        c = src[i]
        if c in " \t\r\n":
            i += 1
            continue
        if src.startswith("//", i):
            n = src.find("\n", i)
            n = stop if n < 0 or n > stop else n
            _comment(comments, path, src, i, n)
            i = n
            continue
        if src.startswith("/*", i):
            n = src.index("*/", i) + 2
            _comment(comments, path, src, i, n)
            i = n
            continue
        if c in "'\"":
            j = _string(src, i, c)
            out.append(Lit(path, i, j, "js", c, _decode(src[i + 1:j - 1])))
            i, prev = j, "s"
            continue
        if c == "`":
            j = _template(src, i, path, out, comments, regexes)
            out.append(Lit(path, i, j, "js", "`", src[i + 1:j - 1]))
            i, prev = j, "s"
            continue
        if c == "/" and (prev in REGEX_BEFORE or re.search(r"\b(return|typeof|case)\s*$", src[max(0, i - 12):i])):
            j, cls = i + 1, False
            while src[j] != "/" or cls:
                if src[j] == "\\":
                    j += 1
                elif src[j] == "[":
                    cls = True
                elif src[j] == "]":
                    cls = False
                j += 1
            if regexes is not None:
                regexes.append((i, j + 1))
            i, prev = j + 1, "r"
            continue
        prev = c if not (c.isalnum() or c in "_$") else "w"
        i += 1
    return out


# an attribute name or an unquoted value holds no quote nor "=": each part of a tag can be read only one way (no
# backtracking blow-up on a malformed tag); lengths bounded
NAME = r"[^\s=>/\"']{1,100}"
VALUE = r"(?:\"[^\"]{0,20000}\"|'[^']{0,20000}'|[^\s>\"'=]{1,1000})"
def _template(src: str, i: int, path: str, out: list, comments, regexes) -> int:
    """End (exclusive) of the template literal starting at src[i] == "`"; its ${…} expressions are scanned as code."""
    j = i + 1
    while src[j] != "`":
        if src[j] == "\\":
            j += 2
        elif src.startswith("${", j):
            depth, k = 1, j + 2
            while depth:
                c = src[k]
                if c == "`":
                    e = _template(src, k, path, out, comments, regexes)
                    out.append(Lit(path, k, e, "js", "`", src[k + 1:e - 1]))
                    k = e
                    continue
                if c in "'\"":
                    e = _string(src, k, c)
                    out.append(Lit(path, k, e, "js", c, _decode(src[k + 1:e - 1])))
                    k = e
                    continue
                depth += {"{": 1, "}": -1}.get(c, 0)
                k += 1
            j = k
        else:
            j += 1
    return j + 1


TAG = re.compile(rf"<(/?)([a-zA-Z][\w-]{{0,50}})((?:\s+{NAME}(?:\s*=\s*{VALUE})?){{0,200}})\s*/?>", re.S)
ATTR = re.compile(rf"({NAME})(?:\s*=\s*({VALUE}))?")


def scan_html(src: str, path: str = "", comments: list | None = None) -> list[Lit]:
    """Text nodes and translated attributes of the markup; <script> scanned as JavaScript, <style> skipped; comments (of the
    markup, the scripts and the styles) to `comments` when given."""
    out: list[Lit] = []
    i = 0
    while i < len(src):
        lt = src.find("<", i)
        end = len(src) if lt < 0 else lt
        if src[i:end].strip():
            out.append(Lit(path, i, end, "text", "", html.unescape(src[i:end])))
        if lt < 0:
            break
        if src.startswith("<!--", lt):
            i = src.index("-->", lt) + 3
            _comment(comments, path, src, lt, i)
            continue
        m = TAG.match(src, lt)
        if not m:
            i = lt + 1
            continue
        name = m.group(2).lower()
        for a in ATTR.finditer(m.group(3)):
            v = a.group(2)
            if a.group(1).lower() in ATTRS and v and v[0] in "\"'":
                s = m.start(3) + a.start(2)
                out.append(Lit(path, s, s + len(v), "attr", v[0], html.unescape(v[1:-1])))
        i = m.end()
        if not m.group(1) and name in ("script", "style"):
            close = src.lower().index(f"</{name}", i)
            if name == "script":
                scan_js(src, path, i, close, out, comments)
            elif comments is not None:
                for m in re.finditer(r"/\*[\s\S]*?\*/", src[i:close]):
                    _comment(comments, path, src, i + m.start(), i + m.end())
            i = close
    return out


def _comment(comments: list | None, path: str, src: str, start: int, end: int) -> None:
    if comments is not None:
        comments.append(Lit(path, start, end, "comment", "", src[start:end]))


def scan_file(p: Path, root: Path, comments: list | None = None) -> list[Lit]:
    src = p.read_text(encoding="utf-8")
    rel = str(p.relative_to(root))
    if p.suffix == ".cs":
        return scan_cs(src, rel, comments=comments)
    if p.suffix in (".js", ".mjs"):
        return scan_js(src, rel, comments=comments)
    return scan_html(src, rel, comments)
