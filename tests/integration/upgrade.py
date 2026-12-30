#!/usr/bin/env python3
"""A real update: a published version of Reco+ installed, set differently from the defaults and used (histories,
computation, Home Screen Sections with a changed table and an account with its own choice), then replaced by this one
as Jellyfin does (plugin changed, server restarted). Nothing must be lost:

- each setting keeps its value, except the documented migrations (old switches turned into a section choice);
- the Home Screen Sections table and the account's own choice stay as they are;
- before the new version's first computation, Jellyfin answers with the old one's cache (no error);
- after the computation, each account's home screen has the same rows;
- going back (UPGRADE_BACK): the old version restarts with the configuration written by the new one;
- the settings page kept open in one browser tab across the update, behind a cache that keeps Reco+'s scripts
  (SIM_BROWSER, `SameTab`): reloaded, it builds every setting.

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

import browser
import sim

FROM = os.environ.get("UPGRADE_FROM", "?")
# from the version published just before: same engine, the home screen must stay the same; from an older series, the
# engine changed on purpose in between (rows compared for information)
STRICT = bool(os.environ.get("UPGRADE_STRICT"))
# rows that a wanted change of the engine adds since the version published just before: (version, account) → rows. Anything
# else, a row lost included, stays a problem; an entry no longer serves once the next version is published.
# 1.8.1: the country weighs less for everyone, a fourth new title enters the top of « famille » and its row reaches its minimum
ROWS_ADDED = {("1.8.1.0", "famille"): {"Nouveautes"}}
PLUGINS = Path(os.environ.get("SIM_PLUGINS", "jf/config/plugins"))
OLD = Path(os.environ.get("SIM_OLD", "old"))
NEW = Path(os.environ.get("SIM_NEW", "new"))
XML = PLUGINS / "configurations" / "Jellyfin.Plugin.RecoPlus.xml"
NAMES = ("cinephile", "anime", "famille", "potter")
# settings changed by the old version (only those it knows): texts, sizes, shapes, switches
TWEAKS = {"RowSize": 14, "RowNewDays": 45, "HssSectionTitle": "Rien que pour toi", "RowNewTitle": "Arrivées récentes",
          "KindNouveautes": "Split", "TitleNouveautesFilms": "Films arrivés", "OverrideSuggestions": False,
          "OverrideSimilar": False, "SimilarPersonalization": 0.4, "ListSize": 150, "NewEpisodesPinned": 2, "UserMinIntervalMinutes": 20}
# values a documented migration of the new version may change (Plugin.Migrate)
MIGRATED = {"UpcomingMinVotes",   # removed in 1.3.0 (Upcoming: no votes yet)
            "OverrideSuggestions", "OverrideMovieRecommendations", "SuggestionsSection", "MovieRecsSection", "ListThresholdsVersion",
            "TrendingMinVotes", "TrendingMinRating", "PopularMinVotes", "PopularMinRating", "ReleasesMinVotes", "ReleasesMinRating"}
# 1.8.0: marker of the changes of the default sections (an update keeps its sections, only the marker moves)
MIGRATED |= {"PresetsVersion"}
# 1.5.0: the rows become sections (HomeSections); these settings move into their section, then are no longer written
ROWS = ("PourToi", "Tendances", "Populaires", "Sorties", "AVenir", "Nouveautes", "ParceQue", "Suite")   # rows from before 1.5.0
MIGRATED |= {"HssSectionTitle", "RowRepeatPercent", "RowMoviesTitle", "RowSeriesTitle", "RowSuiteTitle", "RowNewTitle", "RowNewDays", "RowBecauseTitle",
             "RowTrendingTitle", "RowPopularTitle", "RowReleasesTitle", "RowUpcomingTitle", "CustomSections", "SectionOrder", "CustomsOffered", "TrendingWindow",
             "TrendingCount", "TrendingTaste", "PopularCount", "PopularTaste", "ReleasesCount", "ReleasesTaste", "ReleasesDays", "UpcomingCount", "UpcomingTaste",
             "TrendingRotation", "PopularRotation", "ReleasesRotation", "UpcomingRotation", "TrendingMinPopularity", "TrendingTasteFloor", "PopularMinPopularity",
             "PopularTasteFloor", "ReleasesMinPopularity", "ReleasesTasteFloor", "UpcomingMinPopularity", "UpcomingTasteFloor", "RowNewReleasedDays",
             "ExtendedMixMode", "ExtendedMixEvery", "ExtendedMinFree", "ExtendedMaxFree", "ExtendedDiscoverySlots", "RequestArrivedWhere",
             "SourceFilms"} | {p + r for p in ("Kind", "Show", "Source") for r in ROWS} | {"Title" + r + h for r in ROWS for h in ("Films", "Series")}
# composition of the top of the list (Lists tab before 1.5.0): changed before, it moves into each ranking section
TOP_TWEAKS = {"RandomPercent": 10, "MinSeries": 3}
MIGRATED_PATHS = {"Lists.Window", "Lists.RandomPercent", "Lists.MinMovies", "Lists.MinSeries"}
# 1.5.1: Trending and Upcoming thresholds left at the old defaults → those of the TMDb survey of December 2026 (MigrateListThresholds)
MIGRATED_PATHS |= {"HomeSections.Tendances.MinVotesMovies", "HomeSections.Tendances.MinVotesSeries", "HomeSections.Tendances.MinPopularity",
                   "HomeSections.AVenir.MinPopularity"}
# 1.7.0: 80 titles read for the most popular of all time (survey of December 6, 2026 compared with the real rankings)
MIGRATED_PATHS |= {"HomeSections.Populaires.ListCount"}
# 1.8.0: the saga rule, common before (Engine.Saga), becomes each section's: turned off by the old version, it is off in
# every section after the update and the common value goes back to its default (no longer read)
MIGRATED_PATHS |= {"Engine.Saga"}
# 1.8.0: « watched long ago » and its years, « also suggest what the account has already marked », common before,
# become each section's (no longer written): the old setting → the section's
MIGRATED |= {"ListsLongAgoWatched", "ListsLongAgoYears", "ProposeMarked"}
SEEN_RULES = {"ListsLongAgoWatched": ("LongAgoWatched", True), "ListsLongAgoYears": ("LongAgoYears", 5), "ProposeMarked": ("ProposeMarked", True)}
# where each setting changed by the old version must be found after the conversion into sections
IN_SECTIONS = {"HssSectionTitle": ("PourToi", "Title"), "RowNewTitle": ("Nouveautes", "Title"), "RowNewDays": ("Nouveautes", "NewDays"),
               "KindNouveautes": ("Nouveautes", "Kind"), "TitleNouveautesFilms": ("Nouveautes", "TitleMovies")}


def swap(src: Path, label: str):
    """Like a Jellyfin update: server stopped, the plugin's folder replaced, server restarted."""
    subprocess.run(["docker", "stop", "jf"], check=True, capture_output=True)
    for d in PLUGINS.glob("RecoPlus_*"):
        subprocess.run(["sudo", "rm", "-rf", str(d)], check=True)
    shutil.copytree(src, PLUGINS / f"RecoPlus_{label}")
    subprocess.run(["docker", "start", "jf"], check=True, capture_output=True)
    time.sleep(5)
    sim.wait("démarrage de Jellyfin", lambda: (lambda i: isinstance(i, dict) and i.get("Version"))(sim.call("GET", "/System/Info/Public", tries=1)), timeout=300, every=3)
    sim.wait("Reco+ chargé", lambda: sim.plugin_id("Reco+") and sim.call("GET", "/RecoPlus/Status").get("checks"), timeout=300)
    st = sim.call("GET", "/RecoPlus/Status", query={"lang": "fr"})
    sim.log(f"Reco+ {st.get('version')} chargé ({label})")
    # the loaded version is indeed the installed folder's (not another still loaded or cached)
    want = json.loads((src / "meta.json").read_text(encoding="utf-8")).get("version") if (src / "meta.json").is_file() else None
    if want and st.get("version") != want:
        sim.problems.append(f"{label} : Reco+ {st.get('version')} chargé au lieu de {want}")
    return st


