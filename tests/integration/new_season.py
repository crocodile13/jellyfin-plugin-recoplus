"""New season of a series, in a real library: in front of « For you » for who watched the series to the end, never for who
left it halfway. The engine's own tests could not see it: what the plugin gave the engine was wrong (1.0.30 to 1.8)."""
from __future__ import annotations

import datetime as dt
import os
import shutil
from pathlib import Path

# (account, folder of the series, new season): the first watched every episode (catalog.py), the second three of six
FINISHED = ("cinephile", "Breaking Bad (2008)", 3)
HALFWAY = ("horreur", "The Haunting of Hill House (2018)", 2)
EPISODES = 2


def _date(text: str) -> dt.datetime:
    return dt.datetime.fromisoformat(text[:19]).replace(tzinfo=dt.timezone.utc)


def _episodes(call, series: dict, uid: str) -> list[dict]:
    return call("GET", f"/Shows/{series['Id']}/Episodes", query={"userId": uid, "Fields": "DateCreated"}).get("Items", [])


def _watched_before(call, series: dict, uid: str):
    """Dates the account's last play between the arrival of the library and now. The simulated plays are weeks old, before
    every file: for the plugin, a library rebuilt since, of which nothing is known. It tolerates one hour between a play
    and an arrival: hence the hour taken off."""
    seen = [e for e in _episodes(call, series, uid) if (e.get("UserData") or {}).get("Played")]
    arrived = max(_date(e["DateCreated"]) for e in seen)
    now = dt.datetime.now(dt.timezone.utc)
    when = arrived + (now - arrived) / 2 - dt.timedelta(hours=1)
    call("POST", f"/UserPlayedItems/{seen[-1]['Id']}", query={"userId": uid, "datePlayed": when.strftime("%Y-%m-%dT%H:%M:%S.000Z")})


def _add(call, wait, lib: dict, users: dict) -> None:
    """Puts the new seasons in the library and waits for Jellyfin to have read them."""
    media = Path(os.environ.get("SIM_MEDIA", "../../media"))
    sample = next((media / "movies").rglob("*.mkv"))
    for name, folder, season in (FINISHED, HALFWAY):
        _watched_before(call, lib[folder], users[name])
        d = media / "shows" / folder / f"Season {season:02d}"
        d.mkdir(parents=True, exist_ok=True)
        for e in range(1, EPISODES + 1):
            shutil.copyfile(sample, d / f"{folder.rsplit(' (', 1)[0]} S{season:02d}E{e:02d}.mkv")
    call("POST", "/Library/Refresh")
    for name, folder, season in (FINISHED, HALFWAY):
        wait(f"nouvelle saison de {folder}",
             lambda f=folder, s=season, u=users[name]: sum(e.get("ParentIndexNumber") == s for e in _episodes(call, lib[f], u)) >= EPISODES,
             timeout=300, every=5)


def _front(call, uid: str) -> list[str]:
    """Titles pinned at the front of « For you »."""
    items = call("GET", "/RecoPlus/Preview", query={"userId": uid, "lang": "fr"}).get("items") or []
    return [x.removeprefix("📌 ").removesuffix(" (série)") for x in items if x.startswith("📌 ")]


def run(call, wait, recompute, lib: dict, users: dict, problems: list[str]) -> dict:
    """Both seasons arrive, the lists are computed again: what is in front, for the report."""
    _add(call, wait, lib, users)
    recompute()
    out = {}
    for (name, folder, _), followed in ((FINISHED, True), (HALFWAY, False)):
        title, front = lib[folder]["Name"], _front(call, users[name])
        out[f"{name} : {title}, {'vue en entier' if followed else 'laissée à moitié'}"] = {"en tête": title in front, "tous": front}
        if (title in front) != followed:
            problems.append(f"{name} : nouvelle saison de « {title} », " + ("vue en entier, pas en tête" if followed else "laissée à moitié, en tête")
                            + f" de « Pour toi » ({front})")
    return out
