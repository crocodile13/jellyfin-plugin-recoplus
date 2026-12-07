"""Accueil vu dans un vrai navigateur (Chromium sans écran, Playwright) : ce que voit un compte, avec et sans le mode étendu.

Vérifie que les sections de l'accueil s'affichent (ticket #50 : plus aucune section avec le mode étendu), compte les
rangées Reco+ et les cartes hors bibliothèque, relève les erreurs JavaScript, et garde une capture d'écran de chaque état.
Le compte se connecte avec un jeton obtenu par l'API (jamais écrit sur disque ; masqué dans le journal de la CI).
"""
from __future__ import annotations

import json
import time

SECTIONS_JS = """() => {
  const secs = [...document.querySelectorAll('.sections .verticalSection, .homeSectionsContainer .verticalSection')]
    .filter(s => s.offsetParent !== null && s.querySelector('.card'));
  return {
    sections: secs.length,
    reco: secs.filter(s => [...s.classList].some(c => c.startsWith('RecoPlus'))).length,
    ext: document.querySelectorAll('.recoplus-ext').length,
    own: document.querySelectorAll('.recoplus-own').length,
    je: !!(window.JellyfinEnhanced && window.JellyfinEnhanced.jellyseerrUI),
    je_tag: !!document.querySelector('script[src*="JellyfinEnhanced/script"]'),
    je_obj: !!window.JellyfinEnhanced,
    titles: secs.map(s => (s.querySelector('.sectionTitle') || {}).textContent || '').map(t => t.trim()).slice(0, 30),
    rows: secs.map(s => ({cls: [...s.classList].find(c => c.startsWith('RecoPlus')) || '', title: ((s.querySelector('.sectionTitle') || {}).textContent || '').trim(),
                          cards: s.querySelectorAll('.card').length, ext: s.querySelectorAll('.recoplus-ext').length})).filter(r => r.cls),
    xss: !!window.__rpxss,
  };
}"""


ROUTES = ("/Items/Suggestions", "/Movies/Recommendations", "/Similar", "/RecoPlus/Impressions", "/RecoPlus/Extended", "/RecoPlus/Request")


def _route(routes: dict, r) -> None:
    """Compte les réponses des routes suivies (« chemin → [codes] »)."""
    path = r.url.split("?")[0]
    for k in ROUTES:
        if k in path and (k != "/Items/Suggestions" or "/Users/" not in path):
            routes.setdefault(k, []).append(r.status)
    if "/Users/" in path and path.endswith("/Suggestions"):
        routes.setdefault("/Users/{id}/Suggestions", []).append(r.status)


def own_request(url: str, server_id: str, user_id: str, token: str, name: str, password: str, shot, errors: list) -> dict:
    """Accueil sans Home Screen Sections : la rangée Reco+ de titres hors bibliothèque (cartes Reco+) ; le bouton
    « Demander » d'une carte envoie la demande (RecoPlus/Request) et la carte le dit."""
    from playwright.sync_api import sync_playwright

    creds = {"Servers": [{"Id": server_id, "ManualAddress": url, "LocalAddress": url, "UserId": user_id,
                          "AccessToken": token, "LastConnectionMode": 2, "DateLastAccessed": int(time.time() * 1000)}]}
    res: dict = {}
    with sync_playwright() as p:
        b = p.chromium.launch()
        ctx = b.new_context(viewport={"width": 1600, "height": 2400}, locale="en-US")
        ctx.add_init_script("localStorage.setItem('jellyfin_credentials', %s);" % json.dumps(json.dumps(creds)))
        page = ctx.new_page()
        page.on("pageerror", lambda e: errors.append(f"erreur JavaScript : {e}"))
        routes: dict = {}
        page.on("response", lambda r: _route(routes, r))
        page.goto(f"{url}/web/#/home", wait_until="domcontentloaded")
        page.wait_for_selector(".recoplus-own, #txtManualName", state="attached", timeout=90000)
        if page.query_selector("#txtManualName") is not None:   # jeton injecté non repris : connexion
            if not page.is_visible("#txtManualName") and page.query_selector(".btnManual") is not None:
                page.click(".btnManual")
            page.fill("#txtManualName", name)
            page.fill("#txtManualPassword", password)
            page.keyboard.press("Enter")
        page.wait_for_selector(".recoplus-own button", timeout=90000)
        res["cartes Reco+"] = page.evaluate("() => document.querySelectorAll('.recoplus-own').length")
        btn = page.query_selector(".recoplus-own button")
        with page.expect_response(lambda r: "/RecoPlus/Request" in r.url, timeout=60000) as resp:
            btn.click()
        res["demande"] = resp.value.status
        time.sleep(2)
        res["bouton après"] = btn.text_content()
        page.mouse.wheel(0, 1500)
        time.sleep(12)
        res["routes"] = routes
        page.screenshot(path=str(shot), full_page=True, type="jpeg", quality=60)
        b.close()
    return res


