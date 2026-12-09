"""Galerie visuelle : chaque onglet de la page de configuration dans plusieurs combinaisons (langue, thème, largeur,
niveau), toutes les cartes de section dépliées, le mode « modifier plusieurs sections », et l'accueil jusqu'en bas ;
chaque page découpée en tuiles lisibles (une page entière réduite en une image ne laisse plus rien voir). Contrôles
automatiques en plus du regard : éléments qui se chevauchent, texte coupé ou qui déborde, page plus large que l'écran.

Rangée dans `sim-out/galerie/<combinaison>/` (artifact du run) ; lancée par `SIM_GALLERY` (branches sim-*, à la main),
parcourue en entier avant chaque publication (CLAUDE.md, Tests).
"""
from __future__ import annotations

import time
from pathlib import Path

import browser
from shots import TABS

DESKTOP = {"width": 1440, "height": 900}
PHONE = {"width": 390, "height": 844}
TILE = 1600   # hauteur d'une tuile (pixels de la page)

# chevauchements et débordements : contrôles visibles seulement, nommés par leur texte (jamais une donnée réelle : comptes
# et bibliothèque du test)
LAYOUT_JS = """() => {
  const vis = (e) => { const r = e.getBoundingClientRect(); const s = getComputedStyle(e);
    return r.width > 0 && r.height > 0 && s.visibility !== 'hidden' && s.display !== 'none'; };
  const label = (e) => ((e.closest('.rp-field, .rp-box, .rp-section') || e).textContent || '').trim().replace(/\\s+/g, ' ').slice(0, 60);
  const root = document.querySelector('#RecoPlusConfigPage') || document.body;
  const out = { overlaps: [], clipped: [], overflow: [], squeezed: [], orphans: [], wide: document.documentElement.scrollWidth > window.innerWidth + 1 };
  const fields = [...root.querySelectorAll('.rp-field')].filter(vis);
  for (let i = 0; i < fields.length; i++) {
    const a = fields[i].getBoundingClientRect();
    for (let j = i + 1; j < fields.length && j < i + 12; j++) {
      const b = fields[j].getBoundingClientRect();
      const x = Math.min(a.right, b.right) - Math.max(a.left, b.left), y = Math.min(a.bottom, b.bottom) - Math.max(a.top, b.top);
      if (x > 2 && y > 2 && !fields[i].contains(fields[j]) && !fields[j].contains(fields[i])) { out.overlaps.push(label(fields[i]) + ' / ' + label(fields[j])); }
    }
  }
  for (const e of root.querySelectorAll('label, .selectLabel, .inputLabel, button, .rp-chip, h3, .rp-tab')) {
    if (vis(e) && e.scrollWidth > e.clientWidth + 2 && getComputedStyle(e).overflow !== 'visible') { out.clipped.push(label(e)); }
  }
  // a field sticking out of its frame on the right (phone gallery of 2026-12-08: columns of at least 280 px in a narrower
  // sub-frame) ; the frame is the nearest fieldset, sub-frame, section card or box
  for (const f of fields) {
    const frame = f.parentElement && f.parentElement.closest('fieldset, .rp-subgroup, .rp-section, .rp-box');
    if (!frame) { continue; }
    if (f.getBoundingClientRect().right > frame.getBoundingClientRect().right + 2) { out.overflow.push(label(f)); }
  }
  // text squeezed to a column narrower than a letter, several lines high (a section summary rendered one letter per line)
  for (const e of root.querySelectorAll('span, div, label, li, p, legend, h3, h4, h5, button')) {
    if (!vis(e) || e.children.length || (e.textContent || '').trim().length < 4) { continue; }
    const r = e.getBoundingClientRect(), fs = parseFloat(getComputedStyle(e).fontSize) || 16;
    if (r.width < fs * 1.2 && r.height > fs * 4) { out.squeezed.push(label(e)); }
  }
  // an icon (a mark of one or two characters) alone on its line, its text wrapped below it, in a wrapping flex row
  // (Status tab on a phone, 2026-12-08: "✔" above "Recommendations ready…")
  for (const e of root.querySelectorAll('*')) {
    const cs = getComputedStyle(e);
    if (cs.display !== 'flex' || cs.flexWrap !== 'wrap' || e.children.length < 2 || !vis(e)) { continue; }
    const [mark, text] = e.children;
    if ((mark.textContent || '').trim().length > 2 || !(text.textContent || '').trim()) { continue; }
    if (text.getBoundingClientRect().top >= mark.getBoundingClientRect().bottom - 1) { out.orphans.push(label(e)); }
  }
  out.orphans = [...new Set(out.orphans)].slice(0, 20);
  out.overlaps = out.overlaps.slice(0, 20); out.clipped = [...new Set(out.clipped)].slice(0, 20);
  out.overflow = [...new Set(out.overflow)].slice(0, 20); out.squeezed = [...new Set(out.squeezed)].slice(0, 20);
  return out;
}"""


