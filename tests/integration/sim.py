#!/usr/bin/env python3
"""Test d'intégration et simulation : un vrai Jellyfin (Docker, sur le runner de la CI), Reco+ installé, une bibliothèque
de vrais titres (fichiers factices, métadonnées TMDb), des comptes simulés ; puis ce que Reco+ propose à chacun.

    python sim.py layout <dossier média> <fichier vidéo modèle>   arborescence de la bibliothèque
    python sim.py run                                             tout le reste (JF_URL, SIM_OUT, SIM_EXPECT)

Aucun secret : le mot de passe administrateur est tiré au hasard à chaque exécution et n'est jamais écrit ; le jeton
d'accès ne sort pas de ce processus. Le rapport ne contient que des titres et des comptes fictifs.
Échec (code 1) si un point d'accroche de Reco+ ne tient pas : vérifications de compatibilité, comptes sans liste, titre
déjà vu proposé, rangée attendue vide.
"""
from __future__ import annotations

import datetime as dt
import json
import os
import re
import secrets
import shutil
import sys
import time
import urllib.error
import urllib.parse
import urllib.request
import xml.etree.ElementTree as ET
from pathlib import Path

import eco
from catalog import MOVIES, PERSONAS, SERIES

BASE = os.environ.get("JF_URL", "http://127.0.0.1:8096").rstrip("/")
OUT = Path(os.environ.get("SIM_OUT", "sim-out"))
# plugins attendus dans cette configuration (séparés par des virgules) : hss, je, pr
EXPECT = {x for x in os.environ.get("SIM_EXPECT", "").split(",") if x}
CLIENT = 'MediaBrowser Client="RecoPlusSim", Device="CI", DeviceId="recoplus-sim", Version="1.0"'
NOW = dt.datetime.now(dt.timezone.utc)

problems: list[str] = []


def version_key(v: str) -> tuple:
    """« 1.2.0.0 » → (1, 2, 0, 0)."""
    return tuple(int(x) for x in re.findall(r"\d+", v or ""))


def safe(name: str) -> str:
    return re.sub(r'[<>:"/\\|?*]', "", name)


def log(*a):
    print(*a, flush=True)


# ------------------------------------------------------------------ bibliothèque

NFO = Path(__file__).with_name("nfo")   # métadonnées figées (voir export_nfo) : bibliothèque analysée sans Internet
# hors ligne seulement si chaque titre a sa fiche ; sinon en ligne, et les fiches sont exportées (artifact) pour la suite
OFFLINE = NFO.is_dir() and all((NFO / f"{safe(t)} ({y}).nfo").is_file() for t, y in [(m[0], m[1]) for m in MOVIES] + [(x[0], x[1]) for x in SERIES])


def layout(media: Path, sample: Path):
    for title, year in MOVIES:
        d = media / "movies" / f"{safe(title)} ({year})"
        d.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(sample, d / f"{safe(title)} ({year}).mkv")
        if (NFO / f"{safe(title)} ({year}).nfo").is_file():
            shutil.copyfile(NFO / f"{safe(title)} ({year}).nfo", d / "movie.nfo")
    for title, year, seasons, eps in SERIES:
        if (NFO / f"{safe(title)} ({year}).nfo").is_file():
            (media / "shows" / f"{safe(title)} ({year})").mkdir(parents=True, exist_ok=True)
            shutil.copyfile(NFO / f"{safe(title)} ({year}).nfo", media / "shows" / f"{safe(title)} ({year})" / "tvshow.nfo")
        for s in range(1, seasons + 1):
            d = media / "shows" / f"{safe(title)} ({year})" / f"Season {s:02d}"
            d.mkdir(parents=True, exist_ok=True)
            for e in range(1, eps + 1):
                shutil.copyfile(sample, d / f"{safe(title)} S{s:02d}E{e:02d}.mkv")
    if os.environ.get("SIM_HOSTILE"):
        hostile_titles(media, sample)
    log(f"bibliothèque : {len(MOVIES)} films, {len(SERIES)} séries ({'métadonnées figées (.nfo)' if OFFLINE else 'métadonnées TMDb en ligne'})")


XSS = '<img src=x onerror="window.__rpxss=1"><script>window.__rpxss=1</script>'
HOSTILE = [
    {"title": "Piège " + XSS, "genres": ["Animation", "<b>Drame</b>"], "tags": ["\u0001[1,2]", "\u0001[\"x\""], "studio": "S" * 3000, "plot": XSS},
    {"title": "\u0001[\"Parce que tu as aimé {0}\", 1]", "genres": ["Animation", "Action"], "tags": ["javascript:window.__rpxss=1"], "studio": "\u202e<i>", "plot": ""},
    {"title": "A" * 2000, "genres": ["Comedy", "Animation"], "tags": ["../../etc/passwd"], "studio": "{0}{1}{99}", "plot": "\u0000"},
]


def hostile_titles(media: Path, sample: Path):
    """Films aux métadonnées hostiles (HTML et scripts, faux messages emballés, textes immenses, caractères de contrôle) :
    l'accueil, l'aperçu et l'API doivent les montrer comme du texte, sans erreur."""
    for k, h in enumerate(HOSTILE, 1):
        d = media / "movies" / f"Hostile {k} (2021)"
        d.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(sample, d / f"Hostile {k} (2021).mkv")
        root = ET.Element("movie")
        for tag, val in (("title", h["title"]), ("year", "2021"), ("premiered", "2021-05-01"), ("rating", "8.4"), ("plot", h["plot"]), ("studio", h["studio"])):
            ET.SubElement(root, tag).text = "".join(c for c in val if c in "\t\n" or ord(c) >= 32)   # XML : pas de caractère de contrôle
        for g in h["genres"]:
            ET.SubElement(root, "genre").text = g
        for t in h["tags"]:
            ET.SubElement(root, "tag").text = "".join(c for c in t if ord(c) >= 32)
        ET.ElementTree(root).write(d / "movie.nfo", encoding="utf-8", xml_declaration=True)


def export_nfo(out: Path):
    """Métadonnées de la bibliothèque analysée (TMDb via Jellyfin) écrites en .nfo : les runs suivants s'en servent hors ligne."""
    out.mkdir(parents=True, exist_ok=True)
    r = call("GET", "/Items", query={"IncludeItemTypes": "Movie,Series", "Recursive": "true", "Limit": 2000,
                                       "Fields": "Path,Genres,Tags,Studios,People,ProviderIds,ProductionLocations,OriginalTitle,PremiereDate,OfficialRating"})
    n = 0
    for it in r["Items"]:
        full = call("GET", f"/Items/{it['Id']}")          # notes, langue d'origine : fiche complète
        root = ET.Element("tvshow" if it["Type"] == "Series" else "movie")
        def add(tag, val, **attrs):
            if val not in (None, ""):
                ET.SubElement(root, tag, {k: str(v) for k, v in attrs.items()}).text = str(val)
        add("title", it.get("Name"))
        add("originaltitle", it.get("OriginalTitle"))
        add("year", it.get("ProductionYear"))
        add("premiered", (it.get("PremiereDate") or "")[:10])
        add("rating", full.get("CommunityRating"))
        add("criticrating", full.get("CriticRating"))
        add("mpaa", it.get("OfficialRating"))
        for g in it.get("Genres") or []:
            add("genre", g)
        for t in it.get("Tags") or []:
            add("tag", t)
        for st in it.get("Studios") or []:
            add("studio", st.get("Name"))
        for c in it.get("ProductionLocations") or []:
            add("country", c)
        ids = it.get("ProviderIds") or {}
        if ids.get("Tmdb"):
            add("uniqueid", ids["Tmdb"], type="tmdb", default="true")
        if ids.get("Imdb"):
            add("uniqueid", ids["Imdb"], type="imdb")
        if ids.get("TmdbCollection"):
            s_ = ET.SubElement(root, "set", {"tmdbcolid": ids["TmdbCollection"]})
            ET.SubElement(s_, "name").text = ids["TmdbCollection"]
        for k, person in enumerate(it.get("People") or []):
            kind = person.get("Type")
            if kind in ("Actor", "GuestStar") and k < 30:
                a = ET.SubElement(root, "actor")
                ET.SubElement(a, "name").text = person.get("Name")
                ET.SubElement(a, "role").text = person.get("Role") or ""
                ET.SubElement(a, "sortorder").text = str(k)
            elif kind == "Director":
                add("director", person.get("Name"))
            elif kind == "Writer":
                add("credits", person.get("Name"))
        folder = Path(it.get("Path") or "").name if it["Type"] == "Series" else Path(it.get("Path") or "").parent.name
        ET.indent(root)
        (out / f"{folder}.nfo").write_text(ET.tostring(root, encoding="unicode", xml_declaration=False), encoding="utf-8")
        n += 1
    log(f"{n} fiches .nfo exportées dans {out}")


# ------------------------------------------------------------------ API

class HttpError(RuntimeError):
    def __init__(self, status, method, path, detail=""):
        super().__init__(f"HTTP {status} {method} {path} {detail}".strip())
        self.status = status


TOKEN: str | None = None
USERS_IDS: dict = {}


def call(method: str, path: str, body=None, query: dict | None = None, timeout=60, tries=20, token: str | None = None):
    """Appel de l'API (administrateur, ou le compte du jeton donné) ; 503 (serveur qui démarre ou occupé) : nouvel essai."""
    for k in range(tries):
        try:
            return _call(method, path, body, query, timeout, token)
        except HttpError as e:
            if e.status != 503 or k == tries - 1:
                raise
            time.sleep(3)
    raise ValueError("call : tries doit valoir au moins 1")


def _call(method: str, path: str, body=None, query: dict | None = None, timeout=60, token: str | None = None):
    url = BASE + path + ("?" + urllib.parse.urlencode({k: v for k, v in query.items() if v is not None}) if query else "")
    data = None if body is None else json.dumps(body).encode()
    tok = None if token == "-" else (token or TOKEN)   # « - » : sans session
    auth = CLIENT + (f', Token="{tok}"' if tok else "")
    req = urllib.request.Request(url, data=data, method=method,
                                 headers={"Authorization": auth, "Content-Type": "application/json", "Accept": "application/json"})
    try:
        with urllib.request.urlopen(req, timeout=timeout) as r:
            raw = r.read()
            return json.loads(raw) if raw and r.headers.get_content_type() == "application/json" else None
    except urllib.error.HTTPError as e:
        detail = e.read()[:200].decode(errors="replace")
        e.close()
        raise HttpError(e.code, method, path, detail) from None


def wait(what: str, fn, timeout=600, every=5):
    t0 = time.time()
    while True:
        try:
            r = fn()
            if r:
                return r
        except (HttpError, urllib.error.URLError, ConnectionError, TimeoutError):
            pass   # pas encore prêt : nouvel essai jusqu'au délai
        if time.time() - t0 > timeout:
            raise RuntimeError(f"délai dépassé : {what}")
        time.sleep(every)


def iso(days_ago: float) -> str:
    return (NOW - dt.timedelta(days=days_ago)).strftime("%Y-%m-%dT%H:%M:%S.0000000Z")


# ------------------------------------------------------------------ mise en place

def setup():
    global TOKEN
    info = wait("démarrage de Jellyfin", lambda: (lambda i: i if isinstance(i, dict) and i.get("Version") else None)(call("GET", "/System/Info/Public", tries=1)),
                timeout=300, every=3)
    log(f"Jellyfin {info.get('Version')}")
    global ADMIN_PASSWORD
    password = ADMIN_PASSWORD = secrets.token_urlsafe(24)   # jamais écrit nulle part
    if not info.get("StartupWizardCompleted"):
        call("POST", "/Startup/Configuration", {"UICulture": "en-US", "MetadataCountryCode": "US", "PreferredMetadataLanguage": "en"})
        call("GET", "/Startup/User")
        call("POST", "/Startup/User", {"Name": "admin", "Password": password})
        call("POST", "/Startup/RemoteAccess", {"EnableRemoteAccess": True})
        call("POST", "/Startup/Complete")
    auth = call("POST", "/Users/AuthenticateByName", {"Username": "admin", "Pw": password})
    TOKEN = auth["AccessToken"]
    print(f"::add-mask::{TOKEN}", flush=True)

    for name, kind, path in (("Films", "movies", "/media/movies"), ("Séries", "tvshows", "/media/shows")):
        opts = {"PathInfos": [{"Path": path}]}
        if OFFLINE:
            # métadonnées lues dans les .nfo : aucun téléchargement (fiches, images), aucune extraction d'images
            types = ("Movie",) if kind == "movies" else ("Series", "Season", "Episode")
            # captures (SIM_SHOTS) : les affiches viennent de TMDb, les fiches restent celles des .nfo
            img = ["TheMovieDb"] if os.environ.get("SIM_SHOTS") and t_poster(kind) else []
            opts.update({"TypeOptions": [{"Type": t, "MetadataFetchers": [], "ImageFetchers": img if t in ("Movie", "Series") else [], "MetadataFetcherOrder": [],
                                          "ImageFetcherOrder": img if t in ("Movie", "Series") else []} for t in types],
                         "MetadataSavers": [], "EnableChapterImageExtraction": False, "ExtractChapterImagesDuringLibraryScan": False,
                         "EnableTrickplayImageExtraction": False, "ExtractTrickplayImagesDuringLibraryScan": False,
                         "EnableEmbeddedTitles": False, "EnableEmbeddedExtrasTitles": False, "EnableEmbeddedEpisodeInfos": False})
        call("POST", "/Library/VirtualFolders", {"LibraryOptions": opts}, {"name": name, "collectionType": kind, "refreshLibrary": "false"})
    call("POST", "/Library/Refresh")

    def scanned():
        r = call("GET", "/Items", query={"IncludeItemTypes": "Movie,Series", "Recursive": "true", "Fields": "Genres", "Limit": 1000})
        items = r.get("Items", [])
        with_meta = sum(1 for i in items if i.get("Genres"))
        log(f"  analyse : {len(items)} titres, {with_meta} avec genres")
        return len(items) >= 0.95 * (len(MOVIES) + len(SERIES)) and with_meta >= 0.8 * len(items) and not refreshing()
    wait("analyse de la bibliothèque", scanned, timeout=1500, every=5 if OFFLINE else 20)

    for name in PERSONAS:
        PASSWORDS[name] = secrets.token_urlsafe(18)   # en mémoire seulement
        call("POST", "/Users/New", {"Name": name, "Password": PASSWORDS[name]})


PASSWORDS: dict[str, str] = {}
ADMIN_PASSWORD = ""
WISHED: dict[str, list] = {}   # compte → [(mediaType, tmdbId)] demandés ou en liste de suivi
_tokens: dict[str, str] = {}


def as_user(name: str) -> str:
    """Jeton d'un compte simulé (masqué dans le journal de la CI)."""
    if name not in _tokens:
        t = call("POST", "/Users/AuthenticateByName", {"Username": name, "Pw": PASSWORDS[name]})["AccessToken"]
        print(f"::add-mask::{t}", flush=True)
        _tokens[name] = t
    return _tokens[name]


def refreshing() -> bool:
    tasks = call("GET", "/ScheduledTasks", query={"isHidden": "false"})
    return any(t.get("Key") == "RefreshLibrary" and t.get("State") != "Idle" for t in tasks)


# ------------------------------------------------------------------ comptes simulés

def library():
    r = call("GET", "/Items", query={"IncludeItemTypes": "Movie,Series", "Recursive": "true",
                                       "Fields": "Path,ProductionYear,Genres,OfficialRating,ProviderIds", "Limit": 2000})
    by_folder = {}
    for it in r["Items"]:
        folder = Path(it.get("Path") or "").name if it["Type"] == "Series" else Path(it.get("Path") or "").parent.name
        by_folder[folder] = it
    return by_folder


def find(lib, title, year=None):
    for (t, y) in [(m[0], m[1]) for m in MOVIES] + [(s[0], s[1]) for s in SERIES]:
        if t == title and (year is None or y == year):
            it = lib.get(f"{safe(t)} ({y})")
            if it:
                return it
    raise KeyError(title)


def post_either(paths, query=None, body=None):
    last = None
    for p in paths:
        try:
            return call("POST", p, body, query)
        except HttpError as e:
            if e.status != 404:
                raise
            last = e
    if last is None:
        raise ValueError("post_either : aucune route donnée")
    raise last


def simulate(lib, users):
    for name, p in PERSONAS.items():
        uid = users[name]
        bulk = set(p.get("bulk", []))
        for k, (title, days) in enumerate(p.get("watched", [])):
            it = find(lib, title)
            # un import en masse : tous à quelques secondes d'écart ; sinon chaque titre à sa propre heure
            when = iso(days) if title in bulk else iso(days + (k % 7) / 24)
            if it["Type"] == "Series":
                episodes(it, uid, 10_000, days)
            else:
                post_either([f"/UserPlayedItems/{it['Id']}", f"/Users/{uid}/PlayedItems/{it['Id']}"], {"userId": uid, "datePlayed": when})
        for title, n, days in p.get("episodes", []):
            episodes(find(lib, title), uid, n, days)
        for title, part, days in p.get("abandoned", []):
            it = find(lib, title)
            full = call("GET", f"/Items/{it['Id']}", query={"userId": uid}) or {}
            ticks = int((full.get("RunTimeTicks") or 72_000_000_000) * part)
            post_either([f"/UserItems/{it['Id']}/UserData", f"/Users/{uid}/Items/{it['Id']}/UserData"], {"userId": uid},
                        {"PlaybackPositionTicks": ticks, "LastPlayedDate": iso(days), "Played": False})
        for title in p.get("favorites", []):
            it = find(lib, title)
            post_either([f"/UserFavoriteItems/{it['Id']}", f"/Users/{uid}/FavoriteItems/{it['Id']}"], {"userId": uid})
        for title in p.get("dislikes", []):
            it = find(lib, title)
            post_either([f"/UserItems/{it['Id']}/Rating", f"/Users/{uid}/Items/{it['Id']}/Rating"], {"userId": uid, "likes": "false"})
        log(f"  compte {name} : historique simulé")


def episodes(series, uid, n, days):
    eps = call("GET", f"/Shows/{series['Id']}/Episodes", query={"userId": uid}).get("Items", [])
    eps.sort(key=lambda e: (e.get("ParentIndexNumber") or 0, e.get("IndexNumber") or 0))
    eps = eps[:n]
    for k, e in enumerate(eps):
        # un épisode par jour, le dernier il y a `days` jours (pas un marquage en masse)
        post_either([f"/UserPlayedItems/{e['Id']}", f"/Users/{uid}/PlayedItems/{e['Id']}"],
                    {"userId": uid, "datePlayed": iso(days + len(eps) - 1 - k)})


# ------------------------------------------------------------------ plugins compagnons

def plugin_id(name_part: str):
    return next((p["Id"] for p in call("GET", "/Plugins") if name_part.lower() in p["Name"].lower()), None)


def setup_hss():
    """Comme le bouton « Les ajouter pour moi » de la page : Reco+ active Home Screen Sections et y ajoute ses rangées."""
    r = call("POST", "/RecoPlus/HomeSections/Setup", {}, query={"lang": "fr"})
    log(f"Home Screen Sections : {r.get('message')}")
    st = call("GET", "/RecoPlus/Status").get("hssSetup") or {}
    if r.get("added", -1) <= 0 or not st.get("Enabled") or st.get("InTable") != st.get("Declared"):
        problems.append(f"mise en route de Home Screen Sections : {r.get('message')} — état {st}")
    again = call("POST", "/RecoPlus/HomeSections/Setup", {})
    if again.get("added") != 0:
        problems.append(f"Home Screen Sections : un second passage ajoute encore {again.get('added')} rangée(s)")


def hss_own_choice_check():
    """
    Ticket #80 : un compte qui a enregistré son propre choix de sections avant qu'une rangée Reco+ n'arrive au tableau ne la
    voyait jamais. Ici « potter » enregistre un choix sans « Nouveautés pour toi » ; l'assistant la coche chez lui, une
    fois ; décochée ensuite par le compte, elle le reste.
    """
    tok = as_user("potter")
    row = "RecoPlusNouveautes"

    def mine():
        return call("GET", "/ModularHomeViews/UserSettings", token=tok).get("EnabledSections") or []

    def save(sections):
        # HSS 3.0 : tant que son fichier des choix n'existe pas, un enregistrement crée un fichier vide sans rien y mettre ;
        # on renvoie donc jusqu'à le relire (deux fois au plus)
        for _ in range(2):
            st = call("GET", "/ModularHomeViews/UserSettings", token=tok)
            st["EnabledSections"] = sections
            call("POST", "/ModularHomeViews/UserSettings", st, token=tok)
            if sorted(mine()) == sorted(sections):
                return
        raise RuntimeError(f"choix du compte non enregistré par Home Screen Sections ({mine()})")

    save([x for x in mine() if x != row])
    call("POST", "/RecoPlus/HomeSections/Setup", {})
    if row not in mine():
        problems.append(f"Home Screen Sections : rangée jamais proposée à un compte qui a son propre choix, pas cochée chez lui ({mine()})")
    save([x for x in mine() if x != row])
    call("POST", "/RecoPlus/HomeSections/Setup", {})
    if row in mine():
        problems.append("Home Screen Sections : rangée décochée par le compte recochée par Reco+")
    # l'aperçu le dit
    hidden = call("GET", "/RecoPlus/Preview", query={"userId": USERS_IDS.get("potter"), "lang": "fr"}).get("hiddenRows") or []
    if "Nouveautés pour toi" not in hidden:
        problems.append(f"aperçu : rangée décochée par le compte non signalée ({hidden})")
    save(mine() + [row])   # remise en état pour la suite du test
    log("Home Screen Sections, choix propre d'un compte : rangée nouvelle cochée une fois, décochée respectée")


def setup_je(lib, users):
    """Masquages (« pas intéressé ») et avis notés, faits par chaque compte avec les routes de Jellyfin Enhanced."""
    for name, p in PERSONAS.items():
        tok = None
        items = {}
        for title in p.get("hidden", []):
            it = find(lib, title)
            items[it["Id"]] = {"ItemId": it["Id"], "Name": it["Name"], "Type": it["Type"], "TmdbId": (it.get("ProviderIds") or {}).get("Tmdb", ""),
                               "HideScope": "global", "HiddenAt": iso(1)}
        if items:
            tok = tok or as_user(name)
            call("POST", f"/JellyfinEnhanced/user-settings/{users[name]}/hidden-content.json", {"Items": items}, token=tok)
        for title, stars in p.get("reviews", []):
            it = find(lib, title)
            tmdb = (it.get("ProviderIds") or {}).get("Tmdb")
            if not tmdb:
                problems.append(f"{name} : pas d'identifiant TMDb pour {title} (avis impossible)")
                continue
            tok = tok or as_user(name)
            call("POST", f"/JellyfinEnhanced/reviews/{'tv' if it['Type'] == 'Series' else 'movie'}/{tmdb}", {"Content": "", "Rating": stars}, token=tok)
        if items or p.get("reviews"):
            log(f"  compte {name} : {len(items)} masqué(s), {len(p.get('reviews', []))} avis (Jellyfin Enhanced)")


def setup_seerr(users):
    """Seerr relié à Jellyfin, demandes et listes de suivi des comptes, puis Reco+ relié à Seerr (mode étendu)."""
    key = eco.setup_seerr(ADMIN_PASSWORD, users)
    wished = eco.wishes(PERSONAS, eco.seerr_users(), problems)
    pid = plugin_id("Reco+")
    cfg = call("GET", f"/Plugins/{pid}/Configuration")
    # test seulement : Seerr ne sert personne d'autre (rythme plus élevé) et une exploration plus courte suffit au circuit
    cfg.update({"SeerrEnabled": True, "SeerrUrl": "http://seerr:5055", "ExtendedEnabled": True, "SeerrRate": 30,
                "ExtendedAnchors": 15, "ExtendedDetails": 120})
    call("POST", f"/Plugins/{pid}/Configuration", cfg)
    call("POST", "/RecoPlus/Secret", {"Name": "SeerrApiKey", "Value": key})   # jamais dans la configuration
    if "je" in EXPECT:
        # Jellyfin Enhanced relié à Seerr, comme chez la plupart des utilisateurs du mode étendu : Reco+ réutilise alors ses
        # cartes et sa fiche (chemin du ticket #50, jamais vu dans un navigateur auparavant)
        jid = plugin_id("Jellyfin Enhanced")
        je = call("GET", f"/Plugins/{jid}/Configuration")
        je.update({"JellyseerrEnabled": True, "JellyseerrUrls": "http://seerr:5055", "JellyseerrApiKey": key})
        call("POST", f"/Plugins/{jid}/Configuration", je)
        log("Jellyfin Enhanced relié à Seerr")
    t = call("POST", "/RecoPlus/TestSeerr", {}, query={"lang": "fr"})
    log(f"Reco+ → Seerr : {t.get('message')}")
    if not t.get("ok"):
        problems.append(f"test Seerr de Reco+ : {t.get('message')}")
    return wished


