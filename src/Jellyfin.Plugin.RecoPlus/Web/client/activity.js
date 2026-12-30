// What the account sees and opens in the Reco+ rows.
import { api, live } from './dom.js';
import { jeDetails, keyOf, signedIn, track } from './account.js';
import { remember } from './reason.js';

export var ROW_ID = 'recoplus-extended-row';
var SECTION_PREFIX = 'RecoPlus';
var SEEN_MS = 1000, FLUSH_MS = 15000;

var timers = new WeakMap(), io = null;

// home activity: the row, the place in the row and whether the title is outside the library; the server dates
// the event and adds the settings of the section
export function note(kind, card) {
    var e = eventOf(kind, card);
    if (e) { track.events.push(e); }
}

// the event as the card is now, or null (kind not recorded, card outside the Reco+ rows)
export function eventOf(kind, card) {
    if (track.kinds.indexOf(kind) < 0 || !card) { return null; }
    var sec = recoSection(card), id = cardId(card);
    if (!sec || !id) { return null; }
    var row = sec.id === ROW_ID ? 'Extended' : '';
    for (var i = 0; !row && i < sec.classList.length; i++) {
        var c = sec.classList[i];
        if (c.indexOf(SECTION_PREFIX) === 0 && c.length > SECTION_PREFIX.length) { row = c.slice(SECTION_PREFIX.length); }
    }
    var pos = Array.prototype.indexOf.call(sec.querySelectorAll('.card'), card) + 1;
    return row && pos > 0 ? { Kind: kind, Item: id, Row: row, Pos: pos, Ext: card.classList.contains('recoplus-ext') } : null;
}

function today() { return new Date().toISOString().slice(0, 10); }

export function cardId(card) {
    var id = card.getAttribute('data-rp-id') || card.getAttribute('data-id') || '';
    return /^(?:[0-9a-fA-F]{32}|[0-9a-fA-F-]{36}|tmdb:(?:movie|tv):[0-9]{1,9})$/.test(id) ? id.replace(/-/g, '').toLowerCase() : null;
}

function recoSection(node) {
    var s = node && node.closest ? node.closest('.verticalSection') : null;
    if (!s) { return null; }
    if (s.id === ROW_ID) { return s; }
    for (var i = 0; i < s.classList.length; i++) {
        if (s.classList[i].indexOf(SECTION_PREFIX) === 0) { return s; }
    }
    return null;
}

function markShown(card) {
    var id = cardId(card);
    if (!id || !signedIn() || (!track.on && !track.kinds.length)) { return; }
    var d = today();
    if (track.day !== d) { track.day = d; track.sent = {}; }
    if (track.sent[id]) { return; }
    track.sent[id] = true;
    if (track.on) { track.shown.push(id); }
    note('shown', card);
}

function flush() {
    var a = api();
    if (!signedIn() || (!track.shown.length && !track.opened.length && !track.events.length)) { return; }
    var body = { Shown: track.shown.splice(0, 100), Opened: track.opened.splice(0, 100), Events: track.events.splice(0, 200) };
    a.ajax({ type: 'POST', url: a.getUrl('RecoPlus/Impressions'), data: JSON.stringify(body), contentType: 'application/json' })
        .then(null, function () { /* lost: no matter */ });
}

export function watchCards() {
    if ((!track.on && !track.kinds.length) || typeof IntersectionObserver !== 'function') { return; }
    io = io || new IntersectionObserver(function (entries) {
        entries.forEach(function (e) {
            var card = e.target;
            clearTimeout(timers.get(card));
            if (e.isIntersecting && e.intersectionRatio >= 0.5) {
                timers.set(card, setTimeout(function () {
                    if (document.visibilityState === 'visible' && live(card)) { markShown(card); }
                }, SEEN_MS));
            }
        });
    }, { threshold: [0, 0.5, 1] });
    var cards = document.querySelectorAll('.verticalSection[class*="' + SECTION_PREFIX + '"] .card, #' + ROW_ID + ' .card');
    Array.prototype.forEach.call(cards, function (c) {
        if (c.__rpObserved || !recoSection(c)) { return; }
        c.__rpObserved = true;
        io.observe(c);
    });
}

// Openings (a click anywhere on a card), and what was noted sent regularly and when the page is left
export function watchActivity() {
    document.addEventListener('click', function (ev) {
        var card = ev.target && ev.target.closest ? ev.target.closest('.card') : null;
        if (!card || !recoSection(card) || ev.target.closest('.recoplus-request')) { return; }   // a request is not an opening
        var id = cardId(card);
        if (!id) { return; }
        remember(id);
        signedIn();
        // it may be requested from there: its state is asked again at the next display
        if (card.__rpItem) { delete jeDetails[keyOf(card.__rpItem)]; }
        if (track.on) { track.opened.push(id); }
        note('open', card);
        flush();
    }, true);
    document.addEventListener('visibilitychange', function () { if (document.visibilityState === 'hidden') { flush(); } });
    setInterval(flush, FLUSH_MS);
}
