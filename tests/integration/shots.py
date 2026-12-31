"""Screenshots for the README and the wiki: an account's home screen and each tab of the settings page, in English and
in French, on the integration test's server (a library of real titles, simulated accounts, a real Seerr).

The accounts and their histories are simulated (generic names), the server is throwaway: nothing real or private
appears, the posters stay sharp. The sessions open with an injected token
(never written to disk).
"""
from __future__ import annotations

import base64
import time
from pathlib import Path

import browser
import gallery


def _context(p, url, server_id, user_id, token, locale):
    return browser.context(p, url, server_id, user_id, token, locale, viewport={"width": 1440, "height": 900}, scale=1)


def _open(page, url, path, name, password, ready, out, tag):
    """Opens a page (signing in if needed, `browser.open_page`); on failure, a screenshot of what blocks."""
    try:
        browser.open_page(page, url, path, name, password, ready)
    except Exception:
        page.screenshot(path=str(out / f"echec-{tag}.jpg"), quality=70)   # to see what blocks
        raise


def _menu_colours(page, lang: str, log) -> None:
    """The level menu has the colours of the page's other menus (Jellyfin's theme), open list included."""
    colors = page.evaluate("""() => {
      const c = (s) => { const e = document.querySelector(s); if (!e) return null; const st = getComputedStyle(e); return [st.color, st.backgroundColor]; };
      return { level: c('#rpLevel'), levelOption: c('#rpLevel option'), other: c('#rpCalMethod'), otherOption: c('#rpCalMethod option') };
    }""")
    log(f"couleurs des menus ({lang}) : {colors}")
    # variables of Jellyfin's theme read by the page (accent, bubbles' background): empty = Reco+'s fallback
    theme = page.evaluate("""() => { const r = getComputedStyle(document.documentElement);
      return ['--jf-palette-primary-main', '--jf-palette-background-paper', '--jf-palette-text-primary'].map((v) => v + '=' + (r.getPropertyValue(v).trim() || '∅')); }""")
    log(f"variables du thème ({lang}) : {theme}")
    if colors["levelOption"] != colors["otherOption"] or colors["level"] != colors["other"]:
        raise RuntimeError(f"menu du niveau pas aux couleurs des autres menus : {colors}")


def _no_bubble(page, name: str) -> None:
    """No help bubble open on a screenshot: the pointer left where the last click put it (the toggle of a section
    card) lands, once the page is scrolled back to the top, on another setting's « ? » and its bubble covered the
    setting below it (screenshots of 1.8.0 and 1.8.1); the pointer goes to a corner and the focus is dropped."""
    page.mouse.move(0, 0)
    page.evaluate("() => document.activeElement && document.activeElement.blur && document.activeElement.blur()")
    time.sleep(0.3)
    if page.evaluate("() => document.querySelectorAll('#RecoPlusConfigPage .rp-tip:hover, #RecoPlusConfigPage .rp-tip:focus-within').length"):
        raise RuntimeError(f"{name}: a help bubble stays open over the page")


# visible cards whose image, on the view's screenshot (base64 PNG), is flat: brightness standard deviation under 4
# (a poster is well over 20; a card background without an image is 0). Returns their titles.
FLAT_CARDS = """async (png) => {
  const img = new Image(); img.src = 'data:image/png;base64,' + png; await img.decode();
  const c = document.createElement('canvas'); c.width = img.width; c.height = img.height;
  const g = c.getContext('2d'); g.drawImage(img, 0, 0);
  const k = img.width / window.innerWidth, out = [];
  let seen = 0;
  for (const card of document.querySelectorAll('.verticalSection .card')) {
    const box = card.querySelector('.cardImageContainer, .cardImage, img');
    if (!box) { continue; }
    const r = box.getBoundingClientRect();
    if (r.width < 40 || r.height < 40 || r.top < 0 || r.bottom > window.innerHeight || r.left < 0 || r.right > window.innerWidth) { continue; }
    // the middle of the image: a corner badge (episodes left) on a grey card is not a poster (1.8.0's sim screenshot)
    const d = g.getImageData(Math.round((r.left + r.width * 0.2) * k), Math.round((r.top + r.height * 0.2) * k), Math.round(r.width * 0.6 * k), Math.round(r.height * 0.6 * k)).data;
    let n = 0, s = 0, s2 = 0;
    for (let i = 0; i < d.length; i += 16) { const y = (d[i] + d[i + 1] + d[i + 2]) / 3; n++; s += y; s2 += y * y; }
    const sd = Math.sqrt(Math.max(0, s2 / n - (s / n) * (s / n)));
    seen++;
    if (sd < 4) { out.push((card.querySelector('.cardText') || card).textContent.trim().slice(0, 40)); }
  }
  // no card checked proves nothing: said as a failure
  return seen ? out : ['(no card in the window)'];
}"""