def _stable(page, timeout=45):
    """Attend que le nombre de sections et de cartes hors bibliothèque ne bouge plus (accueil fini de se composer), ni celui
    des cartes Reco+ encore en attente de leur remplacement par Jellyfin Enhanced (affichées tout de suite depuis 1.7.0)."""
    last, same, end = None, 0, time.time() + timeout
    while time.time() < end:
        cur = page.evaluate(SECTIONS_JS)
        key = (cur["sections"], cur["reco"], cur["ext"], cur["own"])
        same = same + 1 if key == last else 0
        last = key
        if same >= 4 and cur["sections"] > 0:
            return cur
        time.sleep(1.5)
    return page.evaluate(SECTIONS_JS)


# messages de console des autres plugins (leurs erreurs ne sont pas celles de Reco+)
FOREIGN = ("🎬 Media Bar",)


def home(url: str, server_id: str, user_id: str, token: str, name: str, password: str, shot, errors: list, block: tuple = ()) -> dict:
    """Ouvre l'accueil du compte et renvoie ce qui s'y affiche ; `block` : adresses des scripts d'autres plugins à ne pas
    charger (pour attribuer un défaut à l'un d'eux)."""
    from playwright.sync_api import sync_playwright

    creds = {"Servers": [{"Id": server_id, "ManualAddress": url, "LocalAddress": url, "UserId": user_id,
                          "AccessToken": token, "LastConnectionMode": 2, "DateLastAccessed": int(time.time() * 1000)}]}
    with sync_playwright() as p:
        b = p.chromium.launch()
        ctx = b.new_context(viewport={"width": 1600, "height": 2400}, locale="fr-FR")
        ctx.add_init_script("localStorage.setItem('jellyfin_credentials', %s);" % json.dumps(json.dumps(creds)))
        page = ctx.new_page()
        page.on("pageerror", lambda e: errors.append(f"erreur JavaScript : {e}"))
        page.on("console", lambda m: errors.append(f"console : {m.text}"[:400]) if m.type == "error" and "Failed to load resource" not in m.text and not m.text.startswith(FOREIGN) else None)
        page.on("response", lambda r: errors.append(f"HTTP {r.status} : {r.url.split('?')[0]}") if r.status >= 400 and not any(x in r.url for x in block) else None)
        # toute adresse qui contient le nom, sans tenir compte de la casse (un motif « **/*x* » ne voit que le dernier segment)
        aborted: list = []
        if block:
            def _blocked(url: str) -> bool:
                return any(x.lower() in url.lower() for x in block)

            def _abort(route):
                aborted.append(route.request.url.split("?")[0])
                route.abort()
            page.route(_blocked, _abort)
        # routes que Reco+ remplace, appelées par l'accueil (bandeaux comme Media Bar Enhanced), et titres montrés envoyés
        routes: dict = {}
        page.on("response", lambda r: _route(routes, r))
        page.goto(f"{url}/web/#/home", wait_until="domcontentloaded")
        try:
            page.wait_for_selector(".sections .verticalSection, .homeSectionsContainer .verticalSection, #txtManualName", timeout=60000)
        except Exception:
            pass   # rien d'affiché à temps : la suite constate ce que montre la page
        login = False
        if page.query_selector("#txtManualName") is not None:   # jeton injecté non repris : le formulaire de connexion
            login = True
            if not page.is_visible("#txtManualName") and page.query_selector(".btnManual") is not None:
                page.click(".btnManual")                      # comptes en vignettes : connexion manuelle
            page.fill("#txtManualName", name)
            page.fill("#txtManualPassword", password)
            page.keyboard.press("Enter")
            page.wait_for_url("**/home**", timeout=60000)
            try:
                page.wait_for_selector(".sections .verticalSection, .homeSectionsContainer .verticalSection", timeout=60000)
            except Exception:
                pass   # accueil vide à temps : la suite constate ce que montre la page
        res = _stable(page)
        page.mouse.wheel(0, 1500)
        time.sleep(12)                                   # titres montrés : envoyés par lots
        res["routes"] = routes
        res["bloqués"] = aborted
        res["login_form"] = login
        res["script"] = page.evaluate("() => !!window.__recoPlusClient")
        page.screenshot(path=str(shot), full_page=True)
        # quitter l'accueil puis y revenir : Jellyfin met en pause chaque rangée (homeSections.pause), puis la reprend ;
        # une erreur du script tombe dans `errors`, jugée comme les autres
        page.evaluate("() => { location.hash = '#/mypreferencesmenu'; }")
        time.sleep(3)
        page.evaluate("() => { location.hash = '#/home'; }")
        time.sleep(3)
        b.close()
    return res