def arrive(lib_before):
    """Une demande arrive : son fichier est posé dans la bibliothèque (comme après Radarr), puis la bibliothèque est relue."""
    media = Path(os.environ.get("SIM_MEDIA", "../../media"))
    arrived = {}
    for name, p in PERSONAS.items():
        if p.get("arrive"):
            title, year = p["arrive"]
            d = media / "movies" / f"{safe(title)} ({year})"
            d.mkdir(parents=True, exist_ok=True)
            sample = next((media / "movies").rglob("*.mkv"))
            shutil.copyfile(sample, d / f"{safe(title)} ({year}).mkv")
            # fiche du titre (comme Radarr la laisserait avec ses métadonnées) : la bibliothèque est analysée hors ligne
            tid = eco.tmdb_id(title, year, "movie")
            det = eco.seerr("GET", f"/api/v1/movie/{tid}") if tid else {}
            root = ET.Element("movie")
            for tag, val in (("title", det.get("title") or title), ("year", year), ("premiered", det.get("releaseDate")), ("rating", det.get("voteAverage"))):
                if val:
                    ET.SubElement(root, tag).text = str(val)
            for g in det.get("genres") or []:
                ET.SubElement(root, "genre").text = g.get("name")
            for k in ((det.get("keywords") or [])[:15]):
                ET.SubElement(root, "tag").text = k.get("name")
            if tid:
                ET.SubElement(root, "uniqueid", {"type": "tmdb", "default": "true"}).text = str(tid)
            ET.indent(root)
            (d / "movie.nfo").write_text(ET.tostring(root, encoding="unicode"), encoding="utf-8")
            arrived[name] = f"{safe(title)} ({year})"
    if not arrived:
        return {}
    call("POST", "/Library/Refresh")
    lib = wait("arrivée dans la bibliothèque", lambda: (lambda l: l if all(k in l for k in arrived.values()) else None)(library()),
               timeout=300, every=5)
    return {name: lib[folder]["Name"] for name, folder in arrived.items()}


# ------------------------------------------------------------------ Reco+

def task(key):
    return next((t for t in call("GET", "/ScheduledTasks", query={"isHidden": "false"}) if t.get("Key") == key), None)


def recompute():
    """Demande un calcul complet et attend qu'il soit fini."""
    computed_after(lambda: call("POST", "/RecoPlus/Recompute"), "calcul complet")


def computed_after(action, label):
    """Fait `action`, puis attend la fin d'un calcul complet démarré après elle (problème s'il n'y en a pas)."""
    # un calcul déjà en cours (celui du démarrage, « aucune liste en cache ») ne compte pas : seulement un calcul qui a
    # démarré après la demande (sinon le rapport lisait les listes d'avant l'exploration Seerr)
    def started(last):
        # Jellyfin écrit jusqu'à 7 décimales et un « Z » : ramenées à ce que fromisoformat accepte
        try:
            return dt.datetime.fromisoformat(re.sub(r"(\.\d{6})\d+", r"\1", str(last.get("StartTimeUtc", ""))).replace("Z", "+00:00"))
        except ValueError:
            return None

    # le dernier calcul connu avant la demande, terminé ou en cours : seul un calcul démarré ensuite compte. Une marge
    # d'horloge (2 s) laissait passer un calcul lancé juste avant par l'enregistrement de la configuration de Seerr, sans
    # sa clé : le rapport lisait les listes d'avant Seerr (12.2, eco)
    before = task("RecoPlusNightly") or {}
    prev = started(before.get("LastExecutionResult") or {}) if before.get("State") == "Idle" else dt.datetime.now(dt.timezone.utc)
    action()

    def done():
        t = task("RecoPlusNightly") or {}
        last = t.get("LastExecutionResult") or {}
        st = started(last) if last else None
        return t.get("State") == "Idle" and st is not None and (prev is None or st > prev) and last
    res = wait("calcul de Reco+", done, timeout=900, every=3)
    log(f"{label} : {res.get('Status')}")
    if res.get("Status") != "Completed":
        problems.append(f"{label} : {res.get('Status')} {res.get('ErrorMessage') or ''}")


def measure(lib, name, uid, p, items):
    """Banc : rang des titres gardés de côté (vraiment regardés ensuite) chez Reco+ et chez la popularité dans le foyer ;
    part du début de « Pour toi » dans les goûts du compte."""
    import bench
    ranked = names(call("GET", "/Items/Suggestions", query={"userId": uid, "limit": 500, "type": "Movie,Series"}).get("Items", []))
    held = [find(lib, t)["Name"] for t, _, _ in p["holdout"]]
    known = {find(lib, t)["Name"] for t, *_ in p.get("watched", []) + p.get("episodes", []) + p.get("abandoned", [])}
    known |= {find(lib, t)["Name"] for t in p.get("favorites", []) + p.get("dislikes", [])}
    # popularité dans le foyer : nombre de comptes qui ont regardé chaque titre (hors titres gardés de côté)
    count: dict[str, int] = {}
    for q in PERSONAS.values():
        for t, *_ in q.get("watched", []) + q.get("episodes", []):
            n_ = find(lib, t)["Name"]
            count[n_] = count.get(n_, 0) + 1
    pool = sorted((i["Name"] for i in lib.values() if i["Name"] not in known), key=lambda x: (-count.get(x, 0), x))
    rank = lambda lst, x: lst.index(x) + 1 if x in lst else None
    uni = bench.universe_of()
    name_uni = {find(lib, t)["Name"]: us for t, us in uni.items()}
    mine = {u for u, w in (p.get("univers") or {}).items() if w >= .15}
    top = items[:20]
    share = sum(1 for t in top if name_uni.get(t, set()) & mine) / len(top) if top and mine else None
    return {"gardes": held, "reco": [rank(ranked, h) for h in held], "popularite": [rank(pool, h) for h in held], "dans_ses_gouts": share}


def hss_row(name, uid, section):
    """Ce que Home Screen Sections renvoie au compte pour une rangée Reco+ (sa propre route, en tant que ce compte)."""
    try:
        r = call("GET", f"/HomeScreen/Section/{section}", query={"userId": uid}, token=as_user(name))
    except HttpError as e:
        problems.append(f"{name} : Home Screen Sections, rangée {section} : {e}")
        return []
    return [i["Name"] for i in (r or {}).get("Items", [])]


def names(ids_or_items):
    return [i["Name"] for i in ids_or_items]


def report(lib, users):
    status = call("GET", "/RecoPlus/Status", query={"lang": "fr"})
    out = {"jellyfin": call("GET", "/System/Info/Public").get("Version"), "status": {
        "version": status.get("version"), "checks": status.get("checks"), "disabled": status.get("disabled"), "hss": status.get("hss"),
        "engine": {k: status["engine"].get(k) for k in ("UsersWithRecs", "LastError", "PlaybackReporting", "JellyfinEnhanced", "Seerr", "TmdbLists", "TmdbListCounts")},
        "alerts": status.get("alerts")}, "accounts": {}}
    for c in status.get("checks") or []:
        name = c["check"]
        optional = any(x in name for x in ("Home Screen Sections", "Jellyfin Enhanced", "Media Bar", "LocalRecs"))
        wanted = ("hss" in EXPECT and "Home Screen" in name) or ("je" in EXPECT and "Enhanced" in name)
        if not c["ok"] and (not optional or wanted):
            problems.append(f"vérification « {name} » : {c['detail']}")
    if status.get("disabled"):
        problems.append(f"parties coupées : {status['disabled']}")
    je_state = status["engine"].get("JellyfinEnhanced") or ""
    if "je" in EXPECT and not re.search(r"[1-9]\d* titres masqués, [1-9]\d* avis", je_state):
        problems.append(f"Jellyfin Enhanced : masquages ou avis non lus ({je_state})")
    if "seerr" in EXPECT and not (status["engine"].get("Seerr") or "").startswith("connecté"):
        problems.append(f"Seerr vu par Reco+ : {status['engine'].get('Seerr')}")
    # sans Seerr configuré, les listes du moment sont « désactivé », pas « Seerr indisponible » (réservé à un Seerr configuré
    # mais injoignable : vérifié quand le test l'arrête)
    if "seerr" not in EXPECT and status["engine"].get("TmdbLists") != "désactivé":
        problems.append(f"listes du moment sans Seerr : « {status['engine'].get('TmdbLists')} » au lieu de « désactivé »")
    if "hss" in EXPECT and "déclarées" not in (status.get("hss") or ""):
        problems.append(f"Home Screen Sections : {status.get('hss')}")

    for name, p in PERSONAS.items():
        uid = users[name]
        seen = {find(lib, t)["Name"] for t, _ in p.get("watched", [])} | {find(lib, t)["Name"] for t, _, _ in p.get("episodes", [])}
        prev = call("GET", "/RecoPlus/Preview", query={"userId": uid, "lang": "fr"})
        items = [re.sub(r"^📌 ", "", x).removesuffix(" (série)") for x in prev.get("items") or []]
        sugg = call("GET", "/Items/Suggestions", query={"userId": uid, "limit": 15, "type": "Movie,Series"})
        recs = call("GET", "/Movies/Recommendations", query={"userId": uid, "categoryLimit": 3, "itemLimit": 6})
        anchor = next((find(lib, t) for t, _ in p.get("watched", []) if find(lib, t)["Type"] == "Movie"), None)
        similar = call("GET", f"/Items/{anchor['Id']}/Similar", query={"userId": uid, "limit": 8}) if anchor else None
        acc = {
            "attendu": p["attendu"], "vu": sorted(seen), "pour_toi": items, "rangees": prev.get("rows") or {},
            "suggestions": names(sugg.get("Items", [])),
            "recommandations_films": [{"parce_que": r.get("BaselineItemName"), "titres": names(r.get("Items", []))} for r in recs or []],
            "plus_comme_ceci": {"de": anchor["Name"], "titres": names(similar.get("Items", []))} if anchor else None,
        }
        # aperçu visuel (onglet Aperçu) : mêmes rangées, « Pour toi » en tête, titres hors bibliothèque à leur place
        cards = prev.get("cards") or []
        acc["apercu_cartes"] = {c["Title"]: len(c["Cards"]) for c in cards}
        # listes du moment telles que le compte les voit, titres hors bibliothèque compris (✦), avec leur année : à relire
        lists = ("Tendances", "Populaires", "Meilleurs", "Sorties", "AVenir")
        acc["listes_apercu"] = {c["Title"]: [f"{x.get('Name')} ({x.get('Year') or '?'})" + (" ✦" if x.get("External") else "") for x in c["Cards"][:12]]
                                for c in cards if any(str(c.get("Id", "")).startswith(l) for l in lists)}
        if items and (not cards or cards[0]["Id"] not in ("PourToi", "PourToiFilms", "PourToiSeries")):
            problems.append(f"{name} : aperçu visuel sans « Pour toi » en tête ({[c['Id'] for c in cards][:3]})")
        if items and cards and cards[0]["Id"] == "PourToi":
            first = [c["Name"] for c in cards[0]["Cards"] if not c["External"]][:3]
            if first != items[:3]:
                problems.append(f"{name} : aperçu visuel, « Pour toi » commence par {first}, la liste servie par {items[:3]}")
        if "seerr" in EXPECT and name in WISHED and not any(c["External"] for r in cards for c in r["Cards"]):
            problems.append(f"{name} : aperçu visuel sans aucun titre hors bibliothèque (mode étendu)")
        out["accounts"][name] = acc
        hidden = {find(lib, t)["Name"] for t in p.get("hidden", [])} if "je" in EXPECT else set()
        everywhere = set(items) | set(acc["suggestions"]) | {x for v in acc["rangees"].values() for x in v}
        if hidden & everywhere:
            problems.append(f"{name} : titre masqué (Jellyfin Enhanced) proposé {sorted(hidden & everywhere)}")
        if "seerr" in EXPECT:
            ext = call("GET", "/RecoPlus/Extended", query={"lang": "fr"}, token=as_user(name))
            acc["hors_bibliotheque"] = [f"{e['Name']} ({e.get('Year') or '?'}){' — ' + e['Reason'] if e.get('Reason') else ''}{' · ' + e['Row'] if e.get('Row') else ''}"
                                        for e in ext.get("items", [])]
            acc["apercu_hors_bibliotheque"] = prev.get("extended") or []
            keys = {(e["MediaType"], e["TmdbId"]) for e in ext.get("items", [])}
            lib_tmdb = {(("tv" if i["Type"] == "Series" else "movie"), int((i.get("ProviderIds") or {}).get("Tmdb") or 0)) for i in lib.values()}
            if keys & lib_tmdb:
                problems.append(f"{name} : titres de la bibliothèque proposés comme hors bibliothèque {sorted(keys & lib_tmdb)}")
            if keys & set(WISHED.get(name, [])):
                problems.append(f"{name} : titre demandé ou en liste de suivi reproposé hors bibliothèque")
            if name != "nouveau" and not ext.get("items"):
                problems.append(f"{name} : aucun titre hors bibliothèque (mode étendu)")
            # « tu as aimé » seulement pour un titre vu ou aimé ; un titre demandé : « tu attends »
            for title, _, _ in p.get("requests", []) + p.get("watchlist", []):
                if any(f"Parce que tu as aimé {title}" in e for e in acc["hors_bibliotheque"]):
                    problems.append(f"{name} : « Parce que tu as aimé {title} » alors qu'il est seulement demandé")
            # saga : jamais un volet plus loin que le premier pas encore vu (Harry Potter 3 et 4 sont dans la bibliothèque) ;
            # les volets sont des films : une série du même nom (« Harry Potter », 2026, en tendance) n'en est pas un
            hp = [f"{e['Name']} ({e.get('Year') or '?'})" for e in ext.get("items", []) if e.get("MediaType") == "movie" and str(e.get("Name", "")).startswith("Harry Potter")]
            if name == "potter" and hp:
                problems.append(f"{name} : volet de Harry Potter hors bibliothèque proposé avant les tomes 3 et 4 {hp}")
            # sans goût connu : pas de pépite tirée au hasard dans tout TMDb
            if name == "nouveau" and any(re.search(r"— Pépite peu connue( ·|$)", e) for e in acc["hors_bibliotheque"]):
                problems.append(f"{name} : pépites tous genres proposées à un compte sans goût connu")
        if "hss" in EXPECT:
            acc["hss_pour_toi"] = hss_row(name, users[name], "RecoPlusPourToi")
            if not acc["hss_pour_toi"]:
                problems.append(f"{name} : rangée « Pour toi » vide dans Home Screen Sections")
            elif seen & set(acc["hss_pour_toi"]):
                problems.append(f"{name} : titres déjà vus dans la rangée HSS {sorted(seen & set(acc['hss_pour_toi']))}")
        # pourquoi chaque titre (fiche du titre) : les raisons servies au script, pour les premiers de « Pour toi »
        why = call("GET", "/RecoPlus/Extended", query={"lang": "fr"}, token=as_user(name)).get("reasons") or {}
        by_id = {i["Id"].replace("-", "").lower(): i["Name"] for i in lib.values()}
        named = {by_id.get(k, k): v for k, v in why.items()}
        acc["raisons"] = {t: named[t] for t in items[:12] if t in named}
        if name != "nouveau" and not why:
            problems.append(f"{name} : aucune raison donnée (fiche du titre)")
        if p.get("holdout") is not None:
            acc["mesure"] = measure(lib, name, uid, p, items)
        if not items:
            problems.append(f"{name} : aucune liste")
        bad = seen & (set(items) | set(acc["suggestions"]))
        if bad:
            problems.append(f"{name} : titres déjà vus proposés {sorted(bad)}")
        if name != "nouveau" and not any(v for k, v in acc["rangees"].items()):
            problems.append(f"{name} : toutes les rangées sont vides")
    # nouvelles sorties (TMDb via Seerr) : au moins un compte en reçoit
    if "seerr" in EXPECT:
        got = {n: a["apercu_cartes"].get("Nouvelles sorties", 0) + a["apercu_cartes"].get("Nouvelles sorties : films", 0)
               + a["apercu_cartes"].get("Nouvelles sorties : séries", 0) for n, a in out["accounts"].items()}
        out["nouvelles_sorties"] = got
        # où les titres de chaque liste se perdent : renvoyés par Seerr, gardés, bibliothèque, hors bibliothèque avec fiche ;
        # puis, par compte, proposables (pool) et placés dans une rangée
        out["listes"] = status["engine"].get("TmdbListCounts")
        for n in out["accounts"]:
            src = (call("GET", "/RecoPlus/Preview", query={"userId": users[n], "lang": "fr"}).get("sources") or {}).get("list")
            out["accounts"][n]["source_listes"] = src
        if not any(got.values()):
            problems.append(f"rangée « Nouvelles sorties » vide pour tous les comptes ({got})")
    return out


def after_report(lib, users):
    """Bouton « Demander » (au nom du compte), puis arrivée d'un titre demandé : en tête de « Pour toi » de celui qui l'a
    demandé pendant quelques jours (RequestArrivedDays, 3 par défaut), dans aucune autre de ses rangées."""
    out = {}
    name = "action"
    items = call("GET", "/RecoPlus/Extended", token=as_user(name)).get("items", [])
    if items:
        it = items[0]
        r = call("POST", "/RecoPlus/Request", {"MediaType": it["MediaType"], "TmdbId": it["TmdbId"]}, token=as_user(name))
        out["demande"] = f"{name} demande « {it['Name']} » : {r}"
        again = call("GET", "/RecoPlus/Extended", token=as_user(name)).get("items", [])
        if any(e["TmdbId"] == it["TmdbId"] and e["MediaType"] == it["MediaType"] for e in again):
            problems.append(f"{name} : titre demandé par le bouton encore proposé")
    arrived = arrive(lib)
    if arrived:
        recompute()
        for who, title in arrived.items():
            seen_in, first = {}, {}
            for n, uid in users.items():
                if n not in PERSONAS:
                    continue
                prev = call("GET", "/RecoPlus/Preview", query={"userId": uid, "lang": "fr"})
                first[n] = (prev.get("items") or [""])[0]
                rows = {"Pour toi": [re.sub(r"^📌 ", "", x) for x in prev.get("items") or []], **(prev.get("rows") or {})}
                where = [k for k, v in rows.items() if title in [x.removesuffix(" (série)") for x in v]]
                if where:
                    seen_in[n] = where
            out["arrivee"] = f"« {title} » demandé par {who} et arrivé : proposé à {seen_in or 'personne'}"
            if first.get(who, "").removesuffix(" (série)") != "📌 " + title:
                problems.append(f"{who} : « {title} », qu'il a demandé et qui vient d'arriver, n'est pas en tête de « Pour toi » ({first.get(who)})")
            if len(seen_in.get(who, [])) > 1:
                problems.append(f"{who} : « {title} » en tête et aussi dans d'autres rangées ({seen_in[who]})")
    return out


def sec_get(cfg, sid):
    """Section d'identifiant sid dans une configuration (HomeSections), ou None."""
    return next((x for x in cfg.get("HomeSections") or [] if x.get("Id") == sid), None)


def sec_set(cfg, sid, **kw):
    """Change des réglages d'une section de la configuration (rien si elle n'existe pas) ; renvoie la configuration."""
    if (x := sec_get(cfg, sid)) is not None:
        x.update(kw)
    return cfg


def sec_add(cfg, sections, first=False):
    """Ajoute des sections : avant la suite du classement (là où une section ajoutée allait avant 1.5.0), ou en tête."""
    cur = list(cfg.get("HomeSections") or [])
    at = 0 if first else next((i for i, x in enumerate(cur) if x.get("Id") == "Suite"), len(cur))
    cfg["HomeSections"] = cur[:at] + list(sections) + cur[at:]
    return cfg


def restored_from(original, cur):
    """Configuration d'avant remise, sauf ce qui ne recule jamais : numéro de section suivant, sections déjà proposées à HSS."""
    r = dict(original)
    r["NextCustomId"] = max(int(original.get("NextCustomId") or 1), int(cur.get("NextCustomId") or 1))
    r["SectionsOffered"] = cur.get("SectionsOffered")
    return r


def row_switch_check(users):
    """
    Interrupteur d'une rangée (onglet Accueil) : coupée, elle n'est plus calculée (absente de l'aperçu de chaque compte,
    ses titres vont aux rangées suivantes) ; remise, elle revient. La suite du classement (films, séries : présente dans
    toutes les variantes) ; avec Seerr, aussi une liste du moment.
    """
    pid = plugin_id("Reco+")
    off = ["Suite"] + (["Populaires"] if "seerr" in EXPECT else [])
    gone = lambda ids: [i for i in ids if i in ("Films", "Series", "Suite") or ("Populaires" in off and i.startswith("Populaires"))]

    def ids_of(name):
        cards = call("GET", "/RecoPlus/Preview", query={"userId": users[name], "lang": "fr"}).get("cards") or []
        return [c["Id"] for c in cards if c.get("Cards")]

    names = [n for n in ("cinephile", "anime", "potter") if n in users]
    before = {n: ids_of(n) for n in names}
    cfg = call("GET", f"/Plugins/{pid}/Configuration")
    for k in off:
        sec_set(cfg, k, Enabled=False)
    call("POST", f"/Plugins/{pid}/Configuration", cfg)
    recompute()
    during = {n: ids_of(n) for n in names}
    cfg = call("GET", f"/Plugins/{pid}/Configuration")
    for k in off:
        sec_set(cfg, k, Enabled=True)
    call("POST", f"/Plugins/{pid}/Configuration", cfg)
    recompute()
    after = {n: ids_of(n) for n in names}
    if not any(gone(v) for v in before.values()):
        problems.append(f"rangée coupée : rien à vérifier, ni suite du classement ni « Populaires » avant ({before})")
    for n in names:
        if gone(during[n]):
            problems.append(f"{n} : rangée coupée encore calculée {gone(during[n])}")
        if gone(before[n]) and not gone(after[n]):
            problems.append(f"{n} : rangée remise mais absente ({after[n]})")
    return {"avant": before, "coupées " + ", ".join(off): during, "remises": after}


def preset_delete_check(users):
    """
    Une section par défaut est une section comme les autres : supprimée (« Nouveautés »), elle n'est plus calculée, sort du
    tableau de Home Screen Sections et du choix d'un compte qui a le sien ; remise (sections par défaut), elle revient avec
    son identifiant, dans le tableau et cochée chez ce compte, une fois.
    """
    pid = plugin_id("Reco+")
    original = call("GET", f"/Plugins/{pid}/Configuration")
    names = [n for n in ("cinephile", "anime") if n in users]
    out = {}
    hss = "hss" in EXPECT
    mine = lambda: [x for x in call("GET", "/ModularHomeViews/UserSettings", token=as_user("potter")).get("EnabledSections") or [] if x.startswith("RecoPlusNouveautes")]
    # sections que HSS sert à « anime » : son accueil, chargé à chaque étape, remplit le cache de HSS (une heure, prolongée
    # à chaque visite) ; une section remise doit y revenir sans redémarrage (1.7.0 : rangées absentes pour un compte)
    served = lambda: {x.get("Section") for x in call("GET", "/HomeScreen/Sections", query={"userId": users["anime"]}, token=as_user("anime")).get("Items") or []}
    before = {"tableau": [x for x in hss_table() if x and x.startswith("RecoPlusNouveautes")], "potter": mine()} if hss else {}
    if hss and "anime" in users:
        before["servies (anime)"] = sorted(x for x in served() if x.startswith("RecoPlusNouveautes"))
    cfg = json.loads(json.dumps(original))
    cfg["HomeSections"] = [x for x in cfg.get("HomeSections") or [] if x.get("Id") != "Nouveautes"]
    call("POST", f"/Plugins/{pid}/Configuration", cfg)
    recompute()
    try:
        for n in names:
            rows = preview_cards(users[n])
            if [k for k in rows if k.startswith("Nouveautes")]:
                problems.append(f"{n} : section « Nouveautés » supprimée encore calculée {sorted(rows)}")
        if hss:
            time.sleep(2)
            out["supprimée"] = {"tableau": [x for x in hss_table() if x and x.startswith("RecoPlusNouveautes")], "potter": mine()}
            if out["supprimée"]["tableau"] or out["supprimée"]["potter"]:
                problems.append(f"section « Nouveautés » supprimée : encore dans HSS {out['supprimée']}")
            # aucune place vide laissée dans le tableau : HSS 3.0 ne sert plus rien quand un écart suit la première place
            if "anime" in users:
                now = served()
                out["sections servies par HSS (anime)"] = len(now)
                if not now:
                    problems.append("section « Nouveautés » supprimée : Home Screen Sections ne sert plus aucune section (place vide dans son tableau)")
    finally:
        cur = call("GET", f"/Plugins/{pid}/Configuration")
        call("POST", f"/Plugins/{pid}/Configuration", restored_from(original, cur))
        recompute()
    if hss:
        time.sleep(2)
        out["remise"] = {"tableau": [x for x in hss_table() if x and x.startswith("RecoPlusNouveautes")], "potter": mine()}
        if before.get("tableau") and not out["remise"]["tableau"]:
            problems.append(f"section « Nouveautés » remise : absente du tableau de HSS {out['remise']}")
        if before.get("potter") and not out["remise"]["potter"]:
            problems.append(f"section « Nouveautés » remise : pas cochée chez un compte qui a son propre choix {out['remise']}")
        if before.get("servies (anime)"):
            out["remise"]["servies (anime)"] = sorted(x for x in served() if x.startswith("RecoPlusNouveautes"))
            if not out["remise"]["servies (anime)"]:
                problems.append("section « Nouveautés » remise : Home Screen Sections ne la sert pas à un compte qui a ouvert son "
                                "accueil pendant la suppression (liste gardée en cache par HSS)")
    back = {n: [k for k in preview_cards(users[n]) if k.startswith("Nouveautes")] for n in names}
    out["calculée à nouveau"] = back
    return out


