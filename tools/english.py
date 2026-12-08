"""English by default (CLAUDE.md): the comments of the code are written in English; French is a translation (README.fr,
the French wiki, french.json), not the language of the code.

`check` lists the comments that read as French, in every file of the code except those under PENDING: the parts not
switched yet (1.8.0, one pull request per domain). Each switch removes its entry; the list then goes away. Quoted text
(« … », "…", `…`) is left out before judging, so an English comment may quote a French text of the interface.

Exit code 1 when a comment outside PENDING reads as French (checked in CI).
"""
from __future__ import annotations

import ast
import io
import re
import sys
import tokenize
from pathlib import Path

import i18n_scan
import web

ROOT = Path(__file__).resolve().parent.parent
FILES = ("src/**/*.cs", "src/**/*.js", "src/**/*.html", "tests/**/*.cs", "tests/**/*.mjs", "tests/**/*.py", "tests/**/*.sh",
         "tools/**/*.py", "prototype/**/*.py", ".github/workflows/*.yml", "build.sh")
# parts still commented in French, switched one domain at a time; a path here is a prefix
PENDING = (
    "src/Jellyfin.Plugin.RecoPlus/Api/",
    "src/Jellyfin.Plugin.RecoPlus/Configuration/",
    "src/Jellyfin.Plugin.RecoPlus/Data/",
    "src/Jellyfin.Plugin.RecoPlus/Integration/",
    "src/Jellyfin.Plugin.RecoPlus/Seerr/",
    "src/Jellyfin.Plugin.RecoPlus/Service/",
    "src/Jellyfin.Plugin.RecoPlus/Tasks/",
    "src/Jellyfin.Plugin.RecoPlus/Plugin",          # Plugin.cs, PluginServiceRegistrator.cs
    "src/Jellyfin.Plugin.RecoPlus/I18n.cs",
    "tests/client/",
    "tests/integration/",
)
# words of French that English does not use (« on », « plus », « a » are left out: English has them too)
FRENCH_WORDS = frozenset("le la les des une est sont pour dans qui que sans avec sur pas aux au du de cette chaque puis où "
                         "être ne ni très aussi déjà selon lorsque quand comme mais donc par sa son ses leur ou il elle "
                         "nous vous ces cet et".split())
# English function words: a comment with none of them and an accented word reads as French (« Série. », « Nom affiché. »)
ENGLISH_WORDS = frozenset("the a an of to and or is are in on at for with from by as it its this that be not no".split())
QUOTED = re.compile(r"«[^»]*»|“[^”]*”|\"[^\"\n]*\"|`[^`\n]*`")
ACCENT = re.compile(r"[àâçéèêëîïôûùüÿœÀÂÇÉÈÊËÎÏÔÛÙÜŸŒ]")


def french(text: str) -> bool:
    """A comment reads as French (quoted text left out): two French function words, one with an accented letter, or an
    accented word without any English function word (a short comment: « Série. »)."""
    t = re.sub(r"\bet al\b", " ", QUOTED.sub(" ", text))
    tokens = re.findall(r"[a-zàâçéèêëîïôûùüÿœ]+", t.lower())
    words = {w for w in tokens if w in FRENCH_WORDS}
    accented = bool(ACCENT.search(t))
    return len(words) >= 2 or (len(words) >= 1 and accented) or (accented and not any(w in ENGLISH_WORDS for w in tokens))


def hash_comments(src: str, python: bool) -> list[tuple[int, str]]:
    """(line, text) of the # comments and docstrings of a Python file (tokenized: a # inside a string is no comment) or of
    the # comments of a YAML or shell file (at the start of a line or after a space, outside quotes)."""
    if python:
        found = [(t.start[0], t.string) for t in tokenize.generate_tokens(io.StringIO(src).readline) if t.type == tokenize.COMMENT]
        # docstrings are the documentation of a Python module, class or function
        for node in ast.walk(ast.parse(src)):
            if isinstance(node, (ast.Module, ast.ClassDef, ast.FunctionDef, ast.AsyncFunctionDef)) and (doc := ast.get_docstring(node)):
                found.append((node.body[0].lineno, doc))
        return sorted(found)
    out = []
    for n, line in enumerate(src.splitlines(), 1):
        quote = ""
        for i, c in enumerate(line):
            if quote:
                quote = "" if c == quote else quote
            elif c in "'\"":
                quote = c
            elif c == "#" and (i == 0 or line[i - 1] in " \t"):
                out.append((n, line[i:]))
                break
    return out


def comments(p: Path) -> list[tuple[int, str]]:
    src = p.read_text(encoding="utf-8")
    if p.suffix in (".py", ".yml", ".sh"):
        return hash_comments(src, p.suffix == ".py")
    found: list[i18n_scan.Lit] = []
    i18n_scan.scan_file(p, ROOT, found)
    return [(src.count("\n", 0, c.start) + 1, c.value) for c in found]


def check(root: Path = ROOT) -> list[str]:
    files = sorted({p for pat in FILES for p in root.glob(pat) if str(p.relative_to(root)) not in web.GENERATED
                    if not any(x in p.parts for x in ("obj", "bin", "node_modules"))})
    bad = []
    for p in files:
        rel = str(p.relative_to(root))
        if rel.startswith(PENDING):
            continue
        for line, text in comments(p):
            if french(text):
                bad.append(f"{rel}:{line}: {' '.join(text.split())[:100]}")
    return bad


def main(argv: list[str]) -> int:
    if argv[1:] != ["check"]:
        print(__doc__)
        return 2
    bad = check()
    for b in bad:
        print(f"::error::comment in French (the code is commented in English): {b}")
    print("every comment outside PENDING is in English" if not bad else f"{len(bad)} comment(s) in French")
    return 1 if bad else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
