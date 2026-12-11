"""Code health: the size of every code file and function, against budgets, with a ratchet.

What drifts is what nothing measures: files and functions grew until they were hard to change (a settings page of
2,600 lines, a computation of 526 lines in one method). This check measures them:
- a file of code holds at most FILE_MAX lines, a function (C# method, JavaScript or Python function) FUNC_MAX lines;
- the offenders of the day are listed in .github/health.json with their size: a new offender, or a listed one that
  grows, fails `check` (CI). The list only shrinks: `baseline` rewrites it with the current sizes but never raises one,
  and drops what is back within budget.
- almost every pull request touches the list, so git merges it with `merge` (merge driver declared in .gitattributes,
  set up once per clone, see CLAUDE.md): a budget both sides keep takes the lower value, an entry one side removed
  goes, an entry one side added stays.

Strings, comments and regular expressions are blanked before counting braces (tools/i18n_scan.py), so a brace in a text
is not a block. Python functions come from the syntax tree.
"""
from __future__ import annotations

import ast
import json
from html.parser import HTMLParser
import re
import sys
from pathlib import Path

import i18n_scan
import web

ROOT = Path(__file__).resolve().parent.parent
BASELINE = ROOT / ".github" / "health.json"
FILE_MAX = 600
FUNC_MAX = 80
FILES = ("src/**/*.cs", "src/**/*.js", "src/**/*.html", "tests/**/*.cs", "tests/**/*.mjs", "tests/**/*.py",
         "tools/**/*.py", "prototype/**/*.py")
SKIP = ("/obj/", "/bin/", "/node_modules/")


def blank(src: str, spans) -> str:
    """src with each (start, end) span replaced by spaces, line breaks kept."""
    out = list(src)
    for a, b in spans:
        for i in range(a, b):
            if out[i] != "\n":
                out[i] = " "
    return "".join(out)


def spans_cs(src: str) -> list[tuple[int, int]]:
    comments: list = []
    lits = i18n_scan.scan_cs(src, comments=comments)
    return [(x.start, x.end) for x in lits + comments]


def spans_js(src: str, start: int = 0, stop: int | None = None) -> list[tuple[int, int]]:
    comments: list = []
    regexes: list = []
    lits = i18n_scan.scan_js(src, start=start, stop=stop, comments=comments, regexes=regexes)
    return [(x.start, x.end) for x in lits + comments] + regexes


def block_end(code: str, open_at: int) -> int:
    """Index just past the brace closing the one at open_at (code already blanked)."""
    depth = 0
    for i in range(open_at, len(code)):
        if code[i] == "{":
            depth += 1
        elif code[i] == "}":
            depth -= 1
            if depth == 0:
                return i + 1
    return len(code)


def line_of(code: str, i: int) -> int:
    return code.count("\n", 0, i) + 1


# a method (not a type: a class or record with a primary constructor also has a name followed by « ( »)
CS_MEMBER = re.compile(r"^[ \t]+(?![^(\n]*\b(?:class|record|struct|interface)\s)"
                       r"(?:(?:public|private|internal|protected|static|async|override|virtual|sealed|unsafe|new)\s+)+"
                       # the return type: names, generics, arrays, nullables, or a tuple « ( … ) », which may span lines
                       r"(?:[\w<>\[\],.?]|\([^()]*\))(?:[\w<>\[\],.? ]|\([^()]*\))*?\s(\w+)\s*(?:<[^>]*>)?\s*\(", re.M)
JS_FUNC = re.compile(r"\bfunction\s+(\w+)\s*\(")


def functions_cs(src: str) -> list[tuple[str, int]]:
    code = blank(src, spans_cs(src))
    out = []
    for m in CS_MEMBER.finditer(code):
        brace, semi = code.find("{", m.end()), code.find(";", m.end())
        arrow = code.find("=>", m.end())
        if brace < 0 or (semi >= 0 and semi < brace) or (0 <= arrow < brace):
            continue                                   # abstract, interface or expression-bodied member: no block
        out.append((m.group(1), line_of(code, block_end(code, brace)) - line_of(code, m.start()) + 1))
    return out


def functions_js(src: str, start: int = 0, stop: int | None = None) -> list[tuple[str, int]]:
    code = blank(src, spans_js(src, start, stop))
    stop = len(code) if stop is None else stop
    out = []
    for m in JS_FUNC.finditer(code, start, stop):
        brace = code.find("{", m.end())
        out.append((m.group(1), line_of(code, block_end(code, brace)) - line_of(code, m.start()) + 1))
    return out


def functions_py(src: str) -> list[tuple[str, int]]:
    out = []

    def visit(node, prefix):
        for n in ast.iter_child_nodes(node):
            if isinstance(n, (ast.FunctionDef, ast.AsyncFunctionDef, ast.ClassDef)):
                name = prefix + n.name
                if not isinstance(n, ast.ClassDef):
                    out.append((name, n.end_lineno - n.lineno + 1))
                visit(n, name + ".")
    visit(ast.parse(src), "")
    return out


def measure(p: Path) -> tuple[int, list[tuple[str, int]]]:
    """(lines of the file, [(function, lines)]) — a page counts its scripts only."""
    src = p.read_text(encoding="utf-8")
    if p.suffix == ".cs":
        return src.count("\n") + 1, functions_cs(src)
    if p.suffix in (".js", ".mjs"):
        return src.count("\n") + 1, functions_js(src)
    if p.suffix == ".py":
        return src.count("\n") + 1, functions_py(src)
    funcs: list = []
    lines = 0
    for a, b in scripts(src):
        lines += src.count("\n", a, b) + 1
        funcs += functions_js(src, a, b)
    return lines, funcs