def feed_check(users):
    """
    Usages : les suggestions (/Items/Suggestions, bandeaux) et les recommandations de films lisent la section choisie
    (onglet Accueil). Section « Nouveautés » : seulement des titres de la bibliothèque arrivés depuis son nombre de jours, une seule
    catégorie pour les recommandations de films ; puis remis à leurs défauts (« Pour toi », catégories « Parce que »).
    """
    pid = plugin_id("Reco+")
    cfg = call("GET", f"/Plugins/{pid}/Configuration")
    days = int((sec_get(cfg, "Nouveautes") or {}).get("NewDays") or 30)
    cfg.update(SuggestionsSection="Nouveautes", MovieRecsSection="Nouveautes")
    call("POST", f"/Plugins/{pid}/Configuration", cfg)
    recompute()
    out = {}
    try:
        cut = dt.datetime.now(dt.timezone.utc) - dt.timedelta(days=days + 1)
        for name in [n for n in ("cinephile", "anime", "famille") if n in users]:
            uid = users[name]
            sugg = call("GET", "/Items/Suggestions", query={"userId": uid, "limit": 15, "type": "Movie,Series", "fields": "DateCreated"}).get("Items", [])
            recs = call("GET", "/Movies/Recommendations", query={"userId": uid, "categoryLimit": 5, "itemLimit": 20, "fields": "DateCreated"}) or []
            old = [i["Name"] for i in sugg + [x for r in recs for x in r.get("Items", [])]
                   if dt.datetime.fromisoformat(re.sub(r"(\.\d{6})\d+", r"\1", str(i.get("DateCreated") or "1970-01-01T00:00:00Z")).replace("Z", "+00:00")) < cut]
            out[name] = {"suggestions": [i["Name"] for i in sugg], "categories": [(r.get("BaselineItemName"), len(r.get("Items", []))) for r in recs]}
            # ce que l'aperçu dit que lit chaque usage = ce que Jellyfin sert vraiment (la section choisie, pas « Pour toi »)
            feeds = {f["Usage"]: f for f in call("GET", "/RecoPlus/Preview", query={"userId": uid, "lang": "fr"}).get("feeds") or []}
            want = [x.removesuffix(" (série)") for x in (feeds.get("Suggestions") or {}).get("Titles", [])]
            out[name]["apercu"] = want[:10]
            if (feeds.get("Suggestions") or {}).get("Section") != "Nouveautes":
                problems.append(f"{name} : l'aperçu ne lit pas la section « Nouveautés » pour les suggestions ({feeds.get('Suggestions')})")
            if [i["Name"] for i in sugg][:10] != want[:10]:
                problems.append(f"{name} : /Items/Suggestions ne sert pas la section choisie ({[i['Name'] for i in sugg][:5]} au lieu de {want[:5]})")
            rec_items = {x["Name"] for r in recs for x in r.get("Items", [])}
            feed_recs = {x.removesuffix(" (série)") for x in (feeds.get("MovieRecs") or {}).get("Titles", [])}
            if rec_items - feed_recs and len(feed_recs) >= 15:
                pass   # l'aperçu ne montre que les 15 premiers : rien à conclure au-delà
            elif rec_items - feed_recs:
                problems.append(f"{name} : /Movies/Recommendations sert des titres hors de la section choisie {sorted(rec_items - feed_recs)[:5]}")
            if not sugg:
                problems.append(f"{name} : suggestions vides avec la section « Nouveautés »")
            if old:
                problems.append(f"{name} : section « Nouveautés » pour les usages, mais des titres anciens servis {old[:5]}")
            if len(recs) > 1:
                problems.append(f"{name} : recommandations de films en {len(recs)} catégories au lieu d'une (section « Nouveautés »)")
    finally:
        cfg = call("GET", f"/Plugins/{pid}/Configuration")
        cfg.update(SuggestionsSection="PourToi", MovieRecsSection="ParceQue")
        call("POST", f"/Plugins/{pid}/Configuration", cfg)
        recompute()
    return out


def norm_id(x) -> str:
    return str(x or "").replace("-", "").lower()


def item_meta(ids) -> dict:
    """Fiches de la bibliothèque (année, sortie, note, genres, saga, type) par identifiant sans tirets."""
    ids = sorted({norm_id(i) for i in ids if i})
    out = {}
    for k in range(0, len(ids), 100):
        r = call("GET", "/Items", query={"Ids": ",".join(ids[k:k + 100]), "Recursive": "true", "Limit": 100,
                                           "Fields": "ProductionYear,PremiereDate,Genres,ProviderIds,DateCreated"})
        for it in r.get("Items", []):
            out[norm_id(it["Id"])] = it
    return out


def preview_cards(uid, lang="fr") -> dict:
    """Rangées de l'aperçu d'un compte (identifiant → cartes), seulement celles qui ont des cartes."""
    return {c["Id"]: c for c in call("GET", "/RecoPlus/Preview", query={"userId": uid, "lang": lang}).get("cards") or [] if c.get("Cards")}


def local_cards(row) -> list:
    return [x for x in (row or {}).get("Cards", []) if not x.get("External")]


def order_breaks(cards, meta, key) -> list:
    """Paires voisines dans le mauvais ordre (décroissant attendu) ; une saga peut avoir remplacé un volume par le premier
    pas encore vu (règle de saga) : une paire qui touche un titre de saga ne compte pas."""
    bad = []
    for a, b in zip(cards, cards[1:]):
        ma, mb = meta.get(norm_id(a.get("ItemId")), {}), meta.get(norm_id(b.get("ItemId")), {})
        if (ma.get("ProviderIds") or {}).get("TmdbCollection") or (mb.get("ProviderIds") or {}).get("TmdbCollection"):
            continue
        va, vb = key(ma), key(mb)
        if va is not None and vb is not None and va < vb:
            bad.append(f"{a['Name']} ({va}) avant {b['Name']} ({vb})")
    return bad


def hss_registered() -> set:
    """Sections que Home Screen Sections connaît vraiment (déclarées, dans ce démarrage de Jellyfin)."""
    return {x.get("Section") for x in call("GET", "/ModularHomeViews/Sections").get("Items", [])}


def hss_table() -> list:
    return [x.get("SectionId") for x in call("GET", f"/Plugins/{plugin_id('Home Screen')}/Configuration").get("SectionSettings") or []]


def custom_section_check(lib, users):
    """
    Sections personnalisées sur un vrai serveur, plusieurs à la fois, de toutes les formes :
    A « Animation » (classement, genre, en 2 rangées), B (titre vide, bibliothèque Films, année, note, ordre par note,
    6 titres), C (nouveautés, ordre par sortie), D (coupée), E (liste du moment, mélange : avec Seerr seulement).
    Chacune ne montre que ce que ses filtres acceptent, aucune ne reprend un titre d'une autre rangée ; la section coupée
    et la liste sans Seerr ne sont ni calculées ni déclarées ; avec HSS, déclarées, dans son tableau et cochées chez un
    compte qui a son propre choix. Puis : ordre de priorité (A en tête prend les titres d'animation de « Pour toi »),
    les deux usages qui lisent une section personnalisée, un redémarrage de Jellyfin (configuration et déclarations
    intactes, rangée coupée enfin retirée de HSS, remise : déclarée à nouveau), la suppression (tableau et choix du compte).
    La configuration est remise comme avant.
    """
    pid = plugin_id("Reco+")
    before = call("GET", f"/Plugins/{pid}/Configuration")
    facets = call("GET", "/RecoPlus/Facets")
    films = next((x["id"] for x in facets.get("libraries") or [] if x.get("name") == "Films"), None)
    out = {"bibliothèques (Facets)": [x.get("name") for x in facets.get("libraries") or []]}
    if not films or "Animation" not in (facets.get("genres") or []):
        problems.append(f"RecoPlus/Facets : bibliothèque « Films » ou genre « Animation » absents ({out['bibliothèques (Facets)']}, {(facets.get('genres') or [])[:10]})")
    n = int(before.get("NextCustomId") or 1)
    A, B, C, D, E, F = (f"Perso{n + k}" for k in range(6))
    seerr = "seerr" in EXPECT
    base = {"Enabled": True, "Source": "Ranking", "Kind": "Both", "Content": "Local", "OrderBy": "Taste"}
    sections = [
        {**base, "Id": A, "Title": "Animation test", "Kind": "Split", "Genres": ["Animation"]},
        {**base, "Id": B, "Title": "", "Libraries": [films] if films else [], "YearMin": 2000, "MinRating": 7, "OrderBy": "Rating", "Size": 6},
        {**base, "Id": C, "Title": "Sorties test", "Source": "New", "NewDays": 3650, "OrderBy": "Released"},
        {**base, "Id": D, "Title": "Coupée test", "Enabled": False},
        {**base, "Id": E, "Title": "Tendances test", "Source": "List", "List": "Tendances", "Content": "Mix"},
        # ancrée sur un titre aimé, tirée d'une liste du moment (avec Seerr) : « Parce que tu as aimé » n'est plus une source à part
        {**base, "Id": F, "Title": "", "Source": "List", "List": "Populaires", "Anchored": True, "SimilarityShare": 0.7, "MinTitles": 3},
    ]
    names_ = [x for x in ("anime", "famille", "cinephile", "potter") if x in users]

    def save(**kw):
        cfg = call("GET", f"/Plugins/{pid}/Configuration")
        cfg.update(kw)
        call("POST", f"/Plugins/{pid}/Configuration", cfg)

    def order(ids):
        """Sections dans cet ordre de priorité (les autres gardent le leur, à la suite)."""
        cur = call("GET", f"/Plugins/{pid}/Configuration")
        secs = cur.get("HomeSections") or []
        cur["HomeSections"] = [x for i in ids for x in secs if x.get("Id") == i] + [x for x in secs if x.get("Id") not in ids]
        call("POST", f"/Plugins/{pid}/Configuration", cur)

    # avant : premier titre d'animation de « Pour toi » de « anime » (pas épinglé), pour l'ordre de priorité
    first_anim = None
    if "anime" in users:
        rows0 = preview_cards(users["anime"])
        pt = [x for r in ("PourToi", "PourToiFilms", "PourToiSeries") for x in local_cards(rows0.get(r)) if not x.get("Pinned")]
        m0 = item_meta(x.get("ItemId") for x in pt)
        first_anim = next((x["Name"] for x in pt if "Animation" in (m0.get(norm_id(x.get("ItemId")), {}).get("Genres") or [])), None)

    call("POST", f"/Plugins/{pid}/Configuration", sec_add(call("GET", f"/Plugins/{pid}/Configuration"), sections) | {"NextCustomId": n + 6})
    recompute()
    try:
        for name in names_:
            rows = preview_cards(users[name])
            meta = item_meta(x.get("ItemId") for r in rows.values() for x in local_cards(r))
            g = lambda x: meta.get(norm_id(x.get("ItemId")), {})
            res = {}
            # A : animation seulement, films d'un côté, séries de l'autre
            for half, want in ((A + "Films", "Movie"), (A + "Series", "Series")):
                cards = local_cards(rows.get(half))
                res[half] = [x["Name"] for x in cards]
                wrong = [x["Name"] for x in cards if "Animation" not in (g(x).get("Genres") or []) or g(x).get("Type") != want]
                if wrong:
                    problems.append(f"{name} : section « Animation test », moitié {half}, titres hors filtre {wrong[:5]}")
            if A in rows:
                problems.append(f"{name} : section en 2 rangées servie aussi en une seule ({A})")
            if name in ("anime", "famille") and not (res[A + "Films"] or res[A + "Series"]):
                problems.append(f"{name} : section « Animation test » vide ({sorted(rows)})")
            # B : bibliothèque Films, depuis 2000, note ≥ 7, par note décroissante, 6 titres au plus
            cards = local_cards(rows.get(B))
            res[B] = [f"{x['Name']} ({g(x).get('ProductionYear')}, {g(x).get('CommunityRating')})" for x in cards]
            wrong = [x["Name"] for x in cards if g(x).get("Type") != "Movie" or (g(x).get("ProductionYear") or 0) < 2000 or (g(x).get("CommunityRating") or 0) < 7]
            if wrong:
                problems.append(f"{name} : section B (bibliothèque Films, depuis 2000, note ≥ 7) avec {wrong[:5]}")
            if len(cards) > 6:
                problems.append(f"{name} : section B réglée à 6 titres, {len(cards)} montrés")
            if name == "cinephile" and not cards:
                problems.append(f"{name} : section B (bibliothèque Films, depuis 2000, note ≥ 7) vide")
            if bad := order_breaks(cards, meta, lambda m: m.get("CommunityRating")):
                problems.append(f"{name} : section B pas rangée par note {bad[:3]}")
            # C : nouveautés, par date de sortie
            cards = local_cards(rows.get(C))
            res[C] = [f"{x['Name']} ({(g(x).get('PremiereDate') or '')[:10]})" for x in cards]
            if name in ("anime", "cinephile") and not cards:
                problems.append(f"{name} : section C (nouveautés) vide")
            if bad := order_breaks(cards, meta, lambda m: (m.get("PremiereDate") or "")[:10] or None):
                problems.append(f"{name} : section C pas rangée par date de sortie {bad[:3]}")
            # D coupée : rien ; E : seulement avec Seerr, avec des titres hors bibliothèque
            if D in rows:
                problems.append(f"{name} : section coupée calculée ({len(rows[D]['Cards'])} cartes)")
            if not seerr and E in rows:
                problems.append(f"{name} : section « liste du moment » sans Seerr calculée")
            if seerr:
                res[E] = [("↗ " if x.get("External") else "") + x["Name"] for x in (rows.get(E) or {}).get("Cards", [])]
                # F : ancrée, titre par défaut « Parce que tu as aimé X », jamais le titre aimé d'une rangée « Parce que »
                f_row = rows.get(F) or {}
                res[F] = {"titre": f_row.get("Title"), "titres": [x["Name"] for x in f_row.get("Cards", [])][:8]}
                anchors = {r.get("Title") for k, r in rows.items() if k.startswith("ParceQue")}
                if f_row and not str(f_row.get("Title") or "").startswith("Parce que tu as aimé "):
                    problems.append(f"{name} : section ancrée sur une liste du moment, titre « {f_row.get('Title')} » sans son titre aimé")
                if f_row and f_row.get("Title") in anchors:
                    problems.append(f"{name} : section ancrée et rangée « Parce que » autour du même titre aimé ({f_row.get('Title')})")
            # aucune section ne reprend un titre d'une autre rangée (reprises coupées par défaut)
            seen, dup = {}, set()
            for rid, r in rows.items():
                for x in local_cards(r):
                    if x["Name"] in seen and seen[x["Name"]] != rid:
                        dup.add(f"{x['Name']} ({seen[x['Name']]}, {rid})")
                    seen[x["Name"]] = rid
            if dup:
                problems.append(f"{name} : titres dans deux rangées avec des sections personnalisées {sorted(dup)[:5]}")
            out[name] = res
        if seerr and not any(x.get("External") for nm in names_ for x in (preview_cards(users[nm]).get(E) or {}).get("Cards", [])):
            problems.append("section « Tendances test » (mélange) sans aucun titre hors bibliothèque, pour aucun compte")
        # titre vide : « Ma sélection », traduit
        if names_:
            en = call("GET", "/RecoPlus/Preview", query={"userId": users[names_[-1]], "lang": "en"}).get("cards") or []
            t_en = next((c["Title"] for c in en if c["Id"] == B), None)
            out["titre par défaut (anglais)"] = t_en
            if t_en is not None and t_en != "My selection":
                problems.append(f"section sans titre : « {t_en} » en anglais au lieu de « My selection »")
        if "hss" in EXPECT:
            reg, table = hss_registered(), hss_table()
            want = {"RecoPlus" + x for x in (A + "Films", A + "Series", B, C)} | ({"RecoPlus" + E} if seerr else set())
            never = {"RecoPlus" + x for x in (A, D)} | (set() if seerr else {"RecoPlus" + E})
            out["déclarées à HSS"] = sorted(x for x in reg if "Perso" in (x or ""))
            if want - reg or never & reg:
                problems.append(f"HSS, sections personnalisées déclarées : manquent {sorted(want - reg)}, en trop {sorted(never & reg)}")
            if want - set(table) or never & set(table):
                problems.append(f"HSS, tableau : manquent {sorted(want - set(table))}, en trop {sorted(never & set(table))}")
            mine = call("GET", "/ModularHomeViews/UserSettings", token=as_user("potter")).get("EnabledSections") or []
            if want - set(mine):
                problems.append(f"HSS : nouvelles sections pas cochées chez un compte qui a son propre choix {sorted(want - set(mine))}")

        # ordre de priorité : A en tête prend le meilleur titre d'animation que « Pour toi » avait
        order([A])
        recompute()
        if "anime" in users and first_anim:
            rows = preview_cards(users["anime"])
            in_a = {x["Name"] for h in (A + "Films", A + "Series") for x in local_cards(rows.get(h))}
            in_pt = {x["Name"] for r in ("PourToi", "PourToiFilms", "PourToiSeries") for x in local_cards(rows.get(r))}
            out["priorité"] = f"« {first_anim} » : dans Animation test {first_anim in in_a}, dans Pour toi {first_anim in in_pt}"
            if first_anim not in in_a or first_anim in in_pt:
                problems.append(f"ordre de priorité, Animation test en tête : « {first_anim} » (premier titre d'animation de Pour toi avant) "
                                f"{'absent de la section' if first_anim not in in_a else 'encore dans Pour toi'}")
        else:
            out["priorité"] = "rien à vérifier : aucun titre d'animation dans « Pour toi » de anime"
        order(["PourToi", "Tendances", "Populaires", "Meilleurs", "Sorties", "AVenir", "Nouveautes", "ParceQue1", "ParceQue2", "ParceQue3", A, B, C, D, E, F, "Suite"])

        # usages : suggestions → B, recommandations de films → A
        save(SuggestionsSection=B, MovieRecsSection=A)
        recompute()
        for name in [x for x in ("cinephile", "anime") if x in users]:
            uid = users[name]
            sugg = call("GET", "/Items/Suggestions", query={"userId": uid, "limit": 15, "type": "Movie,Series", "fields": "ProductionYear"}).get("Items", [])
            recs = call("GET", "/Movies/Recommendations", query={"userId": uid, "categoryLimit": 5, "itemLimit": 20, "fields": "Genres"}) or []
            m = item_meta([i["Id"] for i in sugg] + [x["Id"] for r in recs for x in r.get("Items", [])])
            bad = [i["Name"] for i in sugg if m.get(norm_id(i["Id"]), {}).get("Type") != "Movie" or (m.get(norm_id(i["Id"]), {}).get("ProductionYear") or 0) < 2000
                   or (m.get(norm_id(i["Id"]), {}).get("CommunityRating") or 0) < 7]
            if bad:
                problems.append(f"{name} : /Items/Suggestions lit la section B, mais sert {bad[:5]}")
            if name == "cinephile" and not sugg:
                problems.append(f"{name} : /Items/Suggestions vide avec la section B")
            items = [x for r in recs for x in r.get("Items", [])]
            bad = [x["Name"] for x in items if "Animation" not in (m.get(norm_id(x["Id"]), {}).get("Genres") or [])]
            if bad:
                problems.append(f"{name} : /Movies/Recommendations lit « Animation test », mais sert {bad[:5]}")
            if len(recs) > 1:
                problems.append(f"{name} : /Movies/Recommendations en {len(recs)} catégories avec une section personnalisée")
            out[f"usages ({name})"] = {"suggestions": [i["Name"] for i in sugg][:8], "films": [(r.get("BaselineItemName"), len(r.get("Items", []))) for r in recs]}
        save(SuggestionsSection=before.get("SuggestionsSection") or "PourToi", MovieRecsSection=before.get("MovieRecsSection") or "ParceQue")

        out["redémarrage"] = restart_check(A, B, C)
    finally:
        cur = call("GET", f"/Plugins/{pid}/Configuration")
        call("POST", f"/Plugins/{pid}/Configuration", restored_from(before, cur))   # un identifiant n'est jamais réutilisé
        if "hss" in EXPECT:
            gone = [x for x in hss_table() if "Perso" in (x or "")]
            if gone:
                problems.append(f"sections personnalisées supprimées encore dans le tableau de HSS {gone}")
            mine = call("GET", "/ModularHomeViews/UserSettings", token=as_user("potter")).get("EnabledSections") or []
            if [x for x in mine if "Perso" in (x or "")]:
                problems.append(f"sections personnalisées supprimées encore dans le choix d'un compte {[x for x in mine if 'Perso' in x]}")
        recompute()
    return out


def restart_check(A, B, C):
    """
    Redémarrage de Jellyfin avec des sections personnalisées et une rangée coupée : configuration identique, sections
    déclarées et calculées à nouveau ; HSS n'a pas de retrait, la rangée coupée ne disparaît de ses sections qu'au
    redémarrage ; remise ensuite, elle est déclarée tout de suite (sans redémarrer).
    """
    if not shutil.which("docker"):
        return "pas de Docker ici : redémarrage non vérifié"
    pid = plugin_id("Reco+")
    cfg = call("GET", f"/Plugins/{pid}/Configuration")
    sec_set(cfg, "Nouveautes", Enabled=False)
    call("POST", f"/Plugins/{pid}/Configuration", cfg)
    before = call("GET", f"/Plugins/{pid}/Configuration")
    import subprocess
    subprocess.run(["docker", "restart", "jf"], check=True, capture_output=True)
    time.sleep(5)
    wait("redémarrage de Jellyfin", lambda: (lambda i: isinstance(i, dict) and i.get("Version"))(call("GET", "/System/Info/Public", tries=1)), timeout=300, every=3)
    wait("Reco+ après le redémarrage", lambda: call("GET", "/RecoPlus/Status").get("checks"), timeout=300)
    after = call("GET", f"/Plugins/{pid}/Configuration")
    diff = config_diff(before, after)
    if diff:
        problems.append(f"redémarrage : configuration changée {diff[:8]}")
    out = {"configuration": "identique" if not diff else diff[:8]}
    if "hss" in EXPECT:
        want = {"RecoPlus" + x for x in (A + "Films", A + "Series", B, C)}
        reg = wait("sections Reco+ déclarées à HSS", lambda: (lambda r: r if want <= r else None)(hss_registered()), timeout=180)
        if "RecoPlusNouveautes" in reg:
            problems.append("redémarrage : rangée coupée encore déclarée à Home Screen Sections")
        cfg = call("GET", f"/Plugins/{pid}/Configuration")
        sec_set(cfg, "Nouveautes", Enabled=True)
        call("POST", f"/Plugins/{pid}/Configuration", cfg)
        time.sleep(3)
        back = "RecoPlusNouveautes" in hss_registered()
        if not back:
            problems.append("rangée remise après un redémarrage : pas déclarée à nouveau à Home Screen Sections (il faudrait redémarrer)")
        out["HSS"] = f"rangée coupée retirée au redémarrage : {'RecoPlusNouveautes' not in reg} ; remise, déclarée aussitôt : {back}"
    else:
        cfg = call("GET", f"/Plugins/{pid}/Configuration")
        sec_set(cfg, "Nouveautes", Enabled=True)
        call("POST", f"/Plugins/{pid}/Configuration", cfg)
    recompute()
    return out


def by_id(x):
    """Liste d'objets à identifiant (sections) en dictionnaire par identifiant, sinon None."""
    if isinstance(x, list) and x and all(isinstance(e, dict) and "Id" in e for e in x):
        return {e["Id"]: e for e in x}
    return None


def config_diff(a, b, path="") -> list:
    """Valeurs différentes entre deux configurations (clés absentes d'un côté comprises), chemin par chemin ; une liste
    de sections se compare section par section (« HomeSections.Tendances.MinPopularity »), et son ordre à part."""
    ia, ib = by_id(a), by_id(b)
    if ia is not None and ib is not None:
        # ordre des sections présentes des deux côtés (une section ajoutée ou retirée se voit à part, par ses valeurs)
        ka, kb = [i for i in ia if i in ib], [i for i in ib if i in ia]
        order = [] if ka == kb else [f"{path}.(ordre) : {ka!r} → {kb!r}"]
        return order + config_diff(ia, ib, path)
    if isinstance(a, dict) and isinstance(b, dict):
        res = []
        for k in sorted(set(a) | set(b)):
            res += config_diff(a.get(k), b.get(k), f"{path}.{k}" if path else k)
        return res
    if isinstance(a, float) or isinstance(b, float):
        try:
            return [] if abs(float(a) - float(b)) < 1e-9 else [f"{path} : {a!r} → {b!r}"]
        except (TypeError, ValueError):
            pass
    return [] if a == b else [f"{path} : {str(a)[:80]!r} → {str(b)[:80]!r}"]


