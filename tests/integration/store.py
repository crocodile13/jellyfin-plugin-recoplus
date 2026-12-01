#!/usr/bin/env python3
"""Installation par le catalogue, comme un utilisateur : le dépôt de Reco+ ajouté à un Jellyfin neuf, l'avant-dernière
version installée depuis le catalogue (adresse, somme de contrôle), puis la tâche « Update Plugins » de Jellyfin la met à
jour vers la dernière ; après chaque redémarrage, Reco+ est chargé (actif) dans la bonne version et répond.

    MANIFEST_URL=https://raw.githubusercontent.com/…/<commit>/manifest.json python store.py
"""
from __future__ import annotations

import json
import os
import secrets
import subprocess
import sys
import time

import sim
from sim import call, log

MANIFEST = os.environ.get("MANIFEST_URL", "https://raw.githubusercontent.com/crocodile13/jellyfin-plugin-recoplus/main/manifest.json")
problems: list[str] = []


def restart():
    subprocess.run(["docker", "restart", "jf"], check=True, capture_output=True)
    time.sleep(5)
    sim.wait("redémarrage de Jellyfin", lambda: (lambda i: isinstance(i, dict) and i.get("Version"))(call("GET", "/System/Info/Public", tries=1)), timeout=300, every=3)


def reco():
    return next((p for p in call("GET", "/Plugins") if p.get("Name") == "Reco+"), None)


def main() -> int:
    out: dict = {"catalogue": MANIFEST}
    info = sim.wait("démarrage de Jellyfin", lambda: (lambda i: i if isinstance(i, dict) and i.get("Version") else None)(call("GET", "/System/Info/Public", tries=1)), timeout=300, every=3)
    out["jellyfin"] = info.get("Version")
    password = secrets.token_urlsafe(24)
    call("POST", "/Startup/Configuration", {"UICulture": "en-US", "MetadataCountryCode": "US", "PreferredMetadataLanguage": "en"})
    call("GET", "/Startup/User")
    call("POST", "/Startup/User", {"Name": "admin", "Password": password})
    call("POST", "/Startup/Complete")
    sim.TOKEN = call("POST", "/Users/AuthenticateByName", {"Username": "admin", "Pw": password})["AccessToken"]
    print(f"::add-mask::{sim.TOKEN}", flush=True)

    repos = call("GET", "/Repositories") or []
    repos.append({"Name": "Reco+", "Url": MANIFEST, "Enabled": True})
    call("POST", "/Repositories", repos)
    pkg = sim.wait("Reco+ dans le catalogue", lambda: next((p for p in call("GET", "/Packages") or [] if p.get("name") == "Reco+"), None), timeout=120)
    versions = [v["version"] for v in pkg.get("versions") or []]
    out["versions du catalogue"] = versions[:4]
    if len(versions) < 2:
        problems.append(f"catalogue : moins de deux versions installables pour ce Jellyfin {versions}")
        return finish(out)
    latest, previous = versions[0], versions[1]

    # l'avant-dernière, installée depuis le catalogue
    call("POST", "/Packages/Installed/Reco+", None, query={"assemblyGuid": pkg["guid"], "version": previous, "repositoryUrl": MANIFEST})
    # un plugin installé n'est chargé qu'au redémarrage : on attend son dossier décompressé dans /config/plugins (avec son
    # meta.json), pas sa présence dans /Plugins (Jellyfin n'a pas de route qui liste les installations en cours)
    def unpacked():
        r = subprocess.run(["docker", "exec", "jf", "sh", "-c", "ls -d /config/plugins/*/ 2>/dev/null; ls /config/plugins/*/meta.json 2>/dev/null"],
                           capture_output=True, text=True)
        return [x for x in r.stdout.split() if "reco" in x.lower() and x.endswith("meta.json")]
    try:
        out["dossier installé"] = sim.wait("installation de Reco+", unpacked, timeout=180)
    except RuntimeError:
        logs = subprocess.run(["docker", "logs", "jf"], capture_output=True, text=True)
        out["journal de Jellyfin"] = [x for x in (logs.stdout + logs.stderr).splitlines()
                                      if any(k in x for k in ("Install", "install", "Package", "package", "Reco", "hecksum", "ERR", "WRN"))][-25:]
        problems.append(f"installation de {previous} depuis le catalogue : rien décompressé dans /config/plugins en 3 min")
        return finish(out)
    time.sleep(10)
    restart()
    p = reco()
    out["installée"] = p and f"{p.get('Version')} {p.get('Status')}"
    if not p or p.get("Version") != previous or p.get("Status") != "Active":
        problems.append(f"installation de {previous} depuis le catalogue : {p}")

    # mise à jour par la tâche de Jellyfin
    tasks = call("GET", "/ScheduledTasks", query={"isHidden": "false"})
    upd = next((t for t in tasks if t.get("Key") == "PluginUpdates"), None)
    if not upd:
        problems.append("tâche « Update Plugins » introuvable")
        return finish(out)
    call("POST", f"/ScheduledTasks/Running/{upd['Id']}")
    sim.wait("tâche Update Plugins", lambda: (lambda t: t if t.get("State") == "Idle" and t.get("LastExecutionResult") else None)(
        next(t for t in call("GET", "/ScheduledTasks", query={"isHidden": "false"}) if t.get("Key") == "PluginUpdates")), timeout=300, every=5)
    time.sleep(10)
    restart()
    p = reco()
    out["mise à jour"] = p and f"{p.get('Version')} {p.get('Status')}"
    if not p or p.get("Version") != latest or p.get("Status") != "Active":
        problems.append(f"mise à jour automatique vers {latest} : {p}")
    try:
        st = sim.wait("Reco+ répond", lambda: call("GET", "/RecoPlus/Status").get("checks") is not None and call("GET", "/RecoPlus/Status"), timeout=180)
        out["état"] = {"version": st.get("version"), "parties coupées": st.get("disabled")}
        if st.get("disabled"):
            problems.append(f"après la mise à jour : parties coupées {st['disabled']}")
    except RuntimeError as e:
        problems.append(f"après la mise à jour, Reco+ ne répond pas : {e}")
    return finish(out)


def finish(out) -> int:
    out["problems"] = problems
    md = ["## Installation par le catalogue", "", "```json", json.dumps(out, ensure_ascii=False, indent=1), "```", "",
          "### Problèmes" if problems else "### Aucun problème détecté"] + [f"- {x}" for x in problems]
    if os.environ.get("GITHUB_STEP_SUMMARY"):
        with open(os.environ["GITHUB_STEP_SUMMARY"], "a", encoding="utf-8") as f:
            f.write("\n".join(md) + "\n")
    log("\n".join(md))
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main())
