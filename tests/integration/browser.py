"""Accueil vu dans un vrai navigateur (Chromium sans écran, Playwright) : ce que voit un compte, avec et sans le mode étendu.

Vérifie que les sections de l'accueil s'affichent (ticket #50 : plus aucune section avec le mode étendu), compte les
rangées Reco+ et les cartes hors bibliothèque, relève les erreurs JavaScript, et garde une capture d'écran de chaque état.
Puis fait ce que fait un utilisateur (`journey`) : chaque rangée Reco+ défilée jusqu'à sa dernière carte, chaque carte
Reco+ atteinte au clavier, aucun clic promis sans effet, l'accueil quitté puis retrouvé ; et l'accueil sur un téléphone
(`phone`). Charger et compter ne voyait ni « pause is not a function » en quittant l'accueil (ticket #123), ni une rangée
qu'une souris ne pouvait pas faire défiler.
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


# messages de console des autres plugins (leurs erreurs ne sont pas celles de Reco+)
FOREIGN = ("🎬 Media Bar",)

HOME_READY = ".sections .verticalSection, .homeSectionsContainer .verticalSection"


def context(p, url: str, server_id: str, user_id: str, token: str, locale: str = "fr-FR",
            viewport: dict | None = None, mobile: bool = False, scale: float | None = None):
    """Navigateur et contexte avec la session du compte injectée (jeton jamais écrit sur disque)."""
    creds = {"Servers": [{"Id": server_id, "ManualAddress": url, "LocalAddress": url, "UserId": user_id,
                          "AccessToken": token, "LastConnectionMode": 2, "DateLastAccessed": int(time.time() * 1000)}]}
    b = p.chromium.launch()
    opts = {"viewport": viewport or {"width": 1600, "height": 2400}, "locale": locale, "is_mobile": mobile, "has_touch": mobile}
    if scale:
        opts["device_scale_factor"] = scale
    ctx = b.new_context(**opts)
    ctx.add_init_script("localStorage.setItem('jellyfin_credentials', %s);" % json.dumps(json.dumps(creds)))
    return b, ctx


def watch(page, errors: list, block: tuple = ()) -> tuple[dict, list]:
    """Relève dans `errors` les erreurs JavaScript, les erreurs de console (hors autres plugins connus) et les réponses en
    échec (hors adresses bloquées) ; renvoie les routes suivies et les adresses bloquées."""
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
    return routes, aborted


def open_page(page, url: str, path: str, name: str, password: str, ready: str, timeout: int = 90000) -> bool:
    """Ouvre une page ; si Jellyfin montre le formulaire de connexion (session injectée non reprise), se connecte puis la
    rouvre. Renvoie vrai s'il a fallu se connecter."""
    page.goto(f"{url}/web/#/{path}", wait_until="domcontentloaded")
    # « attached » : la première section trouvée peut être une zone vide cachée ; _stable compte ensuite les visibles
    page.wait_for_selector(ready + ", #txtManualName", state="attached", timeout=timeout)
    if page.query_selector("#txtManualName") is None:
        return False
    if not page.is_visible("#txtManualName") and page.query_selector(".btnManual") is not None:
        page.click(".btnManual")                      # comptes en vignettes : connexion manuelle
    page.fill("#txtManualName", name)
    page.fill("#txtManualPassword", password)
    page.keyboard.press("Enter")
    time.sleep(4)
    page.goto(f"{url}/web/#/{path}", wait_until="domcontentloaded")
    page.wait_for_selector(ready, state="attached", timeout=timeout)
    return True


# rangées Reco+ à l'écran (sections HSS « RecoPlus… » et rangée à part), par sélecteur
RECO_ROWS_JS = """() => [...document.querySelectorAll('.verticalSection')]
  .filter(s => (s.id === 'recoplus-extended-row' || [...s.classList].some(c => c.startsWith('RecoPlus'))) && s.offsetParent !== null && s.querySelector('.card'))
  .map(s => s.id ? '#' + s.id : '.' + [...s.classList].find(c => c.startsWith('RecoPlus')))"""

