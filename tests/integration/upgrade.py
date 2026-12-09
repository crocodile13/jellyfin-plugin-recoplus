#!/usr/bin/env python3
"""Mise à jour réelle : une version publiée de Reco+ installée, réglée autrement que par défaut et utilisée (historiques,
calcul, Home Screen Sections avec un tableau retouché et un compte qui a son propre choix), puis remplacée par celle-ci
comme le fait Jellyfin (plugin changé, serveur redémarré). Rien ne doit se perdre :

- chaque réglage garde sa valeur, sauf les migrations documentées (anciens interrupteurs devenus un choix de section) ;
- le tableau de Home Screen Sections et le choix propre du compte restent tels quels ;
- avant le premier calcul de la nouvelle version, Jellyfin répond avec le cache de l'ancienne (aucune erreur) ;
- après calcul, l'accueil de chaque compte a les mêmes rangées ;
- retour en arrière (UPGRADE_BACK) : l'ancienne version redémarre avec la configuration écrite par la nouvelle.

    UPGRADE_FROM=1.3.0.0 SIM_PLUGINS=jf/config/plugins SIM_OLD=old/RecoPlus SIM_NEW=out/RecoPlus_x python upgrade.py
"""
from __future__ import annotations

import json
import os
import shutil
import subprocess
import sys
import time
from pathlib import Path

import sim
from sim import call, problems, plugin_id, log

FROM = os.environ.get("UPGRADE_FROM", "?")
# depuis la version publiée juste avant : même moteur, l'accueil doit rester le même ; depuis une série plus ancienne, le
# moteur a changé exprès entre-temps (rangées comparées pour information)
STRICT = bool(os.environ.get("UPGRADE_STRICT"))
PLUGINS = Path(os.environ.get("SIM_PLUGINS", "jf/config/plugins"))
OLD = Path(os.environ.get("SIM_OLD", "old"))
NEW = Path(os.environ.get("SIM_NEW", "new"))
XML = PLUGINS / "configurations" / "Jellyfin.Plugin.RecoPlus.xml"
NAMES = ("cinephile", "anime", "famille", "potter")
# réglages changés par l'ancienne version (seulement ceux qu'elle connaît) : textes, tailles, formes, interrupteurs
TWEAKS = {"RowSize": 14, "RowNewDays": 45, "HssSectionTitle": "Rien que pour toi", "RowNewTitle": "Arrivées récentes",
          "KindNouveautes": "Split", "TitleNouveautesFilms": "Films arrivés", "OverrideSuggestions": False,
          "OverrideSimilar": False, "SimilarPersonalization": 0.4, "ListSize": 150, "NewEpisodesPinned": 2, "UserMinIntervalMinutes": 20}
# valeurs qu'une migration documentée de la nouvelle version peut changer (Plugin.Migrate)
MIGRATED = {"UpcomingMinVotes",   # retiré en 1.3.0 (À venir : pas encore de votes)
            "OverrideSuggestions", "OverrideMovieRecommendations", "SuggestionsSection", "MovieRecsSection", "ListThresholdsVersion",
            "TrendingMinVotes", "TrendingMinRating", "PopularMinVotes", "PopularMinRating", "ReleasesMinVotes", "ReleasesMinRating"}
