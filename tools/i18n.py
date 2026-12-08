"""Translation inventory, ahead of switching the source language of the interface from French to English (1.8.0).

`inventory` lists, from the dictionaries (src/RecoPlus.Engine/english.json, german.json, spanish.json, keyed by the
French source text):
- collisions: several French keys with the same English text. Once English is the key they would merge; harmless when
  German and Spanish agree too, otherwise they need a context (gender agreement: « coupé » / « coupée » → "off"), or
  they reveal two wordings of one setting that the charter wants unified;
- keys no code uses (tools/i18n_scan.py: string literals, HTML text and translated attributes, comments excluded):
  leftovers of removed or renamed texts (216 removed on 2026-12-08, then 32 that only a comment or a longer text held);
- dictionaries out of step (a key missing in one language).

`compare BEFORE AFTER` checks two snapshots of the settings page taken with
`RP_SNAPSHOT=file.json TEST_ONLY='^snapshot' node configpage.test.mjs` (every text and readable attribute, in the four
languages, expert level, every card unfolded): the switch must leave them identical, character for character.

Exit code 1 when a dictionary is out of step or holds a key no source uses (checked in CI: no leftover translations);
collisions are reported for the switch, not failed.
"""
from __future__ import annotations

import collections
import json
import sys
from pathlib import Path

import i18n_scan

ROOT = Path(__file__).resolve().parent.parent
DICTS = {lang: ROOT / "src" / "RecoPlus.Engine" / f"{name}.json" for lang, name in (("en", "english"), ("de", "german"), ("es", "spanish"))}
SOURCES = ("src/**/*.cs", "src/**/*.html", "src/**/*.js")
# keys used only through a text assembled at run time (none today: every key appears literally in the sources); a key
# added here says where it is built
RUNTIME: frozenset[str] = frozenset()


def load() -> dict[str, dict[str, str]]:
    return {lang: json.loads(p.read_text(encoding="utf-8")) for lang, p in DICTS.items()}


def collisions(d: dict[str, dict[str, str]]) -> list[dict]:
    """French keys sharing one English text, and whether German and Spanish agree (then merging loses nothing)."""
    by = collections.defaultdict(list)
    for fr, en in d["en"].items():
        by[en].append(fr)
    out = []
    for en, frs in sorted(by.items()):
        if len(frs) > 1:
            same = all(len({d[lang].get(fr) for fr in frs}) == 1 for lang in ("de", "es"))
            out.append({"en": en, "fr": frs, "de": [d["de"].get(f) for f in frs], "es": [d["es"].get(f) for f in frs], "lossless": same})
    return out


def source_texts() -> list[i18n_scan.Lit]:
    """Every text written in the sources (string literals, HTML text nodes and translated attributes), comments excluded."""
    files = sorted({p for pat in SOURCES for p in ROOT.glob(pat) if "/obj/" not in str(p) and "/bin/" not in str(p)})
    return [lit for p in files for lit in i18n_scan.scan_file(p, ROOT)]


def uses(lit: i18n_scan.Lit, keys) -> list[str]:
    """Keys a text of the sources is: the whole text (an HTML text node trimmed, as translateDom reads it), or each option
    label of a setting list `enum:Value=label,…` (configPage.html, translated option by option)."""
    v = lit.value.strip() if lit.kind == "text" else lit.value
    if v in keys:
        return [v]
    if lit.kind == "js" and v.startswith("enum:"):
        return [kv[1] for kv in (o.split("=", 1) for o in v[5:].split(",")) if len(kv) == 2 and kv[1] in keys]
    return []


def unused(d: dict[str, dict[str, str]], texts: list[i18n_scan.Lit]) -> list[str]:
    """Keys no code uses (leftovers of removed or renamed texts; a key only quoted in a comment or only part of a longer
    text counts as unused), except those built at run time."""
    used = {k for lit in texts for k in uses(lit, d["en"])}
    return [k for k in d["en"] if k not in RUNTIME and k not in used]


def out_of_step(d: dict[str, dict[str, str]]) -> list[str]:
    keys = set(d["en"])
    return [f"{lang}: {k}" for lang in ("de", "es") for k in sorted(keys ^ set(d[lang]))]


def inventory() -> int:
    d = load()
    col = collisions(d)
    leftovers = unused(d, source_texts())
    step = out_of_step(d)
    print(f"keys: {len(d['en'])} (de {len(d['de'])}, es {len(d['es'])})")
    print(f"collisions: {len(col)} ({sum(c['lossless'] for c in col)} lossless)")
    for c in col:
        print(f"  {c['en']!r} <= {c['fr']} | de {c['de']} | es {c['es']}{'' if c['lossless'] else '  -> needs a context or one wording'}")
    print(f"keys no code uses: {len(leftovers)}")
    for k in leftovers:
        print(f"  {k!r}")
    for s in step:
        print("out of step: " + s)
    return 1 if step or leftovers else 0


def compare(before: str, after: str) -> int:
    """Two page snapshots (RP_SNAPSHOT of tests/client/configpage.test.mjs): every text of every language identical."""
    a, b = (json.loads(Path(x).read_text(encoding="utf-8")) for x in (before, after))
    bad = 0
    for lang in sorted(set(a) | set(b)):
        x, y = a.get(lang, []), b.get(lang, [])
        for i, (u, v) in enumerate(zip(x, y)):
            if u != v:
                bad += 1
                if bad <= 20:
                    print(f"{lang} #{i}: {u!r} -> {v!r}")
        if len(x) != len(y):
            bad += 1
            print(f"{lang}: {len(x)} texts -> {len(y)}")
    print("identical" if not bad else f"{bad} difference(s)")
    return 1 if bad else 0


def main(argv: list[str]) -> int:
    if len(argv) == 2 and argv[1] == "inventory":
        return inventory()
    if len(argv) == 4 and argv[1] == "compare":
        return compare(argv[2], argv[3])
    print(__doc__)
    return 2


if __name__ == "__main__":
    sys.exit(main(sys.argv))