# cartes Reco+ (hors bibliothèque) : celles de Reco+ s'atteignent au clavier (un lien ou un bouton) ; rien n'y promet un clic
# (curseur en main) sans être un lien ou un bouton. Les cartes de Jellyfin Enhanced sont comptées à part (son code).
CARDS_JS = """() => {
  const focusable = e => e.matches('a[href], button:not([disabled]), [tabindex]:not([tabindex="-1"])');
  const own = [...document.querySelectorAll('.recoplus-own')];
  const dead = [];
  for (const c of own) {
    for (const e of [c, ...c.querySelectorAll('*')]) {
      if (getComputedStyle(e).cursor === 'pointer' && !focusable(e) && !e.closest('a[href], button')) {
        dead.push(((c.querySelector('.cardText') || c).textContent || '').trim().slice(0, 40));
        break;
      }
    }
  }
  return {
    'cartes Reco+': own.length,
    'cartes Reco+ hors clavier': own.filter(c => !focusable(c) && ![...c.querySelectorAll('*')].some(focusable)).length,
    'clics sans effet': dead,
    'cartes de Jellyfin Enhanced': document.querySelectorAll('.recoplus-ext:not(.recoplus-own)').length,
  };
}"""

# défileur d'une rangée : celui de Jellyfin (emby-scroller) ou le repli natif du script
SCROLL_JS = """(sel) => {
  const s = document.querySelector(sel);
  const f = s && (s.querySelector('.emby-scroller, .recoplus-scrollrow') || s.querySelector('.itemsContainer'));
  if (!f) { return null; }
  const cs = getComputedStyle(f);
  return { native: /auto|scroll/.test(cs.overflowX), bar: f.offsetHeight - f.clientHeight > 0, jellyfin: !!f.scroller,
           arrows: !!s.querySelector('.emby-scrollbuttons') };
}"""


def load_all(page, rounds: int = 15) -> int:
    """Home Screen Sections charge les sections par pages, au fil du défilement : descendre jusqu'en bas tant que de
    nouvelles sections arrivent (un seul coup de molette laissait les dernières rangées jamais chargées), puis remonter.
    Renvoie le nombre de sections."""
    count = "() => document.querySelectorAll('.sections .verticalSection, .homeSectionsContainer .verticalSection').length"
    last, same = -1, 0
    for _ in range(rounds):
        n = page.evaluate(count)
        same = same + 1 if n == last else 0
        if same >= 2:
            break
        last = n
        page.evaluate("() => window.scrollTo(0, document.documentElement.scrollHeight)")
        time.sleep(1.5)
    page.evaluate("() => window.scrollTo(0, 0)")
    return last


def _last_visible(page, sel: str) -> bool:
    return page.evaluate("""(sel) => {
      const cards = document.querySelectorAll(sel + ' .card');
      const r = cards.length ? cards[cards.length - 1].getBoundingClientRect() : null;
      return !!r && r.width > 0 && r.left >= -1 && r.right <= window.innerWidth + 1;
    }""", sel)


def _scroll_to_end(page, sel: str) -> dict:
    """Fait défiler une rangée jusqu'à sa dernière carte comme une souris : les flèches de Jellyfin, sinon la molette
    (verticale, la seule de la plupart des souris), sinon la barre de défilement visible (vérifiée par un défilement
    horizontal). « moyen » vide : la dernière carte reste hors d'atteinte."""
    res = {"cartes": page.evaluate("(sel) => document.querySelectorAll(sel + ' .card').length", sel), "défileur": page.evaluate(SCROLL_JS, sel)}
    how = "déjà visible" if _last_visible(page, sel) else ""
    for attempt in range(120):
        if _last_visible(page, sel):
            break
        page.locator(sel).first.scroll_into_view_if_needed()
        nxt = page.query_selector(sel + ' .emby-scrollbuttons button[data-direction="right"]:not([disabled])')
        if nxt is not None and attempt < 80:
            nxt.click()
            how = "flèches"
        else:
            box = page.locator(sel + " .card").first.bounding_box()
            if not box:
                break
            page.mouse.move(box["x"] + box["width"] / 2, box["y"] + box["height"] / 2)
            bar = (res["défileur"] or {}).get("bar")
            # molette verticale d'abord ; la barre visible ensuite (glissée à la souris : imitée par un défilement horizontal)
            page.mouse.wheel(0, 300) if attempt < 100 or not bar else page.mouse.wheel(600, 0)
            how = "molette" if attempt < 100 else "barre de défilement"
        time.sleep(0.4)
    res["moyen"] = how if _last_visible(page, sel) else ""
    return res