# 1.8.0: marker of the changes of the default sections (an update keeps its sections, only the marker moves)
MIGRATED |= {"PresetsVersion"}
# 1.5.0 : les rangées deviennent des sections (HomeSections) ; ces réglages passent dans leur section, puis ne sont plus écrits
ROWS = ("PourToi", "Tendances", "Populaires", "Sorties", "AVenir", "Nouveautes", "ParceQue", "Suite")   # rangées d'avant 1.5.0
MIGRATED |= {"HssSectionTitle", "RowRepeatPercent", "RowMoviesTitle", "RowSeriesTitle", "RowSuiteTitle", "RowNewTitle", "RowNewDays", "RowBecauseTitle",
             "RowTrendingTitle", "RowPopularTitle", "RowReleasesTitle", "RowUpcomingTitle", "CustomSections", "SectionOrder", "CustomsOffered", "TrendingWindow",
             "TrendingCount", "TrendingTaste", "PopularCount", "PopularTaste", "ReleasesCount", "ReleasesTaste", "ReleasesDays", "UpcomingCount", "UpcomingTaste",
             "TrendingRotation", "PopularRotation", "ReleasesRotation", "UpcomingRotation", "TrendingMinPopularity", "TrendingTasteFloor", "PopularMinPopularity",
             "PopularTasteFloor", "ReleasesMinPopularity", "ReleasesTasteFloor", "UpcomingMinPopularity", "UpcomingTasteFloor", "RowNewReleasedDays",
             "ExtendedMixMode", "ExtendedMixEvery", "ExtendedMinFree", "ExtendedMaxFree", "ExtendedDiscoverySlots", "RequestArrivedWhere",
             "SourceFilms"} | {p + r for p in ("Kind", "Show", "Source") for r in ROWS} | {"Title" + r + h for r in ROWS for h in ("Films", "Series")}
# composition du haut de liste (onglet Listes avant 1.5.0) : retouchée avant, elle passe dans chaque section du classement
TOP_TWEAKS = {"RandomPercent": 10, "MinSeries": 3}
MIGRATED_PATHS = {"Lists.Window", "Lists.RandomPercent", "Lists.MinMovies", "Lists.MinSeries"}
# 1.5.1 : seuils de Tendances et d'À venir restés aux anciens défauts → ceux du relevé TMDb de décembre 2026 (MigrateListThresholds)
MIGRATED_PATHS |= {"HomeSections.Tendances.MinVotesMovies", "HomeSections.Tendances.MinVotesSeries", "HomeSections.Tendances.MinPopularity",
                   "HomeSections.AVenir.MinPopularity"}
# 1.7.0 : 80 titres lus pour les plus populaires de tous les temps (relevé du 6 décembre 2026 comparé aux vrais classements)
MIGRATED_PATHS |= {"HomeSections.Populaires.ListCount"}
# où chaque réglage retouché par l'ancienne version doit se retrouver après la conversion en sections
IN_SECTIONS = {"HssSectionTitle": ("PourToi", "Title"), "RowNewTitle": ("Nouveautes", "Title"), "RowNewDays": ("Nouveautes", "NewDays"),
               "KindNouveautes": ("Nouveautes", "Kind"), "TitleNouveautesFilms": ("Nouveautes", "TitleMovies")}


def swap(src: Path, label: str):
    """Comme une mise à jour de Jellyfin : serveur arrêté, dossier du plugin remplacé, serveur relancé."""
    subprocess.run(["docker", "stop", "jf"], check=True, capture_output=True)
    for d in PLUGINS.glob("RecoPlus_*"):
        subprocess.run(["sudo", "rm", "-rf", str(d)], check=True)
    shutil.copytree(src, PLUGINS / f"RecoPlus_{label}")
    subprocess.run(["docker", "start", "jf"], check=True, capture_output=True)
    time.sleep(5)
    sim.wait("démarrage de Jellyfin", lambda: (lambda i: isinstance(i, dict) and i.get("Version"))(call("GET", "/System/Info/Public", tries=1)), timeout=300, every=3)
    sim.wait("Reco+ chargé", lambda: plugin_id("Reco+") and call("GET", "/RecoPlus/Status").get("checks"), timeout=300)
    st = call("GET", "/RecoPlus/Status", query={"lang": "fr"})
    log(f"Reco+ {st.get('version')} chargé ({label})")
    # la version chargée est bien celle du dossier installé (pas une autre restée chargée ou en cache)
    want = json.loads((src / "meta.json").read_text(encoding="utf-8")).get("version") if (src / "meta.json").is_file() else None
    if want and st.get("version") != want:
        problems.append(f"{label} : Reco+ {st.get('version')} chargé au lieu de {want}")
    return st


def xml_text() -> str:
    return subprocess.run(["sudo", "cat", str(XML)], capture_output=True, text=True).stdout


