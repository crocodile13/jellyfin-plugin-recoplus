"""Loading of the export and building of the user × title interactions.

A "title" is a movie or a series. The episode history is aggregated per series."""
from __future__ import annotations

import gzip
import json
import math
from collections import defaultdict
from dataclasses import dataclass, field
from datetime import datetime, timezone

DAY = 86400.0



BULK_MIN_TITLES, BULK_GAP = 4, 120.0   # titles marked watched in bulk: at least this many, at most this many seconds apart


def mark_backfill(h: dict) -> int:
    """Unknown date: watched without any date, or marked "watched" in bulk (≥ 4 titles less than 2 min apart)."""
    n = 0
    xs = list(h.values())
    for x in xs:
        if (x.played or x.episodes > 0) and not x.start and not x.last and not x.backfill:
            x.backfill = True
            n += 1
    seen = sorted((x for x in xs if (x.played or x.episodes > 0) and x.start), key=lambda x: (x.start, x.title))
    i = 0
    while i < len(seen):
        j = i
        while j + 1 < len(seen) and seen[j + 1].start - seen[j].start <= BULK_GAP:
            j += 1
        if j - i + 1 >= BULK_MIN_TITLES:
            for k in range(i, j + 1):
                if not seen[k].backfill:
                    seen[k].backfill = True
                    n += 1
        i = j + 1
    # cluster of end dates ("mark as watched" on started titles): the known start, otherwise unknown date
    ends = sorted((x for x in xs if (x.played or x.episodes > 0) and x.last and not x.backfill), key=lambda x: (x.last, x.title))
    i = 0
    while i < len(ends):
        j = i
        while j + 1 < len(ends) and ends[j + 1].last - ends[j].last <= BULK_GAP:
            j += 1
        if j - i + 1 >= BULK_MIN_TITLES:
            for k in range(i, j + 1):
                x = ends[k]
                if x.start and x.start < x.last - BULK_GAP:
                    x.last = x.start
                else:
                    x.backfill = True
                    n += 1
        i = j + 1
    return n

def ts(s: str | None) -> float | None:
    if not s:
        return None
    s = s.replace("Z", "+00:00")
    if " " in s and "T" not in s:
        s = s.replace(" ", "T")
    try:
        d = datetime.fromisoformat(s)
    except ValueError:
        d = datetime.fromisoformat(s[:19])
    if d.tzinfo is None:
        d = d.replace(tzinfo=timezone.utc)
    return d.timestamp()


@dataclass
class Title:
    id: str
    kind: str                     # Movie | Series
    name: str
    year: int | None
    genres: list
    tags: list
    studios: list
    people: dict
    community: float | None
    added: float | None
    n_episodes: int = 0
    colls: list = field(default_factory=list)   # collections Jellyfin contenant ce titre
    released: float | None = None               # release date (not the date added)
    critic: float | None = None                 # critics' rating, 0-100
    countries: list = field(default_factory=list)
    language: str | None = None                 # langue originale (ISO 639-1)
    votes: int | None = None                    # votes behind the community rating (TMDb)

    def release_key(self) -> tuple:
        """Order of the parts of a saga: release date, otherwise the middle of the year, then name and identifier."""
        when = self.released
        if when is None:
            when = datetime(self.year, 7, 1, tzinfo=timezone.utc).timestamp() if self.year and 1 <= self.year <= 9999 else math.inf
        return when, self.name, self.id


@dataclass
class Interaction:
    """Ce qu'un utilisateur a fait d'un titre."""
    title: str
    start: float                  # premier contact (date)
    last: float                   # last activity
    completion: float             # 0..1 (movie: watched=1 / position; series: share of episodes watched)
    played: bool                  # movie watched, or at least one episode watched
    episodes: int = 0             # episodes watched (series)
    plays: int = 0
    fav: bool = False
    requested: float = 0.0        # demande Seerr (date), 0 sinon
    watchlisted: float = 0.0      # Seerr watchlist (date), 0 otherwise
    rewatch: float = 0.0          # revisionnage 0..1
    fav_seasons: int = 0          # seasons in favorites (series)
    fav_episodes: int = 0         # episodes in favorites (series)
    rating: float | None = None   # note explicite -1..+1
    hidden: bool = False          # hidden ("not interested")
    hours: float = 0.0            # series: hours watched (0 = unknown)
    backfill: bool = False        # unknown date (watched without a date, marked in bulk)


@dataclass
class Dataset:
    titles: dict
    users: dict = field(default_factory=dict)      # user -> {title_id: Interaction}
    meta: dict = field(default_factory=dict)


def movie_rewatch(plays) -> float:
    """Like the plugin (HistoryMath): 2 plays = 0.5; 3 and more = 1."""
    plays = plays or 0
    return min(1.0, (plays - 1) / 2.0) if plays >= 2 else 0.0


def likes_rating(x):
    """Jellyfin thumb → -1/+1 (the 0-10 rating is not exported)."""
    lk = x.get("likes")
    return None if lk is None else (1.0 if lk else -1.0)


