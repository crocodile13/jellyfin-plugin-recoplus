"""Realistic bench: about thirty accounts generated (fixed seed: reproducible) from mixed profiles, with varied
behaviours, and an objective measure besides the human reading.

Each account has a mix of tastes (universes of universes.py, with weights), an activity level, a share of plays
outside its taste (the noise), drops, favourites, « I don't like », series devoured or dropped, a history spread over
more than a year. Special cases: bulk import (« mark as watched » on a list at once), shared family account, changing
taste, favourites only (watched elsewhere).

Measure: the last 3 titles really watched by each account are kept out of the simulated history; after the
computation, at which rank did Reco+ offer them? Compared with a « what the household watches » baseline (popularity),
computed here on the same data. Plus the share of the start of « For you » that falls within the account's taste.
"""
from __future__ import annotations

import random

from universes import U

# (name, universes and weights, activity: titles watched, noise: share outside its taste)
PROFILES = [
    ("otaku", {"ghibli_anime": .8, "scifi": .2}),
    ("pixar", {"famille": .85, "comedie": .15}),
    ("marvel", {"superheros": .6, "action": .3, "scifi": .1}),
    ("frissons", {"horreur": .75, "polar": .25}),
    ("polar", {"polar": .7, "drame": .2, "coree": .1}),
    ("cinephile", {"drame": .35, "coree": .25, "cinema_fr": .25, "polar": .15}),
    ("sf", {"scifi": .7, "fantasy": .2, "superheros": .1}),
    ("fantasy", {"fantasy": .7, "famille": .15, "scifi": .15}),
    ("romcom", {"romance": .6, "comedie": .3, "drame": .1}),
    ("sitcom", {"comedie": .8, "romance": .2}),
    ("docu", {"documentaire": .8, "drame": .2}),
    ("francophile", {"cinema_fr": .7, "comedie": .2, "drame": .1}),
    ("kdrama", {"coree": .7, "romance": .3}),
]
LEVELS = {"gros": (34, .08), "moyen": (16, .12), "petit": (6, .15)}
HOLDOUT = 3


def _pool(weights):
    items = []
    for u, w in weights.items():
        for t, y, k in U[u]:
            items.append((t, y, k, u, w))
    return items


def _pick(rng, weights, n, exclude):
    """n titles drawn by the universes' weights (no duplicate)."""
    pool = [x for x in _pool(weights) if (x[0], x[1]) not in exclude]
    out = []
    while pool and len(out) < n:
        tot = sum(x[4] for x in pool)
        r, acc = rng.random() * tot, 0.0
        for i, x in enumerate(pool):
            acc += x[4]
            if acc >= r:
                out.append(x)
                exclude.add((x[0], x[1]))
                pool = [p for p in pool if (p[0], p[1]) != (x[0], x[1])]
                break
    return out


def _account(rng, weights, n, noise, span=400, start=2):
    """Historique d'un compte : (watched, episodes, abandoned, favorites, dislikes, holdout)."""
    taken: set = set()
    liked = _pick(rng, weights, n + HOLDOUT, taken)
    others = {u: 1.0 for u in U if u not in weights}
    noisy = _pick(rng, others, max(1, round(n * noise)), taken) if others else []
    # dates: more recent ones denser; those set aside are the most recent
    days = sorted((start + span * (rng.random() ** 1.6) for _ in liked), reverse=True)
    liked = list(zip(liked, days))
    holdout = [x for x, _ in liked[-HOLDOUT:]]
    liked = liked[:-HOLDOUT]
    watched, episodes, abandoned, favorites, dislikes = [], [], [], [], []
    for (t, y, k, u, w), d in liked:
        r = rng.random()
        if k == "s":
            if r < .2:
                episodes.append((t, rng.choice([1, 2]), round(d) + 35))      # dropped after 1-2 episodes, long ago
            elif r < .5:
                episodes.append((t, rng.randint(3, 7), round(d)))            # en cours
            else:
                watched.append((t, round(d)))                                # devoured
        elif r < .1:
            abandoned.append((t, round(rng.uniform(.1, .5), 2), round(d) + 35))
        else:
            watched.append((t, round(d)))
        if rng.random() < .12:
            favorites.append(t)
    for (t, y, k, u, w) in noisy:
        d = round(start + span * rng.random())
        if rng.random() < .5:
            (abandoned if k == "m" else episodes).append((t, .2, d + 35) if k == "m" else (t, 1, d + 35))
            if rng.random() < .4:
                dislikes.append(t)
        else:
            watched.append((t, d))
    return watched, episodes, abandoned, favorites, dislikes, [(t, y, k) for t, y, k, u, w in holdout]