def pour_toi_off_check(users):
    """« Pour toi » coupée : ni calculée ni montrée, et ses meilleurs titres passent aux rangées suivantes (avant 1.4.0,
    masquée par HSS, elle les gardait pour elle et ils disparaissaient de l'accueil)."""
    pid = plugin_id("Reco+")
    names_ = [x for x in ("cinephile", "anime") if x in users]
    top = {}
    for name in names_:
        rows = preview_cards(users[name])
        top[name] = [x["Name"] for r in ("PourToi", "PourToiFilms", "PourToiSeries") for x in local_cards(rows.get(r)) if not x.get("Pinned")][:3]
    cfg = call("GET", f"/Plugins/{pid}/Configuration")
    sec_set(cfg, "PourToi", Enabled=False)
    call("POST", f"/Plugins/{pid}/Configuration", cfg)
    recompute()
    out = {}
    try:
        for name in names_:
            rows = preview_cards(users[name])
            where = {t: next((rid for rid, r in rows.items() for x in local_cards(r) if x["Name"] == t), None) for t in top[name]}
            out[name] = where
            if any(r in rows for r in ("PourToi", "PourToiFilms", "PourToiSeries")):
                problems.append(f"{name} : « Pour toi » coupée mais encore calculée")
            if top[name] and not where[top[name][0]]:
                problems.append(f"{name} : « Pour toi » coupée, son premier titre « {top[name][0]} » n'est plus sur l'accueil ({sorted(rows)})")
    finally:
        cfg = call("GET", f"/Plugins/{pid}/Configuration")
        sec_set(cfg, "PourToi", Enabled=True)
        call("POST", f"/Plugins/{pid}/Configuration", cfg)
        recompute()
    return out


def config_page_check(users):
    """
    Page de configuration dans un vrai navigateur, en administrateur : chaque onglet s'ouvre sans erreur JavaScript ;
    Enregistrer sans rien toucher ne change aucune valeur (une section aux valeurs inconnues de la bibliothèque comprise) ;
    une section créée dans la page (titre, films seulement, genre coché, taille, montée d'un cran dans la priorité, lue par
    les suggestions) est enregistrée telle quelle ; dupliquer et supprimer aussi. La configuration est remise comme avant.
    """
    try:
        from playwright.sync_api import sync_playwright
        import shots
    except ImportError:
        return {"absent": "Playwright non installé"}
    pid = plugin_id("Reco+")
    original = call("GET", f"/Plugins/{pid}/Configuration")
    n = int(original.get("NextCustomId") or 1)
    keep = {"Id": f"Perso{n}", "Title": "Gardée telle quelle", "Enabled": True, "Source": "Ranking", "Kind": "Both", "Content": "Local",
            "OrderBy": "Rating", "Genres": ["Genre absent de la bibliothèque"], "People": ["Personne inconnue"], "YearMin": 1990, "MinRating": 6.5, "Size": 9}
    cfg = dict(original)
    sections = [keep]
    if os.environ.get("SIM_HOSTILE"):
        # titres aux métadonnées hostiles, forcés dans l'aperçu (étiquettes qu'eux seuls portent, en tête de la priorité)
        sections.append({"Id": f"Perso{n + 1}", "Title": "Pièges", "Enabled": True, "Source": "Ranking", "Kind": "Both", "Content": "Local",
                         "OrderBy": "Taste", "Tags": ["javascript:window.__rpxss=1", "../../etc/passwd"]})
    sec_add(cfg, sections[1:], first=True)   # pièges : section en tête de la priorité
    sec_add(cfg, sections[:1])
    cfg["NextCustomId"] = n + 2
    call("POST", f"/Plugins/{pid}/Configuration", cfg)
    if os.environ.get("SIM_HOSTILE"):
        recompute()
    start = call("GET", f"/Plugins/{pid}/Configuration")
    info = call("GET", "/System/Info/Public")
    admin_id = next(u["Id"] for u in call("GET", "/Users") if u["Name"] == "admin")
    errors: list = []
    other_plugin_errors: list = []
    out = {}
    get = lambda: call("GET", f"/Plugins/{pid}/Configuration")

    def submit(page):
        page.evaluate("() => document.querySelector('#rpSaved').classList.add('rp-hidden')")
        page.click("#rpSaveBar button[type=submit]")
        # enregistrer passe par Jellyfin, qui peut être occupé par un calcul complet : 30 s ne suffisaient pas toujours (12.4 je,
        # 2026-12-02, le même test vert juste avant et juste après)
        page.wait_for_selector("#rpSaved:not(.rp-hidden)", state="visible", timeout=90000)
        time.sleep(1)

    try:
        with sync_playwright() as p:
            b, ctx = shots._context(p, BASE, info.get("Id", ""), admin_id, TOKEN, "fr-FR")
            page = ctx.new_page()
            page.on("dialog", lambda d: d.accept())   # « Supprimer la section … ? »
            page.on("pageerror", lambda e: errors.append(f"erreur JavaScript : {e}"))
            # an error raised by another plugin's script is attributed to it by the script's address, not by its text
            page.on("console", lambda m: (other_plugin_errors.append(f"{m.location.get('url', '')} : {m.text}"[:300])
                                          if OTHER_PLUGIN_SCRIPT.search(m.location.get("url") or "") else errors.append(f"console : {m.text}"[:300]))
                    if m.type == "error" and "Failed to load resource" not in m.text else None)
            shots._open(page, BASE, "configurationpage?name=RecoPlus", "admin", ADMIN_PASSWORD, "#RecoPlusConfigPage .rp-tab", OUT, "config-ui")
            time.sleep(3)
            page.select_option("#rpLevel", "3")
            page.dispatch_event("#rpLevel", "change")
            tabs = page.evaluate("() => [...document.querySelectorAll('#RecoPlusConfigPage .rp-tab')].filter(b => b.offsetParent && !b.classList.contains('rp-dev')).map(b => b.dataset.tab)")
            # accessibilité (axe-core) de la page Reco+ seule, onglet par onglet : règles WCAG A et AA
            a11y: dict = {}
            try:
                page.add_script_tag(url="https://cdnjs.cloudflare.com/ajax/libs/axe-core/4.10.2/axe.min.js")
            except Exception as e:
                a11y["axe"] = f"non chargé : {e}"
            for tab in tabs:
                page.click(f'.rp-tab[data-tab="{tab}"]')
                time.sleep(1)
                if "axe" not in a11y:
                    v = page.evaluate("""async () => (await axe.run('#RecoPlusConfigPage', {runOnly: {type: 'tag', values: ['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa']}}))
                        .violations.map(x => ({id: x.id, impact: x.impact, n: x.nodes.length,
                            exemples: x.nodes.slice(0, 4).map(n => [String(n.target), ((n.any || [])[0] || {}).data || null])}))""")
                    for x in v:
                        k = f"{x['id']} ({x['impact']})"
                        a11y.setdefault(k, {})[tab] = x["n"]
                        a11y[k].setdefault("exemples", []).extend(x.get("exemples") or [])
                        a11y[k]["exemples"] = a11y[k]["exemples"][:8]
            out["onglets"] = tabs
            out["accessibilité"] = a11y or "aucune violation WCAG A / AA"
            grave = {k: {t: n for t, n in v.items() if t != "exemples"} for k, v in a11y.items() if "(serious)" in k or "(critical)" in k}
            if grave:
                problems.append(f"page de configuration : accessibilité, violations WCAG A / AA sérieuses ou critiques {grave} (exemples dans le rapport)")
            # aperçu d'un compte (titres de la bibliothèque, hostiles compris) : affiché comme du texte, aucun script exécuté
            page.click('.rp-tab[data-tab="apercu"]')
            try:
                page.select_option("#rpPreviewUser", users.get("anime") or next(iter(users.values())))
            except Exception:
                pass   # compte absent de la liste : aperçu du compte proposé par défaut
            page.click("#rpPreviewBtn")
            try:
                page.wait_for_selector("#rpPreviewCards .rp-pv-card", timeout=60000)
            except Exception:
                pass   # aperçu vide : la vérification qui suit porte sur les scripts, pas sur les cartes
            time.sleep(2)
            if page.evaluate("() => !!window.__rpxss"):
                problems.append("page de configuration, aperçu : un script venu des métadonnées s'est exécuté")
            out["aperçu, script exécuté"] = page.evaluate("() => !!window.__rpxss")
            if os.environ.get("SIM_HOSTILE"):
                shown = page.evaluate("() => (document.querySelector('#rpPreviewCards') || {}).textContent || ''")
                out["aperçu, titres hostiles affichés"] = "Piège" in shown or "AAAAAAAAAA" in shown
                if not out["aperçu, titres hostiles affichés"]:
                    problems.append("page de configuration, aperçu : titres hostiles jamais affichés (contrôle des scripts sans objet)")

            # 1. enregistrer sans rien toucher
            page.click('.rp-tab[data-tab="general"]')
            submit(page)
            diff = config_diff(start, get())
            out["enregistrer sans changement"] = diff[:10] or "aucune valeur changée"
            if diff:
                problems.append(f"page : enregistrer sans rien toucher change {len(diff)} valeur(s) {diff[:6]}")

            # 2. une section créée dans la page
            page.click('.rp-tab[data-tab="accueil"]')
            cards = "() => [...document.querySelectorAll('#rpSections .rp-section')].map(c => c.dataset.id)"
            page.select_option("#rpSectionFrom", "Suite")
            page.click("#rpSectionAdd")
            new = page.evaluate(cards)[-1]
            page.fill(f"#rp_s_{new}_Title", "Créée dans la page")
            page.select_option(f"#rp_s_{new}_Kind", "Movies")
            # filtres : champs à jetons, frappe caractère par caractère puis Entrée (genre proposé, étiquette inconnue gardée)
            page.type(f"#rp_s_{new}_Genres", "Animation", delay=15)
            page.press(f"#rp_s_{new}_Genres", "Enter")
            page.type(f"#rp_s_{new}_ExcludeTags", "found footage", delay=15)
            page.press(f"#rp_s_{new}_ExcludeTags", "Enter")
            page.fill(f"#rp_s_{new}_Size", "7")
            order_before = page.evaluate(cards)
            page.click(f'#rpSections .rp-section[data-id="{new}"] button[data-move="-1"]')
            order_page = page.evaluate(cards)
            page.select_option("#rp_c_SuggestionsSection", new)
            submit(page)
            c = get()
            made = sec_get(c, new)
            out["section créée"] = made
            want = {"Title": "Créée dans la page", "Kind": "Movies", "Genres": ["Animation"], "ExcludeTags": ["found footage"], "Size": 7, "Enabled": True, "Source": "Ranking"}
            if not made or any(made.get(k) != v for k, v in want.items()):
                problems.append(f"page : section créée mal enregistrée {made} (attendu {want})")
            i = order_before.index(new) if new in order_before else -1
            saved_order = [x.get("Id") for x in c.get("HomeSections") or []]
            if i <= 0 or new not in saved_order or order_page.index(new) != i - 1 or saved_order[: len(order_page)] != order_page:
                problems.append(f"page : priorité montée d'un cran mal enregistrée (page {order_page}, enregistrée {saved_order})")
            if c.get("SuggestionsSection") != new:
                problems.append(f"page : suggestions réglées sur la section créée, enregistré {c.get('SuggestionsSection')}")
            k0 = sec_get(c, keep["Id"])
            if config_diff(sec_get(start, keep["Id"]), k0 or {}):
                problems.append(f"page : la section existante a changé en en créant une autre {config_diff(sec_get(start, keep['Id']), k0 or {})[:5]}")
            other = [d for d in config_diff({**start, "HomeSections": None}, {**c, "HomeSections": None}) if d.split(" ")[0].split(".")[0] not in ("NextCustomId", "SuggestionsSection", "SectionsOffered")]
            if other:
                problems.append(f"page : créer une section a changé d'autres réglages {other[:6]}")

            # 3. dupliquer la section existante, supprimer celle créée
            page.click('.rp-tab[data-tab="accueil"]')
            page.click(f'#rpSections .rp-section[data-id="{keep["Id"]}"] .rp-section-head button.raised >> nth=0')
            page.click(f'#rpSections .rp-section[data-id="{new}"] .rp-section-head button.raised >> nth=1')
            submit(page)
            d = get()
            ids = [x.get("Id") for x in d.get("HomeSections") or []]
            start_ids = {x.get("Id") for x in start.get("HomeSections") or []}
            copy = next((x for x in d.get("HomeSections") or [] if x.get("Id") not in start_ids and x.get("Id") != new), None)
            out["après duplication et suppression"] = ids
            if new in ids:
                problems.append("page : section supprimée encore enregistrée")
            if not copy or config_diff({**sec_get(start, keep["Id"]), "Id": "", "Title": ""}, {**copy, "Id": "", "Title": ""}):
                problems.append(f"page : copie d'une section différente de l'originale {copy}")
            if d.get("SuggestionsSection") != "Jellyfin":
                problems.append(f"page : section lue par les suggestions supprimée, enregistré {d.get('SuggestionsSection')} au lieu de Jellyfin")
            out["suggestions après suppression"] = d.get("SuggestionsSection")
            page.screenshot(path=str(OUT / "config-sections.jpg"), full_page=True, type="jpeg", quality=60)

            # 4. la page et l'accueil en allemand et en espagnol (réglage « Langue » du plugin)
            src = Path(__file__).resolve().parents[2] / "src" / "RecoPlus.Engine"
            for lang_name, file in (("German", "german"), ("Spanish", "spanish")):
                tr = json.loads((src / f"{file}.json").read_text(encoding="utf-8"))
                c = get()
                c["Language"] = lang_name
                call("POST", f"/Plugins/{pid}/Configuration", c)
                page.reload(wait_until="domcontentloaded")
                page.wait_for_selector("#RecoPlusConfigPage .rp-tab", state="attached", timeout=90000)
                time.sleep(3)
                labels = dict(page.evaluate("() => [...document.querySelectorAll('#RecoPlusConfigPage .rp-tab')].map(b => [b.dataset.tab, b.textContent.trim()])"))
                want = {"etat": tr["Status"], "general": tr["General"], "accueil": tr["Home"], "apercu": tr["Preview"]}
                add = page.evaluate("() => (document.querySelector('#rpSectionAdd') || {}).textContent || ''").strip()
                wrong = {k: labels.get(k) for k, v in want.items() if labels.get(k) != v}
                if "listes" in labels:   # onglet Listes dissous en 1.5.0 (réglages dans l'onglet Accueil et les sections)
                    wrong["onglet Listes"] = labels["listes"]
                if add != tr["Add a section"]:
                    wrong["#rpSectionAdd"] = add
                rows = preview_cards(next(iter(users.values())) if not users.get("cinephile") else users["cinephile"], lang="fr")
                pt = next((r["Title"] for k, r in rows.items() if k == "PourToi"), None)
                if pt is not None and not ((sec_get(original, "PourToi") or {}).get("Title") or "") and pt != tr["For you"]:
                    wrong["rangée Pour toi"] = pt
                out[f"langue {lang_name}"] = wrong or "page et rangées traduites"
                if wrong:
                    problems.append(f"page en {lang_name} : textes non traduits {wrong}")
            b.close()
    finally:
        call("POST", f"/Plugins/{pid}/Configuration", restored_from(original, get()))
    errors = [e for e in errors if "favicon" not in e and "🎬 Media Bar" not in e]   # erreurs des autres plugins : pas celles de Reco+
    out["erreurs"] = errors[:10]
    if other_plugin_errors:
        out["erreurs d'autres plugins (attribuées par l'adresse de leur script)"] = other_plugin_errors[:10]
    if errors:
        problems.append(f"page de configuration : {len(errors)} erreur(s) JavaScript {errors[:3]}")
    return out


ADMIN_ROUTES = [("GET", "/RecoPlus/Status"), ("GET", "/RecoPlus/Genres"), ("GET", "/RecoPlus/Facets"), ("GET", "/RecoPlus/Preview"),
                ("GET", "/RecoPlus/Logs"), ("POST", "/RecoPlus/Recompute"), ("POST", "/RecoPlus/HomeSections/Setup"), ("POST", "/RecoPlus/Checks"),
                ("POST", "/RecoPlus/Secret"), ("POST", "/RecoPlus/TestSeerr"), ("POST", "/RecoPlus/TestWebhook"), ("POST", "/RecoPlus/Calibration/Start"),
                ("GET", "/RecoPlus/Calibration/Data"), ("GET", "/RecoPlus/Calibration/Export"), ("POST", "/RecoPlus/Calibration/Cancel"),
                ("POST", "/RecoPlus/Calibration/Apply"), ("POST", "/RecoPlus/Calibration/Rollback"), ("POST", "/RecoPlus/Engine/Reset"),
                ("GET", "/RecoPlus/Activity/Export"), ("POST", "/RecoPlus/Activity/Erase")]
USER_ROUTES = [("GET", "/RecoPlus/Extended"), ("POST", "/RecoPlus/Impressions"), ("POST", "/RecoPlus/Request"), ("POST", "/RecoPlus/Client"),
               ("GET", "/RecoPlus/Me"), ("POST", "/RecoPlus/Me"), ("GET", "/RecoPlus/UserPage"), ("GET", "/RecoPlus/I18n")]


def status_of(method, path, token, query=None, body=None) -> int:
    """Code HTTP d'un appel (jeton donné ; « - » : aucun jeton). Une réponse 2xx vaut 200."""
    try:
        _call(method, path, body if body is not None else ({} if method == "POST" else None), query, 30, token=token)
        return 200
    except HttpError as e:
        return e.status


def security_check(users):
    """
    Droits : un compte ordinaire n'atteint aucune route d'administration de Reco+ (configuration, aperçu, secrets,
    calibrage, journal…) ; sans session, aucune route du plugin sauf le script et l'icône ; un compte ne lit que ses propres
    réglages. Secrets : la clé de Seerr n'apparaît nulle part en entier (configuration, état, journal du plugin et du
    serveur, fichiers de Jellyfin) sauf dans le magasin de secrets, lisible par le seul serveur. Lancé en dernier : une
    route mal protégée ferait vraiment son effet.
    """
    out = {}
    name = next(x for x in ("famille", "cinephile", "anime") if x in users)
    tok = as_user(name)
    other = next(u for n, u in users.items() if n not in (name, "admin"))
    open_ = [f"{m} {p}" for m, p in ADMIN_ROUTES if status_of(m, p, tok, {"userId": other}) not in (401, 403)]
    if open_:
        problems.append(f"sécurité : routes d'administration atteintes par un compte ordinaire {open_}")
    anon = [f"{m} {p}" for m, p in ADMIN_ROUTES + USER_ROUTES if status_of(m, p, "-") not in (401, 403)]
    if anon:
        problems.append(f"sécurité : routes atteintes sans session {anon}")
    pid = plugin_id("Reco+")
    cfg_user = status_of("GET", f"/Plugins/{pid}/Configuration", tok)
    out["configuration lue par un compte ordinaire"] = cfg_user
    if cfg_user == 200:
        problems.append("sécurité : la configuration de Reco+ est lisible par un compte ordinaire (Jellyfin)")
    if status_of("POST", f"/Plugins/{pid}/Configuration", tok, body=call("GET", f"/Plugins/{pid}/Configuration")) == 200:
        problems.append("sécurité : la configuration de Reco+ est modifiable par un compte ordinaire")
    # un compte ne voit que ses réglages, même en demandant ceux d'un autre
    if call("GET", "/RecoPlus/Me", query={"lang": "fr", "userId": other}, token=tok) != call("GET", "/RecoPlus/Me", query={"lang": "fr"}, token=tok):
        problems.append("sécurité : RecoPlus/Me avec l'identifiant d'un autre compte ne rend pas les réglages du compte connecté")
    out["routes vérifiées"] = len(ADMIN_ROUTES) + len(USER_ROUTES)
    key = getattr(eco, "SEERR_KEY", None)
    if key and shutil.which("docker"):
        import subprocess
        where = []
        if key in json.dumps(call("GET", f"/Plugins/{pid}/Configuration")):
            where.append("configuration")
        if key in json.dumps(call("GET", "/RecoPlus/Status", query={"lang": "fr"})):
            where.append("état")
        if key in json.dumps(call("GET", "/RecoPlus/Logs", query={"all": "true"})):
            where.append("journal du plugin")
        logs = subprocess.run(["docker", "logs", "jf"], capture_output=True, text=True)
        if key in logs.stdout + logs.stderr:
            where.append("journal du serveur")
        files = subprocess.run(["docker", "exec", "jf", "grep", "-rlF", key, "/config"], capture_output=True, text=True).stdout.split()
        # Jellyfin Enhanced garde sa propre copie de la clé (sa configuration) : son affaire, pas celle de Reco+
        where += [f for f in files if not f.endswith("/secrets.json") and "JellyfinEnhanced" not in f]
        if where:
            problems.append(f"sécurité : clé de Seerr en clair dans {where}")
        found = subprocess.run(["docker", "exec", "jf", "find", "/config", "-path", "*RecoPlus*", "-name", "secrets.json", "-exec", "stat", "-c", "%a %n", "{}", "+"],
                               capture_output=True, text=True).stdout
        modes = sorted(x for x in found.split("\n") if x.strip())
        out["magasin de secrets"] = modes
        if any(not m.startswith("600 ") for m in modes):
            problems.append(f"sécurité : magasin de secrets lisible par d'autres {modes}")
        out["clé de Seerr en clair"] = where or "nulle part"
    return out


def split_merge_check(users):
    """
    Rangée préréglée séparée puis réunie, avec HSS : dans le tableau, la nouvelle forme prend la place de l'ancienne ;
    seul un compte qui a son propre choix est mis à jour ; un compte qui suit le tableau n'obtient pas de choix figé.
    """
    import subprocess
    pid = plugin_id("Reco+")

    def entries():
        if not shutil.which("docker"):
            return None
        raw = subprocess.run(["docker", "exec", "jf", "sh", "-c", "cat /config/plugins/configurations/*HomeScreenSections*/ModularHomeSettings.json 2>/dev/null"],
                             capture_output=True, text=True).stdout
        try:
            data = json.loads(raw or "null")
        except ValueError:
            return None
        lst = data.get("UserSettings") if isinstance(data, dict) else data
        return len(lst or [])

    def table_ids():
        return [x for x in hss_table() if x and x.startswith("RecoPlusNouveautes")]

    out = {"avant": table_ids()}
    n0, pos0 = entries(), hss_table().index("RecoPlusNouveautes") if "RecoPlusNouveautes" in hss_table() else None
    mine0 = call("GET", "/ModularHomeViews/UserSettings", token=as_user("potter")).get("EnabledSections") or []
    try:
        for kind, want in (("Split", ["RecoPlusNouveautesFilms", "RecoPlusNouveautesSeries"]), ("Both", ["RecoPlusNouveautes"])):
            cfg = call("GET", f"/Plugins/{pid}/Configuration")
            sec_set(cfg, "Nouveautes", Kind=kind)
            call("POST", f"/Plugins/{pid}/Configuration", cfg)
            time.sleep(2)
            ids = table_ids()
            mine = call("GET", "/ModularHomeViews/UserSettings", token=as_user("potter")).get("EnabledSections") or []
            out[kind] = {"tableau": ids, "potter": [x for x in mine if x.startswith("RecoPlusNouveautes")], "choix enregistrés": entries()}
            if sorted(ids) != sorted(want):
                problems.append(f"rangée « Nouveautés » en {kind} : tableau HSS {ids} au lieu de {want}")
            if pos0 is not None and ids and hss_table().index(ids[0]) != pos0:
                problems.append(f"rangée « Nouveautés » en {kind} : plus à sa place dans le tableau ({hss_table().index(ids[0])} au lieu de {pos0})")
            if ("RecoPlusNouveautes" in mine0) and sorted(x for x in mine if x.startswith("RecoPlusNouveautes")) != sorted(want):
                problems.append(f"rangée « Nouveautés » en {kind} : choix propre du compte {mine} au lieu de {want}")
            if n0 is not None and entries() != n0:
                problems.append(f"rangée « Nouveautés » en {kind} : {entries()} comptes avec un choix enregistré au lieu de {n0} (comptes figés)")
    finally:
        cfg = call("GET", f"/Plugins/{pid}/Configuration")
        sec_set(cfg, "Nouveautes", Kind="Both")
        call("POST", f"/Plugins/{pid}/Configuration", cfg)
    return out


