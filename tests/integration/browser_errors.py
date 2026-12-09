"""Browser errors seen by the integration test: which are Reco+'s (or unknown, a problem) and which are another
plugin's or Jellyfin's (listed with their reason, never counted as Reco+'s). Nothing is added here without being
attributed."""
from __future__ import annotations

import re

# scripts of other plugins whose errors are theirs, whatever their text: Media Bar Enhanced (/MediaBar/slideshowpure.js,
# seen in the stack of « Failed to parse JSON from chunk » when it loads its translations, integration of 2026-12-09)
OTHER_PLUGIN_SCRIPT = re.compile(r"/MediaBar/")

# home screen errors that do not come from Reco+, with their reason
KNOWN_HOME_ERRORS = (
    (re.compile(r"^HTTP 404 : \S+/web/avatars/list\.txt$"), "interface de Jellyfin : liste d'avatars absente du serveur"),
    (re.compile(r"^HTTP 404 : \S+/Items/[0-9a-f]{32}/Images/\w+/\d+$"), "bibliothèque de test : image absente (l'interface de Jellyfin la demande)"),
    (re.compile(r"^HTTP 404 : \S+/web/x$"), "titre piégé inséré comme du HTML par Media Bar Enhanced (faille connue de ce plugin)"),
)


def classify_home_errors(errors: list, expect: set) -> tuple[list, dict]:
    """Splits the home screen errors: (Reco+'s or unknown, {reason: count} for the known ones from elsewhere)."""
    ours, known = [], {}
    for e in errors:
        why = next((w for rx, w in KNOWN_HOME_ERRORS if rx.search(str(e))), None)
        if why and not ("web/x" in str(e) and "mbe" not in expect):   # « x » can be attributed only with Media Bar Enhanced
            known[why] = known.get(why, 0) + 1
        else:
            ours.append(e)
    return ours, known


def watch_console(page, errors: list, others: list) -> None:
    """Records a page's console errors; one raised by another plugin's script goes to `others`, attributed by the
    script's address (where it is raised), not by its text."""
    def on(m):
        if m.type != "error" or "Failed to load resource" in m.text:
            return
        url = m.location.get("url") or ""
        if OTHER_PLUGIN_SCRIPT.search(url):
            others.append(f"{url} : {m.text}"[:300])
        else:
            errors.append(f"console : {m.text}"[:300])
    page.on("console", on)


def report_page_errors(out: dict, problems: list, where: str, errors: list, others: list) -> None:
    """A page's errors in the report: Reco+'s or unknown ones are a problem; another plugin's are listed apart (by its
    script's address, or by Media Bar's « 🎬 Media Bar » prefix), as is the browser's missing favicon."""
    errors = [e for e in errors if "favicon" not in e and "🎬 Media Bar" not in e]
    out["erreurs"] = errors[:10]
    if others:
        out["erreurs d'autres plugins (attribuées par l'adresse de leur script)"] = others[:10]
    if errors:
        problems.append(f"{where} : {len(errors)} erreur(s) JavaScript {errors[:3]}")
