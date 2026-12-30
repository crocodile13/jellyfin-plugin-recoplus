"""A title's origin and an account's familiarity with it, like Origin.cs."""
from collections import defaultdict


def origin_keys(t) -> list:
    """Origins of a title like Origin.Keys: "l:fr" (original language) and "c:france" (production country)."""
    res = []
    lang = (t.language or "").strip().lower()
    if len(lang) >= 2:
        res.append("l:" + lang[:2])
    for c in t.countries or []:
        k = "c:" + (c or "").strip().lower()
        if len(k) > 2 and k not in res:
            res.append(k)
    return res


UNKNOWN = 5.0   # virtual liked titles of no origin


def origin_deviation(ds, user, liked: dict, cands, prior) -> dict:
    """Like Origin.Deviation: the account's familiarity with each candidate's origin, minus the candidates' mean."""
    h, total = defaultdict(float), 0.0
    for t, s in liked.items():
        if t not in ds.titles:
            continue
        ks = origin_keys(ds.titles[t])
        if not ks:
            continue
        total += s
        for k in ks:
            h[k] += s
    homes = []
    for x in (ds.meta.get("home_origins") or {}).get(user) or []:
        x = (x or "").strip().lower()
        if len(x) > 2 and x not in homes:
            homes.append(x)
    p = max(0.0, prior)
    denom = total + (p + UNKNOWN if homes else 0.0)
    if not denom > 0:
        return {c: 0.0 for c in cands}

    def fam(k):
        return (h.get(k, 0.0) + (p if k in homes else 0.0)) / denom
    f = {}
    for c in cands:
        ks = origin_keys(ds.titles[c]) if c in ds.titles else []
        if ks:
            f[c] = max([0.0] + [fam(k) for k in ks])
    mean = sum(f.values()) / len(f) if f else 0.0
    return {c: (f[c] - mean if c in f else 0.0) for c in cands}
