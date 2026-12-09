"""CHANGELOG.md (Keep a Changelog format): a version's section, for its release notes, and its check.

- `notes VERSION`: notes of this version's GitHub release — the Jellyfin window badge (compat.json), the version's
  section without its « Jellyfin A to B. » sentence (the badge says it), then the comparison link with the previous
  version (reference `[VERSION]: …` at the bottom of the file).
- `check VERSION`: the « Unreleased » section exists, the version has its dated section and its comparison reference.
- `collect`: the `Changelog:` lines of the PRs merged since the last release, sorted by heading according to the
  title's type (`feat` → Added, `fix` → Fixed, `security` → Security, the rest → Changed; `none` dropped), to review
  then paste into « Unreleased »; a single source, each PR's description (no conflict between parallel PRs).

VERSION: `1.7.0` or `1.7.0.0` (the fourth number, always 0, is the catalogue's).
"""
from __future__ import annotations

import json
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
HEAD = re.compile(r"^## \[(?P<v>[^\]]+)\](?: - (?P<date>\d{4}-\d{2}-\d{2}))?\s*$", re.M)


def short(version: str) -> str:
    """« 1.7.0.0 » → « 1.7.0 »."""
    parts = version.split(".")
    return ".".join(parts[:3]) if len(parts) == 4 and parts[3] == "0" else version


def section(text: str, version: str) -> str | None:
    """Body of the `## [version]` section (without the title), up to the next section or the references."""
    v = short(version)
    heads = list(HEAD.finditer(text))
    for i, m in enumerate(heads):
        if m.group("v") == v:
            end = heads[i + 1].start() if i + 1 < len(heads) else len(text)
            body = text[m.end():end]
            body = re.split(r"^## |^\[[^\]]+\]: ", body, maxsplit=1, flags=re.M)[0]
            return body.strip()
    return None


def link(text: str, version: str) -> str | None:
    m = re.search(rf"^\[{re.escape(short(version))}\]: (\S+)$", text, re.M)
    return m.group(1) if m else None


def notes(text: str, version: str, compat: dict) -> str:
    body = section(text, version)
    if body is None:
        raise SystemExit(f"CHANGELOG.md : pas de section [{short(version)}]")
    f, t = compat["from"], compat["to"]
    if not (re.fullmatch(r"\d+\.\d+", f) and re.fullmatch(r"\d+\.\d+", t)):
        raise SystemExit("compat.json : fenêtre mal formée")
    body = re.sub(rf"^Jellyfin {re.escape(f)} to {re.escape(t)}\. ", "", body)
    out = [f"![Jellyfin {f} to {t}](https://img.shields.io/badge/Jellyfin-{f}%E2%80%93{t}-00a4dc)", "", body]
    url = link(text, version)
    if url:
        out += ["", f"**Full changelog**: {url}"]
    return "\n".join(out) + "\n"


def check(text: str, version: str) -> list[str]:
    bad = []
    if not re.search(r"^## \[Unreleased\]\s*$", text, re.M):
        bad.append("pas de section [Unreleased]")
    m = next((h for h in HEAD.finditer(text) if h.group("v") == short(version)), None)
    if m is None:
        bad.append(f"pas de section [{short(version)}]")
    elif not m.group("date"):
        bad.append(f"section [{short(version)}] sans date (« ## [{short(version)}] - AAAA-MM-JJ »)")
    if link(text, version) is None:
        bad.append(f"pas de référence « [{short(version)}]: … » en bas du fichier")
    return bad


SECTIONS = {"feat": "Added", "fix": "Fixed", "security": "Security"}
ORDER = ("Added", "Changed", "Fixed", "Security")


def entry(title: str, body: str) -> tuple[str, str] | None:
    """(heading, line) of a PR, or None when it has nothing visible (`Changelog: none`, or no line)."""
    m = re.search(r"^Changelog:[ \t]*(\S.*)$", body or "", re.M | re.I)
    if not m or m.group(1).strip().lower().rstrip(".") == "none":
        return None
    kind = re.match(r"^([a-z]+)", title or "")
    return SECTIONS.get(kind.group(1) if kind else "", "Changed"), m.group(1).strip()


def collect(prs: list[dict]) -> str:
    """Markdown headings of the given PRs (title, body, number), in Keep a Changelog order."""
    by: dict[str, list[str]] = {}
    for pr in prs:
        e = entry(pr.get("title", ""), pr.get("body", ""))
        if e:
            by.setdefault(e[0], []).append(f"- {e[1]} (#{pr.get('number')})")
    return "\n\n".join(f"### {k}\n" + "\n".join(by[k]) for k in ORDER if k in by) + ("\n" if by else "")


def merged_since_last_release() -> list[dict]:
    import subprocess
    tag = subprocess.run(["gh", "release", "view", "--json", "publishedAt", "-q", ".publishedAt"],
                         capture_output=True, text=True, check=True).stdout.strip()
    out = subprocess.run(["gh", "pr", "list", "--state", "merged", "--base", "main", "--limit", "200", "--search",
                          f"merged:>={tag[:10]}", "--json", "number,title,body,mergedAt"],
                         capture_output=True, text=True, check=True).stdout
    return sorted((p for p in json.loads(out) if p["mergedAt"] > tag), key=lambda p: p["mergedAt"])


def main(argv: list[str]) -> int:
    if len(argv) == 2 and argv[1] == "collect":
        sys.stdout.write(collect(merged_since_last_release()))
        return 0
    if len(argv) != 3 or argv[1] not in ("notes", "check"):
        print(__doc__)
        return 2
    text = (ROOT / "CHANGELOG.md").read_text(encoding="utf-8")
    if argv[1] == "notes":
        sys.stdout.write(notes(text, argv[2], json.loads((ROOT / "compat.json").read_text(encoding="utf-8"))))
        return 0
    bad = check(text, argv[2])
    for b in bad:
        print(f"::error file=CHANGELOG.md::{b}")
    return 1 if bad else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
