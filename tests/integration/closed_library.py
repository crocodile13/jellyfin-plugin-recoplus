"""A library closed to an account: none of its titles reaches the account, by any of Jellyfin's lists that Reco+ answers.
Jellyfin's own rule was assumed (« the rights are applied to the titles asked for ») and wrong up to 1.8.1: only a real
server with a second library shows it."""
from __future__ import annotations

import os
import re
import secrets
import shutil
from pathlib import Path

MODEL = "Alien (1979)"          # its page, copied under another title: the closest one possible in the library
CLOSED = "Closed Library Twin"
YEAR = 1980


def _add_library(call, wait) -> dict:
    """A second movies library with one title, its page read from its file only (nothing downloaded)."""
    media = Path(os.environ.get("SIM_MEDIA", "../../media"))
    d = media / "closed" / f"{CLOSED} ({YEAR})"
    d.mkdir(parents=True, exist_ok=True)
    shutil.copyfile(next((media / "movies").rglob("*.mkv")), d / f"{CLOSED} ({YEAR}).mkv")
    page = (Path(__file__).parent / "nfo" / f"{MODEL}.nfo").read_text(encoding="utf-8")
    page = re.sub(r"<uniqueid.*?</uniqueid>\s*|<(tmdbid|imdbid|id|set|originaltitle|sorttitle)\b.*?</\1>\s*", "", page, flags=re.S)
    page = re.sub(r"<title>.*?</title>", f"<title>{CLOSED}</title>", page, count=1)
    (d / f"{CLOSED} ({YEAR}).nfo").write_text(page, encoding="utf-8")
    options = {"PathInfos": [{"Path": "/media/closed"}], "MetadataSavers": [], "TypeOptions": [
        {"Type": "Movie", "MetadataFetchers": [], "ImageFetchers": [], "MetadataFetcherOrder": [], "ImageFetcherOrder": []}]}
    call("POST", "/Library/VirtualFolders", {"LibraryOptions": options}, {"name": "Fermée", "collectionType": "movies", "refreshLibrary": "true"})

    def found():
        r = call("GET", "/Items", query={"IncludeItemTypes": "Movie", "Recursive": "true", "SearchTerm": CLOSED, "Fields": "Genres"})
        return next((i for i in r.get("Items", []) if i["Name"] == CLOSED and i.get("Genres")), None)
    return wait("bibliothèque fermée analysée", found, timeout=300, every=5)


def _lists(call, uid: str, token: str, model: str) -> dict:
    """Every list of Jellyfin that Reco+ answers, as the account asks for it: titles by list."""
    recs = call("GET", "/Movies/Recommendations", query={"userId": uid, "categoryLimit": 10, "itemLimit": 50}, token=token)
    out = {"plus de titres similaires": call("GET", f"/Items/{model}/Similar", query={"userId": uid, "limit": 50}, token=token).get("Items", []),
           "suggestions": call("GET", "/Items/Suggestions", query={"userId": uid, "limit": 500, "type": "Movie,Series"}, token=token).get("Items", []),
           "films recommandés": [i for c in recs or [] for i in c.get("Items", [])]}
    return {k: [i["Name"] for i in v] for k, v in out.items()}


def run(call, wait, recompute, lib: dict, problems: list[str]) -> dict:
    """An account that may open everything gets the title; its library closed, before then after a new computation, never."""
    twin = _add_library(call, wait)
    folders = {f["Name"]: f["ItemId"] for f in call("GET", "/Library/VirtualFolders")}
    password = secrets.token_urlsafe(18)   # in memory only
    user = call("POST", "/Users/New", {"Name": "restreint", "Password": password})
    token = call("POST", "/Users/AuthenticateByName", {"Username": "restreint", "Pw": password})["AccessToken"]
    print(f"::add-mask::{token}", flush=True)
    model, uid = lib[MODEL]["Id"], user["Id"]
    call("POST", f"/UserPlayedItems/{model}", query={"userId": uid})
    recompute()
    out = {"tout ouvert": _lists(call, uid, token, model)}
    if CLOSED not in out["tout ouvert"]["plus de titres similaires"]:
        problems.append(f"bibliothèque fermée : « {CLOSED} » absent de « Plus de titres similaires » même ouverte, le contrôle ne prouve rien")
    policy = {**call("GET", f"/Users/{uid}")["Policy"], "EnableAllFolders": False, "EnabledFolders": [v for k, v in folders.items() if k != "Fermée"]}
    call("POST", f"/Users/{uid}/Policy", policy)
    out["fermée, avant le calcul"] = _lists(call, uid, token, model)
    recompute()
    out["fermée, après le calcul"] = _lists(call, uid, token, model)
    for when, lists in out.items():
        if when == "tout ouvert":
            continue
        problems += [f"bibliothèque fermée au compte : « {twin['Name']} » donné par « {name} » ({when})" for name, titles in lists.items() if CLOSED in titles]
        if not lists["plus de titres similaires"]:
            problems.append(f"bibliothèque fermée : « Plus de titres similaires » vide pour les bibliothèques ouvertes ({when})")
    call("DELETE", f"/Users/{uid}")
    return {when: {k: {"titres": len(v), "titre fermé": CLOSED in v} for k, v in lists.items()} for when, lists in out.items()}