def personas(seed=20261123):
    """Generated accounts: each profile as a heavy and a light viewer, plus special cases."""
    rng = random.Random(seed)
    out = {}
    for name, weights in PROFILES:
        for level in ("gros", "petit") if name in ("otaku", "polar", "pixar", "sf", "romcom", "docu") else ("moyen",):
            n, noise = LEVELS[level]
            w, e, a, f, dl, h = _account(rng, weights, n, noise)
            out[f"b_{name}_{level}"] = {
                "attendu": "goûts : " + ", ".join(f"{u} {round(p * 100)} %" for u, p in weights.items()),
                "univers": weights, "watched": w, "episodes": e, "abandoned": a, "favorites": f, "dislikes": dl, "holdout": h,
            }
    # bulk import: 12 titles marked watched at once (dates unknown), then a few real plays
    w, e, a, f, dl, h = _account(rng, {"polar": .6, "drame": .4}, 16, .05)
    bulk = [t for t, _ in w[:12]]
    out["b_import_masse"] = {"attendu": "polar et drame ; 12 titres importés d'un coup comptent comme des goûts anciens",
                             "univers": {"polar": .6, "drame": .4}, "watched": [(t, 300) for t in bulk] + w[12:], "episodes": e,
                             "abandoned": a, "favorites": f, "dislikes": dl, "holdout": h, "bulk": bulk}
    # shared family account: children and parents on the same account
    mix = {"famille": .5, "horreur": .25, "romance": .25}
    w, e, a, f, dl, h = _account(rng, mix, 24, .05)
    out["b_famille_partagee"] = {"attendu": "mélange enfants (famille) et parents (horreur, romance) : les deux doivent apparaître",
                                 "univers": mix, "watched": w, "episodes": e, "abandoned": a, "favorites": f, "dislikes": dl, "holdout": h}
    # changing taste: crime long ago, anime for two months
    w1, e1, a1, f1, d1, _ = _account(rng, {"polar": 1.0}, 12, 0, span=200, start=200)
    w2, e2, a2, f2, d2, h2 = _account(rng, {"ghibli_anime": 1.0}, 8, 0, span=50, start=2)
    out["b_gout_change"] = {"attendu": "polar ancien, anime récent : l'anime doit dominer le début, le polar rester présent",
                            "univers": {"ghibli_anime": .7, "polar": .3}, "watched": w1 + w2, "episodes": e1 + e2, "abandoned": a1 + a2,
                            "favorites": f1 + f2, "dislikes": d1 + d2, "holdout": h2}
    # favourites only: liked elsewhere, nothing watched here
    fav = [t for t, y, k, u, w in _pick(rng, {"scifi": .6, "fantasy": .4}, 8, set())]
    out["b_favoris_seuls"] = {"attendu": "science-fiction et fantasy aimées ailleurs (favoris seulement)",
                              "univers": {"scifi": .6, "fantasy": .4}, "watched": [], "episodes": [], "abandoned": [], "favorites": fav,
                              "dislikes": [], "holdout": []}
    return out


def universe_of():
    """Title → universes it belongs to."""
    res: dict = {}
    for u, items in U.items():
        for t, y, k in items:
            res.setdefault(t, set()).add(u)
    return res