def had(cfg: dict, path: str) -> bool:
    """La configuration a ce chemin (« Engine.WTaste »)."""
    cur = cfg
    for k in path.split("."):
        cur = sim.by_id(cur) or cur   # une liste de sections : par identifiant, comme sim.config_diff
        if not isinstance(cur, dict) or k not in cur:
            return False
        cur = cur[k]
    return True


def own_choice(name):
    return call("GET", "/ModularHomeViews/UserSettings", token=sim.as_user(name)).get("EnabledSections") or []


def snapshot(users) -> dict:
    snap = {"config": call("GET", f"/Plugins/{plugin_id('Reco+')}/Configuration"),
            "hss": [x for x in call("GET", f"/Plugins/{plugin_id('Home Screen')}/Configuration").get("SectionSettings") or []
                    if str(x.get("SectionId") or "").startswith("RecoPlus")],
            "potter": sorted(own_choice("potter")), "rows": {}, "pour_toi": {}}
    for n in NAMES:
        rows = sim.preview_cards(users[n])
        snap["rows"][n] = sorted(rows)
        snap["pour_toi"][n] = [x["Name"] for r in ("PourToi", "PourToiFilms", "PourToiSeries") for x in sim.local_cards(rows.get(r))]
    return snap


def served(users, label):
    """Les routes que Jellyfin sert à la place de ses réponses : aucune erreur, et des titres."""
    out = {}
    for n in ("cinephile", "anime"):
        uid = users[n]
        try:
            s = call("GET", "/Items/Suggestions", query={"userId": uid, "limit": 10, "type": "Movie,Series"}).get("Items", [])
            r = call("GET", "/Movies/Recommendations", query={"userId": uid, "categoryLimit": 3, "itemLimit": 6}) or []
            p = call("GET", "/RecoPlus/Preview", query={"userId": uid, "lang": "fr"})
            out[n] = f"suggestions {len(s)}, recommandations de films {len(r)} catégories, aperçu {len(p.get('items') or [])} titres"
            if not s or not r or not p.get("items"):
                problems.append(f"{label}, {n} : réponse vide ({out[n]})")
        except sim.HttpError as e:
            problems.append(f"{label}, {n} : {e}")
    return out


