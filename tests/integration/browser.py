"""Home screen seen in a real browser (headless Chromium, Playwright): what an account sees, with and without the extended mode.

Checks that the home sections show (issue #50: no section at all with the extended mode), counts the Reco+ rows and
the cards outside the library, notes JavaScript errors, and keeps a screenshot of each state. Then does what a user
does (`journey`): each Reco+ row scrolled to its last card, each Reco+ card reached by keyboard, no click promised
without effect, the home screen left then found again; and the home screen on a phone (`phone`). Loading and counting
saw neither « pause is not a function » when leaving the home screen (issue #123) nor a row a mouse could not scroll.
The account signs in with a token obtained through the API (never written to disk; masked in the CI log).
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
    """Counts the answers of the followed routes (« path → [codes] »)."""
    path = r.url.split("?")[0]
    for k in ROUTES:
        if k in path and (k != "/Items/Suggestions" or "/Users/" not in path):
            routes.setdefault(k, []).append(r.status)
    if "/Users/" in path and path.endswith("/Suggestions"):
        routes.setdefault("/Users/{id}/Suggestions", []).append(r.status)


# console messages of the other plugins (their errors are not Reco+'s)
FOREIGN = ("🎬 Media Bar",)

HOME_READY = ".sections .verticalSection, .homeSectionsContainer .verticalSection"


def context(p, url: str, server_id: str, user_id: str, token: str, locale: str = "fr-FR",
            viewport: dict | None = None, mobile: bool = False, scale: float | None = None):
    """Browser and context with the account's session injected (token never written to disk)."""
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
    """Notes in `errors` the JavaScript errors, the console errors (other known plugins excluded) and the failed answers
    (blocked addresses excluded); returns the followed routes and the blocked addresses."""
    page.on("pageerror", lambda e: errors.append(f"erreur JavaScript : {e}"))
    page.on("console", lambda m: errors.append(f"console : {m.text}"[:400]) if m.type == "error" and "Failed to load resource" not in m.text and not m.text.startswith(FOREIGN) else None)
    page.on("response", lambda r: errors.append(f"HTTP {r.status} : {r.url.split('?')[0]}") if r.status >= 400 and not any(x in r.url for x in block) else None)
    # any address containing the name, ignoring case (a « **/*x* » pattern only sees the last segment)
    aborted: list = []
    if block:
        def _blocked(url: str) -> bool:
            return any(x.lower() in url.lower() for x in block)

        def _abort(route):
            aborted.append(route.request.url.split("?")[0])
            route.abort()
        page.route(_blocked, _abort)
    # routes Reco+ replaces, called by the home screen (banners like Media Bar Enhanced), and titles shown sent
    routes: dict = {}
    page.on("response", lambda r: _route(routes, r))
    return routes, aborted


def open_page(page, url: str, path: str, name: str, password: str, ready: str, timeout: int = 90000) -> bool:
    """Opens a page; if Jellyfin shows the sign-in form (injected session not taken), signs in then opens it again.
    Returns true if signing in was needed."""
    page.goto(f"{url}/web/#/{path}", wait_until="domcontentloaded")
    # « attached »: the first section found can be a hidden empty area; _stable then counts the visible ones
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


# Reco+ rows on screen (HSS « RecoPlus… » sections and the separate row), by selector
RECO_ROWS_JS = """() => [...document.querySelectorAll('.verticalSection')]
  .filter(s => (s.id === 'recoplus-extended-row' || [...s.classList].some(c => c.startsWith('RecoPlus'))) && s.offsetParent !== null && s.querySelector('.card'))
  .map(s => s.id ? '#' + s.id : '.' + [...s.classList].find(c => c.startsWith('RecoPlus')))"""

# Reco+ cards (outside the library): Reco+'s are reached by keyboard (a link or a button); nothing promises a click there
# (hand cursor) without being a link or a button. Jellyfin Enhanced's cards are counted apart (its code).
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