def tiles(page, folder: Path, name: str) -> int:
    """La page entière en tuiles de TILE pixels de haut ; renvoie leur nombre."""
    height = page.evaluate("() => document.documentElement.scrollHeight")
    width = page.viewport_size["width"]
    n = 0
    for top in range(0, max(1, height), TILE):
        n += 1
        page.screenshot(path=str(folder / f"{name}-{n:02d}.jpg"), type="jpeg", quality=80, full_page=True,
                        clip={"x": 0, "y": top, "width": width, "height": min(TILE, height - top)})
    return n


def config(url: str, server_id: str, admin: tuple, folder: Path, viewport: dict, mobile: bool, level: str, extras: bool) -> dict:
    """Chaque onglet au niveau donné (cartes de section toutes dépliées) ; `extras` : mode « modifier plusieurs
    sections ». Renvoie, par onglet, le nombre de tuiles et les anomalies de mise en page."""
    from playwright.sync_api import sync_playwright

    folder.mkdir(parents=True, exist_ok=True)
    report: dict = {}
    with sync_playwright() as p:
        b, ctx = browser.context(p, url, server_id, admin[0], admin[1], viewport=viewport, mobile=mobile, scale=1)
        page = ctx.new_page()
        errors: list = []
        browser.watch(page, errors)
        browser.open_page(page, url, "configurationpage?name=RecoPlus", admin[2], admin[3], "#RecoPlusConfigPage .rp-tab")
        time.sleep(3)
        page.select_option("#rpLevel", level)
        page.dispatch_event("#rpLevel", "change")
        for i, (tab, label) in enumerate(TABS, 1):
            if not page.is_visible(f'.rp-tab[data-tab="{tab}"]'):
                report[label] = {"caché à ce niveau": True}   # onglet d'un niveau plus élevé (Moteur, Calibrage au niveau basique)
                continue
            page.click(f'.rp-tab[data-tab="{tab}"]')
            time.sleep(1.5)
            if tab == "accueil":
                page.evaluate("""() => document.querySelectorAll('#rpSections .rp-section .rp-toggle[aria-expanded="false"]').forEach((b) => b.click())""")
                time.sleep(1)
            if tab == "apercu":
                try:
                    page.click("#rpPreviewBtn")
                    page.wait_for_selector("#rpPreviewCards .rp-pv-card", timeout=60000)
                    time.sleep(3)
                except Exception:
                    pass   # aperçu indisponible (aucun compte prêt) : la capture le montre
            report[label] = {"tuiles": tiles(page, folder, f"{i:02d}-{label}"), **page.evaluate(LAYOUT_JS)}
        if extras:
            page.click('.rp-tab[data-tab="accueil"]')
            time.sleep(1)
            page.click("#rpBulk")
            time.sleep(1)
            page.click("label:has(#rpBulkAll)")   # every section ticked: the editor and its unchanged / changed states
            time.sleep(1)
            report["modifier plusieurs sections"] = {"tuiles": tiles(page, folder, "20-modifier-plusieurs-sections"), **page.evaluate(LAYOUT_JS)}
        report["erreurs"] = errors[:10]
        b.close()
    return report


def home(url: str, server_id: str, user: tuple, folder: Path, viewport: dict, mobile: bool) -> dict:
    """L'accueil d'un compte chargé jusqu'en bas (toutes les pages de Home Screen Sections), en tuiles."""
    from playwright.sync_api import sync_playwright

    folder.mkdir(parents=True, exist_ok=True)
    with sync_playwright() as p:
        b, ctx = browser.context(p, url, server_id, user[0], user[1], viewport=viewport, mobile=mobile, scale=1)
        page = ctx.new_page()
        errors: list = []
        browser.watch(page, errors)
        browser.open_page(page, url, "home", user[2], user[3], browser.HOME_READY)
        browser.load_all(page)
        time.sleep(4)
        out = {"tuiles": tiles(page, folder, "accueil"), "page plus large que l'écran": page.evaluate(
            "() => document.documentElement.scrollWidth > window.innerWidth + 1"), "erreurs": errors[:10]}
        b.close()
    return out
