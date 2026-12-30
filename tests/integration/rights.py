"""Who reaches what: every route of Reco+ tried by an ordinary account and without a session, and where the secrets are."""
from __future__ import annotations

import json
import shutil
import subprocess

ADMIN_ROUTES = [("GET", "/RecoPlus/Status"), ("GET", "/RecoPlus/Genres"), ("GET", "/RecoPlus/Facets"), ("GET", "/RecoPlus/Preview"),
                ("GET", "/RecoPlus/Sections/Presets"), ("GET", "/RecoPlus/Sections/Blank"), ("GET", "/RecoPlus/Logs"),
                ("POST", "/RecoPlus/Recompute"), ("POST", "/RecoPlus/HomeSections/Setup"), ("POST", "/RecoPlus/Checks"),
                ("POST", "/RecoPlus/Secret"), ("POST", "/RecoPlus/TestSeerr"), ("POST", "/RecoPlus/TestWebhook"), ("POST", "/RecoPlus/Calibration/Start"),
                ("GET", "/RecoPlus/Calibration/Data"), ("GET", "/RecoPlus/Calibration/Export"), ("POST", "/RecoPlus/Calibration/Cancel"),
                ("POST", "/RecoPlus/Calibration/Apply"), ("POST", "/RecoPlus/Calibration/Rollback"), ("POST", "/RecoPlus/Engine/Reset"),
                ("GET", "/RecoPlus/Activity/Export"), ("POST", "/RecoPlus/Activity/Erase"),
                ("GET", "/RecoPlus/Experiment/Results"), ("POST", "/RecoPlus/Experiment/Start"), ("POST", "/RecoPlus/Experiment/Stop"),
                ("POST", "/RecoPlus/Experiment/Adopt"), ("POST", "/RecoPlus/Experiment/Undo")]   # complete: checked by RouteRightsTests
USER_ROUTES = [("GET", "/RecoPlus/Extended"), ("POST", "/RecoPlus/Impressions"), ("POST", "/RecoPlus/Request"), ("POST", "/RecoPlus/Client"),
               ("GET", "/RecoPlus/Me"), ("POST", "/RecoPlus/Me"), ("GET", "/RecoPlus/UserPage"), ("GET", "/RecoPlus/I18n")]


def check(call, status_of, as_user, plugin_id, key: str | None, users: dict, problems: list) -> dict:
    """
    Rights: an ordinary account reaches no administration route of Reco+ (configuration, preview, secrets, calibration,
    log…); without a session, no route of the plugin except the script and the icon; an account reads only its own
    settings. Secrets: Seerr's key appears nowhere in full (configuration, status, the plugin's and the server's logs,
    Jellyfin's files) except in the secret store, readable by the server only. Run last: a badly protected route would
    really have its effect.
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
    # an account sees only its own settings, even when asking for another's
    if call("GET", "/RecoPlus/Me", query={"lang": "fr", "userId": other}, token=tok) != call("GET", "/RecoPlus/Me", query={"lang": "fr"}, token=tok):
        problems.append("sécurité : RecoPlus/Me avec l'identifiant d'un autre compte ne rend pas les réglages du compte connecté")
    mine = {k: call("GET", "/RecoPlus/Extended", query={"lang": "fr"} | ({"userId": other} if k else {}), token=tok).get("items") for k in (0, 1)}
    if mine[0] != mine[1]:
        problems.append("sécurité : RecoPlus/Extended avec l'identifiant d'un autre compte ne rend pas les titres du compte connecté")
    # Jellyfin refuses another account's suggestions and recommendations: Reco+, which answers in its place, must too
    asked = {p: status_of("GET", p, tok, {"userId": other}) for p in ("/Items/Suggestions", f"/Users/{other}/Suggestions", "/Movies/Recommendations")}
    out["suggestions d'un autre compte"] = asked
    if any(c == 200 for c in asked.values()):
        problems.append(f"sécurité : les suggestions d'un autre compte sont lisibles {asked}")
    out["routes vérifiées"] = len(ADMIN_ROUTES) + len(USER_ROUTES)
    if key and shutil.which("docker"):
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
        # Jellyfin Enhanced keeps its own copy of the key (its configuration): its business, not Reco+'s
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