def main() -> int:
    sim.OUT.mkdir(parents=True, exist_ok=True)
    report = {"depuis": FROM}
    sim.setup()
    lib = sim.library()
    users = {u["Name"]: u["Id"] for u in call("GET", "/Users")}
    sim.USERS_IDS.update(users)
    sim.simulate(lib, users)
    pid = plugin_id("Reco+")
    sim.wait("vérifications de Reco+", lambda: call("GET", "/RecoPlus/Status").get("checks"), timeout=300)
    cfg = call("GET", f"/Plugins/{pid}/Configuration")
    report["réglages changés"] = {k: v for k, v in TWEAKS.items() if k in cfg}
    cfg.update(report["réglages changés"])
    # composition du haut de liste : un réglage commun seulement avant 1.5.0 (ensuite, dans chaque section du classement)
    if isinstance(cfg.get("Lists"), dict) and not cfg.get("SectionsVersion"):
        cfg["Lists"].update(TOP_TWEAKS)
        report["réglages changés"]["Lists"] = TOP_TWEAKS
    call("POST", f"/Plugins/{pid}/Configuration", cfg)
    sim.setup_hss()
    # tableau de HSS retouché par l'administrateur : une rangée coupée, une autre déplacée
    hid = plugin_id("Home Screen")
    h = call("GET", f"/Plugins/{hid}/Configuration")
    for s in h.get("SectionSettings") or []:
        if s.get("SectionId") == "RecoPlusSuite" or s.get("SectionId") == "RecoPlusFilms":
            s["Enabled"] = False
        if s.get("SectionId") == "RecoPlusPourToi":
            s["Order"] = (s.get("Order") or 0) + 7
    call("POST", f"/Plugins/{hid}/Configuration", h)
    # un compte avec son propre choix, sans une rangée Reco+
    # Une rangée jamais proposée à un compte qui a son propre choix y est cochée une fois (ticket #80, depuis 1.1.3) :
    # ce premier passage se fait sous l'ancienne version (assistant), puis le compte la décoche ; elle doit le rester
    tok = sim.as_user("potter")

    def untick():
        for _ in range(2):   # HSS 3.0 : le premier enregistrement crée le fichier sans rien y mettre
            st = call("GET", "/ModularHomeViews/UserSettings", token=tok)
            st["EnabledSections"] = [x for x in st.get("EnabledSections") or [] if x != "RecoPlusNouveautesFilms"]
            call("POST", "/ModularHomeViews/UserSettings", st, token=tok)
    untick()
    call("POST", "/RecoPlus/HomeSections/Setup", {})
    untick()
    call("POST", "/RecoPlus/HomeSections/Setup", {})
    sim.recompute()
    old = snapshot(users)
    (sim.OUT / "avant.xml").write_text(xml_text(), encoding="utf-8")
    report["avant"] = {"version": call("GET", "/RecoPlus/Status").get("version"), "rangées": old["rows"]}
    # ce que le test reproche à l'ancienne version ne compte pas ici : seulement ce que la mise à jour change
    report["avant"]["remarques sur l'ancienne version"] = list(problems)
    problems.clear()

    # mise à jour
    swap(NEW, "new")
    report["juste après (cache de l'ancienne version)"] = served(users, "juste après la mise à jour")
    new_cfg = call("GET", f"/Plugins/{pid}/Configuration")
    # un réglage que l'ancienne version n'avait pas (nouveau, à son défaut) ne compte pas
    diff = [d for d in sim.config_diff(old["config"], new_cfg) if had(old["config"], d.split(" : ")[0])]
    lost = [d for d in diff if d.split(" : ")[0].split(".")[0] not in MIGRATED and d.split(" : ")[0] not in MIGRATED_PATHS]
    report["configuration"] = {"changé": diff[:30]}
    if lost:
        problems.append(f"mise à jour depuis {FROM} : réglages changés {lost[:8]}")
    # 1.7.0 : rangée à part sans HSS coupée sur une nouvelle installation, gardée par une mise à jour (accueil inchangé) :
    # allumée depuis une version qui ne connaissait pas le réglage (elle montrait la rangée), sinon la valeur d'avant
    want = old["config"].get("StandaloneRow", True)
    if new_cfg.get("StandaloneRow") is not want:
        problems.append(f"mise à jour depuis {FROM} : rangée à part sans HSS pas gardée (StandaloneRow = {new_cfg.get('StandaloneRow')}, attendu {want})")
    if "OverrideSuggestions" in old["config"]:
        want = "Jellyfin" if old["config"].get("OverrideSuggestions") is False else "PourToi"
        if new_cfg.get("SuggestionsSection") != want:
            problems.append(f"mise à jour : suggestions coupées avant, SuggestionsSection = {new_cfg.get('SuggestionsSection')} au lieu de {want}")
        if new_cfg.get("MovieRecsSection") != ("ParceQue" if old["config"].get("OverrideMovieRecommendations", True) else "Jellyfin"):
            problems.append(f"mise à jour : MovieRecsSection = {new_cfg.get('MovieRecsSection')}")
    # rangées devenues sections : chaque réglage retouché avant est dans sa section, avec les identifiants d'avant
    secs = {x.get("Id"): x for x in new_cfg.get("HomeSections") or []}
    report["sections"] = list(secs)
    if old["config"].get("HssSectionTitle") is not None:
        for k, (sid, field) in IN_SECTIONS.items():
            if k in old["config"] and (secs.get(sid) or {}).get(field) != old["config"][k]:
                problems.append(f"mise à jour : {k} = {old['config'][k]!r} avant, section {sid}.{field} = {(secs.get(sid) or {}).get(field)!r}")
        # composition du haut de liste : la même dans chaque section du classement (l'accueil reste le même, comparé plus bas)
        for sid in ("PourToi", "Suite", "ParceQue1"):
            got = {k: (secs.get(sid) or {}).get("Top" + k) for k in TOP_TWEAKS}
            if got != TOP_TWEAKS:
                problems.append(f"mise à jour : composition du haut de liste {TOP_TWEAKS} avant, section {sid} {got}")
        missing = [i for i in ("PourToi", "Nouveautes", "ParceQue1", "ParceQue2", "ParceQue3", "Suite") if i not in secs]
        if missing:
            problems.append(f"mise à jour : sections d'avant absentes {missing}")
    # un enregistrement (comme la page) n'écrit plus les anciens interrupteurs
    call("POST", f"/Plugins/{pid}/Configuration", new_cfg)
    xml = xml_text()
    (sim.OUT / "apres.xml").write_text(xml, encoding="utf-8")
    if "<OverrideSuggestions>" in xml or "<OverrideMovieRecommendations>" in xml:
        problems.append("mise à jour : anciens interrupteurs encore écrits dans la configuration après un enregistrement")
    if old_rows := [k for k in ("<ShowPourToi>", "<KindNouveautes>", "<HssSectionTitle>", "<CustomSections", "<SectionOrder", "<ExtendedMixMode>", "<RandomPercent>") if k in xml]:
        problems.append(f"mise à jour : anciens réglages des rangées encore écrits après un enregistrement {old_rows}")
    sim.recompute()
    new = snapshot(users)
    hss_old = {x["SectionId"]: x for x in old["hss"]}
    for x in new["hss"]:
        o = hss_old.get(x["SectionId"])
        if o and sim.config_diff(o, x):
            problems.append(f"mise à jour : tableau HSS, {x['SectionId']} changé {sim.config_diff(o, x)[:4]}")
    if set(hss_old) - {x["SectionId"] for x in new["hss"]}:
        problems.append(f"mise à jour : rangées sorties du tableau HSS {sorted(set(hss_old) - {x['SectionId'] for x in new['hss']})}")
    # avant 1.1.3, Reco+ ne retenait pas ce qu'il proposait : le premier passage (une fois) se fait après la mise à jour
    if new["potter"] != old["potter"] and sim.version_key(FROM) >= (1, 1, 3):
        problems.append(f"mise à jour : choix propre du compte changé {sorted(set(old['potter']) ^ set(new['potter']))}")
    report["accueil comparé"] = "strictement" if STRICT else "pour information (moteur changé depuis cette série)"
    for n in NAMES:
        a, b = old["pour_toi"][n][:10], new["pour_toi"][n][:10]
        changed = new["rows"][n] != old["rows"][n] or (a and len(set(a) & set(b)) < 0.7 * len(a))
        if changed and STRICT:
            problems.append(f"mise à jour, {n} : accueil changé, rangées {old['rows'][n]} → {new['rows'][n]}, Pour toi {a[:5]} → {b[:5]}")
    report["après"] = {"version": call("GET", "/RecoPlus/Status").get("version"), "rangées": new["rows"],
                       "Pour toi": {n: (old["pour_toi"][n][:5], new["pour_toi"][n][:5]) for n in NAMES}}

    # retour à l'ancienne version
    if os.environ.get("UPGRADE_BACK"):
        st = swap(OLD, "old")
        report["retour en arrière"] = {"version": st.get("version"), "vérifications": [c["check"] for c in st.get("checks") or [] if not c["ok"]],
                                       **served(users, "retour à l'ancienne version")}
        if st.get("disabled"):
            problems.append(f"retour à {FROM} : parties coupées {st['disabled']}")

    report["problems"] = problems
    (sim.OUT / "report.json").write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding="utf-8")
    md = [f"## Mise à jour depuis Reco+ {FROM}", "", "```json", json.dumps({k: v for k, v in report.items() if k != "problems"}, ensure_ascii=False, indent=1)[:6000], "```",
          ""] + sim.problem_lines(problems)
    return sim.publish("\n".join(md), problems)


if __name__ == "__main__":
    sys.exit(main())