def journey(page) -> dict:
    """Parcours d'un utilisateur sur l'accueil déjà ouvert : chaque rangée Reco+ jusqu'au bout, cartes au clavier et sans
    clic sans effet, puis l'accueil quitté (Jellyfin met chaque rangée en pause) et retrouvé (il les reprend). Les erreurs
    vont dans la liste suivie par `watch`."""
    rows = page.evaluate(RECO_ROWS_JS)
    out: dict = {"rangées": {sel: _scroll_to_end(page, sel) for sel in rows}}
    out.update(page.evaluate(CARDS_JS))
    page.evaluate("() => window.scrollTo(0, 0)")
    page.evaluate("() => { location.hash = '#/mypreferencesmenu'; }")
    time.sleep(3)
    page.evaluate("() => { location.hash = '#/home'; }")
    page.wait_for_selector(HOME_READY, state="attached", timeout=60000)
    _stable(page, timeout=30)
    out["retour à l'accueil"] = {"rangées Reco+ avant": len(rows), "après": len(page.evaluate(RECO_ROWS_JS))}
    return out


def walked(page) -> dict:
    """`journey`, son échec rapporté au lieu d'interrompre le reste de la visite."""
    try:
        return journey(page)
    except Exception as e:
        return {"échec": f"{type(e).__name__}: {e}"[:300]}


def phone(url: str, server_id: str, user_id: str, token: str, name: str, password: str, shot, errors: list) -> dict:
    """Accueil sur un téléphone (390 × 844, tactile) : pas de défilement horizontal de la page, chaque rangée Reco+
    défilable au doigt (défilement natif), erreurs relevées."""
    from playwright.sync_api import sync_playwright

    with sync_playwright() as p:
        b, ctx = context(p, url, server_id, user_id, token, viewport={"width": 390, "height": 844}, mobile=True, scale=2)
        page = ctx.new_page()
        watch(page, errors)
        open_page(page, url, "home", name, password, HOME_READY)
        load_all(page)
        res = _stable(page)
        rows = page.evaluate(RECO_ROWS_JS)
        res["page plus large que l'écran"] = page.evaluate("() => document.documentElement.scrollWidth > window.innerWidth + 1")
        res["rangées sans défilement au doigt"] = [sel for sel in rows if not (page.evaluate(SCROLL_JS, sel) or {}).get("native")
                                                   and page.evaluate("(sel) => { const c = document.querySelector(sel + ' .itemsContainer'); return !!c && c.scrollWidth > c.clientWidth + 1; }", sel)]
        page.screenshot(path=str(shot), full_page=True, type="jpeg", quality=60)
        b.close()
    return res


def own_request(url: str, server_id: str, user_id: str, token: str, name: str, password: str, shot, errors: list) -> dict:
    """Accueil sans Home Screen Sections : la rangée à part de titres hors bibliothèque (cartes Reco+) ; le bouton
    « Demander » d'une carte envoie la demande (RecoPlus/Request) et la carte le dit ; puis le parcours d'un utilisateur."""
    from playwright.sync_api import sync_playwright

    res: dict = {}
    with sync_playwright() as p:
        b, ctx = context(p, url, server_id, user_id, token, locale="en-US")
        page = ctx.new_page()
        routes, _ = watch(page, errors)
        open_page(page, url, "home", name, password, ".recoplus-own button")
        res["cartes Reco+"] = page.evaluate("() => document.querySelectorAll('.recoplus-own').length")
        btn = page.query_selector(".recoplus-own button")
        with page.expect_response(lambda r: "/RecoPlus/Request" in r.url, timeout=60000) as resp:
            btn.click()
        res["demande"] = resp.value.status
        time.sleep(2)
        res["bouton après"] = btn.text_content()
        time.sleep(4)                                    # défileur de Jellyfin activé (ou repli du script)
        page.screenshot(path=str(shot), full_page=True, type="jpeg", quality=60)
        res["parcours"] = walked(page)
        time.sleep(12)                                   # titres montrés : envoyés par lots
        res["routes"] = routes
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