class _Scripts(HTMLParser):
    """Offsets of the contents of the <script> elements of a page (an HTML parser: any case, any attributes)."""

    def __init__(self, src: str):
        super().__init__(convert_charrefs=False)
        self.starts = [0] + [i + 1 for i, c in enumerate(src) if c == "\n"]
        self.spans: list[tuple[int, int]] = []
        self.open: int | None = None

    # HTMLParser keeps its own "offset" attribute: this one is named at
    def at(self) -> int:
        line, col = self.getpos()
        return self.starts[line - 1] + col

    def handle_starttag(self, tag, attrs):
        if tag == "script":
            self.open = self.at() + len(self.get_starttag_text() or "")

    def handle_endtag(self, tag):
        if tag == "script" and self.open is not None:
            self.spans.append((self.open, self.at()))
            self.open = None


def scripts(src: str) -> list[tuple[int, int]]:
    p = _Scripts(src)
    p.feed(src)
    p.close()
    return p.spans


def current(root: Path = ROOT) -> dict:
    """Offenders now: {"files": {path: lines}, "functions": {"path::name": lines}} (a name met twice: its largest)."""
    files, funcs = {}, {}
    # a generated page is not measured: its sources are (tools/web.py)
    for p in sorted({p for pat in FILES for p in root.glob(pat) if not any(s in "/" + str(p.relative_to(root)) + "/" for s in SKIP)
                     and str(p.relative_to(root)) not in web.GENERATED}):
        rel = str(p.relative_to(root))
        n, fs = measure(p)
        if n > FILE_MAX:
            files[rel] = n
        for name, k in fs:
            if k > FUNC_MAX:
                key = f"{rel}::{name}"
                funcs[key] = max(k, funcs.get(key, 0))
    return {"files": files, "functions": funcs}


def problems(now: dict, base: dict) -> list[str]:
    bad = []
    for kind, limit in (("files", FILE_MAX), ("functions", FUNC_MAX)):
        for k, n in sorted(now[kind].items()):
            was = base.get(kind, {}).get(k)
            if was is None:
                bad.append(f"{k}: {n} lines, budget {limit}: split it (a new offender is never listed)")
            elif n > was:
                bad.append(f"{k}: {n} lines, was {was}: it may only shrink (split before adding)")
    return bad


def load() -> dict:
    return json.loads(BASELINE.read_text(encoding="utf-8")) if BASELINE.exists() else {"files": {}, "functions": {}}


def baseline(now: dict, base: dict) -> dict:
    """The new list: current sizes, never above the listed ones; what is back within budget leaves it."""
    out = {}
    for kind in ("files", "functions"):
        out[kind] = {k: min(n, base.get(kind, {}).get(k, n)) for k, n in sorted(now[kind].items())}
    return out


def merged(base: dict, ours: dict, theirs: dict) -> dict:
    """Three-way merge of two lists: a budget both keep takes the lower value; an entry one side removed (back within
    budget, or its code gone) goes; an entry one side added stays."""
    out = {}
    for kind in ("files", "functions"):
        b, o, t = (x.get(kind, {}) for x in (base, ours, theirs))
        out[kind] = {k: min(o.get(k, t.get(k)), t.get(k, o.get(k))) for k in sorted(o.keys() | t.keys())
                     if (k in o and k in t) or k not in b}
    return out


def main(argv: list[str]) -> int:
    if argv[1:] == ["check"]:
        now, base = current(), load()
        bad = problems(now, base)
        for b in bad:
            print(f"::error::code health: {b}")
        smaller = [k for kind in ("files", "functions") for k, n in base.get(kind, {}).items() if now[kind].get(k, 0) < n]
        if smaller:
            print(f"{len(smaller)} listed item(s) shrank: run `python3 tools/health.py baseline` to lower the list")
        print(f"{len(now['files'])} file(s) over {FILE_MAX} lines, {len(now['functions'])} function(s) over {FUNC_MAX}" + (f"; {len(bad)} problem(s)" if bad else ""))
        return 1 if bad else 0
    if argv[1:] == ["baseline"]:
        out = baseline(current(), load())
        BASELINE.write_text(json.dumps(out, indent=1, sort_keys=True) + "\n", encoding="utf-8")
        print(f"{BASELINE.relative_to(ROOT)}: {len(out['files'])} file(s), {len(out['functions'])} function(s)")
        return 0
    if len(argv) == 5 and argv[1] == "merge":   # git merge driver: base, ours (written with the result), theirs
        base, ours, theirs = (json.loads(Path(p).read_text(encoding="utf-8")) for p in argv[2:])
        Path(argv[3]).write_text(json.dumps(merged(base, ours, theirs), indent=1, sort_keys=True) + "\n", encoding="utf-8")
        return 0
    if argv[1:] == ["report"]:
        now = current()
        for kind in ("files", "functions"):
            for k, n in sorted(now[kind].items(), key=lambda kv: -kv[1])[:15]:
                print(f"{n:6}  {k}")
        return 0
    print(__doc__)
    return 2


if __name__ == "__main__":
    sys.exit(main(sys.argv))