# boxes of the settings page left unpainted in a screenshot: along both inner edges (the box's padding, never any content), a
# pixel of the page's background colour means that the box was not drawn there (1.9.1: two thirds of a tab missing)
UNPAINTED_BOXES = """async ({ png, frame }) => {
  const img = new Image(); img.src = 'data:image/png;base64,' + png; await img.decode();
  const c = document.createElement('canvas'); c.width = img.width; c.height = img.height;
  const g = c.getContext('2d'); g.drawImage(img, 0, 0);
  const k = img.width / frame.width, at = (x, y) => g.getImageData(Math.round(x * k), Math.round(y * k), 1, 1).data;
  const back = at(2, frame.height - 3), out = [];
  let seen = 0;
  for (const box of document.querySelectorAll('#RecoPlusConfigPage .rp-box')) {
    const r = box.getBoundingClientRect(), left = r.left + window.scrollX - frame.x, top = r.top + window.scrollY - frame.y;
    if (r.width < 40 || r.height < 40) { continue; }
    seen++;
    let bare = 0;
    for (let y = top + 12; y < top + r.height - 12; y += 10) {
      for (const x of [left + 4, left + r.width - 5]) {
        const d = at(x, y);
        if ([0, 1, 2].every((i) => Math.abs(d[i] - back[i]) <= 2)) { bare++; }
      }
    }
    if (bare) { out.push((box.textContent || '').trim().replace(/\\s+/g, ' ').slice(0, 40) + ' (' + bare + ')'); }
  }
  // no box checked proves nothing: said as a failure
  return seen ? out : ['(no box in the tab)'];
}"""


def sections(page, path: Path) -> list:
    """The settings page as it is, whole, for the report; returns what sticks out of its frame there (gallery.py)."""
    page.screenshot(path=str(path), full_page=True, type="jpeg", quality=60)
    return [f"page : hors de son cadre, {what}" for what in page.evaluate(gallery.LAYOUT_JS)["overflow"]]


def _config_shot(page, path: Path, log) -> None:
    """The open tab of the settings page, in full, cropped at the Reco+ page's position (Jellyfin's fixed bar stays above,
    out of the frame). The page is scrolled to the bottom first, so that every part is drawn (sim-shots-170, then 1.9.1:
    nothing painted below the first screen), and what was painted is checked on the pixels; the old screenshot stays in
    place rather than a page with holes."""
    for attempt in range(4):
        height = page.evaluate("document.documentElement.scrollHeight")
        for y in range(0, height + 900, 800):
            page.evaluate(f"window.scrollTo(0, {y})")
            time.sleep(0.3)
        page.evaluate("() => Promise.all([...document.querySelectorAll('#rpPreviewCards img')].map((i) => i.complete ? null : new Promise((r) => { i.onload = i.onerror = r; setTimeout(r, 10000); })))")
        time.sleep(1)
        page.evaluate("window.scrollTo(0, 0)")
        _no_bubble(page, path.name)
        frame = page.evaluate("""() => {
          const e = document.querySelector('#RecoPlusConfigPage .content-primary') || document.querySelector('#RecoPlusConfigPage');
          const r = e.getBoundingClientRect();
          return {x: r.left + window.scrollX, y: r.top + window.scrollY, width: r.width, height: r.height};
        }""")
        png = page.screenshot(full_page=True, clip=frame)
        bare = page.evaluate(UNPAINTED_BOXES, {"png": base64.b64encode(png).decode(), "frame": frame})
        if not bare:
            path.write_bytes(png)
            return
        log(f"{path.name} : {len(bare)} encadré(s) pas entièrement dessiné(s), passe {attempt + 1} : {bare[:6]}")
    (path.parent / f"echec-{path.name}").write_bytes(png)
    raise RuntimeError(f"{path.name}: boxes not painted {bare[:6]}")


