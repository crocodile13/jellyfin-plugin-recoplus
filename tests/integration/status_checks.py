"""Checks of the Status tab's compatibility list (`checks` of /RecoPlus/Status), shared by the integration runs."""
from __future__ import annotations

import json
import urllib.request

# companion plugins: missing, their check fails without being a problem, unless the run installs them
OPTIONAL = ("Home Screen Sections", "Jellyfin Enhanced", "Media Bar", "LocalRecs")


def failed(checks: list | None, expect) -> list[str]:
    """Each failed check is a problem, except a companion plugin the run does not install."""
    out = []
    for c in checks or []:
        name = c["check"]
        optional = any(x in name for x in OPTIONAL)
        wanted = ("hss" in expect and "Home Screen" in name) or ("je" in expect and "Enhanced" in name)
        if not c["ok"] and (not optional or wanted):
            out.append(f"vérification « {name} » : {c['detail']}")
    return out


def older_web_client(base: str, name: str, password: str, checks, problems: list, old: str = "10.11.5") -> dict:
    """A browser served the web client of an older Jellyfin (issue #292: its Home Screen Sections rows stay empty)
    announces itself as « Jellyfin Web » with that version: the Status tab fails a check that names it, and passes again
    once its session is closed. `checks()` reads the list as the administrator; what fails goes into `problems`."""
    header = f'MediaBrowser Client="Jellyfin Web", Device="CI", DeviceId="recoplus-old-web", Version="{old}"'

    def post(path: str, body: dict | None, token: str | None = None):
        auth = header + (f', Token="{token}"' if token else "")
        req = urllib.request.Request(base + path, data=json.dumps(body or {}).encode(), method="POST",
                                     headers={"Authorization": auth, "Content-Type": "application/json", "Accept": "application/json"})
        with urllib.request.urlopen(req, timeout=60) as r:
            raw = r.read()
            return json.loads(raw) if raw and r.headers.get_content_type() == "application/json" else None

    token = post("/Users/AuthenticateByName", {"Username": name, "Pw": password})["AccessToken"]
    print(f"::add-mask::{token}", flush=True)
    try:
        during = [c for c in checks() or [] if old in (c.get("detail") or "")]
    finally:
        post("/Sessions/Logout", None, token)
    after = [c for c in checks() or [] if old in (c.get("detail") or "")]
    if not during or during[0]["ok"]:
        problems.append(f"client web {old} connecté : aucune vérification en échec ne le nomme ({during})")
    if after:
        problems.append(f"client web {old} déconnecté : encore nommé par l'onglet État ({after})")
    return {"pendant": during[:1], "après": "plus nommé" if not after else after[:1]}
