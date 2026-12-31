"""Leftovers of what was removed or renamed, that nothing else would notice. `python3 tools/leftovers.py check` (CI) fails on:

- a name quoted in the documentation (between backticks: file, command, setting, class, method) that the repository no
  longer holds;
- a CSS class of our pages (rp-…, recoplus…) that no markup nor script uses;
- a documentation comment left alone in the C# code (its member moved or gone: another summary or a blank line follows).

Unused translations are found by tools/i18n.py, unused names of the page modules by ESLint.
"""
from __future__ import annotations

import re
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
WEB = ROOT / "src" / "Jellyfin.Plugin.RecoPlus" / "Web"
GENERATED = ("configPage.html", "client.js")   # tools/web.py: their sources are read
DOCS = ("CLAUDE.md", "CONTRIBUTING.md", "README.md", "README.fr.md", "docs/*.md")
CODE = (".cs", ".js", ".mjs", ".py", ".html", ".yml", ".json", ".csproj", ".css", ".sh", ".props", ".xml")
# names of other projects, or that exist only outside the repository: quoted on purpose
ELSEWHERE = {
    "MonitorLiveUpdatedSectionsForUser": "Home Screen Sections", "pageHash": "Home Screen Sections",
    "GetCachedSectionsForUser": "Home Screen Sections", "ModularHomeSettings.json": "Home Screen Sections",
    "Sessions": "Jellyfin", "apphost.js": "jellyfin-web", "appName": "jellyfin-web", "appVersion": "jellyfin-web",
    "emby-slider": "jellyfin-web", "selectArrow": "jellyfin-web",
    "log-failed": "GitHub CLI", "jellyfin-plugin-recoplus.wiki.git": "the wiki's repository",
    "integration-12.4-eco": "an artifact of the integration run", "editorconfig": "planned (code charter)",
}


def quoted(text: str) -> set[str]:
    """Names between backticks (a quote may go on to the next line), fenced blocks left out: identifiers, paths and options
    of at least four characters; one cut by a placeholder (« plugins/RecoPlus_<version> ») is not a whole name."""
    paragraphs = re.sub(r"```.*?```", "", text, flags=re.S).split("\n\n")
    spans = (m for p in paragraphs for m in re.findall(r"`([^`]+)`", p))
    words = (w.strip("./-") for m in spans for w in re.findall(r"[A-Za-z_.][\w./-]{3,}(?![\w./-]|[<{*…])", re.sub(r"<[^<>]*>", "<", m)))
    return {w for w in words if len(w) >= 4}


def gone(names: set[str], files: list[str], code: str) -> list[str]:
    """Names found neither in a path nor in the code; `Type.Member` is known by its member."""
    def known(w: str) -> bool:
        last = re.split(r"[./]", w)[-1]
        return w in ELSEWHERE or w in code or any(w in f for f in files) or w.rsplit("/", 1)[-1] in ELSEWHERE \
            or ("/" not in w and (last in ELSEWHERE or re.search(rf"\b{re.escape(last)}\b", code) is not None))
    return sorted(w for w in names if not known(w))


def styles(name: str, text: str) -> list[str]:
    """The CSS of a page (its style elements) or of a script (rules written in its strings)."""
    if name.endswith(".js"):
        return re.findall(r"['\"`]([^'\"`\n]*\.[A-Za-z][^'\"`\n]*\{[^'\"`\n]*)['\"`]", text)
    return re.findall(r"<style[^>]*>(.*?)</style>", text, flags=re.S)


def unused_classes(pages: dict[str, str]) -> list[str]:
    """Our classes that have a rule but that no markup nor script names; « rp-lvl-' + n » names every rp-lvl-…"""
    defined = {c for name, text in pages.items() for css in styles(name, text)
               for selector in re.findall(r"([^{}]+)\{", re.sub(r"/\*.*?\*/", "", css, flags=re.S))
               for c in re.findall(r"\.((?:rp-|recoplus)[\w-]*)", selector)}
    rest = "\n".join(re.sub(r"<style[^>]*>.*?</style>", "", text, flags=re.S) for text in pages.values())
    # a rule written in a string of a script is not a use of its class
    for name, text in pages.items():
        for css in styles(name, text) if name.endswith(".js") else ():
            rest = rest.replace(css, "")
    built = tuple(re.findall(r"((?:rp-|recoplus)[\w-]*-)['\"`]\s*\+", rest))
    return sorted(c for c in defined if not re.search(rf"(?<![\w-]){re.escape(c)}(?![\w-])", rest) and not (built and c.startswith(built)))


def orphan_docs(text: str) -> list[int]:
    """Lines (from 1) of the summaries that document nothing: another summary or a blank line follows their comment."""
    lines, out = [x.strip() for x in text.split("\n")], []
    for i, line in enumerate(lines):
        if line.startswith("/// <summary>"):
            j = i + 1
            while j < len(lines) and lines[j].startswith("///") and not lines[j].startswith("/// <summary>"):
                j += 1
            if j >= len(lines) or not lines[j] or lines[j].startswith("/// <summary>"):
                out.append(i + 1)
    return out


def check() -> int:
    files = subprocess.run(["git", "ls-files"], cwd=ROOT, capture_output=True, text=True, check=True).stdout.split("\n")
    texts = {f: (ROOT / f).read_text(encoding="utf-8", errors="ignore") for f in files if f.endswith(CODE) and (ROOT / f).is_file()}
    code = "\n".join(t for f, t in texts.items() if f != "tools/leftovers.py")
    bad = [f"{p.relative_to(ROOT)}: `{w}` is no longer in the repository" for pat in DOCS for p in sorted(ROOT.glob(pat))
           for w in gone(quoted(p.read_text(encoding="utf-8")), files, code)]
    pages = {str(p.relative_to(WEB)): p.read_text(encoding="utf-8") for p in sorted(WEB.rglob("*")) if p.suffix in (".js", ".html") and p.name not in GENERATED}
    bad += [f"Web: the CSS class .{c} is used nowhere" for c in unused_classes(pages)]
    bad += [f"{f}:{n}: this summary documents nothing" for f, t in texts.items() if f.endswith(".cs") for n in orphan_docs(t)]
    for b in bad:
        print(f"::error::leftover: {b}")
    print("no leftover" if not bad else f"{len(bad)} leftover(s)")
    return 1 if bad else 0


if __name__ == "__main__":
    if sys.argv[1:] != ["check"]:
        sys.exit(__doc__)
    sys.exit(check())
