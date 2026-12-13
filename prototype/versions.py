"""Another version of a title already watched (remake, reboot, new adaptation), as the engine finds it (OtherVersions.cs).

The same title, normalized, another year, not of the same saga, and a sign that it is the same work: a writer or a
creator in common, or the TMDb keyword « remake » or « reboot » (which also accepts a title that only begins with the
other one, and another original language).
"""
import unicodedata

MAX_WORDS = 8   # longest title prefix looked up, in words


def normalize(name) -> str:
    """Lowercase, without accents nor punctuation, « × » as x, without a year in the end (« Dune (2021) »)."""
    out = []
    for ch in unicodedata.normalize("NFD", name or ""):
        cat = unicodedata.category(ch)
        if cat == "Mn":
            continue
        out.append("x" if ch == "×" else ch.lower() if cat[0] == "L" or cat == "Nd" else " ")
    words = "".join(out).split()
    if len(words) > 1 and len(words[-1]) == 4 and all("0" <= c <= "9" for c in words[-1]):
        words.pop()
    return " ".join(words)


def _prefixes(n: str):
    """Shorter prefixes of a normalized title, in words: at least two, at most MAX_WORDS."""
    words = n.split(" ")
    return [" ".join(words[:k]) for k in range(2, min(len(words), MAX_WORDS + 1))]


def _remake(t) -> bool:
    return any((normalize(tag).split(" ") or [""])[-1] in ("remake", "reboot") for tag in t.tags)


def _authors(t) -> set:
    return {p.lower() for r in ("Writer", "Creator") for p in t.people.get(r, [])}


def _same_language(a, b) -> bool:
    return (a is None and b is None) or (a is not None and b is not None and a.lower() == b.lower())


def _same(c, w, remake) -> bool:
    return (c.id != w.id and c.year is not None and w.year is not None and c.year != w.year and not set(c.colls) & set(w.colls)
            and (remake or (_same_language(c.language, w.language) and bool(_authors(c) & _authors(w)))))


def other_versions(titles: dict, watched, candidates) -> dict:
    """Each candidate that is another version of a watched title → that title (the first by identifier on a tie)."""
    full, prefixes = {}, {}
    for i in sorted(set(watched)):
        w = titles.get(i)
        n = normalize(w.name) if w else ""
        if not n:
            continue
        full.setdefault(n, []).append(w)
        for p in _prefixes(n):
            prefixes.setdefault(p, []).append(w)
    found = {}
    for i in sorted(set(candidates)):
        c = titles.get(i)
        n = normalize(c.name) if c else ""
        if not n:
            continue
        remake = _remake(c)
        near = list(full.get(n, []))
        if remake:
            near += prefixes.get(n, []) + [w for p in _prefixes(n) for w in full.get(p, [])]
        match = sorted((w for w in near if _same(c, w, remake)), key=lambda w: w.id)
        if match:
            found[i] = match[0].id
    return found
