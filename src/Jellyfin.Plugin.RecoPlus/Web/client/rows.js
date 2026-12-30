// The rows of the home screen that carry titles outside the library: Home Screen Sections' ones, or a separate one.
import { el, live } from './dom.js';
import { TX, keyOf, signedIn } from './account.js';
import { ROW_ID } from './activity.js';
import { EXT, buildCards, shapeOf } from './cards.js';
import { jeReady, upgradeCards } from './enhanced.js';

export var ROW = /^RecoPlus[A-Za-z0-9]{1,40}(?:_[0-9]{1,2}(?:Films|Series)?)?$/;   // a section of ours: HomeRows.IsRowId on the server
var SCROLLER_MS = 1500;   // time left to jellyfin-web to activate the scroller of the separate row

// Final order of a row: "" = the next card of the library, "movie:123" = this title outside the library
// (absent if it was set aside). A row that keeps library titles is completed with the next ones if a title outside
// the library is missing; a Seerr-only row is not. Never more than `size` cards.
export function compose(lib, layout, byKey, size) {
    var seq = [], li = 0, hasLib = false;
    layout.forEach(function (t) {
        if (!t) { hasLib = true; if (li < lib.length) { seq.push(lib[li++]); } return; }
        if (byKey[t]) { seq.push(byKey[t]); }
    });
    while (hasLib && seq.length < size && li < lib.length) { seq.push(lib[li++]); }
    return seq.slice(0, Math.max(0, size | 0));
}

var EMPTY_ROW = {};   // mark of a processed row that had no card of the library

// Builds a row as the server composed it; again: called later when Jellyfin Enhanced was not ready in time
export function mix(container, d, layout, size, again) {
    var isCard = function (c) { return c.classList.contains('card') && !c.classList.contains(EXT); };
    var shape = shapeOf(container);
    // a title that leaves the row (requested meanwhile, refused to the account): the next library card takes its
    // place, if the row keeps some; a row left without any card gets the library's back
    var refill = function () {
        if (!live(container)) { return; }
        container.__recoPlusPlaced--;
        var n = (container.__recoPlusSpare || []).shift();
        if (n) { container.appendChild(n); }
        if (!container.querySelector('.card')) { (container.__recoPlusRemoved || []).forEach(function (l) { container.appendChild(l); }); }
        var section = container.closest('.verticalSection');
        if (section && container.__recoPlusWasHidden && !container.querySelector('.card')) { section.classList.add('hide'); }   // nothing left to show
    };
    var upgrade = function (cards) {
        container.__recoPlusUpgrading = true;
        upgradeCards(d, cards, shape, refill).then(null, function () { /* Reco+ cards kept */ }).then(function () {
            container.__recoPlusUpgrading = false;
            // Jellyfin Enhanced not ready in time: a single other attempt when it is (check, at the next
            // update of the page or in 10 s)
            container.__recoPlusJeTried = jeReady();
            if (!container.__recoPlusJeTried && container.querySelector('.recoplus-own')) { setTimeout(again, 10000); }
        });
    };
    // row already built whose Reco+ cards still wait for Jellyfin Enhanced, now ready
    if (container.__recoPlusDoneFor && !container.__recoPlusUpgrading && !container.__recoPlusJeTried && jeReady()
        && container.querySelector('.recoplus-own')) {
        upgrade(Array.prototype.slice.call(container.querySelectorAll('.recoplus-own')));
        return;
    }
    var first = Array.prototype.find.call(container.children, isCard);
    // row without any library title: Home Screen Sections creates it hidden; it lives on its titles outside the library
    var marker = first || EMPTY_ROW;
    if (!first && !layout.some(function (t) { return !!t; })) { return; }
    // already processed for this rendering of HSS (even if no title found its place): nothing to redo. A row without any
    // library title has no first card that changes when jellyfin-web reloads it in the same container (back on the
    // home screen): it is done only if the cards placed there are still there, otherwise it stayed empty and hidden,
    // or every title left it (requested, refused): nothing to redo before the server gives other titles
    // (the next account in the same tab may be allowed what this one was refused)
    var titles = signedIn() + ' ' + layout.join(' ');
    var done = container.__recoPlusDoneFor === marker && (first || (container.__recoPlusPlaced <= 0 && container.__recoPlusTitles === titles));
    if (done || container.querySelector('.' + EXT)) { return; }
    var wanted = {};
    layout.forEach(function (t) { if (t) { wanted[t] = true; } });
    var ext = buildCards(d, shape, (d.items || []).filter(function (it) { return wanted[keyOf(it)]; }));
    var lib = Array.prototype.filter.call(container.children, isCard);
    container.__recoPlusDoneFor = lib[0] || EMPTY_ROW;
    container.__recoPlusPlaced = 0;
    container.__recoPlusTitles = titles;
    container.__recoPlusJeTried = false;
    if (!ext.length) { return; }
    var byKey = {};
    ext.forEach(function (c) { byKey[(c.getAttribute('data-rp-id') || '').replace(/^tmdb:/, '')] = c; });
    var seq = compose(lib, layout, byKey, size || d.rowSize || lib.length);
    var spare = lib.filter(function (l) { return seq.indexOf(l) < 0; });
    spare.forEach(function (l) { l.remove(); });   // taken out of the row (kept to fill a place left free)
    container.__recoPlusSpare = layout.some(function (t) { return !t; }) ? spare.slice() : [];
    container.__recoPlusRemoved = spare;
    // the titles outside the library set in between: a library card never moves (it would lose the focus)
    for (var i = seq.length - 1, next = null; i >= 0; next = seq[i--]) {
        if (seq[i].parentNode !== container) { container.insertBefore(seq[i], next); }
    }
    container.__recoPlusPlaced = ext.filter(function (c) { return seq.indexOf(c) >= 0; }).length;
    var section = container.closest('.verticalSection');
    container.__recoPlusWasHidden = !!section && section.classList.contains('hide');
    if (section && seq.length) { section.classList.remove('hide'); }
    upgrade(ext.filter(function (c) { return seq.indexOf(c) >= 0; }));
}