def bounds_check(users):
    """Valeurs absurdes écrites par l'API (énormes, négatives, textes inconnus) : le serveur les borne, le calcul tient,
    chaque rangée garde une taille raisonnable ; puis la configuration est remise."""
    pid = plugin_id("Reco+")
    original = call("GET", f"/Plugins/{pid}/Configuration")
    skip = {"NextCustomId", "ListThresholdsVersion", "ExtendedBoldness"}
    out = {}
    try:
        for label, big in (("énormes", 10 ** 9), ("négatives", -(10 ** 9))):
            cfg = json.loads(json.dumps(original))
            def walk(d):
                for k, v in list(d.items()):
                    if k in skip:
                        continue
                    if isinstance(v, bool):
                        continue
                    if isinstance(v, (int, float)):
                        d[k] = big if isinstance(v, int) else float(big)
                    elif isinstance(v, dict):
                        walk(v)
                    elif isinstance(v, list):
                        for x in v:
                            if isinstance(x, dict):
                                walk(x)
            walk(cfg)
            cfg.update(TimeZone="Pas/UnFuseau", Region="ZZ,??", RegionFallback="Atlantide", RatingCountry="XX")
            # sections inconnue et en double : ignorées, jamais une erreur
            cfg["HomeSections"] = [{"Id": "Inconnue", "Title": "identifiant inconnu"}] +(cfg.get("HomeSections") or []) + [dict((cfg.get("HomeSections") or [{}])[-1])]
            call("POST", f"/Plugins/{pid}/Configuration", cfg)
            recompute()
            st = call("GET", "/RecoPlus/Status")
            if st["engine"].get("LastError"):
                problems.append(f"valeurs {label} : calcul en échec ({st['engine']['LastError']})")
            sizes = {}
            for name in [x for x in ("cinephile", "anime") if x in users]:
                rows = preview_cards(users[name])
                sizes[name] = {k: len(v["Cards"]) for k, v in rows.items()}
                # des minimums énormes peuvent tout écarter : une rangée vide n'est pas une erreur ici
                if any(len(v["Cards"]) > 60 for v in rows.values()):
                    problems.append(f"valeurs {label}, {name} : rangée de plus de 60 titres {sizes[name]}")
            out[label] = sizes
        # beaucoup de sections, beaucoup de filtres : le calcul tient en temps borné, l'enregistrement aussi
        cfg = json.loads(json.dumps(original))
        n = int(cfg.get("NextCustomId") or 1)
        cfg["HomeSections"] = (cfg.get("HomeSections") or []) + [{"Id": f"Perso{n + k}", "Title": f"Masse {k}", "Enabled": True, "Source": ["Ranking", "New", "List"][k % 3], "Kind": "Split",
                                  "Content": "Mix", "OrderBy": ["Taste", "Random", "Rating"][k % 3], "Genres": [f"g{j}" for j in range(100)] + ["Animation"],
                                  "People": [f"p{j}" for j in range(100)]} for k in range(300)]
        cfg["NextCustomId"] = n + 300
        t0 = time.time()
        code, _ = raw_call("POST", f"/Plugins/{pid}/Configuration", json.dumps(cfg).encode())
        recompute()
        dt = time.time() - t0
        st = call("GET", "/RecoPlus/Status")
        out["300 sections"] = {"enregistrement": code, "secondes": round(dt), "erreur": st["engine"].get("LastError")}
        if code >= 500 or st["engine"].get("LastError") or dt > 600:
            problems.append(f"300 sections ajoutées : {out['300 sections']}")
    finally:
        call("POST", f"/Plugins/{pid}/Configuration", restored_from(original, call("GET", f"/Plugins/{pid}/Configuration")))   # jamais réutilisé
        recompute()
    back = {n: len(preview_cards(users[n])) for n in ("cinephile", "anime") if n in users}
    out["remises"] = back
    if not all(back.values()):
        problems.append(f"valeurs hors bornes : configuration remise, mais des comptes sans rangée {back}")
    return out


def docker(*args, check=False) -> str:
    """Commande Docker sur le conteneur du test (sortie standard) ; vide sans Docker."""
    if not shutil.which("docker"):
        return ""
    import subprocess
    r = subprocess.run(["docker", *args], capture_output=True, text=True)
    if check and r.returncode:
        raise RuntimeError(f"docker {' '.join(args[:3])} : {r.stderr.strip()[:200]}")
    return r.stdout


def data_dir() -> str:
    """Dossier de données de Reco+ dans le conteneur."""
    found = docker("exec", "jf", "find", "/config", "-name", "recommandations.json", "-path", "*RecoPlus*").split()
    return found[0].rsplit("/", 1)[0] if found else ""


def hook_requests() -> list:
    p = os.environ.get("SIM_HOOK_LOG")
    if not p or not Path(p).is_file():
        return []
    return [json.loads(x) for x in Path(p).read_text(encoding="utf-8").splitlines() if x.strip()]


def webhook_check():
    """
    Notifications : le bouton de test atteint le récepteur (Gotify : jeton dans son en-tête, titre « Reco+ : … ») ; le jeton
    enregistré ne part jamais vers une autre adresse ; une redirection n'est pas suivie (le jeton n'atteint pas l'adresse
    de la redirection). Puis une vraie alerte : un calcul qui échoue (écriture impossible) lève l'alerte (état, journal
    d'activité de Jellyfin, webhook) ; réparé, elle tombe et les listes précédentes ont été servies entre-temps.
    """
    if not os.environ.get("SIM_HOOK"):
        return {"absent": "pas de récepteur de webhooks"}
    hook = os.environ["SIM_HOOK"].rstrip("/")
    pid = plugin_id("Reco+")
    token = "tok-" + secrets.token_hex(8)
    print(f"::add-mask::{token}", flush=True)
    out = {}
    original = call("GET", f"/Plugins/{pid}/Configuration")
    t = call("POST", "/RecoPlus/TestWebhook", {"Kind": "Gotify", "Url": hook + "/hook", "Token": token}, query={"lang": "fr"})
    got = [r for r in hook_requests() if r["path"] == "/hook"]
    out["test"] = t.get("message")
    def title(r):
        try:
            return json.loads(r["body"]).get("title") or ""
        except ValueError:
            return ""
    if not t.get("ok") or not got or got[-1]["headers"].get("X-Gotify-Key") != token or not title(got[-1]).startswith("Reco+ :"):
        problems.append(f"webhook de test : {t} ; reçu {[(g['path'], g['body'][:80]) for g in got[-1:]]}")
    # enregistré : adresse et jeton dans le magasin de secrets, sorte dans la configuration
    call("POST", "/RecoPlus/Secret", {"Name": "WebhookUrl", "Value": hook + "/hook"})
    call("POST", "/RecoPlus/Secret", {"Name": "WebhookToken", "Value": token})
    cfg = call("GET", f"/Plugins/{pid}/Configuration")
    cfg["Webhook"] = "Gotify"
    call("POST", f"/Plugins/{pid}/Configuration", cfg)
    if not call("POST", "/RecoPlus/TestWebhook", {}, query={"lang": "fr"}).get("ok"):
        problems.append("webhook enregistré : le test échoue")
    # une autre adresse sans jeton saisi : refusée, rien n'y part
    n0 = len(hook_requests())
    t = call("POST", "/RecoPlus/TestWebhook", {"Kind": "Gotify", "Url": hook + "/ailleurs"}, query={"lang": "fr"})
    if t.get("ok") or any(r["path"] == "/ailleurs" for r in hook_requests()[n0:]):
        problems.append(f"webhook : le jeton enregistré est parti vers une autre adresse ({t})")
    # redirection : pas suivie
    t = call("POST", "/RecoPlus/TestWebhook", {"Kind": "Gotify", "Url": hook + "/redirect", "Token": token}, query={"lang": "fr"})
    stolen = [r for r in hook_requests() if r["path"] == "/stolen"]
    out["redirection"] = t.get("message")
    if stolen:
        problems.append("webhook : redirection suivie, le jeton est arrivé à l'adresse de redirection")
    if t.get("ok"):
        problems.append(f"webhook : une redirection compte comme un envoi réussi ({t})")
    # une vraie alerte : le fichier des listes remplacé par un dossier, son écriture échoue (comme un disque plein ou un
    # dossier sans droits) ; l'alerte part (état, journal d'activité, webhook), les listes restent servies ; réparé, elle tombe
    d = data_dir()
    if d:
        before = {n: len(preview_cards(u)) for n, u in list(USERS_IDS.items())[:2]}
        n0 = len(hook_requests())
        docker("exec", "jf", "sh", "-c", f"mv '{d}/recommandations.json' '{d}/rec.bak' && mkdir '{d}/recommandations.json'", check=True)
        try:
            call("POST", "/RecoPlus/Recompute")
            st = wait("alerte d'écriture impossible", lambda: (lambda s: s if any(a.get("Key") == "cache" for a in s.get("alerts") or []) else None)(
                call("GET", "/RecoPlus/Status", query={"lang": "fr"})), timeout=600)
            out["alerte"] = [a.get("Title") for a in st.get("alerts") or []]
            time.sleep(5)
            sent = [title(r) for r in hook_requests()[n0:] if r["path"] == "/hook"]
            out["webhook de l'alerte"] = sent
            if not sent:
                problems.append("écriture impossible : aucun webhook envoyé")
            act = call("GET", "/System/ActivityLog/Entries", query={"limit": 50}).get("Items", [])
            if not any(e.get("Type") == "RecoPlusAlert" for e in act):
                problems.append("écriture impossible : rien dans le journal d'activité de Jellyfin")
            during = {n: len(preview_cards(u)) for n, u in list(USERS_IDS.items())[:2]}
            if during != before:
                problems.append(f"écriture impossible : listes plus servies ({before} → {during})")
        finally:
            docker("exec", "jf", "sh", "-c", f"rmdir '{d}/recommandations.json'; mv '{d}/rec.bak' '{d}/recommandations.json'")
        recompute()
        try:
            wait("alerte retirée", lambda: not any(a.get("Key") == "cache" for a in call("GET", "/RecoPlus/Status").get("alerts") or []), timeout=180)
        except RuntimeError:
            problems.append("écriture réparée : l'alerte reste affichée")
    call("POST", "/RecoPlus/Secret", {"Name": "WebhookUrl", "Value": ""})
    call("POST", "/RecoPlus/Secret", {"Name": "WebhookToken", "Value": ""})
    cur = call("GET", f"/Plugins/{pid}/Configuration")
    cur["Webhook"] = original.get("Webhook", "None")
    call("POST", f"/Plugins/{pid}/Configuration", cur)
    return out


def calibration_check():
    """
    Calibrage de bout en bout : historique disponible, lancement, fin sans erreur et rapport ; appliquer garde l'ancien
    réglage, revenir le remet ; remettre le moteur par défaut se défait de même ; annuler un calibrage l'arrête ; l'export
    du jeu de calibrage est pseudonymisé (aucun nom de compte) et lisible.
    """
    pid = plugin_id("Reco+")
    out = {}
    original = call("GET", f"/Plugins/{pid}/Configuration")
    data = call("GET", "/RecoPlus/Calibration/Data", query={"lang": "fr"})
    out["cas"] = data.get("cases")
    call("POST", "/RecoPlus/Calibration/Start")
    st = wait("fin du calibrage", lambda: (lambda c: c if c and not c.get("running") and (c.get("report") or c.get("error")) else None)(
        call("GET", "/RecoPlus/Status", query={"lang": "fr"}).get("calibration")), timeout=1500, every=10)
    rep = st.get("report")
    out["rapport"] = {k: rep.get(k) for k in ("folds", "cvDelta", "ciLow", "ciHigh", "recommended")} if rep else st.get("error")
    if not rep:
        problems.append(f"calibrage sans rapport : {st.get('error')} ({data.get('cases')} cas)")
    else:
        call("POST", "/RecoPlus/Calibration/Apply")
        a = call("GET", f"/Plugins/{pid}/Configuration")
        if config_diff(a.get("PreviousEngine") or {}, original["Engine"]):
            problems.append("calibrage appliqué : l'ancien réglage n'est pas gardé pour revenir en arrière")
        call("POST", "/RecoPlus/Calibration/Rollback")
        if config_diff(call("GET", f"/Plugins/{pid}/Configuration")["Engine"], original["Engine"]):
            problems.append("calibrage : revenir en arrière ne remet pas le réglage d'avant")
    # moteur par défaut, puis retour
    cfg = call("GET", f"/Plugins/{pid}/Configuration")
    key = next((k for k, v in cfg["Engine"].items() if isinstance(v, float) and 0 < v < 1), None)
    if key:
        cfg["Engine"][key] = round(cfg["Engine"][key] / 2, 4)
        call("POST", f"/Plugins/{pid}/Configuration", cfg)
        tuned = call("GET", f"/Plugins/{pid}/Configuration")["Engine"]
        call("POST", "/RecoPlus/Engine/Reset")
        r = call("GET", f"/Plugins/{pid}/Configuration")
        if r["Engine"].get(key) == tuned.get(key) or config_diff(r.get("PreviousEngine") or {}, tuned):
            problems.append(f"moteur par défaut : {key} pas remis, ou réglage d'avant non gardé")
        call("POST", "/RecoPlus/Calibration/Rollback")
        if config_diff(call("GET", f"/Plugins/{pid}/Configuration")["Engine"], tuned):
            problems.append("moteur par défaut puis retour : le réglage d'avant ne revient pas")
    # annuler
    call("POST", "/RecoPlus/Calibration/Start")
    time.sleep(3)
    call("POST", "/RecoPlus/Calibration/Cancel")
    try:
        wait("calibrage annulé", lambda: not call("GET", "/RecoPlus/Status").get("calibration", {}).get("running"), timeout=120, every=3)
    except RuntimeError:
        problems.append("calibrage : annuler ne l'arrête pas en deux minutes")
    # export pseudonymisé
    raw = urllib.request.urlopen(urllib.request.Request(BASE + "/RecoPlus/Calibration/Export", headers={"Authorization": CLIENT + f', Token="{TOKEN}"'}), timeout=300).read()
    text = raw.decode("utf-8", "replace")
    try:
        ds = json.loads(text)
    except ValueError:
        ds = None
        problems.append("export du jeu de calibrage : pas du JSON")
    # comptes : seulement des alias u01, u02… (un nom de compte peut être aussi un genre ou une étiquette : « action »)
    accounts = list((ds or {}).get("users") or {}) if isinstance(ds, dict) else []
    leaked = [a for a in accounts if not re.fullmatch(r"u\d{2,}", a)]
    leaked += [u.replace("-", "") for u in USERS_IDS.values() if u.replace("-", "") in text.replace("-", "")]
    if isinstance(ds, dict) and len(accounts) < len(PERSONAS) // 2:
        problems.append(f"export du jeu de calibrage : {len(accounts)} comptes seulement")
    out["export"] = f"{len(raw)} octets, clés {sorted(ds)[:8] if isinstance(ds, dict) else '?'}"
    if leaked:
        problems.append(f"export du jeu de calibrage : comptes non pseudonymisés {leaked[:5]}")
    cur = call("GET", f"/Plugins/{pid}/Configuration")
    cur["Engine"], cur["PreviousEngine"] = original["Engine"], original.get("PreviousEngine")
    call("POST", f"/Plugins/{pid}/Configuration", cur)
    return out


def activity_check(lib, users):
    """Recalcul sur l'activité, sans « Recalculer » : un titre en tête de « Pour toi », marqué vu, en sort après le délai
    de regroupement ; et deux demandes de calcul complet d'affilée (la seconde pendant le premier) font deux calculs."""
    pid = plugin_id("Reco+")
    original = call("GET", f"/Plugins/{pid}/Configuration")
    cfg = dict(original)
    cfg.update(DebounceSeconds=10, UserMinIntervalMinutes=0)
    call("POST", f"/Plugins/{pid}/Configuration", cfg)
    out = {}
    try:
        name = "cinephile" if "cinephile" in users else next(iter(PERSONAS))
        uid = users[name]
        rows = preview_cards(uid)
        top = next((x for r in ("PourToi", "PourToiFilms") for x in local_cards(rows.get(r)) if not x.get("Pinned") and not x.get("Series")), None)
        if not top:
            return {"rien à vérifier": "aucun film en tête de « Pour toi »"}
        iid = top["ItemId"]
        post_either([f"/UserPlayedItems/{iid}", f"/Users/{uid}/PlayedItems/{iid}"], {"userId": uid, "datePlayed": iso(0)})
        t0 = time.time()
        try:
            wait(f"{top['Name']} retiré après avoir été vu", lambda: all(x["Name"] != top["Name"] for r in preview_cards(uid).values() for x in r["Cards"]), timeout=300, every=5)
            out["vu puis retiré"] = f"« {top['Name']} » en {time.time() - t0:.0f} s"
        except RuntimeError:
            problems.append(f"{name} : « {top['Name']} » vu, encore proposé cinq minutes après (recalcul sur l'activité)")
        # deux demandes d'affilée : la seconde, faite pendant le premier calcul, n'est pas perdue (un calcul démarre après
        # elle) ; sur une petite bibliothèque le premier peut finir avant : rien de plus à conclure alors
        call("POST", "/RecoPlus/Recompute")
        overlap = (task("RecoPlusNightly") or {}).get("State") != "Idle"
        computed_after(lambda: call("POST", "/RecoPlus/Recompute"), "calcul demandé pendant un autre")
        out["deux demandes"] = "seconde demande pendant le premier calcul : servie" if overlap else "premier calcul déjà fini : seconde demande servie"
    finally:
        cur = call("GET", f"/Plugins/{pid}/Configuration")
        cur.update(DebounceSeconds=original.get("DebounceSeconds"), UserMinIntervalMinutes=original.get("UserMinIntervalMinutes"))
        call("POST", f"/Plugins/{pid}/Configuration", cur)
    return out


def similar_check(lib, users):
    """« Plus comme ceci » sur le dernier volet vu d'une saga dont le suivant est dans la bibliothèque et pas vu : le
    suivant vient en premier."""
    out = {}
    coll = {}
    for it in lib.values():
        c = (it.get("ProviderIds") or {}).get("TmdbCollection")
        if c and it["Type"] == "Movie":
            coll.setdefault(c, []).append(it)
    for name, p in PERSONAS.items():
        seen = {find(lib, t)["Id"] for t, _ in p.get("watched", [])}
        for parts in coll.values():
            parts = sorted(parts, key=lambda x: x.get("ProductionYear") or 0)
            for a, b in zip(parts, parts[1:]):
                if a["Id"] in seen and b["Id"] not in seen and not any(x["Id"] in seen for x in parts[parts.index(b):]):
                    sim_ = call("GET", f"/Items/{a['Id']}/Similar", query={"userId": users[name], "limit": 8}).get("Items", [])
                    out[f"{name} : {a['Name']}"] = [x["Name"] for x in sim_][:4]
                    if not sim_ or sim_[0]["Id"] != b["Id"]:
                        problems.append(f"{name} : « Plus comme ceci » de « {a['Name']} » ne commence pas par « {b['Name']} » ({[x['Name'] for x in sim_][:3]})")
                    break
    return out or {"rien à vérifier": "aucune saga à moitié vue"}


