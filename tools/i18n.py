"""Translation inventory. English is the source language of the interface (1.8.0): the English text is the key of the
dictionaries src/RecoPlus.Engine/french.json, german.json, spanish.json; a key may carry a context after "|"
("on|feminine": a text English writes alike and French does not), dropped when shown in English.

`inventory` lists:
- keys no code uses (tools/i18n_scan.py: string literals, HTML text and translated attributes, comments excluded):
  leftovers of removed or renamed texts;
- dictionaries out of step (a key missing in one language);
- texts of the code written as a French key of 1.7 (they would still render, through the reverse of french.json, but
  the code is English): none outside the files of DATA, whose French words are data.

`sort` puts each dictionary in the order of its keys (checked by tests/client/web.test.mjs): a new text then takes
its place among the others instead of the end of the file, where the texts of two PRs always conflict. It also ties the
French quotation marks to their words (non-breaking space, written \\u00a0 to stay visible): never alone at the end or
the start of a line, whoever renders the text (server, settings page, home script).

`compare BEFORE AFTER` checks two snapshots of the settings page taken with
`RP_SNAPSHOT=file.json TEST_ONLY='^snapshot' node configpage.test.mjs` (every text and readable attribute, in the four
languages, expert level, every card unfolded): a change of the keys must leave them identical, character for character.

Exit code 1 when a dictionary is out of step, holds a key no source uses, or a text of the code is a French key outside
DATA (checked in CI).
"""
from __future__ import annotations

import json
import sys
from pathlib import Path

import i18n_scan
import web

ROOT = Path(__file__).resolve().parent.parent
DICTS = {lang: ROOT / "src" / "RecoPlus.Engine" / f"{name}.json" for lang, name in (("fr", "french"), ("de", "german"), ("es", "spanish"))}
SOURCES = ("src/**/*.cs", "src/**/*.html", "src/**/*.js")
# keys used only through a text assembled at run time (none today: every key appears literally in the sources); a key
# added here says where it is built
RUNTIME: frozenset[str] = frozenset()
# files whose French words are data, not texts to translate: the only places a French key of 1.7 may stay in the code
DATA = {
    "src/RecoPlus.Engine/HomeRows.cs": "row ids registered with Home Screen Sections (« Films », « Tendances »)",
    "src/Jellyfin.Plugin.RecoPlus/Configuration/PluginConfiguration.Legacy.cs": "default titles written by 1.x, compared as data",
}


def load() -> dict[str, dict[str, str]]:
    return {lang: json.loads(p.read_text(encoding="utf-8")) for lang, p in DICTS.items()}


def source_texts() -> list[i18n_scan.Lit]:
    """Every text written in the sources (string literals, HTML text nodes and translated attributes), comments excluded."""
    files = sorted({p for pat in SOURCES for p in ROOT.glob(pat) if "/obj/" not in str(p) and "/bin/" not in str(p)
                    and str(p.relative_to(ROOT)) not in web.GENERATED})   # a generated page: its sources are read
    return [lit for p in files for lit in i18n_scan.scan_file(p, ROOT)]


def uses(lit: i18n_scan.Lit, keys, legacy=None) -> list[str]:
    """Keys a text of the sources is: the whole text (an HTML text node trimmed, as translateDom reads it), or each option
    label of a setting list `enum:Value=label,…` (configPage.html, translated option by option). `legacy` (French text →
    key) also counts a key still written in French."""
    def key(x: str) -> str | None:
        return x if x in keys else (legacy or {}).get(x)
    v = lit.value.strip() if lit.kind == "text" else lit.value
    if (k := key(v)) is not None:
        return [k]
    if lit.kind == "js" and v.startswith("enum:"):
        return [k for kv in (o.split("=", 1) for o in v[5:].split(",")) if len(kv) == 2 and (k := key(kv[1])) is not None]
    return []


def legacy_of(d: dict[str, dict[str, str]]) -> dict[str, str]:
    """French text → its English key (the French keys of 1.7, written with plain spaces inside « »)."""
    return {fr.replace("\u00a0", " "): en for en, fr in d["fr"].items() if fr not in d["fr"]}


def unused(d: dict[str, dict[str, str]], texts: list[i18n_scan.Lit]) -> list[str]:
    """Keys no code uses (leftovers of removed or renamed texts; a key only quoted in a comment or only part of a longer
    text counts as unused), except those built at run time."""
    legacy = legacy_of(d)
    used = {k for lit in texts for k in uses(lit, d["fr"], legacy)}
    return [k for k in d["fr"] if k not in RUNTIME and k not in used]


def still_french(d: dict[str, dict[str, str]], texts: list[i18n_scan.Lit]) -> list[i18n_scan.Lit]:
    """Texts of the code written as a French key of 1.7 (not as their English key)."""
    legacy = legacy_of(d)
    return [lit for lit in texts if uses(lit, {}, legacy)]


def out_of_step(d: dict[str, dict[str, str]]) -> list[str]:
    keys = set(d["fr"])
    return [f"{lang}: {k}" for lang in ("de", "es") for k in sorted(keys ^ set(d[lang]))]


def inventory() -> int:
    d = load()
    texts = source_texts()
    leftovers = unused(d, texts)
    step = out_of_step(d)
    french = still_french(d, texts)
    print(f"keys: {len(d['fr'])} (de {len(d['de'])}, es {len(d['es'])})")
    print(f"keys no code uses: {len(leftovers)}")
    for k in leftovers:
        print(f"  {k!r}")
    for s in step:
        print("out of step: " + s)
    by_file: dict[str, int] = {}
    for lit in french:
        by_file[lit.path] = by_file.get(lit.path, 0) + 1
    stray = [lit for lit in french if lit.path not in DATA]
    print(f"texts written as a French key: {len(french)}" + "".join(f"\n  {f}: {n}{'' if f in DATA else '  <- not data: switch to English'}" for f, n in sorted(by_file.items())))
    return 1 if step or leftovers or stray else 0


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


def typeset(text: str) -> str:
    """French text whose quotation marks keep their word: a non-breaking space inside « »."""
    return text.replace("« ", "«\u00a0").replace(" »", "\u00a0»")


def written(d: dict[str, str], french: bool) -> str:
    """A dictionary as its file holds it: keys in order, French quotation marks tied, non-breaking spaces visible."""
    d = {k: typeset(v) if french else v for k, v in sorted(d.items())}
    return json.dumps(d, ensure_ascii=False, indent=2).replace("\u00a0", "\\u00a0")


def sort() -> int:
    """Each dictionary in the order of its keys (code points): a new text takes its place among the others, instead of
    every PR adding its texts at the end of the same three files, where two of them always conflict."""
    for lang, path in DICTS.items():
        raw = path.read_text(encoding="utf-8")
        path.write_text(written(json.loads(raw), lang == "fr") + ("\n" if raw.endswith("\n") else ""), encoding="utf-8")
    print("dictionaries sorted")
    return 0


def main(argv: list[str]) -> int:
    if len(argv) == 2 and argv[1] == "inventory":
        return inventory()
    if len(argv) == 2 and argv[1] == "sort":
        return sort()
    if len(argv) == 4 and argv[1] == "compare":
        return compare(argv[2], argv[3])
    print(__doc__)
    return 2


if __name__ == "__main__":
    sys.exit(main(sys.argv))