// ---- separate row (without Home Screen Sections)

export function standalone(sections, d) {
    var cards = buildCards(d, 'Portrait');
    if (!cards.length || document.getElementById(ROW_ID)) { return; }
    var sec = el('div', 'verticalSection');
    sec.id = ROW_ID;
    var head = el('div', 'sectionTitleContainer sectionTitleContainer-cards padded-left');
    head.appendChild(el('h2', 'sectionTitle sectionTitle-cards', d.title || TX.title));
    sec.appendChild(head);
    // the scroller of Jellyfin's rows (same classes as its own, sections/recentlyAdded.ts): arrows on a
    // computer, wheel, drag, focus centered on a TV; jellyfin-web activates it by itself ("is" attribute)
    var scroller = el('div', 'padded-top-focusscale padded-bottom-focusscale');
    scroller.setAttribute('is', 'emby-scroller');
    scroller.setAttribute('data-centerfocus', 'true');
    // not "emby-itemscontainer": multiple selection, context menu and refresh assume titles of the
    // library. Jellyfin still calls pause() on each .itemsContainer when leaving the Home tab
    // (homeSections.pause, without checking it exists; resume() checks): an empty pause (issue #123)
    var row = el('div', 'itemsContainer scrollSlider focuscontainer-x');
    row.pause = function () {};
    cards.forEach(function (c) { row.appendChild(c); });
    scroller.appendChild(row);
    sec.appendChild(scroller);
    var first = sections.firstElementChild;
    if (first && first.nextSibling) { sections.insertBefore(sec, first.nextSibling); } else { sections.appendChild(sec); }
    // Jellyfin's scroller missing (not activated in time, other version): native scrolling, visible bar
    setTimeout(function () { if (!scroller.scroller) { scroller.classList.add('recoplus-scrollrow'); } }, typeof window.__recoPlusScrollerMs === 'number' ? window.__recoPlusScrollerMs : SCROLLER_MS);
    upgradeCards(d, cards, 'Portrait', null).then(null, function () { /* Reco+ cards kept */ });
}

export function homeSections() {
    return document.querySelector('#homeTab .sections, #indexPage .tabContent[data-index="0"] .sections');
}

// ---- titles of the "Because you liked …" rows

export function renameRows(d) {
    var t = d && d.rowTitles;
    if (!t) { return; }
    Object.keys(t).forEach(function (id) {
        if (!ROW.test(id)) { return; }
        var h = document.querySelector('.verticalSection.' + id + ' .sectionTitle');
        if (h && h.textContent !== t[id]) { h.textContent = t[id]; }
    });
}