def home(url: str, server_id: str, user_id: str, token: str, name: str, password: str, shot, errors: list, block: tuple = (),
         walk: bool = True) -> dict:
    """Ouvre l'accueil du compte et renvoie ce qui s'y affiche, puis (`walk`) le parcours d'un utilisateur ; `block` :
    adresses des scripts d'autres plugins à ne pas charger (pour attribuer un défaut à l'un d'eux)."""
    from playwright.sync_api import sync_playwright

    with sync_playwright() as p:
        b, ctx = context(p, url, server_id, user_id, token)
        page = ctx.new_page()
        routes, aborted = watch(page, errors, block)
        try:
            login = open_page(page, url, "home", name, password, HOME_READY, timeout=60000)
        except Exception:
            login = None   # rien d'affiché à temps : la suite constate ce que montre la page
        load_all(page)
        res = _stable(page)
        page.mouse.wheel(0, 1500)
        time.sleep(12)                                   # titres montrés : envoyés par lots
        res["routes"] = routes
        res["bloqués"] = aborted
        res["login_form"] = login
        res["script"] = page.evaluate("() => !!window.__recoPlusClient")
        page.screenshot(path=str(shot), full_page=True)
        if walk and res.get("sections"):
            res["parcours"] = walked(page)
        b.close()
    return res


def _background(page, sel: str) -> str:
    return page.eval_on_selector(sel, "e => getComputedStyle(e).backgroundColor")


def sticky_focus(page, clicked: str, other: str) -> str | None:
    """A button clicked with the mouse looks like its neighbour again once the pointer leaves it (as in Jellyfin's own
    dashboard); reached with the keyboard, it keeps the theme's focus colour. `other`: a raised button of the same tab,
    placed just before `clicked`. Returns the problem, or None."""
    page.click(clicked)
    page.mouse.move(0, 0)
    time.sleep(0.5)
    if _background(page, clicked) != _background(page, other):
        return f"button {clicked} stays coloured after a mouse click ({_background(page, clicked)}, not {_background(page, other)})"
    page.keyboard.press("Shift+Tab")
    page.keyboard.press("Tab")
    time.sleep(0.5)
    if _background(page, clicked) == _background(page, other):
        return f"button {clicked}: no focus colour when reached with the keyboard"
    return None


AXE_JS = """async () => (await axe.run('#RecoPlusConfigPage', {runOnly: {type: 'tag', values: ['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa']}}))
    .violations.map(x => ({id: x.id, impact: x.impact, n: x.nodes.length,
        exemples: x.nodes.slice(0, 4).map(n => [String(n.target), ((n.any || [])[0] || {}).data || null])}))"""


def axe_tabs(page, tabs: list) -> dict:
    """Accessibility (axe-core) of the Reco+ settings page alone, tab by tab: WCAG A and AA rules. Each violation: the
    number of nodes per tab and a few examples; "axe" when the library could not be loaded."""
    a11y: dict = {}
    try:
        page.add_script_tag(url="https://cdnjs.cloudflare.com/ajax/libs/axe-core/4.10.2/axe.min.js")
    except Exception as e:
        a11y["axe"] = f"non chargé : {e}"
    for tab in tabs:
        page.click(f'.rp-tab[data-tab="{tab}"]')
        time.sleep(1)
        if "axe" in a11y:
            continue
        for x in page.evaluate(AXE_JS):
            k = f"{x['id']} ({x['impact']})"
            a11y.setdefault(k, {})[tab] = x["n"]
            a11y[k].setdefault("exemples", []).extend(x.get("exemples") or [])
            a11y[k]["exemples"] = a11y[k]["exemples"][:8]
    return a11y