# a row's scroller: Jellyfin's (emby-scroller) or the script's native fallback
SCROLL_JS = """(sel) => {
  const s = document.querySelector(sel);
  const f = s && (s.querySelector('.emby-scroller, .recoplus-scrollrow') || s.querySelector('.itemsContainer'));
  if (!f) { return null; }
  const cs = getComputedStyle(f);
  return { native: /auto|scroll/.test(cs.overflowX), bar: f.offsetHeight - f.clientHeight > 0, jellyfin: !!f.scroller,
           arrows: !!s.querySelector('.emby-scrollbuttons') };
}"""


def load_all(page, rounds: int = 15) -> int:
    """Home Screen Sections loads the sections by pages, as one scrolls: go down to the bottom while new sections arrive
    (a single wheel turn left the last rows never loaded), then back up.
    Returns the number of sections."""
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
    """Scrolls a row to its last card like a mouse: Jellyfin's arrows, otherwise the wheel (vertical, the only one of
    most mice), otherwise the visible scroll bar (checked by a horizontal scroll). An empty « moyen »: the last card
    stays out of reach."""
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
            # vertical wheel first; the visible bar next (dragged with the mouse: imitated by a horizontal scroll)
            page.mouse.wheel(0, 300) if attempt < 100 or not bar else page.mouse.wheel(600, 0)
            how = "molette" if attempt < 100 else "barre de défilement"
        time.sleep(0.4)
    res["moyen"] = how if _last_visible(page, sel) else ""
    return res


# what a journey may find wrong on the cards (its key), as the report says it
CARD_FLAWS = {"clics sans effet": "élément(s) qui promettent un clic sans être un lien ni un bouton", "boutons hors de leur carte": "bouton « Demander »"}

REQUEST_BUTTON_JS = """(card) => {
  const b = card.querySelector('.jellyseerr-request-button');
  if (!b) { return 'bouton jamais apparu au survol'; }
  if (!b.querySelector('.jellyseerr-season-summary')) {
    b.insertAdjacentHTML('beforeend', '<div class="jellyseerr-season-summary">19/23 comptabilisées</div>');
  }
  const f = card.querySelector('.cardScalable').getBoundingClientRect(), r = b.getBoundingClientRect();
  return r.left < f.left - 1 || r.right > f.right + 1 || r.bottom > f.bottom + 1 || b.scrollWidth > b.clientWidth + 1
    ? `bouton de ${Math.round(r.width)} px dans une carte de ${Math.round(f.width)} px` : '';
}"""


def _request_button(page) -> list:
    """Jellyfin Enhanced's Request button, which appears on hover, stays inside its card in a Reco+ row, even with its
    longest text (a series whose seasons are partly requested: the count is added if the title has none)."""
    card = page.locator(".recoplus-ext.jellyseerr-card:visible").first
    if card.count() == 0:
        return []
    card.scroll_into_view_if_needed()
    time.sleep(1)
    box = card.bounding_box()
    page.mouse.move(box["x"] + box["width"] / 2, box["y"] + box["height"] / 3)
    time.sleep(1)
    flaw = card.evaluate(REQUEST_BUTTON_JS)
    return [flaw] if flaw else []


def journey(page) -> dict:
    """A user's journey on the home screen already open: each Reco+ row to the end, cards by keyboard and no click
    without effect, then the home screen left (Jellyfin pauses each row) and found again (it resumes them). The errors
    go into the list followed by `watch`."""
    rows = page.evaluate(RECO_ROWS_JS)
    out: dict = {"boutons hors de leur carte": _request_button(page), "rangées": {sel: _scroll_to_end(page, sel) for sel in rows}}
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
    """`journey`, its failure reported instead of interrupting the rest of the visit."""
    try:
        return journey(page)
    except Exception as e:
        return {"échec": f"{type(e).__name__}: {e}"[:300]}


def phone(url: str, server_id: str, user_id: str, token: str, name: str, password: str, shot, errors: list) -> dict:
    """Home screen on a phone (390 × 844, touch): no horizontal scrolling of the page, each Reco+ row scrollable by
    finger (native scrolling), errors noted."""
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
    """Home screen without Home Screen Sections: the separate row of titles outside the library (Reco+ cards); a card's
    « Request » button sends the request (RecoPlus/Request) and the card says so; then a user's journey."""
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
        time.sleep(4)                                    # Jellyfin's scroller enabled (or the script's fallback)
        page.screenshot(path=str(shot), full_page=True, type="jpeg", quality=60)
        res["parcours"] = walked(page)
        time.sleep(12)                                   # titles shown: sent in batches
        res["routes"] = routes
        b.close()
    return res