def load(path: str) -> Dataset:
    d = json.load(gzip.open(path))
    titles = {}
    for i in d["items"]:
        titles[i["id"]] = Title(i["id"], i["type"], i["name"] or "", i.get("year"), i.get("genres") or [],
                                i.get("tags") or [], i.get("studios") or [], i.get("people") or {},
                                i.get("community"), ts(i.get("added")),
                                released=ts(i.get("premiere")), critic=i.get("critic"),
                                countries=i.get("countries") or [], language=i.get("language"))
    for c in d.get("collections", []):
        for k in c["items"]:
            if k in titles:
                titles[k].colls.append(c["id"])
    ep_series = {}
    ep_hours = defaultdict(list)
    for e in d["episodes"]:
        ep_series[e["id"]] = e["series"]
        if e["series"] in titles:
            titles[e["series"]].n_episodes += 1
        if e.get("runtime"):
            ep_hours[e["series"]].append(e["runtime"] / 36e9)
    mean_hours = {k: sum(v) / len(v) for k, v in ep_hours.items()}
    # first contact per (user, title) from the Playback Reporting sessions; an old file (replaced by
    # Radarr/Sonarr, new id) is attached to the current title by its name, if it is unique (like the plugin)
    def norm(n):
        import unicodedata
        n = unicodedata.normalize("NFD", (n or "").strip())
        return " ".join("".join(c for c in n if unicodedata.category(c) != "Mn").lower().split())
    by_name = {}
    for t in titles.values():
        k = (t.kind, norm(t.name))
        by_name[k] = None if k in by_name else t.id
    import re
    ep_re = re.compile(r"^(?P<series>.+?) - s\d+e\d+(?: - .*)?$")
    first_seen = {}
    for s in d.get("sessions", []):
        tid = ep_series.get(s["id"], s["id"])
        if tid not in titles and s.get("name"):
            if s["type"] == "Movie":
                tid = by_name.get(("Movie", norm(s["name"]))) or tid
            elif s["type"] == "Episode" and (m := ep_re.match(s["name"])):
                tid = by_name.get(("Series", norm(m.group("series")))) or tid
        t = ts(s["at"])
        if t and tid in titles:
            k = (s["user"], tid)
            first_seen[k] = min(first_seen.get(k, t), t)
    users = {}
    for a in d["accounts"]:
        per_series = defaultdict(list)
        inter = {}
        fav_seasons = defaultdict(int)
        for x in a["items"]:
            if x["type"] == "Season":
                if x.get("fav") and x.get("series") in titles:
                    fav_seasons[x["series"]] += 1
                continue
            if x["type"] == "Episode":
                if x.get("series") in titles:
                    per_series[x["series"]].append(x)
                continue
            if x["id"] not in titles:
                continue
            t = titles[x["id"]]
            last = ts(x.get("last"))
            if t.kind == "Movie":
                comp = 1.0 if x["played"] else min(1.0, (x.get("pct") or 0) / 100)
                start = first_seen.get((a["user"], t.id), last)
                inter[t.id] = Interaction(t.id, start or 0, last or 0, comp, x["played"], plays=x["plays"],
                                          fav=x["fav"], rewatch=movie_rewatch(x["plays"]), rating=likes_rating(x))
            elif t.kind == "Series" and (x["fav"] or likes_rating(x) is not None):
                y = inter.setdefault(t.id, Interaction(t.id, 0, 0, 0, False))
                y.fav = y.fav or x["fav"]
                y.rating = likes_rating(x)
        for sid, eps in per_series.items():
            played = [e for e in eps if e["played"]]
            lasts = [ts(e["last"]) for e in eps if e.get("last")]
            lasts = [v for v in lasts if v]
            if not lasts and not played:
                continue
            n = max(titles[sid].n_episodes, 1)
            prev = inter.get(sid)
            start = first_seen.get((a["user"], sid), min(lasts)) if lasts else 0
            hours = sum((e.get("runtime") or 0) / 36e9 or mean_hours.get(sid, 0.75) for e in played)
            inter[sid] = Interaction(sid, start, max(lasts) if lasts else 0, min(1.0, len(played) / n), bool(played),
                                     episodes=len(played), plays=len(played), fav=bool(prev and prev.fav),
                                     rating=prev.rating if prev else None,
                                     fav_episodes=sum(1 for e in eps if e.get("fav")),
                                     rewatch=min(1.0, sum(1 for e in eps if (e.get("plays") or 0) >= 2) / 3.0),
                                     hours=hours)
        for sid, n in fav_seasons.items():
            inter.setdefault(sid, Interaction(sid, 0, 0, 0, False)).fav_seasons = n
        users[a["user"]] = {k: v for k, v in inter.items()
                            if v.last or v.played or v.episodes or v.fav or v.rating is not None or v.fav_seasons or v.fav_episodes}
        mark_backfill(users[a["user"]])
    # Effective date added: a title replaced or rescanned keeps its first known appearance
    for h in users.values():
        for tid, x in h.items():
            t = titles[tid]
            if x.start and (t.added is None or x.start < t.added):
                t.added = x.start
    colls = {c["id"]: [k for k in c["items"] if k in titles] for c in d.get("collections", [])}
    return Dataset(titles, users, {"exported": d["export"]["at"], "now": ts(d["export"]["at"]), "colls": colls})