# the settings page as the administrator sees it: settings built, or the page's message when its components are not the
# right ones (1.8.0 was given the ui.js of 1.7.1 by a cache in front of Jellyfin and built no setting: « RecoPlusUi.el is
# not a function »)
PAGE_READY = "#RecoPlusConfigPage [data-fields] .rp-field, #RecoPlusConfigPage .rp-badcode"
PAGE_STATE = """() => ({ fields: document.querySelectorAll('#RecoPlusConfigPage [data-fields] .rp-field').length,
  message: (document.querySelector('#RecoPlusConfigPage .rp-badcode') || {}).textContent || '',
  stamp: (window.RecoPlusUi || {}).stamp || '' })"""


class SameTab:
    """The settings page in one browser tab kept across the update, behind a cache that keeps Reco+'s scripts by their
    address whatever Jellyfin says (a reverse proxy set to cache every .js, as on the server where 1.8.0 built no
    setting; Chromium alone asks again, Reco+ sends them with « no-cache »). Reloaded after the update, the page must
    build every setting. (Opened again without reloading, Jellyfin shows the view it kept, the old page: nothing to
    prove there; an older ui.js still loaded in the page is tested in tests/client/configpage-start.test.mjs.)"""

    def __init__(self, users: dict):
        from playwright.sync_api import sync_playwright
        self.errors: list = []
        self.cached: dict = {}
        self.pw = sync_playwright().start()
        info = sim.call("GET", "/System/Info/Public")
        self.b, ctx = browser.context(self.pw, sim.BASE, info.get("Id", ""), users["admin"], sim.TOKEN)
        ctx.route("**/RecoPlus/*.js*", self._cache)
        self.page = ctx.new_page()
        self.page.on("pageerror", lambda e: self.errors.append(f"erreur JavaScript : {e}"))
        # the tabs: an older page may name its fields otherwise (the count before is for information)
        browser.open_page(self.page, sim.BASE, "configurationpage?name=RecoPlus", "admin", sim.ADMIN_PASSWORD, "#RecoPlusConfigPage .rp-tab")
        time.sleep(3)
        self.before = self.page.evaluate(PAGE_STATE)

    def _cache(self, route):
        """The cache in front of Jellyfin: the first answer for an address is the one given ever after."""
        url = route.request.url
        if url not in self.cached:
            r = route.fetch()
            self.cached[url] = (r.status, r.body())
        status, body = self.cached[url]
        route.fulfill(status=status, body=body, content_type="application/javascript; charset=utf-8")

    def after_update(self) -> dict:
        self.errors.clear()   # the server stopped under the open page: its failed requests do not count
        out = {"avant la mise à jour": self.before}
        self.page.reload(wait_until="domcontentloaded")
        try:
            self.page.wait_for_selector(PAGE_READY, state="attached", timeout=90000)
        except Exception:   # neither settings nor message (a page stopped half-built): counted below
            pass
        time.sleep(2)
        st = out["rechargée derrière le cache"] = self.page.evaluate(PAGE_STATE)
        out["scripts gardés par le cache"] = sorted(u.split("/RecoPlus/")[-1] for u in self.cached)
        if st["message"] or st["fields"] < max(1, self.before["fields"] // 2):
            sim.problems.append(f"mise à jour depuis {FROM}, page des réglages rechargée derrière un cache : {st['fields']} réglages construits "
                                f"(avant : {self.before['fields']}){', message « ' + st['message'] + ' »' if st['message'] else ''}")
        if self.errors:
            sim.problems.append(f"mise à jour depuis {FROM}, page des réglages : {self.errors[:3]}")
        out["erreurs"] = self.errors[:5]
        self.b.close()
        self.pw.stop()
        return out


def xml_text() -> str:
    return subprocess.run(["sudo", "cat", str(XML)], capture_output=True, text=True).stdout


def had(cfg: dict, path: str) -> bool:
    """La configuration a ce chemin (« Engine.WTaste »)."""
    cur = cfg
    for k in path.split("."):
        cur = sim.by_id(cur) or cur   # a list of sections: by identifier, as sim.config_diff
        if not isinstance(cur, dict) or k not in cur:
            return False
        cur = cur[k]
    return True


def own_choice(name):
    return sim.call("GET", "/ModularHomeViews/UserSettings", token=sim.as_user(name)).get("EnabledSections") or []


def snapshot(users) -> dict:
    snap = {"config": sim.call("GET", f"/Plugins/{sim.plugin_id('Reco+')}/Configuration"),
            "hss": [x for x in sim.call("GET", f"/Plugins/{sim.plugin_id('Home Screen')}/Configuration").get("SectionSettings") or []
                    if str(x.get("SectionId") or "").startswith("RecoPlus")],
            "potter": sorted(own_choice("potter")), "rows": {}, "pour_toi": {}}
    for n in NAMES:
        rows = sim.preview_cards(users[n])
        snap["rows"][n] = sorted(rows)
        snap["pour_toi"][n] = [x["Name"] for r in ("PourToi", "PourToiFilms", "PourToiSeries") for x in sim.local_cards(rows.get(r))]
    return snap


def rows_changed(account: str, before: list, after: list) -> bool:
    """A row lost, or added without being declared in ROWS_ADDED."""
    return [x for x in after if x in before or x not in ROWS_ADDED.get((FROM, account), ())] != before


def served(users, label):
    """The routes Jellyfin serves instead of its own answers: no error, and titles."""
    out = {}
    for n in ("cinephile", "anime"):
        uid = users[n]
        try:
            s = sim.call("GET", "/Items/Suggestions", query={"userId": uid, "limit": 10, "type": "Movie,Series"}).get("Items", [])
            r = sim.call("GET", "/Movies/Recommendations", query={"userId": uid, "categoryLimit": 3, "itemLimit": 6}) or []
            p = sim.call("GET", "/RecoPlus/Preview", query={"userId": uid, "lang": "fr"})
            out[n] = f"suggestions {len(s)}, recommandations de films {len(r)} catégories, aperçu {len(p.get('items') or [])} titres"
            if not s or not r or not p.get("items"):
                sim.problems.append(f"{label}, {n} : réponse vide ({out[n]})")
        except sim.HttpError as e:
            sim.problems.append(f"{label}, {n} : {e}")
    return out


# 1.8.0 moved these settings into each section: from 1.8.0 on, the common ones are no longer read, nothing to carry over
SEEN_RULES_UNTIL = (1, 8)


def seen_rules_set(cfg: dict, report: dict):
    """The common saga rule turned off and « watched long ago » turned on by an old version (1.8.0 moves them into each section)."""
    if sim.version_key(FROM)[:2] >= SEEN_RULES_UNTIL:
        return
    if isinstance(cfg.get("Engine"), dict) and "Saga" in cfg["Engine"]:
        cfg["Engine"]["Saga"] = False
        report["réglages changés"]["Engine.Saga"] = False
    for k, (_, v) in SEEN_RULES.items():
        if k in cfg:
            cfg[k] = v
            report["réglages changés"][k] = v


def seen_rules_kept(old_cfg: dict, new_cfg: dict):
    """What the old version set for the already seen is in every section (the home screen, compared after, stays the same)."""
    if sim.version_key(FROM)[:2] >= SEEN_RULES_UNTIL:
        return
    if (old_cfg.get("Engine") or {}).get("Saga") is False:
        still_on = [x.get("Id") for x in new_cfg.get("HomeSections") or [] if x.get("Saga") is not False]
        if still_on:
            sim.problems.append(f"update from {FROM}: saga rule off before, still on in the sections {still_on[:6]}")
    for k, (field, v) in SEEN_RULES.items():
        lost = [x.get("Id") for x in new_cfg.get("HomeSections") or [] if x.get(field) != v] if old_cfg.get(k) == v else []
        if lost:
            sim.problems.append(f"update from {FROM}: {k} = {v} before, {field} not in the sections {lost[:6]}")


def hss_change():
    """The Home Screen Sections table changed by the administrator: one row switched off, another moved."""
    hid = sim.plugin_id("Home Screen")
    h = sim.call("GET", f"/Plugins/{hid}/Configuration")
    for s in h.get("SectionSettings") or []:
        if s.get("SectionId") == "RecoPlusSuite" or s.get("SectionId") == "RecoPlusFilms":
            s["Enabled"] = False
        if s.get("SectionId") == "RecoPlusPourToi":
            s["Order"] = (s.get("Order") or 0) + 7
    sim.call("POST", f"/Plugins/{hid}/Configuration", h)


def hss_kept(old_hss: list, new_hss: list):
    """The Home Screen Sections table changed by the administrator stays as it was: each row, none gone."""
    hss_old = {x["SectionId"]: x for x in old_hss}
    for x in new_hss:
        o = hss_old.get(x["SectionId"])
        if o and sim.config_diff(o, x):
            sim.problems.append(f"mise à jour : tableau HSS, {x['SectionId']} changé {sim.config_diff(o, x)[:4]}")
    if set(hss_old) - {x["SectionId"] for x in new_hss}:
        sim.problems.append(f"mise à jour : rangées sorties du tableau HSS {sorted(set(hss_old) - {x['SectionId'] for x in new_hss})}")


def main() -> int:
    sim.OUT.mkdir(parents=True, exist_ok=True)
    report = {"depuis": FROM}
    sim.setup()
    lib = sim.library()
    users = {u["Name"]: u["Id"] for u in sim.call("GET", "/Users")}
    sim.USERS_IDS.update(users)
    sim.simulate(lib, users)
    pid = sim.plugin_id("Reco+")
    sim.wait("vérifications de Reco+", lambda: sim.call("GET", "/RecoPlus/Status").get("checks"), timeout=300)
    cfg = sim.call("GET", f"/Plugins/{pid}/Configuration")
    report["réglages changés"] = {k: v for k, v in TWEAKS.items() if k in cfg}
    cfg.update(report["réglages changés"])
    # composition of the top of the list: a common setting only before 1.5.0 (then in each ranking section)
    if isinstance(cfg.get("Lists"), dict) and not cfg.get("SectionsVersion"):
        cfg["Lists"].update(TOP_TWEAKS)
        report["réglages changés"]["Lists"] = TOP_TWEAKS
    seen_rules_set(cfg, report)
    sim.call("POST", f"/Plugins/{pid}/Configuration", cfg)
    sim.setup_hss()
    hss_change()
    # an account with its own choice, without one Reco+ row
    # A row never offered to an account that has its own choice is ticked there once (issue #80, since 1.1.3): that
    # first pass happens under the old version (assistant), then the account unticks it; it must stay unticked
    tok = sim.as_user("potter")

    def untick():
        for _ in range(2):   # HSS 3.0: the first save creates the file without putting anything in it
            st = sim.call("GET", "/ModularHomeViews/UserSettings", token=tok)
            st["EnabledSections"] = [x for x in st.get("EnabledSections") or [] if x != "RecoPlusNouveautesFilms"]
            sim.call("POST", "/ModularHomeViews/UserSettings", st, token=tok)
    untick()
    sim.call("POST", "/RecoPlus/HomeSections/Setup", {})
    untick()
    sim.call("POST", "/RecoPlus/HomeSections/Setup", {})
    sim.recompute()
    old = snapshot(users)
    (sim.OUT / "avant.xml").write_text(xml_text(), encoding="utf-8")
    report["avant"] = {"version": sim.call("GET", "/RecoPlus/Status").get("version"), "rangées": old["rows"]}
    # what the test holds against the old version does not count here: only what the update changes
    report["avant"]["remarques sur l'ancienne version"] = list(sim.problems)
    sim.problems.clear()

    tab = SameTab(users) if os.environ.get("SIM_BROWSER") else None

    # update
    swap(NEW, "new")
    if tab:
        report["page des réglages ouverte pendant la mise à jour"] = tab.after_update()
    report["juste après (cache de l'ancienne version)"] = served(users, "juste après la mise à jour")
    new_cfg = sim.call("GET", f"/Plugins/{pid}/Configuration")
    # a setting the old version did not have (new, at its default) does not count
    diff = [d for d in sim.config_diff(old["config"], new_cfg) if had(old["config"], d.split(" : ")[0])]
    lost = [d for d in diff if d.split(" : ")[0].split(".")[0] not in MIGRATED and d.split(" : ")[0] not in MIGRATED_PATHS]
    report["configuration"] = {"changé": diff[:30]}
    if lost:
        sim.problems.append(f"mise à jour depuis {FROM} : réglages changés {lost[:8]}")
    # 1.7.0: separate row without HSS off on a new installation, kept by an update (home screen unchanged): on from a
    # version that did not know the setting (it showed the row), otherwise the value from before
    want = old["config"].get("StandaloneRow", True)
    if new_cfg.get("StandaloneRow") is not want:
        sim.problems.append(f"mise à jour depuis {FROM} : rangée à part sans HSS pas gardée (StandaloneRow = {new_cfg.get('StandaloneRow')}, attendu {want})")
    if "OverrideSuggestions" in old["config"]:
        want = "Jellyfin" if old["config"].get("OverrideSuggestions") is False else "PourToi"
        if new_cfg.get("SuggestionsSection") != want:
            sim.problems.append(f"mise à jour : suggestions coupées avant, SuggestionsSection = {new_cfg.get('SuggestionsSection')} au lieu de {want}")
        if new_cfg.get("MovieRecsSection") != ("ParceQue" if old["config"].get("OverrideMovieRecommendations", True) else "Jellyfin"):
            sim.problems.append(f"mise à jour : MovieRecsSection = {new_cfg.get('MovieRecsSection')}")
    # rows turned into sections: each setting changed before is in its section, with the identifiers from before
    secs = {x.get("Id"): x for x in new_cfg.get("HomeSections") or []}
    report["sections"] = list(secs)
    if old["config"].get("HssSectionTitle") is not None:
        for k, (sid, field) in IN_SECTIONS.items():
            if k in old["config"] and (secs.get(sid) or {}).get(field) != old["config"][k]:
                sim.problems.append(f"mise à jour : {k} = {old['config'][k]!r} avant, section {sid}.{field} = {(secs.get(sid) or {}).get(field)!r}")
        # composition of the top of the list: the same in each ranking section (the home screen stays the same, compared below)
        for sid in ("PourToi", "Suite", "ParceQue1"):
            got = {k: (secs.get(sid) or {}).get("Top" + k) for k in TOP_TWEAKS}
            if got != TOP_TWEAKS:
                sim.problems.append(f"mise à jour : composition du haut de liste {TOP_TWEAKS} avant, section {sid} {got}")
        missing = [i for i in ("PourToi", "Nouveautes", "ParceQue1", "ParceQue2", "ParceQue3", "Suite") if i not in secs]
        if missing:
            sim.problems.append(f"mise à jour : sections d'avant absentes {missing}")
    seen_rules_kept(old["config"], new_cfg)
    # a save (like the page's) no longer writes the old switches
    sim.call("POST", f"/Plugins/{pid}/Configuration", new_cfg)
    xml = xml_text()
    (sim.OUT / "apres.xml").write_text(xml, encoding="utf-8")
    if "<OverrideSuggestions>" in xml or "<OverrideMovieRecommendations>" in xml:
        sim.problems.append("mise à jour : anciens interrupteurs encore écrits dans la configuration après un enregistrement")
    if old_rows := [k for k in ("<ShowPourToi>", "<KindNouveautes>", "<HssSectionTitle>", "<CustomSections", "<SectionOrder", "<ExtendedMixMode>", "<RandomPercent>") if k in xml]:
        sim.problems.append(f"mise à jour : anciens réglages des rangées encore écrits après un enregistrement {old_rows}")
    sim.recompute()
    new = snapshot(users)
    hss_kept(old["hss"], new["hss"])
    # before 1.1.3, Reco+ did not remember what it offered: the first pass (once) happens after the update
    if new["potter"] != old["potter"] and sim.version_key(FROM) >= (1, 1, 3):
        sim.problems.append(f"mise à jour : choix propre du compte changé {sorted(set(old['potter']) ^ set(new['potter']))}")
    report["accueil comparé"] = "strictement" if STRICT else "pour information (moteur changé depuis cette série)"
    for n in NAMES:
        a, b = old["pour_toi"][n][:10], new["pour_toi"][n][:10]
        changed = rows_changed(n, old["rows"][n], new["rows"][n]) or (a and len(set(a) & set(b)) < 0.7 * len(a))
        if changed and STRICT:
            sim.problems.append(f"mise à jour, {n} : accueil changé, rangées {old['rows'][n]} → {new['rows'][n]}, Pour toi {a[:5]} → {b[:5]}")
    report["après"] = {"version": sim.call("GET", "/RecoPlus/Status").get("version"), "rangées": new["rows"],
                       "Pour toi": {n: (old["pour_toi"][n][:5], new["pour_toi"][n][:5]) for n in NAMES}}

    # back to the old version
    if os.environ.get("UPGRADE_BACK"):
        st = swap(OLD, "old")
        report["retour en arrière"] = {"version": st.get("version"), "vérifications": [c["check"] for c in st.get("checks") or [] if not c["ok"]],
                                       **served(users, "retour à l'ancienne version")}
        if st.get("disabled"):
            sim.problems.append(f"retour à {FROM} : parties coupées {st['disabled']}")

    report["problems"] = sim.problems
    (sim.OUT / "report.json").write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding="utf-8")
    md = [f"## Mise à jour depuis Reco+ {FROM}", "", "```json", json.dumps({k: v for k, v in report.items() if k != "problems"}, ensure_ascii=False, indent=1)[:6000], "```",
          ""] + sim.problem_lines(sim.problems)
    return sim.publish("\n".join(md), sim.problems)


if __name__ == "__main__":
    sys.exit(main())