def _stable(page, timeout=45):
    """Waits until the number of sections and of cards outside the library no longer moves (home screen done composing),
    nor that of the Reco+ cards still waiting to be replaced by Jellyfin Enhanced's (shown at once since 1.7.0)."""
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
    """Opens the account's home screen and returns what it shows, then (`walk`) a user's journey; `block`: addresses of
    other plugins' scripts not to load (to attribute a defect to one of them)."""
    from playwright.sync_api import sync_playwright

    with sync_playwright() as p:
        b, ctx = context(p, url, server_id, user_id, token)
        page = ctx.new_page()
        routes, aborted = watch(page, errors, block)
        try:
            login = open_page(page, url, "home", name, password, HOME_READY, timeout=60000)
        except Exception:
            login = None   # nothing shown in time: what follows notes what the page shows
        load_all(page)
        res = _stable(page)
        page.mouse.wheel(0, 1500)
        time.sleep(12)                                   # titles shown: sent in batches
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


def like_the_dashboard(page) -> list:
    """The settings page's tabs and help bubbles behave as Jellyfin's dashboard components (MUI), measured side by side on
    the dashboard (sim run of December 2026): an arrow moves to the next tab, Escape closes a bubble shown by hovering
    (WCAG 1.4.13). Returns the problems; leaves the page on the State tab."""
    out = []
    page.focus('.rp-tab[data-tab="etat"]')
    page.keyboard.press("ArrowRight")
    if page.evaluate("() => document.activeElement.getAttribute('data-tab')") in (None, "etat"):
        out.append("tabs: the right arrow does not move to the next tab (the dashboard's tabs do)")
    page.click('.rp-tab[data-tab="general"]')
    tip = "#RecoPlusConfigPage .rp-pane.on .rp-tip"
    page.hover(tip)
    time.sleep(0.3)

    def shown() -> bool:
        return page.eval_on_selector(tip, "e => getComputedStyle(e.querySelector('.rp-bubble')).display !== 'none'")
    if not shown():
        out.append("help bubble: not shown when hovered")
    page.keyboard.press("Escape")
    time.sleep(0.3)
    if shown():
        out.append("help bubble: Escape does not close it (the dashboard's bubbles close)")
    page.mouse.move(0, 0)
    page.click('.rp-tab[data-tab="etat"]')
    return out


AXE_JS = """async () => (await axe.run('#RecoPlusConfigPage', {runOnly: {type: 'tag', values: ['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa']}}))
    .violations.map(x => ({id: x.id, impact: x.impact, n: x.nodes.length,
        exemples: x.nodes.slice(0, 4).map(n => [String(n.target), ((n.any || [])[0] || {}).data || null])}))"""


def axe_tabs(page, tabs: list) -> dict:
    """Accessibility (axe-core) of the Reco+ settings page alone, tab by tab: WCAG A and AA rules. Each violation: the
    number of nodes per tab and a few examples; "axe" when the library could not be loaded."""
    a11y: dict = {}
    for left in (2, 1, 0):   # fetched from outside: tried again before saying it could not be checked
        try:
            page.add_script_tag(url="https://cdnjs.cloudflare.com/ajax/libs/axe-core/4.10.2/axe.min.js")
            break
        except Exception as e:
            if not left:
                a11y["axe"] = f"non chargé : {e}"
            time.sleep(3)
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


def accessibility(page, tabs: list, problems: list):
    """`axe_tabs`, judged: a serious or critical violation is a problem, and so is a check that could not be made."""
    a11y = axe_tabs(page, tabs)
    if "axe" in a11y:
        problems.append(f"page de configuration : accessibilité non vérifiée, axe {a11y['axe']}"[:300])
    grave = {k: {t: n for t, n in v.items() if t != "exemples"} for k, v in a11y.items() if "(serious)" in k or "(critical)" in k}
    if grave:
        problems.append(f"page de configuration : accessibilité, violations WCAG A / AA sérieuses ou critiques {grave} (exemples dans le rapport)")
    return a11y or "aucune violation WCAG A / AA"
