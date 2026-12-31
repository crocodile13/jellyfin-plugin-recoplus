"""A requested title arrives in a real library, as after Radarr: its file and its page (movie.nfo), then a scan."""
from __future__ import annotations

import os
import shutil
import xml.etree.ElementTree as ET
from pathlib import Path

import eco


def _page(title: str, year: int, tid: int) -> str:
    """The title's page, as Radarr would leave it with its metadata: the test's library is scanned offline."""
    det = eco.seerr("GET", f"/api/v1/movie/{tid}")
    root = ET.Element("movie")
    for tag, val in (("title", det.get("title") or title), ("year", year), ("premiered", det.get("releaseDate")), ("rating", det.get("voteAverage"))):
        if val:
            ET.SubElement(root, tag).text = str(val)
    for g in det.get("genres") or []:
        ET.SubElement(root, "genre").text = g.get("name")
    for k in (det.get("keywords") or [])[:15]:
        ET.SubElement(root, "tag").text = k.get("name")
    ET.SubElement(root, "uniqueid", {"type": "tmdb", "default": "true"}).text = str(tid)
    ET.indent(root)
    return ET.tostring(root, encoding="unicode")


def _read(library: dict, folders) -> bool:
    """Every title is there and its page is read. Jellyfin first creates a title under its folder's name, without the TMDb
    id that ties it to its request: a computation started in between left it out of the top (bench of 2026-12-28)."""
    return all(((library.get(f) or {}).get("ProviderIds") or {}).get("Tmdb") for f in folders)


def run(call, wait, library, safe, personas: dict, problems: list[str]) -> dict:
    """The requests that arrive (catalog.py, `arrive`): account → its title's name, once Jellyfin has read it."""
    movies = Path(os.environ.get("SIM_MEDIA", "../../media")) / "movies"
    arrived = {}
    for name, p in personas.items():
        if not p.get("arrive"):
            continue
        title, year = p["arrive"]
        tid = eco.tmdb_id(title, year, "movie")
        if not tid:
            problems.append(f"{name} : « {title} » introuvable dans Seerr, arrivée pas vérifiée")
            continue
        folder = f"{safe(title)} ({year})"
        sample = next(movies.rglob("*.mkv"))
        (movies / folder).mkdir(parents=True, exist_ok=True)
        (movies / folder / "movie.nfo").write_text(_page(title, year, tid), encoding="utf-8")
        shutil.copyfile(sample, movies / folder / f"{folder}.mkv")
        arrived[name] = folder
    if not arrived:
        return {}
    call("POST", "/Library/Refresh")
    lib = wait("arrivée dans la bibliothèque, fiche lue", lambda: (lambda now: now if _read(now, arrived.values()) else None)(library()), timeout=300)
    return {name: lib[folder]["Name"] for name, folder in arrived.items()}