def _home_frame(page) -> dict:
    """The frame of the home screenshot: from the first filled row (above: the header and the empty place of a banner), over
    the width of the screen (the rows overflow). The window covers the whole frame, scrolled to the top: the checks then see
    what the screenshot takes (a full-page screenshot redraws the page: 1.8.0's lost its library posters with every check
    green). After enlarging, the empty area above the rows takes a height proportional to the window."""
    height, frame = 2000, {}
    for _ in range(4):   # enlarging the window moves the rows down (the banner grows with it): until they stay
        page.set_viewport_size({"width": 1440, "height": height})
        time.sleep(3)
        page.evaluate("() => window.scrollTo(0, 0)")
        top = page.evaluate("""() => {
          const s = [...document.querySelectorAll('.sections .verticalSection, .homeSectionsContainer .verticalSection')]
            .find(x => x.offsetParent !== null && x.querySelector('.card'));
          return s ? s.getBoundingClientRect().top + window.scrollY : 0;
        }""")
        frame = {"x": 0, "y": max(0, top - 24), "width": 1440, "height": 1150}
        if frame["y"] + frame["height"] <= height:
            return frame
        height = int(frame["y"] + frame["height"] + 200)
    return frame


def take(url: str, server_id: str, admin: tuple, account: tuple, lang: str, out, log=print) -> list:
    """admin / account = (identifier, token, name, password). Writes the screenshots in `out`; returns their names."""
    from playwright.sync_api import sync_playwright

    locale = "fr-FR" if lang == "fr" else "en-US"
    made = []
    with sync_playwright() as p:
        # the account's home screen: sections composed, cards outside the library included
        b, ctx = _context(p, url, server_id, account[0], account[1], locale)
        page = ctx.new_page()
        _open(page, url, "home", account[2], account[3], browser.HOME_READY, out, f"home-{lang}")
        browser._stable(page)
        time.sleep(4)                                            # posters loaded
        # cards without any image (Jellyfin has not downloaded the library's images yet: `defaultCardBackground`, without
        # `data-src`, hence invisible to the blurred poster check; seen on the screenshots of 1.1.2 and 1.1.3, grey boxes):
        # the home screen is reloaded while some remain, then we give up (the old screenshot stays in place)
        # each visible card image of the rows must really load: background image (Jellyfin's and Home Screen Sections'
        # cards), `data-src` (lazy loading) or an img tag (Jellyfin Enhanced's cards); without any address, or a failing
        # address (image not downloaded by Jellyfin yet), the card is grey
        blank = """() => new Promise(done => {
          const vis = e => { const r = e.getBoundingClientRect(); return r.bottom > 0 && r.top < window.innerHeight && r.width > 40; };
          const cards = [...document.querySelectorAll('.verticalSection .card')].filter(vis);
          const urlOf = c => {
            const img = c.querySelector('img[src]');
            if (img && img.getAttribute('src')) { return img.src; }
            for (const e of c.querySelectorAll('.cardImageContainer, .cardImage, [data-src]')) {
              const d = e.getAttribute('data-src');
              if (d) { return d; }
              const m = /url\\(["']?([^"')]+)["']?\\)/.exec(getComputedStyle(e).backgroundImage || '');
              if (m) { return m[1]; }
            }
            return null;
          };
          let bad = 0;
          const one = c => new Promise(res => {
            const u = urlOf(c);
            if (!u) { bad++; res(); return; }
            const i = new Image();
            i.onload = () => { if (!i.naturalWidth) { bad++; } res(); };
            i.onerror = () => { bad++; res(); };
            i.src = u;
          });
          const t = setTimeout(() => done(bad + 1000), 30000);
          Promise.all(cards.map(one)).then(() => { clearTimeout(t); done(bad); });
        })"""
        for attempt in range(8):
            empty = page.evaluate(blank)
            if empty == 0:
                break
            log(f"accueil ({lang}) : {empty} carte(s) sans image, nouvel essai dans 20 s")
            time.sleep(20)
            page.reload(wait_until="domcontentloaded")
            page.wait_for_selector(".sections .verticalSection, .homeSectionsContainer .verticalSection", state="attached", timeout=90000)
            time.sleep(6)
        else:
            page.screenshot(path=str(out / f"echec-home-{lang}.jpg"), type="jpeg", quality=70)
            b.close()
            raise RuntimeError(f"home-{lang}: cards without image")
        # JPEG: mostly posters, little fine text
        frame = _home_frame(page)
        # Jellyfin shows a blurred preview (blurhash) until a poster is loaded, and its lazy loader does not fire in this
        # browser without a screen (seen: 23 posters never asked in 60 s). The screenshot therefore loads them itself, as the
        # loader does: image downloaded, set as background, blurred preview hidden. The rows can be redrawn afterwards (seen
        # in French: 23/23 loaded then a blurred screenshot): we start again until no visible card of the rows still waits for
        # its image (`data-src`; `lazy-hidden` alone says nothing: 15 elements outside posters keep it), and check right
        # before the screenshot.
        load = """() => new Promise(done => {
          const cards = [...document.querySelectorAll('[data-src]')]
            .filter(e => { const r = e.getBoundingClientRect(); return r.bottom > 0 && r.top < window.innerHeight && r.width > 0; });
          let ok = 0, bad = 0;
          const one = e => new Promise(res => {
            const url = e.getAttribute('data-src'), img = new Image();
            img.onload = () => {
              e.style.backgroundImage = "url('" + url + "')";
              e.removeAttribute('data-src');
              e.classList.remove('lazy-hidden');
              (e.parentElement || e).querySelectorAll('.blurhash-canvas').forEach(c => { c.style.display = 'none'; });
              ok++; res();
            };
            img.onerror = () => { bad++; res(); };
            img.src = url;
          });
          const t = setTimeout(() => done({ ok, bad, total: cards.length }), 30000);
          Promise.all(cards.map(one)).then(() => { clearTimeout(t); done({ ok, bad, total: cards.length }); });
        })"""
        pending = """() => {
          const vis = e => { const r = e.getBoundingClientRect(); return r.bottom > 0 && r.top < window.innerHeight && r.width > 0
            && getComputedStyle(e).display !== 'none'; };
          return [...document.querySelectorAll('.verticalSection [data-src], .verticalSection .blurhash-canvas')].filter(vis).length;
        }"""
        # Jellyfin's fade leaves the blurred preview over the poster already set for a while (seen: a blurred screenshot with
        # every image in place): without animation, blurred previews hidden, posters visible at once
        page.add_style_tag(content="*, *::before, *::after { transition: none !important; animation: none !important; } "
                                   ".blurhash-canvas { display: none !important; } .lazy-hidden { opacity: 1 !important; }")
        left = -1
        for attempt in range(6):
            loaded = page.evaluate(load)
            time.sleep(2)
            left = page.evaluate(pending)
            log(f"accueil ({lang}) : passe {attempt + 1}, affiches chargées {loaded['ok']}/{loaded['total']}, "
                f"en échec {loaded['bad']}, encore floues {left}")
            if left == 0:
                break
        if left != 0:
            # no blurred image: the old screenshot stays in place
            log(f"accueil ({lang}) : {left} affiche(s) encore floue(s), capture abandonnée")
            page.screenshot(path=str(out / f"echec-home-{lang}.jpg"), type="jpeg", quality=70)
            b.close()
            raise RuntimeError(f"home-{lang}: posters still blurred")
        # last check, on what will really be in the image: each visible card shows an image (background set or img tag
        # loaded). The previous checks only see addresses: the screenshot of 1.3.0 had all its library cards grey (blurred
        # preview hidden, image never set) with 19/19 « loaded »
        shown = """() => {
          const vis = e => { const r = e.getBoundingClientRect(); return r.bottom > 0 && r.top < window.innerHeight && r.width > 40; };
          const out = [];
          for (const c of [...document.querySelectorAll('.verticalSection .card')].filter(vis)) {
            const img = c.querySelector('img');
            if (img && img.complete && img.naturalWidth > 0) { continue; }
            const box = [...c.querySelectorAll('.cardImageContainer, .cardImage, [data-src]')];
            if (box.some(e => /url\\(/.test(getComputedStyle(e).backgroundImage || ''))) { continue; }
            const title = (c.querySelector('.cardText') || c).textContent.trim().slice(0, 40);
            out.push(title + ' [' + box.map(e => e.className + (e.getAttribute('data-src') ? ' data-src' : '')).join(' | ') + ']');
          }
          return out;
        }"""
        for attempt in range(4):
            grey = page.evaluate(shown)
            if not grey:
                break
            log(f"accueil ({lang}) : {len(grey)} carte(s) sans image affichée, passe {attempt + 1} : {grey[:6]}")
            page.evaluate(load)
            time.sleep(3)
        else:
            page.screenshot(path=str(out / f"echec-home-{lang}.jpg"), type="jpeg", quality=70)
            b.close()
            raise RuntimeError(f"home-{lang}: cards still grey")
        # check on the pixels: the page can say an image is set while nothing is painted (screenshot of 1.5.0: library cards
        # in plain grey, standard deviation 0, with all the checks above green). The view is copied into a canvas and each
        # visible card must show something other than a flat area
        flat = []
        for attempt in range(4):
            png = base64.b64encode(page.screenshot()).decode()
            flat = page.evaluate(FLAT_CARDS, png)
            if not flat:
                break
            log(f"accueil ({lang}) : {len(flat)} carte(s) peinte(s) d'un aplat, passe {attempt + 1} : {flat[:6]}")
            page.evaluate(load)
            time.sleep(3)
        else:
            page.screenshot(path=str(out / f"echec-home-{lang}.jpg"), type="jpeg", quality=70)
            b.close()
            raise RuntimeError(f"home-{lang}: cards painted flat (no poster on screen)")
        name = f"home-{lang}.jpg"
        page.screenshot(path=str(out / name), type="jpeg", quality=82, clip=frame)
        made.append(name)
        b.close()

        # settings page, advanced level, each tab
        b, ctx = _context(p, url, server_id, admin[0], admin[1], locale)
        page = ctx.new_page()
        _open(page, url, "configurationpage?name=RecoPlus", admin[2], admin[3], "#RecoPlusConfigPage .rp-tab", out, f"config-{lang}")
        time.sleep(3)
        # Jellyfin's bar would cover the top of the page in an element screenshot
        page.add_style_tag(content=".skinHeader { display: none !important; } .mainAnimatedPage { padding-top: 0 !important; }")
        page.select_option("#rpLevel", "2")
        page.dispatch_event("#rpLevel", "change")
        _menu_colours(page, lang, log)
        for tab, label in gallery.TABS:
            page.click(f'.rp-tab[data-tab="{tab}"]')
            time.sleep(1.5)
            if tab == "accueil":
                # cards folded by default: the first unfolded, to show a section's settings
                try:
                    if page.get_attribute("#rpSections .rp-section .rp-toggle >> nth=0", "aria-expanded") != "true":
                        page.click("#rpSections .rp-section .rp-toggle >> nth=0")
                        time.sleep(0.5)
                except Exception:
                    pass   # card not found: the screenshot shows the folded cards
            if tab == "apercu":
                try:
                    page.select_option("#rpPreviewUser", label=account[2])
                except Exception:
                    pass   # account missing from the list: preview of the account offered by default
                page.click("#rpPreviewBtn")
                page.wait_for_selector("#rpPreviewCards .rp-pv-card", timeout=60000)
                time.sleep(4)
            name = f"config-{label}-{lang}.png"
            _config_shot(page, out / name, log)
            made.append(name)
        b.close()
    log(f"captures ({lang}) : {', '.join(made)}")
    return made