def playback_reporting_check(lib, users):
    """Lectures enregistrées par Playback Reporting (vraies sessions de lecture d'un compte, API des sessions) : Reco+ les
    relit au calcul complet suivant (état : nombre d'entrées)."""
    name = "famille" if "famille" in users else next(iter(PERSONAS))
    uid, tok = users[name], as_user(name)
    rows = preview_cards(uid)
    films = [x for r in rows.values() for x in local_cards(r) if not x.get("Series")][:2]
    for it in films:
        full = call("GET", f"/Items/{it['ItemId']}", query={"userId": uid})
        ticks = int(full.get("RunTimeTicks") or 72_000_000_000)
        ps = secrets.token_hex(8)
        call("POST", "/Sessions/Playing", {"ItemId": it["ItemId"], "PlaySessionId": ps, "PositionTicks": 0, "CanSeek": True, "PlayMethod": "DirectPlay"}, token=tok)
        # Playback Reporting n'enregistre une lecture que si elle est encore en cours 20 s après son début : progression
        # envoyée toutes les 5 s pendant 26 s, comme un vrai lecteur
        for k in range(1, 7):
            time.sleep(5)
            call("POST", "/Sessions/Playing/Progress", {"ItemId": it["ItemId"], "PlaySessionId": ps, "PositionTicks": ticks * k // 60, "PlayMethod": "DirectPlay"}, token=tok)
        call("POST", "/Sessions/Playing/Stopped", {"ItemId": it["ItemId"], "PlaySessionId": ps, "PositionTicks": ticks // 10}, token=tok)
    time.sleep(5)
    recompute()
    st = call("GET", "/RecoPlus/Status", query={"lang": "fr"})["engine"].get("PlaybackReporting") or ""
    m = re.search(r"(\d+)", st)
    out = {"état": st, "lancés": [x["Name"] for x in films]}
    if not m or int(m.group(1)) == 0:
        problems.append(f"Playback Reporting : lectures non lues par Reco+ ({st})")
    return out


def home_activity_check(users):
    """Mesure de l'activité de l'accueil (coupée par défaut) : coupée, rien n'est noté ; active, une carte vue et une
    ouverte envoyées par un compte arrivent au tableau de l'onglet État après un calcul, l'export est pseudonymisé
    (aucun identifiant de compte), l'effacement de tous les comptes vide tout ; enfin la mesure est recoupée."""
    pid = plugin_id("Reco+")
    name = "cinephile" if "cinephile" in users else next(iter(PERSONAS))
    uid, tok = users[name], as_user(name)
    item = next(iter(call("GET", "/RecoPlus/Preview", query={"userId": uid, "lang": "fr"}).get("items") or []), None)
    ids = [i["Id"] for i in call("GET", "/Items", query={"userId": uid, "recursive": "true", "includeItemTypes": "Movie", "limit": 1}).get("Items", [])]
    events = [{"Kind": "shown", "Item": ids[0], "Row": "PourToi", "Pos": 1}, {"Kind": "open", "Item": ids[0], "Row": "PourToi", "Pos": 1}]
    out = {"titre": bool(item)}

    def export():
        return call("GET", "/RecoPlus/Activity/Export")

    call("POST", "/RecoPlus/Impressions", {"Shown": [], "Opened": [], "Events": events}, token=tok)
    out["coupée : comptes exportés"] = len(export().get("accounts") or {})
    if out["coupée : comptes exportés"]:
        problems.append("activité de l'accueil : notée alors que la mesure est coupée (défaut)")
    cfg = call("GET", f"/Plugins/{pid}/Configuration")
    cfg["TrackActivity"] = True
    call("POST", f"/Plugins/{pid}/Configuration", cfg)
    try:
        call("POST", "/RecoPlus/Impressions", {"Shown": [], "Opened": [], "Events": events}, token=tok)
        recompute()
        summary = call("GET", "/RecoPlus/Status", query={"lang": "fr"}).get("engine", {}).get("Activity") or {}
        out["tableau"] = summary.get("All")
        if (summary.get("All") or {}).get("Opened", 0) < 1 or (summary.get("All") or {}).get("Shown", 0) < 1:
            problems.append(f"activité de l'accueil : carte vue et ouverte absentes du tableau {summary.get('All')}")
        ex = json.dumps(export())
        out["export pseudonymisé"] = uid.replace("-", "") not in ex and uid not in ex and '"u01"' in ex
        if not out["export pseudonymisé"]:
            problems.append("activité de l'accueil : l'export n'est pas pseudonymisé (identifiant de compte présent, ou pas de « u01 »)")
        call("POST", "/RecoPlus/Activity/Erase", {"All": True, "Kinds": ["activity"]})
        out["après effacement : comptes exportés"] = len(export().get("accounts") or {})
        if out["après effacement : comptes exportés"]:
            problems.append("activité de l'accueil : des données restent après « tous les comptes »")
    finally:
        cfg = call("GET", f"/Plugins/{pid}/Configuration")
        cfg["TrackActivity"] = False
        call("POST", f"/Plugins/{pid}/Configuration", cfg)
    return out


def plugin_off_check(users):
    """Plugin coupé : Jellyfin répond lui-même (aucune réponse de Reco+, rangées HSS vides) ; compte ignoré : pareil pour
    lui seul ; compte supprimé de Jellyfin : oublié par Reco+ (aucune trace dans ses fichiers après un calcul)."""
    pid = plugin_id("Reco+")
    out = {}
    name = "cinephile" if "cinephile" in users else next(iter(PERSONAS))
    uid = users[name]
    feed = [x.removesuffix(" (série)") for x in next((f["Titles"] for f in call("GET", "/RecoPlus/Preview", query={"userId": uid, "lang": "fr"}).get("feeds") or [] if f["Usage"] == "Suggestions"), [])]

    def served():
        return [i["Name"] for i in call("GET", "/Items/Suggestions", query={"userId": uid, "limit": 10, "type": "Movie,Series"}).get("Items", [])]

    def hss_rows():
        if "hss" not in EXPECT:
            return None
        try:
            return len(call("GET", "/HomeScreen/Section/RecoPlusPourToi", query={"userId": uid}, token=as_user(name)).get("Items") or [])
        except HttpError:
            return None

    on = served()
    for label, change in (("plugin coupé", {"Enabled": False}), ("compte ignoré", {"ExcludedUsers": [uid]})):
        cfg = call("GET", f"/Plugins/{pid}/Configuration")
        cfg.update(change)
        call("POST", f"/Plugins/{pid}/Configuration", cfg)
        time.sleep(2)
        off, rows = served(), hss_rows()
        out[label] = {"suggestions": off[:5], "rangée HSS Pour toi": rows}
        if feed and off[:10] == feed[:10]:
            problems.append(f"{label} : /Items/Suggestions sert encore la liste de Reco+")
        if rows:
            problems.append(f"{label} : rangée HSS « Pour toi » encore remplie ({rows} titres)")
        cfg = call("GET", f"/Plugins/{pid}/Configuration")
        cfg.update({"Enabled": True, "ExcludedUsers": []})
        call("POST", f"/Plugins/{pid}/Configuration", cfg)
    if served()[:10] != on[:10]:
        problems.append("plugin remis : les suggestions ne reviennent pas à la liste de Reco+")
    # compte supprimé
    pw = secrets.token_urlsafe(12)
    u = call("POST", "/Users/New", {"Name": "ephemere", "Password": pw})
    any_movie = next(iter(library().values()))
    post_either([f"/UserPlayedItems/{any_movie['Id']}", f"/Users/{u['Id']}/PlayedItems/{any_movie['Id']}"], {"userId": u["Id"], "datePlayed": iso(1)})
    recompute()
    present = call("GET", "/RecoPlus/Preview", query={"userId": u["Id"], "lang": "fr"}).get("items") is not None
    call("DELETE", f"/Users/{u['Id']}")
    recompute()
    d, key = data_dir(), u["Id"].replace("-", "")
    left = docker("exec", "jf", "grep", "-rl", key, d).split() if d else []
    out["compte supprimé"] = f"calculé avant : {present} ; fichiers qui le citent encore : {left or 'aucun'}"
    if left:
        problems.append(f"compte supprimé de Jellyfin encore dans les fichiers de Reco+ {left}")
    return out


def seerr_outage_check(users):
    """Seerr arrêté : le calcul aboutit vite (coupe-circuit), les titres de la bibliothèque restent servis, l'état le dit ;
    relancé, Reco+ le retrouve."""
    out = {}
    name = "cinephile" if "cinephile" in users else next(iter(PERSONAS))
    docker("stop", "seerr", check=True)
    try:
        t0 = time.time()
        recompute()
        out["calcul sans Seerr"] = f"{time.time() - t0:.0f} s"
        st = call("GET", "/RecoPlus/Status", query={"lang": "fr"})
        out["état"] = st["engine"].get("Seerr")
        if st["engine"].get("LastError"):
            problems.append(f"Seerr arrêté : calcul en échec ({st['engine']['LastError']})")
        if (st["engine"].get("Seerr") or "").startswith("connecté"):
            problems.append(f"Seerr arrêté : l'état dit encore « {st['engine'].get('Seerr')} »")
        out["listes du moment"] = st["engine"].get("TmdbLists")
        if st["engine"].get("TmdbLists") != "Seerr indisponible":
            problems.append(f"Seerr arrêté : listes du moment « {st['engine'].get('TmdbLists')} » au lieu de « Seerr indisponible »")
        if time.time() - t0 > 300:
            problems.append(f"Seerr arrêté : calcul de {time.time() - t0:.0f} s (coupe-circuit)")
        if not call("GET", "/RecoPlus/Preview", query={"userId": users[name], "lang": "fr"}).get("items"):
            problems.append("Seerr arrêté : plus aucune liste de la bibliothèque")
        if status_of("GET", "/RecoPlus/Extended", as_user(name)) != 200:
            problems.append("Seerr arrêté : RecoPlus/Extended en erreur")
    finally:
        docker("start", "seerr")
    wait("Seerr relancé", lambda: call("POST", "/RecoPlus/TestSeerr", {}, query={"lang": "fr"}).get("ok"), timeout=420, every=15)
    time.sleep(310)   # fin du coupe-circuit (5 min)
    recompute()
    st = call("GET", "/RecoPlus/Status", query={"lang": "fr"})["engine"].get("Seerr") or ""
    out["relancé"] = st
    if not st.startswith("connecté"):
        problems.append(f"Seerr relancé : Reco+ ne le retrouve pas ({st})")
    return out


def reco_export_check():
    """Outil reco-export sur ce vrai serveur (clé d'API créée pour l'occasion, puis supprimée) : export lisible, comptes
    pseudonymisés, aucun nom de compte ni identifiant, la clé nulle part."""
    import subprocess
    import tempfile
    call("POST", "/Auth/Keys", query={"app": "reco-export-ci"})
    key = next(k["AccessToken"] for k in call("GET", "/Auth/Keys").get("Items", []) if k.get("AppName") == "reco-export-ci")
    print(f"::add-mask::{key}", flush=True)
    out = {}
    try:
        with tempfile.TemporaryDirectory() as tmp:
            env = Path(tmp) / "api.env"
            env.write_text(f"JF_URL={BASE}\nJF_KEY={key}\n", encoding="utf-8")
            env.chmod(0o600)
            dest = Path(tmp) / "export"
            tool = Path(__file__).resolve().parents[2] / "tools" / "reco-export" / "reco-export.py"
            r = subprocess.run([sys.executable, str(tool), "--env", str(env), "--out", str(dest)], capture_output=True, text=True, timeout=900)
            files = sorted(p.name for p in dest.rglob("*") if p.is_file())
            out["code"], out["fichiers"] = r.returncode, files
            if r.returncode:
                problems.append(f"reco-export : code {r.returncode} {r.stderr[-300:]}")
            blob = "".join(p.read_text(encoding="utf-8", errors="replace") for p in dest.rglob("*") if p.is_file() and "mapping" not in p.name.lower() and "correspond" not in p.name.lower())
            leaked = [n for n in PERSONAS if re.search(r'"' + re.escape(n) + r'"', blob)] + [u for u in USERS_IDS.values() if u.replace("-", "") in blob.replace("-", "")]
            if key in blob or key in r.stdout + r.stderr:
                problems.append("reco-export : la clé d'API apparaît dans l'export ou la sortie")
            if leaked:
                problems.append(f"reco-export : comptes non pseudonymisés {leaked[:5]}")
    finally:
        call("DELETE", f"/Auth/Keys/{key}")
    return out


def with_resources(fn) -> dict:
    """Durée de `fn` et mémoire maximale du conteneur Jellyfin pendant ce temps (relevée toutes les 2 s)."""
    import threading
    samples: list[float] = []
    stop = threading.Event()
    units = {"KiB": 1 / 1024, "MiB": 1, "GiB": 1024, "kB": 1 / 1000, "MB": 1, "GB": 1000, "B": 1 / 1048576}

    def loop():
        while not stop.is_set():
            m = re.match(r"([\d.]+)\s*([A-Za-z]+)", docker("stats", "jf", "--no-stream", "--format", "{{.MemUsage}}").strip())
            if m and m.group(2) in units:
                samples.append(float(m.group(1)) * units[m.group(2)])
            stop.wait(2)
    th = threading.Thread(target=loop, daemon=True)
    th.start()
    t0 = time.time()
    try:
        fn()
    finally:
        stop.set()
        th.join(10)
    return {"secondes": round(time.time() - t0), "mémoire max (Mio)": round(max(samples or [0]))}


def raw_call(method: str, path: str, data: bytes | None = None, query: dict | None = None, token: str | None = None, ctype="application/json", timeout=30):
    """Requête brute (corps tel quel) : code HTTP et durée ; 0 = pas de réponse (serveur tombé, délai dépassé)."""
    url = BASE + path + ("?" + urllib.parse.urlencode(query) if query else "")
    tok = None if token == "-" else (token or TOKEN)
    req = urllib.request.Request(url, data=data, method=method, headers={"Authorization": CLIENT + (f', Token="{tok}"' if tok else ""), "Content-Type": ctype})
    t0 = time.time()
    try:
        with urllib.request.urlopen(req, timeout=timeout) as r:
            r.read(1 << 20)
            return r.status, time.time() - t0
    except urllib.error.HTTPError as e:
        e.close()
        return e.code, time.time() - t0
    except (urllib.error.URLError, TimeoutError, ConnectionError):
        return 0, time.time() - t0


FUZZ_BODIES = {
    "vide": b"",
    "pas du JSON": b"{pas du json",
    "null": b"null",
    "tableau": b"[]",
    "types faux": b'{"Shown": "x", "Opened": 5, "TimeZone": ["a"], "Languages": "fr", "MediaType": 7, "TmdbId": "abc", "Region": {"a": 1}, "Url": 12, "Kind": "nope", "Name": null}',
    "profond": b"[" * 5000 + b"]" * 5000,
    "énorme": b'{"Shown": ["' + b"a" * 1_500_000 + b'"]}',
    "contrôle": '{"TimeZone": "\\u0000\\u202e<script>", "Languages": ["../../etc/passwd", "\\u0001[1]"], "Region": "ZZ,\\u0000"}'.encode(),
}
FUZZ_QUERIES = [{"userId": "pas-un-guid", "lang": "../../etc"}, {"userId": "00000000-0000-0000-0000-000000000000", "cursor": "x" * 5000, "all": "peut-être"},
                {"lang": "\u0001[1]", "userId": ""}]
# routes d'administration sans effet durable sur l'état (celles qui recalculent, calibrent ou remettent à zéro : à part)
FUZZ_ADMIN = [("GET", "/RecoPlus/Status"), ("GET", "/RecoPlus/Genres"), ("GET", "/RecoPlus/Facets"), ("GET", "/RecoPlus/Preview"),
              ("GET", "/RecoPlus/Logs"), ("POST", "/RecoPlus/Checks"), ("POST", "/RecoPlus/Secret"), ("POST", "/RecoPlus/TestSeerr"),
              ("POST", "/RecoPlus/TestWebhook"), ("GET", "/RecoPlus/Calibration/Data")]


def api_fuzz_check(users):
    """
    Toutes les routes de Reco+ (et celles de Jellyfin qu'il remplace) reçoivent des corps et des paramètres hostiles :
    jamais d'erreur 500, jamais plus de 10 s, Jellyfin toujours debout ; un corps de plus de 64 Kio sur une route d'un
    compte est refusé avant d'être lu (413).
    """
    name = next(x for x in ("famille", "cinephile", "anime") if x in users)
    tok = as_user(name)
    bad, slow, big = [], [], []
    routes = [(m, p, None) for m, p in FUZZ_ADMIN] + [(m, p, tok) for m, p in USER_ROUTES]
    uid = users[name]
    item = next(iter(library().values()))["Id"]
    routes += [("GET", "/Items/Suggestions", tok), ("GET", "/Movies/Recommendations", tok), ("GET", f"/Items/{item}/Similar", tok)]
    n = 0
    for method, path, token in routes:
        payloads = [(k, v) for k, v in FUZZ_BODIES.items()] if method == "POST" else [("", None)]
        for label, body in payloads:
            for q in FUZZ_QUERIES:
                code, dt = raw_call(method, path, body, q, token=token)
                n += 1
                if code == 0 or code >= 500:
                    bad.append(f"{method} {path} [{label}] {q} → {code or 'pas de réponse'}")
                if dt > 10:
                    slow.append(f"{method} {path} [{label}] {dt:.0f} s")
                if token is tok and method == "POST" and label == "énorme" and code != 413:
                    big.append(f"{method} {path} → {code}")
    alive = raw_call("GET", "/System/Info/Public", token="-")[0] == 200 and raw_call("GET", "/RecoPlus/Status")[0] == 200
    if bad:
        problems.append(f"entrées hostiles sur l'API : {len(bad)} réponse(s) 500 ou sans réponse {bad[:6]}")
    if slow:
        problems.append(f"entrées hostiles sur l'API : réponses de plus de 10 s {slow[:4]}")
    if big:
        problems.append(f"corps de plus de 64 Kio accepté sur une route d'un compte {big[:4]}")
    if not alive:
        problems.append("entrées hostiles sur l'API : Jellyfin ou Reco+ ne répond plus")
    # le compte de la requête est toujours celui du jeton
    if call("GET", "/RecoPlus/Me", query={"lang": "fr", "userId": users.get("admin", uid)}, token=tok) != call("GET", "/RecoPlus/Me", query={"lang": "fr"}, token=tok):
        problems.append("entrées hostiles : RecoPlus/Me suit un identifiant de la requête")
    return {"requêtes": n, "erreurs": len(bad), "lentes": len(slow), "debout": alive}


def hostile_seerr_check(users):
    """
    Seerr malveillant (proxy « hostile » devant le vrai Seerr) : HTML et scripts dans les titres, adresses javascript:,
    types faux, listes gonflées, réponse énorme, JSON tronqué, réponse lente, erreur 500. Le calcul aboutit à chaque fois
    sans erreur, en temps borné, Jellyfin reste debout, et rien de dangereux n'atteint l'accueil : chemins d'images
    validés, titres jamais exécutés (vérifié dans un vrai navigateur en mode HTML).
    """
    proxy = os.environ.get("SIM_HOSTILE_SEERR")
    key = getattr(eco, "SEERR_KEY", None)
    if not proxy or not key:
        return {"absent": "pas de Seerr malveillant"}
    pid = plugin_id("Reco+")
    original = call("GET", f"/Plugins/{pid}/Configuration")

    def mode(m):
        urllib.request.urlopen(urllib.request.Request(os.environ.get("SIM_HOSTILE_CTL", "http://127.0.0.1:8001") + "/__mode?m=" + m, method="POST"), timeout=10).read()

    cfg = dict(original)
    cfg["SeerrUrl"] = proxy
    call("POST", f"/Plugins/{pid}/Configuration", cfg)
    call("POST", "/RecoPlus/Secret", {"Name": "SeerrApiKey", "Value": key, "For": proxy})   # lié à cette adresse
    out = {}
    name = next(x for x in ("action", "cinephile", "anime") if x in users)
    tok = as_user(name)
    img = re.compile(r"^/[A-Za-z0-9_-]+\.(jpg|jpeg|png|webp|svg)$")
    try:
        for m in ("html", "types", "big", "broken", "huge", "error", "slow"):
            mode(m)
            t0 = time.time()
            try:
                recompute()
            except RuntimeError as e:
                problems.append(f"Seerr malveillant ({m}) : calcul jamais fini ({e})")
            dt = time.time() - t0
            st = call("GET", "/RecoPlus/Status", query={"lang": "fr"})
            ext = call("GET", "/RecoPlus/Extended", query={"lang": "fr"}, token=tok) or {}
            items = ext.get("items") or []
            bad_img = [x.get(k) for x in items for k in ("PosterPath", "BackdropPath") if x.get(k) and not img.match(str(x.get(k)))]
            out[m] = {"secondes": round(dt), "titres hors bibliothèque": len(items), "erreur": st["engine"].get("LastError"), "Seerr": st["engine"].get("Seerr")}
            if st["engine"].get("LastError"):
                problems.append(f"Seerr malveillant ({m}) : calcul en échec {st['engine']['LastError']}")
            if dt > 420:
                problems.append(f"Seerr malveillant ({m}) : calcul de {dt:.0f} s")
            if bad_img:
                problems.append(f"Seerr malveillant ({m}) : chemins d'image non validés servis à l'accueil {bad_img[:3]}")
            if any(len(str(x.get("Name") or "")) > 2000 for x in items):
                problems.append(f"Seerr malveillant ({m}) : titre de plus de 2 000 caractères servi")
            if raw_call("GET", "/System/Info/Public", token="-")[0] != 200:
                problems.append(f"Seerr malveillant ({m}) : Jellyfin ne répond plus")
                break
            if m == "html" and os.environ.get("SIM_BROWSER") and "hss" in EXPECT:
                try:
                    import browser
                    errors: list = []
                    info = call("GET", "/System/Info/Public")
                    res = browser.home(BASE, info.get("Id", ""), users[name], tok, name, PASSWORDS[name], OUT / "accueil-seerr-malveillant.png", errors)
                    ours, known = classify_home_errors(errors)
                    out[m]["navigateur"] = {"script exécuté": res.get("xss"), "cartes hors bibliothèque": res.get("ext"),
                                            "erreurs de Reco+ ou inconnues": ours[:10], "erreurs connues d'ailleurs": known}
                    if res.get("xss"):
                        problems.append("Seerr malveillant : un script venu de Seerr s'est exécuté sur l'accueil")
                    if ours:
                        problems.append(f"Seerr malveillant, navigateur : {len(ours)} erreur(s) de Reco+ ou inconnues {ours[:3]}")
                except Exception as e:
                    problems.append(f"Seerr malveillant, navigateur : {type(e).__name__}: {e}")
    finally:
        mode("off")
        cur = call("GET", f"/Plugins/{pid}/Configuration")
        cur["SeerrUrl"] = original["SeerrUrl"]
        call("POST", f"/Plugins/{pid}/Configuration", cur)
        call("POST", "/RecoPlus/Secret", {"Name": "SeerrApiKey", "Value": key, "For": original["SeerrUrl"]})
        recompute()
    return out


def corrupted_files_check(users):
    """Fichiers des autres plugins abîmés : avis et masquages de Jellyfin Enhanced illisibles, de mauvais types ou énormes ;
    lignes absurdes dans la base de Playback Reporting. Le calcul aboutit sans erreur, puis tout est remis."""
    out = {}
    if "je" in EXPECT:
        files = docker("exec", "jf", "sh", "-c", "find /config -path '*JellyfinEnhanced*' \\( -name reviews.json -o -name hidden-content.json \\) 2>/dev/null").split()
        out["Jellyfin Enhanced"] = len(files)
        for variant, content in (("illisible", "{pas du json"), ("types faux", '{"Reviews": "x", "Items": [1, "a", null]}'), ("profond", "[" * 5000 + "]" * 5000)):
            for f in files:
                docker("exec", "jf", "sh", "-c", f"cp '{f}' '{f}.bak' && printf '%s' '{content}' > '{f}'")
            try:
                recompute()
                st = call("GET", "/RecoPlus/Status", query={"lang": "fr"})["engine"]
                out[f"JE {variant}"] = st.get("JellyfinEnhanced")
                if st.get("LastError"):
                    problems.append(f"fichiers de Jellyfin Enhanced {variant} : calcul en échec {st['LastError']}")
            finally:
                for f in files:
                    docker("exec", "jf", "sh", "-c", f"mv '{f}.bak' '{f}'")
    db = os.environ.get("SIM_JF_CONFIG") and Path(os.environ["SIM_JF_CONFIG"]) / "data" / "playback_reporting.db"
    if "pr" in EXPECT and db and shutil.which("sudo"):
        import subprocess
        sql = ("INSERT INTO PlaybackActivity (DateCreated, UserId, ItemId, ItemType, ItemName, PlaybackMethod, ClientName, DeviceName, PlayDuration) VALUES "
               "('pas une date', 'pas-un-guid', NULL, '<b>x</b>', '<img src=x onerror=1>', 'x', 'x', 'x', -5), "
               "('', '', '', '', '', '', '', '', 0), "
               "('9999-99-99', '00000000000000000000000000000000', 'ffffffffffffffffffffffffffffffff', 'Movie', '" + "x" * 5000 + "', 'x', 'x', 'x', 999999999)")
        code = ("import sqlite3,sys; c=sqlite3.connect(sys.argv[1]); c.execute(sys.argv[2]); c.commit(); c.close()")
        r = subprocess.run(["sudo", "python3", "-c", code, str(db), sql], capture_output=True, text=True)
        out["Playback Reporting, lignes absurdes"] = "ajoutées" if r.returncode == 0 else r.stderr[-200:]
        if r.returncode != 0:   # sinon le test passerait sans avoir rien vérifié
            problems.append(f"lignes absurdes dans Playback Reporting : insertion impossible ({r.stderr.strip()[-160:]})")
        try:
            recompute()
            st = call("GET", "/RecoPlus/Status", query={"lang": "fr"})["engine"]
            out["Playback Reporting, état"] = st.get("PlaybackReporting")
            if st.get("LastError"):
                problems.append(f"lignes absurdes dans Playback Reporting : calcul en échec {st['LastError']}")
        finally:
            subprocess.run(["sudo", "python3", "-c", "import sqlite3,sys; c=sqlite3.connect(sys.argv[1]); c.execute(\"DELETE FROM PlaybackActivity WHERE PlaybackMethod IN ('x', '')\"); c.commit(); c.close()", str(db)],
                           capture_output=True)
    return out


def user_page_check():
    """
    Page Reco+ de l'utilisateur et pays du compte : le navigateur signale fuseau et langues, le pays détecté en découle ;
    un choix du compte passe avant, un pays mal formé est refusé ; avec Plugin Pages, la page est dans son menu.
    """
    out = {}
    name = "action"
    tok = as_user(name)
    call("POST", "/RecoPlus/Client", {"TimeZone": "Europe/Brussels", "Languages": ["fr-BE", "fr"]}, token=tok)
    me = call("GET", "/RecoPlus/Me", query={"lang": "fr"}, token=tok)
    out["pays détecté"] = f"{me['region']['auto']} (indices : {', '.join(c['source'] + '=' + c['country'] for c in me['region']['clues'])})"
    if me["region"]["auto"] != "BE" or not me["region"]["detected"]:
        problems.append(f"{name} : pays détecté {me['region']} au lieu de la Belgique (fuseau Europe/Brussels)")
    if "hss" not in EXPECT:
        # sans Plugin Pages, pas de page pour voir ni annuler un choix : l'enregistrement est refusé. Sans Seerr, le pays
        # reste réglable (origine des titres, facteur actif par défaut), pas le choix des titres hors bibliothèque
        try:
            call("POST", "/RecoPlus/Me", {"Region": "CA"}, token=tok)
            problems.append(f"{name} : réglage d'un compte accepté sans Plugin Pages")
        except HttpError as e:
            if e.status != 403:
                problems.append(f"{name} : réglage d'un compte sans Plugin Pages, réponse {e.status} au lieu de 403")
        return out
    call("POST", "/RecoPlus/Me", {"Region": "CA", "Extended": None}, token=tok)
    if call("GET", "/RecoPlus/Me", token=tok)["region"]["current"] != "CA":
        problems.append(f"{name} : le pays choisi dans sa page n'est pas retenu")
    try:
        call("POST", "/RecoPlus/Me", {"Region": "Belgique"}, token=tok)
        problems.append(f"{name} : pays mal formé accepté")
    except HttpError as e:
        if e.status != 400:
            problems.append(f"{name} : pays mal formé, réponse {e.status} au lieu de 400")
    call("POST", "/RecoPlus/Me", {"Region": None, "Extended": None}, token=tok)
    # un autre compte ne voit pas ce qu'un compte a signalé (identité du jeton)
    other = call("GET", "/RecoPlus/Me", token=as_user("potter"))
    if any(c["source"] == "timezone" for c in other["region"]["clues"]):
        problems.append("potter : voit le fuseau signalé par un autre compte")
    if "hss" in EXPECT:   # Plugin Pages installé avec Home Screen Sections
        def listed():
            pages = call("GET", "/PluginPages/User", token=tok) or {}
            return [p for p in pages.get("Items", []) if p.get("Id") == "Jellyfin.Plugin.RecoPlus"]
        try:
            page = wait("page Reco+ dans Plugin Pages", listed, timeout=180)[0]
            call("GET", page["Url"], token=tok)
            out["Plugin Pages"] = f"page « {page.get('DisplayText')} » ({page.get('Url')}) dans le menu"
        except (RuntimeError, HttpError) as e:
            problems.append(f"Plugin Pages : page Reco+ absente du menu des utilisateurs ({e})")
    return out


# Audace des découvertes : même courbe que la page (configPage.html, BOLD) : 0 prudente, 50 équilibrée, 100 aventureuse
BOLD = [("ExtendedMinVotes", 2000, 500, 100, 50, True), ("ExtendedMinRating", 7.8, 7.5, 7.0, 0.1, False),
        ("ExtendedGemGenres", 1, 3, 6, 1, False), ("ExtendedNoise", 0.1, 0.3, 0.6, 0.05, False)]


def bold_values(a: float) -> dict:
    import math
    out = {}
    for k, v0, v1, v2, step, log_ in BOLD:
        lo, hi, x = (v0, v1, a / 50) if a <= 50 else (v1, v2, (a - 50) / 50)
        v = math.exp(math.log(lo) + (math.log(hi) - math.log(lo)) * x) if log_ else lo + (hi - lo) * x
        v = round(math.floor(v / step + 0.5) * step, 3)   # arrondi comme Math.round
        out[k] = int(v) if isinstance(step, int) else v
    return out


def boldness_experiment():
    """Titres hors bibliothèque de chaque compte en prudente puis en aventureuse : votes TMDb, notes, sources, extraits."""
    pid = plugin_id("Reco+")
    out = {}
    for label, a in (("prudente", 0), ("aventureuse", 100), ("équilibrée", 50)):
        cfg = call("GET", f"/Plugins/{pid}/Configuration")
        cfg.update(bold_values(a), ExtendedBoldness=a)
        call("POST", f"/Plugins/{pid}/Configuration", cfg)
        if label == "équilibrée":
            break   # réglage par défaut remis pour la suite
        recompute()
        res = {}
        for name in PERSONAS:
            if name not in PASSWORDS:
                continue
            items = call("GET", "/RecoPlus/Extended", token=as_user(name)).get("items", [])
            votes = []
            for it in items[:40]:
                try:
                    d = eco.seerr("GET", f"/api/v1/{'tv' if it['MediaType'] == 'tv' else 'movie'}/{it['TmdbId']}")
                    votes.append(int(d.get("voteCount") or 0))
                except Exception:
                    pass   # fiche illisible : ce titre ne compte pas dans le relevé
            votes.sort()
            res[name] = {
                "n": len(items),
                "votes_median": votes[len(votes) // 2] if votes else None,
                "rating_mean": round(sum(it.get("Vote") or 0 for it in items) / max(1, len(items)), 2),
                "titles": [f"{it['Name']} ({it.get('Year') or '?'}) — {it.get('Reason') or it.get('Because') or ''}" for it in items[:10]],
            }
        out[label] = res
        log(f"audace {label} : médiane des votes " + ", ".join(f"{n} {v['votes_median']}" for n, v in res.items()))
    return out


def section_diversity_experiment(lib, users):
    """Banc : accueil de chaque compte avec la diversité sur la liste du compte, puis dans chaque section (réglage commun),
    plus deux sections filtrées par genre ajoutées pour l'occasion ; par rangée hors « Pour toi » et listes du moment :
    part dans les goûts du compte, univers différents parmi les 10 premiers, titres gardés de côté trouvés sur l'accueil.
    Les sections ajoutées sont retirées et le réglage remis à la fin."""
    import bench
    pid = plugin_id("Reco+")
    base = call("GET", f"/Plugins/{pid}/Configuration")
    def known(t):
        try:
            return find(lib, t)["Name"]
        except KeyError:
            return None   # titre d'un univers absent de la bibliothèque du banc
    uni = {n_: us for t, us in bench.universe_of().items() if (n_ := known(t))}
    extra = [{"Id": f"Perso{900 + i}", "Enabled": True, "Source": "Ranking", "Genres": [g], "Title": f"Genre {g}", "Content": "Local"}
             for i, g in enumerate(("Drama", "Animation"))]
    clean = lambda x: re.sub(r"^📌 ", "", x).removesuffix(" (série)")
    out = {}
    for label, on in (("liste du compte", False), ("chaque section", True)):
        cfg = json.loads(json.dumps(base))
        cfg.setdefault("Engine", {})["SectionDiversity"] = on
        cfg["HomeSections"] = cfg["HomeSections"] + extra
        call("POST", f"/Plugins/{pid}/Configuration", cfg)
        recompute()
        rows_stats, held_found, samples = {}, [], {}
        for name, p in PERSONAS.items():
            if name not in users:
                continue
            mine = {u for u, w in (p.get("univers") or {}).items() if w >= .15}
            rows = call("GET", "/RecoPlus/Preview", query={"userId": users[name], "lang": "fr"}).get("rows") or {}
            held = {find(lib, t)["Name"] for t, _, _ in p.get("holdout") or []}
            home = [clean(x) for r_, xs in rows.items() for x in xs]
            held_found.append(sum(1 for h in held if h in home) / len(held) if held else None)
            for row, xs in rows.items():
                if row.startswith("PourToi") or any(row.startswith(l) for l in ("Tendances", "Populaires", "Meilleurs", "Sorties", "AVenir")):
                    continue
                top = [clean(x) for x in xs[:10]]
                if not top or not mine:
                    continue
                st = rows_stats.setdefault(row, {"gouts": [], "univers": []})
                st["gouts"].append(sum(1 for t in top if uni.get(t, set()) & mine) / len(top))
                st["univers"].append(len(set().union(*(uni.get(t, set()) for t in top))))
                if name in list(PERSONAS)[:3]:
                    samples.setdefault(name, {})[row] = top
        avg = lambda v: round(sum(v) / len(v), 3) if v else None
        out[label] = {
            "rangees": {r_: {"dans_les_gouts": avg(v["gouts"]), "univers_top10": avg(v["univers"]), "comptes": len(v["gouts"])} for r_, v in sorted(rows_stats.items())},
            "gardes_sur_l_accueil": avg([x for x in held_found if x is not None]),
            "exemples": samples,
        }
        log(f"diversité ({label}) : gardés sur l'accueil {out[label]['gardes_sur_l_accueil']}, "
            + ", ".join(f"{r_} {v['dans_les_gouts']}/{v['univers_top10']}" for r_, v in out[label]["rangees"].items()))
    call("POST", f"/Plugins/{pid}/Configuration", base)
    recompute()
    return out


def index_check():
    """index.html servie par Jellyfin : balise du script Reco+, et revérifiée à chaque chargement (ticket #50)."""
    with urllib.request.urlopen(BASE + "/web/index.html", timeout=30) as r:
        page, cc = r.read().decode("utf-8", "replace"), r.headers.get("Cache-Control", "")
    if "RecoPlus/client.js" not in page:
        problems.append("index.html : balise du script Reco+ absente")
    if "no-cache" not in cc:
        problems.append(f"index.html : Cache-Control « {cc} » (no-cache attendu : sinon un navigateur garde l'ancien script)")
    # languages: each dictionary embedded in the DLL and served, keyed by the English text (French, German, Spanish:
    # complete, not an English fallback; English: none, the source)
    langs = {}
    for lang, probe in (("fr", "Recalculer maintenant"), ("de", "Jetzt neu berechnen"), ("es", "Recalcular ahora"), ("en", None)):
        r = call("GET", "/RecoPlus/I18n", query={"lang": lang})
        d = r.get("dict") or {}
        langs[lang] = len(d)
        if r.get("lang") != lang or d.get("Recompute now") != probe:
            problems.append(f"language {lang}: answer {r.get('lang')}, “Recompute now” → {d.get('Recompute now')!r} (expected {probe!r})")
    return {"script": "RecoPlus/client.js" in page, "cache": cc, "je": "JellyfinEnhanced/script" in page, "langues": langs}


def t_poster(kind: str) -> bool:
    """Affiches téléchargées pour cette sorte de bibliothèque (captures seulement)."""
    return kind in ("movies", "tvshows")


def shots_take():
    """Captures du README et du wiki (anglais puis français) ; dans l'artifact, dossier shots/."""
    import shots
    out = OUT / "shots"
    out.mkdir(exist_ok=True)
    # images de la bibliothèque : téléchargées de TMDb pendant l'analyse, parfois après elle (captures de 1.1.2 et 1.1.3 :
    # cartes grises). On attend qu'elles soient là ; celles qui manquent sont redemandées une fois
    def missing():
        r = call("GET", "/Items", query={"IncludeItemTypes": "Movie,Series", "Recursive": "true", "Fields": "BackdropImageTags", "Limit": 1000})
        return [i["Id"] for i in r.get("Items", []) if not (i.get("ImageTags") or {}).get("Primary") and not i.get("BackdropImageTags")]
    lacking = missing()
    if lacking:
        log(f"captures : {len(lacking)} titres sans image, redemandées")
        for iid in lacking:
            try:
                call("POST", f"/Items/{iid}/Refresh", query={"MetadataRefreshMode": "None", "ImageRefreshMode": "FullRefresh", "ReplaceAllImages": "false"})
            except HttpError:
                pass   # rafraîchissement refusé : le titre reste sans image, la capture le montre
        try:
            wait("images de la bibliothèque", lambda: len(missing()) <= 2 or None, timeout=600, every=15)
        except RuntimeError:
            log(f"captures : encore {len(missing())} titres sans image (la capture de l'accueil vérifie chaque carte)")
    info = call("GET", "/System/Info/Public")
    ids = {u["Name"]: u["Id"] for u in call("GET", "/Users")}
    pid = plugin_id("Reco+")
    made = []
    # captures publiques : les sections par défaut seulement ; celles ajoutées par les tests (pièges aux titres hostiles,
    # titre en HTML) sont coupées le temps des captures (1.7.0 : un titre piégé de 1 000 caractères emplissait l'aperçu)
    # the trap titles of the library (HOSTILE, folders « Hostile N (2021) ») leave this throwaway server: the captures come
    # last, after every test that needs them (excluding them by their tags did not hold: a later save recomputed without
    # the filter, and the captures of 1.7.0 still showed a 1,000-character title). Their folders are removed on the host
    # and the library rescanned (the media are mounted read-only: Jellyfin cannot delete them itself)
    media = Path(os.environ.get("SIM_MEDIA", "../../media"))
    gone = [d for d in (media / "movies").glob("Hostile * (2021)") if d.is_dir()]
    for d in gone:
        shutil.rmtree(d)
    if gone:
        def trapped():
            return [i for i in call("GET", "/Items", query={"Recursive": "true", "IncludeItemTypes": "Movie", "Fields": "Path"}).get("Items") or []
                    if re.search(r"[/\\]Hostile \d+ \(2021\)", i.get("Path") or "")]
        call("POST", "/Library/Refresh")
        wait("titres piégés hors de la bibliothèque", lambda: not trapped() and not refreshing(), timeout=600, every=10)
    log(f"captures : {len(gone)} titres piégés retirés de la bibliothèque")
    before = call("GET", f"/Plugins/{pid}/Configuration")
    tested = [x for x in before.get("HomeSections") or [] if str(x.get("Id", "")).startswith("Perso") and x.get("Enabled")]
    cfg = dict(before)
    cfg["HomeSections"] = [dict(x, Enabled=False) if x in tested else x for x in before.get("HomeSections") or []]
    call("POST", f"/Plugins/{pid}/Configuration", cfg)
    # toujours recalculé : l'aperçu lit le dernier calcul, qui peut dater des sections que les tests ont déjà retirées
    recompute()
    try:
        for lang, value in (("en", "English"), ("fr", "French")):
            cfg = call("GET", f"/Plugins/{pid}/Configuration")
            cfg["Language"] = value
            call("POST", f"/Plugins/{pid}/Configuration", cfg)
            time.sleep(2)
            made += shots.take(BASE, info.get("Id", ""), (ids["admin"], TOKEN, "admin", ADMIN_PASSWORD),
                               (ids["anime"], as_user("anime"), "anime", PASSWORDS["anime"]), lang, out, log)
    finally:
        cur = call("GET", f"/Plugins/{pid}/Configuration")
        for k in ("HomeSections", "Language"):
            cur[k] = before.get(k)
        call("POST", f"/Plugins/{pid}/Configuration", cur)
    return made


def set_theme(user_id: str, theme: str) -> None:
    """Thème de l'interface et du tableau de bord de Jellyfin pour ce compte (préférences d'affichage « usersettings »)."""
    q = {"userId": user_id, "client": "emby"}
    prefs = call("GET", "/DisplayPreferences/usersettings", query=q)
    prefs.setdefault("CustomPrefs", {}).update({"appTheme": theme, "dashboardTheme": theme})
    call("POST", "/DisplayPreferences/usersettings", prefs, query=q)


# galerie (SIM_GALLERY) : langue de Reco+, thème de Jellyfin, largeur et niveau de chaque passe sur la page de configuration
GALLERY = (
    ("fr-sombre-ordinateur-expert", "French", "dark", False, "3", True),
    ("fr-clair-ordinateur-expert", "French", "light", False, "3", False),
    ("en-sombre-telephone-expert", "English", "dark", True, "3", False),
    ("de-sombre-ordinateur-expert", "German", "dark", False, "3", False),
    ("es-sombre-ordinateur-basique", "Spanish", "dark", False, "1", False),
)


def gallery_take() -> dict:
    """Galerie visuelle (gallery.py) : chaque onglet dans chaque combinaison de GALLERY, puis l'accueil d'un compte sur
    ordinateur et téléphone ; dans l'artifact, dossier galerie/. Les anomalies de mise en page sont listées pour être
    jugées en regardant les tuiles (pas encore un échec : la première galerie fixe la référence)."""
    import gallery
    info = call("GET", "/System/Info/Public")
    ids = {u["Name"]: u["Id"] for u in call("GET", "/Users")}
    pid = plugin_id("Reco+")
    original = call("GET", f"/Plugins/{pid}/Configuration")
    admin = (ids["admin"], TOKEN, "admin", ADMIN_PASSWORD)
    root = OUT / "galerie"
    out: dict = {}
    try:
        for name, language, theme, mobile, level, extras in GALLERY:
            cfg = call("GET", f"/Plugins/{pid}/Configuration")
            cfg["Language"] = language
            call("POST", f"/Plugins/{pid}/Configuration", cfg)
            set_theme(ids["admin"], theme)
            time.sleep(2)
            try:
                out[name] = gallery.config(BASE, info.get("Id", ""), admin, root / name, gallery.PHONE if mobile else gallery.DESKTOP, mobile, level, extras)
            except Exception as e:
                out[name] = {"échec": f"{type(e).__name__}: {e}"[:300]}
                problems.append(f"galerie, {name} : {out[name]['échec']}")
        user = (ids["anime"], as_user("anime"), "anime", PASSWORDS["anime"])
        for name, viewport, mobile in (("accueil-ordinateur", gallery.DESKTOP, False), ("accueil-telephone", gallery.PHONE, True)):
            try:
                out[name] = gallery.home(BASE, info.get("Id", ""), user, root / name, viewport, mobile)
            except Exception as e:
                out[name] = {"échec": f"{type(e).__name__}: {e}"[:300]}
                problems.append(f"galerie, {name} : {out[name]['échec']}")
    finally:
        set_theme(ids["admin"], "dark")
        cur = call("GET", f"/Plugins/{pid}/Configuration")
        call("POST", f"/Plugins/{pid}/Configuration", restored_from(original, cur))
    # anomalies of each page of each combination (the report is combination → tab → measures; reading only the first
    # level found nothing, ever): a field out of its frame, text squeezed to a letter per line or a page wider than the
    # screen fail the run; overlaps and clipped text are listed to be judged on the tiles
    pages = {f"{n}, {tab}": m for n, r in out.items() if isinstance(r, dict)
             for tab, m in ([("", r)] + [(t, v) for t, v in r.items() if isinstance(v, dict)]) if "tuiles" in m}
    for where, m in pages.items():
        for kind, what in (("overflow", "field out of its frame"), ("squeezed", "text squeezed to a letter per line"),
                           ("orphans", "icon alone on its line")):
            if m.get(kind):
                problems.append(f"galerie, {where.rstrip(', ')} : {what} {m[kind][:5]}")
        if m.get("wide"):
            problems.append(f"galerie, {where.rstrip(', ')} : page wider than the screen")
    found = {w.rstrip(", "): {k: m[k] for k in ("overlaps", "clipped") if m.get(k)} for w, m in pages.items()}
    log(f"galerie : {sum(m.get('tuiles', 0) for m in pages.values())} tuiles")
    out["anomalies à juger"] = {w: f for w, f in found.items() if f}
    return out


# erreurs du navigateur sur l'accueil qui ne viennent pas de Reco+ : listées avec leur raison, jamais comptées comme les
# siennes ; toute autre erreur (de Reco+ ou inconnue) est un problème. Ne rien ajouter ici sans l'avoir attribué.
# scripts of other plugins whose errors are theirs, whatever their text: Media Bar Enhanced (/MediaBar/slideshowpure.js,
# seen in the stack of « Failed to parse JSON from chunk » when it loads its translations, integration of 2026-12-09)
OTHER_PLUGIN_SCRIPT = re.compile(r"/MediaBar/")

KNOWN_HOME_ERRORS = (
    (re.compile(r"^HTTP 404 : \S+/web/avatars/list\.txt$"), "interface de Jellyfin : liste d'avatars absente du serveur"),
    (re.compile(r"^HTTP 404 : \S+/Items/[0-9a-f]{32}/Images/\w+/\d+$"), "bibliothèque de test : image absente (l'interface de Jellyfin la demande)"),
    (re.compile(r"^HTTP 404 : \S+/web/x$"), "titre piégé inséré comme du HTML par Media Bar Enhanced (faille connue de ce plugin)"),
)


def classify_home_errors(errors: list) -> tuple[list, dict]:
    """Sépare les erreurs de l'accueil : (celles de Reco+ ou inconnues, {raison : nombre} pour les connues d'ailleurs)."""
    ours, known = [], {}
    for e in errors:
        why = next((w for rx, w in KNOWN_HOME_ERRORS if rx.search(str(e))), None)
        if why and not ("web/x" in str(e) and "mbe" not in EXPECT):   # « x » n'est attribuable qu'avec Media Bar Enhanced
            known[why] = known.get(why, 0) + 1
        else:
            ours.append(e)
    return ours, known


def row_size(cfg: dict, row: str) -> int:
    """Taille d'une rangée, comme `RowSizeOf` et `HomeRows.SectionOf` : celle de sa section, sinon la taille commune
    (5 à 60) ; une moitié « …Films » / « …Series » est celle de sa section, « Films » / « Series » celles de la suite."""
    base = "Suite" if row in ("Films", "Series") else re.sub(r"(?<=.)(Films|Series)$", "", row)
    sec = next((x for x in cfg.get("HomeSections") or [] if x.get("Id") == base), None) or {}
    size = int(sec.get("Size") or 0)
    return max(5, min(60, size if size > 0 else int(cfg.get("RowSize") or 0)))


def main_section(cfg: dict) -> dict | None:
    """Section principale, comme `PluginConfiguration.MainSection` : la première active rangée par le classement, non ancrée,
    à épinglés de préférence."""
    on = [x for x in cfg.get("HomeSections") or [] if x.get("Enabled") and x.get("Source") in ("Ranking", 0) and not x.get("Anchored")]
    return next((x for x in on if x.get("Pins")), on[0] if on else None)


def judge_journey(where: str, j: dict | None, cfg: dict) -> None:
    """Juge le parcours d'un utilisateur (`browser.journey`) : chaque rangée Reco+ atteinte jusqu'à sa dernière carte et pas
    plus longue que sa section, chaque carte Reco+ au clavier, aucun clic promis sans effet, l'accueil retrouvé entier."""
    if not j or j.get("échec"):
        problems.append(f"{where} : parcours de l'utilisateur pas fait {(j or {}).get('échec', '')}")
        return
    main = main_section(cfg)
    for sel, r in (j.get("rangées") or {}).items():
        r["borne"] = row_size(cfg, sel[len(".RecoPlus"):]) if sel.startswith(".RecoPlus") else row_size(cfg, (main or {}).get("Id", ""))
        if not r.get("moyen"):
            problems.append(f"{where} : rangée {sel}, dernière carte hors d'atteinte à la souris ({r.get('cartes')} cartes, défileur {r.get('défileur')})")
        if r.get("cartes", 0) > r["borne"]:
            problems.append(f"{where} : rangée {sel}, {r.get('cartes')} cartes pour une section de {r['borne']}")
    if j.get("cartes Reco+ hors clavier"):
        problems.append(f"{where} : {j['cartes Reco+ hors clavier']} carte(s) Reco+ sans rien d'atteignable au clavier")
    if j.get("clics sans effet"):
        problems.append(f"{where} : élément(s) qui promettent un clic sans être un lien ni un bouton {j['clics sans effet'][:5]}")
    back = j.get("retour à l'accueil") or {}
    if back.get("après", 0) < back.get("rangées Reco+ avant", 0):
        problems.append(f"{where} : rangées Reco+ perdues en quittant l'accueil puis en y revenant {back}")


def filled_rows(uid: str, extended: bool) -> set:
    """Rangées Reco+ qui ont des titres dans l'aperçu du compte. Mode étendu coupé : seuls les titres de la bibliothèque
    comptent (l'aperçu peut garder ceux d'avant jusqu'au prochain calcul)."""
    return {"RecoPlus" + k for k, row in preview_cards(uid).items() if extended or local_cards(row)}


def rows_not_shown(uid: str, name: str, res: dict, extended: bool, before: set) -> list:
    """Rangées Reco+ que Home Screen Sections sert au compte et qui ont des titres dans son aperçu avant et après le passage
    du navigateur, mais qu'il n'affiche pas (une rangée servie et remplie doit se voir ; une vide est masquée par HSS, c'est
    voulu). Une rangée remplie d'un côté seulement (recalcul pendant le passage) n'est pas jugée : elle est dite à part."""
    served = {x.get("Section") for x in call("GET", "/HomeScreen/Sections", query={"userId": uid}, token=as_user(name)).get("Items") or []}
    after = filled_rows(uid, extended)
    shown = {x.get("cls") for x in res.get("rows") or []}
    changed = sorted(((before ^ after) & served) - shown)
    if changed:
        res["rangées non jugées (aperçu changé pendant le passage)"] = changed
    return sorted((served & before & after) - shown)


def phone_check(where: str, uid: str, name: str, shot) -> dict:
    """Accueil du compte sur un téléphone (`browser.phone`) : page pas plus large que l'écran, rangées Reco+ défilables
    au doigt, erreurs jugées comme celles de l'accueil."""
    import browser
    info, errors = call("GET", "/System/Info/Public"), []
    try:
        res = browser.phone(BASE, info.get("Id", ""), uid, as_user(name), name, PASSWORDS[name], shot, errors)
    except Exception as e:
        problems.append(f"{where}, téléphone : {type(e).__name__}: {e}"[:300])
        return {"echec": str(e)[:300]}
    ours, known = classify_home_errors(errors)
    res["erreurs"], res["erreurs connues d'ailleurs"] = ours[:15], known
    if ours:
        problems.append(f"{where}, téléphone : {len(ours)} erreur(s) de Reco+ ou inconnues {ours[:3]}")
    if res.get("page plus large que l'écran"):
        problems.append(f"{where}, téléphone : la page défile de côté (plus large que l'écran)")
    if res.get("rangées sans défilement au doigt"):
        problems.append(f"{where}, téléphone : rangées impossibles à faire défiler au doigt {res['rangées sans défilement au doigt']}")
    return res


def dependencies_check() -> dict:
    """Avertissements de plugins manquants en tête de la page (État) : Home Screen Sections absent seulement dans les
    variantes sans lui, Plugin Pages absent seulement là où il manque (page des utilisateurs active par défaut), File
    Transformation jamais (toujours installé avec eux) ; chaque avertissement nomme le dépôt où trouver le plugin."""
    st = call("GET", "/RecoPlus/Status", query={"lang": "fr"})
    deps = st.get("dependencies") or []
    keys = sorted(d.get("Key") for d in deps)
    want = sorted(([] if "hss" in EXPECT else ["hss"]) + ([] if plugin_id("Plugin Pages") else ["pages"]))
    if keys != want:
        problems.append(f"avertissements de plugins manquants : {keys}, attendus {want}")
    for d in deps:
        if "iamparadox.dev" not in (d.get("Message") or ""):
            problems.append(f"avertissement « {d.get('Title')} » sans le dépôt où trouver le plugin")
    return {"avertissements": [d.get("Title") for d in deps]}


def server_log_check() -> dict:
    """Erreurs du journal de Jellyfin sur tout le run : celles de Reco+ (catégorie Jellyfin.Plugin.RecoPlus, ou une exception
    dont la pile passe par lui) sont des problèmes, même quand elles ne cassent rien ailleurs ; celles des autres
    composants sont comptées par message. Les pannes provoquées par le test (Seerr malveillant, écriture impossible,
    fichiers abîmés) écrivent des avertissements, pas des erreurs."""
    import subprocess
    logs = subprocess.run(["docker", "logs", "jf"], capture_output=True, text=True)
    lines = (logs.stdout + logs.stderr).splitlines()
    ours, others = [], {}
    for i, line in enumerate(lines):
        m = re.match(r"\[[\d:. -]+\] \[(ERR|FTL)\] \[\d+\] ([\w.]+): (.*)", line)
        if not m:
            continue
        stack = " ".join(lines[i + 1:i + 30])   # la pile suit la ligne
        if m.group(2).startswith("Jellyfin.Plugin.RecoPlus") or "Jellyfin.Plugin.RecoPlus" in stack or "RecoPlus.Engine" in stack:
            ours.append(line[:300])
        else:
            key = f"{m.group(2)} : {re.sub(r'[0-9a-f]{32}|[0-9a-f-]{36}|\d+', '…', m.group(3))[:160]}"
            others[key] = others.get(key, 0) + 1
    if ours:
        problems.append(f"journal du serveur : {len(ours)} erreur(s) de Reco+ {ours[:3]}")
    return {"erreurs de Reco+": ours[:20], "erreurs d'autres composants": others}


def browser_check():
    """Accueil d'un compte dans un vrai navigateur, mode étendu actif puis coupé (ticket #50) ; captures dans l'artifact."""
    try:
        import browser
    except ImportError:
        return {"absent": "Playwright non installé"}
    name = "anime"
    info = call("GET", "/System/Info/Public")
    uid = {u["Name"]: u["Id"] for u in call("GET", "/Users")}[name]
    pid = plugin_id("Reco+")
    out = {}
    # une section personnalisée sur le vrai accueil (mélange avec Seerr : ses titres hors bibliothèque aussi), dont le titre
    # contient du HTML : affiché comme texte, jamais exécuté
    original = call("GET", f"/Plugins/{pid}/Configuration")
    n = int(original.get("NextCustomId") or 1)
    sid = f"Perso{n}"
    cfg = dict(original)
    sections = [{"Id": sid, "Title": 'Animation <img src=x onerror="window.__rpxss=1">', "Enabled": True, "Source": "Ranking",
                 "Kind": "Both", "Content": "Mix" if "seerr" in EXPECT else "Local", "OrderBy": "Taste", "Genres": ["Animation"]}]
    trap = f"Perso{n + 1}"
    if os.environ.get("SIM_HOSTILE"):
        # titres aux métadonnées hostiles, forcés à l'écran (étiquettes qu'eux seuls portent, section en tête de la priorité)
        sections.append({"Id": trap, "Title": "Pièges", "Enabled": True, "Source": "Ranking", "Kind": "Both", "Content": "Local", "OrderBy": "Taste",
                         "Tags": ["javascript:window.__rpxss=1", "../../etc/passwd"]})
    # pièges en tête de la priorité (ils prennent leurs titres avant tout le monde), puis la section ; sinon la section avant la suite
    sec_add(cfg, sections[::-1] if os.environ.get("SIM_HOSTILE") else sections, first=bool(os.environ.get("SIM_HOSTILE")))
    cfg["NextCustomId"] = n + 2
    call("POST", f"/Plugins/{pid}/Configuration", cfg)
    recompute()
    for label, ext in (("mode étendu", True), ("sans mode étendu", False), ("mode étendu remis", True)):
        cfg = call("GET", f"/Plugins/{pid}/Configuration")
        if cfg.get("ExtendedEnabled") != ext:
            cfg["ExtendedEnabled"] = ext
            if ext:
                # rallumé : Reco+ recalcule de lui-même (un compte recalculé pendant la coupure n'a plus de titres hors
                # bibliothèque) ; aucun calcul demandé ici, celui attendu doit venir de l'enregistrement
                computed_after(lambda: call("POST", f"/Plugins/{pid}/Configuration", cfg), "calcul après le mode étendu rallumé")
            else:
                call("POST", f"/Plugins/{pid}/Configuration", cfg)
                time.sleep(3)
        before = filled_rows(uid, ext)
        errors: list = []
        try:
            res = browser.home(BASE, info.get("Id", ""), uid, as_user(name), name, PASSWORDS[name],
                               OUT / f"accueil-{safe(label)}.png", errors, walk=label != "mode étendu remis")
        except Exception as e:
            res = {"sections": 0, "echec": str(e)[:300]}
        ours, known = classify_home_errors(errors)
        res["erreurs"] = ours[:15]
        res["erreurs connues d'ailleurs"] = known
        if ours:
            problems.append(f"navigateur, {label} : {len(ours)} erreur(s) de Reco+ ou inconnues sur l'accueil {ours[:3]}")
        if not res.get("sections") and "hss" in EXPECT:
            # accueil vide : ce que HSS sert à ce compte, ce que Reco+ en dit, le tableau de l'administrateur (diagnostic)
            diag = {}
            for what, fn in (("HSS, sections du compte", lambda: call("GET", "/HomeScreen/Sections", query={"userId": uid}, token=as_user(name))),
                             ("HSS, choix du compte", lambda: call("GET", "/ModularHomeViews/UserSettings", token=as_user(name))),
                             ("HSS, tableau", lambda: [(x.get("SectionId"), x.get("Enabled")) for x in call("GET", f"/Plugins/{plugin_id('Home Screen')}/Configuration").get("SectionSettings") or []]),
                             ("Reco+, parties coupées", lambda: call("GET", "/RecoPlus/Status").get("disabled")),
                             ("Reco+, aperçu", lambda: sorted(preview_cards(uid)))):
                try:
                    diag[what] = str(fn())[:1500]
                except Exception as e:
                    diag[what] = f"{type(e).__name__}: {e}"[:300]
            res["diagnostic"] = diag
        if label != "mode étendu remis" and res.get("sections"):
            judge_journey(f"navigateur, {label}", res.get("parcours"), cfg)
            res["rangées servies non affichées"] = rows_not_shown(uid, name, res, ext, before)
            if res["rangées servies non affichées"]:
                problems.append(f"navigateur, {label} : rangées servies par HSS avec des titres mais absentes de l'accueil {res['rangées servies non affichées']}")
        out[label] = res
        log(f"navigateur, {label} : {res.get('sections')} sections, {res.get('reco')} rangées Reco+, {res.get('ext')} cartes hors bibliothèque, "
            f"erreurs de Reco+ ou inconnues {len(ours)}, connues d'ailleurs {sum(known.values())}")
    phone = phone_check("navigateur", uid, name, OUT / "accueil-telephone.jpg")
    cur = call("GET", f"/Plugins/{pid}/Configuration")
    call("POST", f"/Plugins/{pid}/Configuration", restored_from(original, cur))
    foreign_flaws: dict = {}
    for label, res in list(out.items()):
        row = next((x for x in res.get("rows") or [] if x.get("cls") == "RecoPlus" + sid), None)
        res["section personnalisée"] = row
        if not row or not row.get("cards"):
            problems.append(f"navigateur, {label} : section personnalisée absente ou vide sur l'accueil ({[x.get('cls') for x in res.get('rows') or []]})")
        elif "seerr" in EXPECT and label != "sans mode étendu" and not row.get("ext"):
            problems.append(f"navigateur, {label} : section personnalisée « mélange » sans titre hors bibliothèque")
        if res.get("xss"):
            # un autre plugin de l'accueil peut insérer lui-même du HTML venu des métadonnées : l'accueil est rechargé sans
            # ses scripts ; s'il est alors propre, la faille est la sienne (rapportée à part), sinon celle de Reco+
            foreign = None
            if "mbe" in EXPECT:
                try:
                    again = browser.home(BASE, info.get("Id", ""), uid, as_user(name), name, PASSWORDS[name], OUT / f"accueil-{safe(label)}-sans-media-bar.png", [], block=("MediaBarEnhanced",))
                    if not again.get("bloqués"):
                        problems.append(f"navigateur, {label} : rechargement sans Media Bar Enhanced, mais aucun de ses fichiers bloqué (attribution impossible)")
                    foreign = "Media Bar Enhanced" if again.get("bloqués") and not again.get("xss") else None
                except Exception as e:
                    problems.append(f"navigateur, {label} : rechargement sans Media Bar Enhanced impossible ({type(e).__name__}: {e})")
            if foreign:
                foreign_flaws[foreign] = ("insère du HTML venu des métadonnées (titre sans logo, genres) : un script "
                                                                          "placé dans les métadonnées s'exécute sur l'accueil ; sans lui, rien ne s'exécute")
            else:
                problems.append(f"navigateur, {label} : du HTML venu d'un titre (section ou métadonnées) a été exécuté")
        if os.environ.get("SIM_HOSTILE"):
            pieges = next((x for x in res.get("rows") or [] if x.get("cls") == "RecoPlus" + trap), None)
            res["titres hostiles affichés"] = (pieges or {}).get("cards", 0)
            if not pieges or not pieges.get("cards"):
                problems.append(f"navigateur, {label} : titres hostiles jamais affichés (contrôle des scripts sans objet) {[x.get('cls') for x in res.get('rows') or []]}")
    # jugé à part (phone_check) : pas un des états de l'accueil que la boucle ci-dessus relit
    out["téléphone"] = phone
    if foreign_flaws:
        out["failles d'autres plugins"] = foreign_flaws
    m = out["mode étendu"]
    imp = (m.get("routes") or {}).get("/RecoPlus/Impressions") or []
    if not imp or any(c >= 400 for c in imp):
        problems.append(f"navigateur : titres montrés jamais envoyés, ou refusés ({imp})")
    if "mbe" in EXPECT:
        # Media Bar Enhanced, option des recommandations personnelles active : sa barre lit les routes que Reco+ remplace
        routes = m.get("routes") or {}
        used = {k: v for k, v in routes.items() if k in ("/Users/{id}/Suggestions", "/Items/Suggestions", "/Movies/Recommendations")}
        out["Media Bar Enhanced"] = {"routes remplacées appelées": used}
        if not used:
            problems.append(f"Media Bar Enhanced (recommandations personnelles) : aucune route remplacée par Reco+ appelée sur l'accueil ({sorted(routes)})")
        elif any(c >= 400 for v in used.values() for c in v):
            problems.append(f"Media Bar Enhanced : routes remplacées en erreur {used}")
    on, off = out["mode étendu"].get("sections", 0), out["sans mode étendu"].get("sections", 0)
    m = out["mode étendu"]
    if "seerr" in EXPECT and "je" in EXPECT and m.get("je_obj") and m.get("own", 0) > 0:
        problems.append(f"navigateur : Jellyfin Enhanced relié à Seerr, mais {m.get('own')} cartes de secours Reco+ (ses cartes attendues)")
    if off == 0:
        problems.append(f"navigateur : aucune section affichée même sans mode étendu ({out['sans mode étendu']})")
    elif on < off:
        problems.append(f"navigateur : {on} sections avec le mode étendu contre {off} sans (ticket #50)")
    return out


def markdown(r) -> str:
    L = [f"## Reco+ {r['status']['version']} sur Jellyfin {r['jellyfin']} ({', '.join(sorted(EXPECT)) or 'Reco+ seul'})", ""]
    L.append("| Vérification | | Détail |\n|---|---|---|")
    for c in r["status"]["checks"] or []:
        L.append(f"| {c['check']} | {'✔' if c['ok'] else '✖'} | {c['detail']} |")
    L.append("")
    L.append(f"Home Screen Sections : {r['status']['hss']}  ")
    L.append(f"Comptes prêts : {r['status']['engine']['UsersWithRecs']} — erreur : {r['status']['engine']['LastError'] or 'aucune'}")
    L.append("")
    for k, v in (r.get("seerr") or {}).items():
        L.append(f"Seerr, {k} : {v}  ")
    if r.get("nouvelles_sorties") is not None:
        L.append(f"Nouvelles sorties (cartes par compte) : {r.get('nouvelles_sorties')}  ")
        L.append(f"Listes TMDb (renvoyés, gardés, bibliothèque, hors bibliothèque) : {r['status']['engine'].get('TmdbListCounts')} — {r['status']['engine'].get('TmdbLists')}  ")
        L.append("Listes, par compte (trouvés, détaillés, proposés, placés) : " + "; ".join(f"{n} {a.get('source_listes')}" for n, a in r["accounts"].items()) + "  ")
    for k, v in (r.get("page utilisateur") or {}).items():
        L.append(f"Page de l'utilisateur, {k} : {v}  ")
    for label, res in (r.get("audace") or {}).items():
        L.append(f"**Audace {label}** : " + " ; ".join(f"{n} {v['n']} titres, votes médians {v['votes_median']}, note moyenne {v['rating_mean']}" for n, v in res.items()) + "  ")
        for n, v in res.items():
            L.append(f"  - {n} : " + " · ".join(v["titles"][:6]) + "  ")
    if r.get("index"):
        i = r["index"]
        L.append(f"index.html : script Reco+ {'présent' if i['script'] else 'absent'}, Jellyfin Enhanced {'présent' if i['je'] else 'absent'}, Cache-Control « {i['cache']} » ; textes servis : {i.get('langues')}  ")
    for k, v in (r.get("navigateur") or {}).items():
        if isinstance(v, dict):
            L.append(f"Navigateur, {k} : {v.get('sections')} sections ({v.get('reco')} Reco+), {v.get('ext')} cartes hors bibliothèque ({v.get('own')} de Reco+, Jellyfin Enhanced {'prêt' if v.get('je') else 'chargé sans Seerr' if v.get('je_obj') else 'balise sans script' if v.get('je_tag') else 'absent'}), "
                     f"script {'chargé' if v.get('script') else 'absent'}, {len(v.get('erreurs') or [])} erreur(s) JavaScript  ")
            L += [f"  - {e}  " for e in (v.get("erreurs") or [])[:5]]
        else:
            L.append(f"Navigateur : {v}  ")
    bench_rows = [(n, a["mesure"]) for n, a in r["accounts"].items() if a.get("mesure") and a["mesure"]["gardes"]]
    if bench_rows:
        def hit(m, key, k):
            ranks = [x for mm in m for x in mm[key]]
            return sum(1 for x in ranks if x is not None and x <= k) / max(1, len(ranks))
        def mrr(m, key):
            ranks = [x for mm in m for x in mm[key]]
            return sum(1 / x for x in ranks if x) / max(1, len(ranks))
        ms = [m for _, m in bench_rows]
        shares = [m["dans_ses_gouts"] for m in ms if m["dans_ses_gouts"] is not None]
        L += ["", "### Banc : mesure objective",
              f"Titres gardés de côté (les {len(ms[0]['gardes'])} derniers vraiment regardés de chaque compte), retrouvés parmi les 20 premiers : "
              f"**Reco+ {hit(ms, 'reco', 20):.0%}** contre popularité dans le foyer {hit(ms, 'popularite', 20):.0%} ; parmi les 10 premiers : "
              f"Reco+ {hit(ms, 'reco', 10):.0%} contre {hit(ms, 'popularite', 10):.0%} ; rang réciproque moyen {mrr(ms, 'reco'):.3f} contre {mrr(ms, 'popularite'):.3f}. "
              f"Début de « Pour toi » dans les goûts du compte : {sum(shares) / max(1, len(shares)):.0%} en moyenne.", "",
              "| Compte | Gardés | Rang Reco+ | Rang popularité | Pour toi dans ses goûts |", "|---|---|---|---|---|"]
        for n, m in bench_rows:
            L.append(f"| {n} | {', '.join(m['gardes'])} | {', '.join(str(x or '—') for x in m['reco'])} | {', '.join(str(x or '—') for x in m['popularite'])} | "
                     f"{'—' if m['dans_ses_gouts'] is None else format(m['dans_ses_gouts'], '.0%')} |")
    shown_keys = {"jellyfin", "status", "accounts", "seerr", "nouvelles_sorties", "page utilisateur", "audace", "index", "navigateur", "problems", "tmdb", "captures"}
    for k, v in r.items():
        if k not in shown_keys:
            L.append(f"**{k}** : `{json.dumps(v, ensure_ascii=False)[:1500]}`  ")
    L.append("")
    L += problem_lines(problems)
    for name, a in r["accounts"].items():
        L += ["", f"### {name}", f"*Attendu : {a['attendu']}*", "", f"**Vu** : {', '.join(a['vu']) or '—'}", "",
              f"**Pour toi** : {', '.join(a['pour_toi'][:15])}", ""]
        for row, titles in a["rangees"].items():
            L.append(f"- **{row}** : {', '.join(titles[:10]) or '(vide)'}")
        if a.get("raisons"):
            L.append("- **Pourquoi (fiche du titre)** : " + "; ".join(f"{t} — {w}" for t, w in a["raisons"].items()))
        L.append(f"- **/Items/Suggestions** : {', '.join(a['suggestions'][:10])}")
        for c in a["recommandations_films"]:
            L.append(f"- **/Movies/Recommendations — parce que {c['parce_que']}** : {', '.join(c['titres'])}")
        for row, titles in (a.get("listes_apercu") or {}).items():
            L.append(f"- **{row}, aperçu (✦ hors bibliothèque)** : {', '.join(titles) or '(vide)'}")
        if a.get("hors_bibliotheque") is not None:
            L.append(f"- **Hors bibliothèque (Seerr)** : {'; '.join(a['hors_bibliotheque'][:12]) or '(aucun)'}")
        if a.get("hss_pour_toi") is not None:
            L.append(f"- **Home Screen Sections, « Pour toi » vu par le compte** : {', '.join(a['hss_pour_toi'][:10]) or '(vide)'}")
        if a["plus_comme_ceci"]:
            L.append(f"- **Plus comme ceci ({a['plus_comme_ceci']['de']})** : {', '.join(a['plus_comme_ceci']['titres'])}")
    return "\n".join(L) + "\n"


def run():
    OUT.mkdir(parents=True, exist_ok=True)
    setup()
    lib = library()
    log(f"bibliothèque indexée : {len(lib)} titres")
    if os.environ.get("SIM_EXPORT_NFO") or not OFFLINE:   # pas encore de métadonnées figées : on les exporte (artifact)
        export_nfo(OUT / "nfo")
    users = {u["Name"]: u["Id"] for u in call("GET", "/Users")}
    USERS_IDS.update({n: u for n, u in users.items() if n in PERSONAS})
    simulate(lib, users)
    if "je" in EXPECT:
        setup_je(lib, users)
    if "hss" in EXPECT:
        setup_hss()
        USERS_IDS.update(users)
        try:
            hss_own_choice_check()
        except Exception as e:
            problems.append(f"choix propre d'un compte dans Home Screen Sections : {e}")
    if "seerr" in EXPECT:
        WISHED.update(setup_seerr(users))
        if "hss" in EXPECT:
            # Seerr relié : les rangées des listes TMDb existent maintenant ; l'assistant les ajoute au tableau de HSS
            r = call("POST", "/RecoPlus/HomeSections/Setup", {}, query={"lang": "fr"})
            log(f"Home Screen Sections, avec Seerr : {r.get('message')}")
    # Reco+ : vérifications de compatibilité 20 s après le démarrage, planificateur 60 s après
    wait("vérifications de Reco+", lambda: call("GET", "/RecoPlus/Status").get("checks"), timeout=300)
    res = with_resources(recompute)
    r = report(lib, users)
    r["calcul complet"] = res
    # banc (~400 titres, 30 comptes) : un serveur modeste doit tenir (Jellyfin compris)
    if os.environ.get("SIM_BENCH") and (res["mémoire max (Mio)"] > 3000 or res["secondes"] > 600):
        problems.append(f"banc : calcul complet trop lourd {res}")
    try:
        r["page utilisateur"] = user_page_check()
    except Exception as e:
        problems.append(f"page de l'utilisateur : {e}")
    try:
        r["index"] = index_check()
    except Exception as e:
        problems.append(f"index.html : {e}")
    try:
        r["interrupteurs de rangée"] = row_switch_check(users)
    except Exception as e:
        problems.append(f"interrupteurs de rangée : {e}")
    try:
        r["section par défaut supprimée puis remise"] = preset_delete_check(users)
    except Exception as e:
        problems.append(f"section par défaut supprimée : {e}")
    try:
        r["usages"] = feed_check(users)
    except Exception as e:
        problems.append(f"usages (suggestions, recommandations de films) : {e}")
    try:
        r["section personnalisée"] = custom_section_check(lib, users)
    except Exception as e:
        problems.append(f"section personnalisée : {e}")
    try:
        r["Pour toi coupée"] = pour_toi_off_check(users)
    except Exception as e:
        problems.append(f"« Pour toi » coupée : {e}")
    if os.environ.get("SIM_BROWSER"):
        try:
            r["page de configuration"] = config_page_check(users)
        except Exception as e:
            problems.append(f"page de configuration dans le navigateur : {e}")
    if "seerr" in EXPECT:
        try:
            r["seerr"] = after_report(lib, users)
        except Exception as e:   # le rapport s'écrit quand même ; l'erreur est un problème du test
            problems.append(f"Seerr, après le rapport : {e}")
    if "seerr" in EXPECT and os.environ.get("SIM_TMDB_STATS"):
        try:
            import tmdb_stats
            r["tmdb"] = tmdb_stats.collect(OUT / "tmdb-stats.json")
        except Exception as e:
            problems.append(f"relevé TMDb : {e}")
    if os.environ.get("SIM_BENCH") and os.environ.get("SIM_SECTION_DIVERSITY"):
        try:
            r["diversité par section"] = section_diversity_experiment(lib, users)
        except Exception as e:
            problems.append(f"expérience de diversité par section : {e}")
    if "seerr" in EXPECT and os.environ.get("SIM_BOLDNESS"):
        try:
            r["audace"] = boldness_experiment()
        except Exception as e:
            problems.append(f"expérience d'audace : {e}")
    if "hss" in EXPECT:
        try:
            r["rangée séparée puis réunie"] = split_merge_check(users)
        except Exception as e:
            problems.append(f"rangée séparée puis réunie : {e}")
    try:
        r["valeurs hors bornes"] = bounds_check(users)
    except Exception as e:
        problems.append(f"valeurs hors bornes : {e}")
    if "mbe" in EXPECT:
        try:
            mid = plugin_id("Media Bar Enhanced")
            if not mid:
                problems.append("Media Bar Enhanced attendu mais pas chargé par Jellyfin")
            else:
                mc = call("GET", f"/Plugins/{mid}/Configuration")
                mc["UseRecommendations"] = True
                call("POST", f"/Plugins/{mid}/Configuration", mc)
        except Exception as e:
            problems.append(f"Media Bar Enhanced : réglage impossible ({type(e).__name__}: {e})")
    if "hss" in EXPECT and os.environ.get("SIM_BROWSER"):
        r["navigateur"] = browser_check()
    try:
        r["plugins manquants"] = dependencies_check()
    except Exception as e:
        problems.append(f"avertissements de plugins manquants : {type(e).__name__}: {e}")
    if "seerr" in EXPECT and "hss" not in EXPECT and os.environ.get("SIM_BROWSER"):
        try:
            import browser
            pid = plugin_id("Reco+")
            cfg = call("GET", f"/Plugins/{pid}/Configuration")
            # nouvelle installation : rangée à part coupée (Home Screen Sections est la vraie forme de l'accueil), puis allumée
            if cfg.get("StandaloneRow") is not False or call("GET", "/RecoPlus/Extended", token=as_user("action")).get("homeRow"):
                problems.append(f"rangée à part sans HSS : pas coupée sur une nouvelle installation ({cfg.get('StandaloneRow')})")
            cfg["StandaloneRow"] = True
            call("POST", f"/Plugins/{pid}/Configuration", cfg)
            info, errors = call("GET", "/System/Info/Public"), []
            res = browser.own_request(BASE, info.get("Id", ""), users["action"], as_user("action"), "action", PASSWORDS["action"], OUT / "accueil-cartes-recoplus.jpg", errors)
            ours, known = classify_home_errors(errors)
            res["erreurs"], res["erreurs connues d'ailleurs"] = ours[:10], known
            r["navigateur, cartes Reco+"] = res
            if res.get("demande") != 200 or "✓" not in (res.get("bouton après") or ""):
                problems.append(f"navigateur : bouton « Demander » d'une carte Reco+ ({res.get('demande')}, « {res.get('bouton après')} »)")
            if ours:
                problems.append(f"navigateur, cartes Reco+ : {len(ours)} erreur(s) de Reco+ ou inconnues {ours[:3]}")
            judge_journey("navigateur, rangée à part sans HSS", res.get("parcours"), cfg)
            res["téléphone"] = phone_check("navigateur, rangée à part sans HSS", users["action"], "action", OUT / "accueil-cartes-recoplus-telephone.jpg")
        except Exception as e:
            problems.append(f"navigateur, cartes Reco+ sans HSS : {type(e).__name__}: {e}")
    if os.environ.get("SIM_GALLERY") and os.environ.get("SIM_BROWSER"):
        try:
            r["galerie"] = gallery_take()
        except Exception as e:
            problems.append(f"galerie : {type(e).__name__}: {e}")
    if os.environ.get("SIM_SHOTS"):
        try:
            r["captures"] = shots_take()
        except Exception as e:
            problems.append(f"captures : {e}")
    for label, fn, when in (
            ("Plus comme ceci", lambda: similar_check(lib, users), True),
            ("recalcul sur l'activité", lambda: activity_check(lib, users), True),
            ("Playback Reporting", lambda: playback_reporting_check(lib, users), "pr" in EXPECT),
            ("notifications", webhook_check, bool(os.environ.get("SIM_HOOK"))),
            ("calibrage", calibration_check, bool(os.environ.get("SIM_CALIBRATION"))),
            ("reco-export", reco_export_check, bool(os.environ.get("SIM_CALIBRATION"))),
            ("activité de l'accueil", lambda: home_activity_check(users), True),
            ("plugin coupé, compte ignoré, compte supprimé", lambda: plugin_off_check(users), True),
            ("Seerr arrêté", lambda: seerr_outage_check(users), "seerr" in EXPECT and "hss" not in EXPECT),
            ("entrées hostiles sur l'API", lambda: api_fuzz_check(users), True),
            ("Seerr malveillant", lambda: hostile_seerr_check(users), "seerr" in EXPECT and bool(os.environ.get("SIM_HOSTILE_SEERR"))),
            ("fichiers des autres plugins abîmés", lambda: corrupted_files_check(users), "je" in EXPECT or "pr" in EXPECT)):
        if not when:
            continue
        try:
            r[label] = fn()
        except Exception as e:
            problems.append(f"{label} : {type(e).__name__}: {e}")
    try:   # en dernier : une route mal protégée ferait vraiment son effet
        r["sécurité"] = security_check(users)
    except Exception as e:
        problems.append(f"sécurité : {e}")
    try:   # tout le run vu : une erreur écrite par Reco+ dans le journal du serveur fait échouer, celles d'ailleurs sont listées
        r["journal du serveur"] = server_log_check()
    except Exception as e:
        problems.append(f"journal du serveur : {type(e).__name__}: {e}")
    r["problems"] = problems
    (OUT / "report.json").write_text(json.dumps(r, ensure_ascii=False, indent=2), encoding="utf-8")
    md = markdown(r)
    (OUT / "report.md").write_text(md, encoding="utf-8")
    return publish(md, problems)


def problem_lines(found: list) -> list[str]:
    """Fin d'un rapport : les problèmes, un par ligne, ou qu'il n'y en a aucun."""
    return ["### Problèmes" if found else "### Aucun problème détecté"] + [f"- {p}" for p in found]


def publish(md: str, found: list) -> int:
    """Rapport d'un run (sim, mise à jour, catalogue) : résumé du job GitHub s'il existe, et journal ; 1 s'il y a un problème."""
    if not md.endswith("\n"):
        md += "\n"
    if os.environ.get("GITHUB_STEP_SUMMARY"):
        with open(os.environ["GITHUB_STEP_SUMMARY"], "a", encoding="utf-8") as f:
            f.write(md)
    log(md)
    return 1 if found else 0


if __name__ == "__main__":
    if len(sys.argv) >= 2 and sys.argv[1] == "layout":
        layout(Path(sys.argv[2]), Path(sys.argv[3]))
    elif len(sys.argv) >= 2 and sys.argv[1] == "run":
        sys.exit(run())
    else:
        print(__doc__)
        sys.exit(2)
