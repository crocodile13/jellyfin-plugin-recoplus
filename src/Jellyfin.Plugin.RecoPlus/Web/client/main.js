/* Reco+ — home screen script of the web interface.
   - "Because you liked …" rows: the generic title declared to Home Screen Sections is replaced by the account's one.
   - Impressions: a card of a Reco+ row visible for at least one second, tab in the foreground, account signed in, is
     recorded as "seen" (once a day); a card opened is recorded as "opened". Nothing else is sent.
   - Why this title: on the page of a title opened from a Reco+ row, a discreet line under its name (nothing on the
     cards of the home screen). The reason comes from the server, in the account's language.
   Titles outside the library (extended mode):
   - Home Screen Sections present: each Reco+ row that gets some (setting per row: Seerr only or mix) is rebuilt as
     the server says, which decided the place of each title; the row keeps its size.
   - Reco+ cards at once (the server has everything needed); Jellyfin Enhanced present and linked to Seerr: each is
     replaced in its place, as soon as its details arrive, by Jellyfin Enhanced's (details, "Request" button, current
     Seerr state: a title requested or arrived meanwhile leaves the row). Details kept 10 minutes.
   - Otherwise: Reco+ cards (request through /RecoPlus/Request), and without HSS a separate row, under the first one.
   All the text is inserted as textContent (no HTML from the server). */
import { el } from './dom.js';
import { load, pause, signedIn, track } from './account.js';
import { fitShape } from './cards.js';
import { jeLoad } from './enhanced.js';
import { ROW, compose, homeSections, mix, renameRows, standalone } from './rows.js';
import { ROW_ID, cardId, watchActivity, watchCards } from './activity.js';
import { detailsId, detailsReason } from './reason.js';

// The server did not answer: asked again after the pause, even if nothing changes in the page
var waiting = false;
function later() {
    if (waiting || !signedIn() || !pause()) { return; }
    waiting = true;
    setTimeout(function () { waiting = false; check(); }, pause());
}

var busy = false;
function check() {
    if (busy) { return; }
    if (detailsId()) { load().then(detailsReason); return; }   // page of a title: the reason only
    var sections = homeSections();
    if (!sections || !sections.children.length) { return; }
    busy = true;
    load().then(function (d) {
        busy = false;
        if (!d) { later(); return; }
        detailsReason(d);
        renameRows(d);
        track.on = !!d.track;
        track.kinds = Array.isArray(d.activity) ? d.activity : [];
        watchCards();
        if (!d.enabled || !d.items || !d.items.length) { return; }
        if (d.hss) {
            Object.keys(d.layouts || {}).forEach(function (id) {
                var layout = d.layouts[id];
                if (!ROW.test(id) || !Array.isArray(layout)) { return; }
                var c = document.querySelector('.verticalSection.' + id + ' .itemsContainer');
                if (c) { mix(c, d, layout, (d.rowSizes || {})[id], check); }
            });
        } else if (d.homeRow && !document.getElementById(ROW_ID)) {
            var s = homeSections();
            if (s && s.children.length) { standalone(s, d); }
        }
    }, function () { busy = false; });
}

function start() {
    window.__recoPlusCompose = compose; // for the tests
    window.__recoPlusCardId = cardId;
    window.__recoPlusFitShape = fitShape;

    // a single sheet for all the script sets on the home screen and the title pages: layout only, no color
    // (those of Jellyfin's theme apply); only the image of a card, a datum, stays in its style attribute
    var style = el('style');
    style.textContent = [
        '.recoplus-scrollrow{overflow-x:auto;overflow-y:hidden}',
        '.recoplus-scrollrow>.itemsContainer{display:flex;flex-wrap:nowrap}',
        '.cardImageContainer.recoplus-whole{background-size:contain;background-repeat:no-repeat;background-position:center}',
        // Jellyfin's .card shows a hand over the whole card (its own open everywhere): on a Reco+ card, only
        // the poster (link) and the Request button are clickable, they keep theirs
        '.card.recoplus-own{cursor:default}',
        // Jellyfin Enhanced's card in our rows: its Request button and the count of seasons already requested, side by side,
        // were wider than the card (12.20.0, in French): the count goes on a second line
        '.recoplus-ext .jellyseerr-request-button{flex-wrap:wrap;max-width:100%;box-sizing:border-box}',
        '.recoplus-ext .jellyseerr-season-summary{order:1;flex-basis:100%;margin-top:0}',
        '.recoplus-request{display:block;margin:.3em auto 0;padding:.3em .9em;font-size:.85em}',
        '.recoplus-said:empty{padding:0}'   /* never hidden: a screen reader announces only a region already there */,
        '.recoplus-reason{font-size:.9em;opacity:.6;margin:.25em 0 .4em}'
    ].join('\n');
    (document.head || document.documentElement).appendChild(style);

    var scheduled = false;
    new MutationObserver(function () {
        if (scheduled) { return; }
        scheduled = true;
        setTimeout(function () { scheduled = false; check(); }, 400);
    }).observe(document.documentElement, { childList: true, subtree: true });
    // as soon as the script loads: the account's list and Jellyfin Enhanced's Seerr module are asked at once,
    // without waiting for the first display of the home screen
    watchActivity();
    load();
    jeLoad();
    setTimeout(check, 0); // home screen already shown when the script loads
}

// loaded once, even if the page carries the script twice
if (!window.__recoPlusClient) {
    window.__recoPlusClient = true;
    start();
}
