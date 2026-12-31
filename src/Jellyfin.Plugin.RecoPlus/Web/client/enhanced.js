// Jellyfin Enhanced's cards, linked to Seerr: they replace Reco+'s as soon as their details arrive.
import { api, handFocus, je, live } from './dom.js';
import { jeDetails, keyOf } from './account.js';
import { EXT, fitShape, reasonOf } from './cards.js';

var JE_WAIT_MS = 6000;
var JE_DETAILS_MS = 10 * 60 * 1000;   // Jellyfin Enhanced details kept for the session (back to the home screen without waiting)
var JE_PARALLEL = 8;

export function jeReady() {
    var j = je();
    return !!(j && j.jellyseerrUI && typeof j.jellyseerrUI.createJellyseerrCard === 'function'
        && j.jellyseerrAPI && typeof j.jellyseerrAPI.checkUserStatus === 'function'
        && typeof j.jellyseerrAPI.fetchMovieDetails === 'function' && typeof j.jellyseerrAPI.fetchTvShowDetails === 'function');
}

// Seerr: 2 pending, 3 processing, 4 partially available, 5 available, 6 blacklisted
function stillProposable(details) {
    var s = details && details.mediaInfo ? details.mediaInfo.status : 0;
    return !(s >= 2 && s <= 6);
}

// fn on each item, `size` at a time; one that fails does not stop the others
function pool(items, size, fn) {
    var next = 0;
    function worker() {
        if (next >= items.length) { return Promise.resolve(); }
        return Promise.resolve(fn(items[next++])).then(null, function () { /* the next one */ }).then(worker);
    }
    var ws = [];
    for (var k = 0; k < Math.min(size, items.length); k++) { ws.push(worker()); }
    return Promise.all(ws);
}

// Jellyfin Enhanced (12.17 and later) only loads its Seerr module on its own pages: we ask its public loader
// for it (JE.loader.ensure), once, if it is linked to Seerr. Without a loader or without Seerr: nothing.
var jeAsked = false;
export function jeLoad() {
    var j = je();
    if (jeAsked || jeReady() || !j || !j.loader || typeof j.loader.ensure !== 'function') { return; }
    if (j.pluginConfig && !j.pluginConfig.JellyseerrEnabled) { return; }
    jeAsked = true;
    try { Promise.resolve(j.loader.ensure(['seerr-api', 'seerr'])).catch(function () {}); } catch (e) { /* loader of another shape: Reco+ cards */ }
}

// Waits for Jellyfin Enhanced (it loads its modules afterwards): up to 6 s, otherwise Reco+ cards (replaced as soon as it arrives)
function jeWait(ms) {
    jeLoad();
    if (jeReady()) { return Promise.resolve(true); }
    return new Promise(function (resolve) {
        var t0 = Date.now();
        var id = setInterval(function () {
            jeLoad();
            if (jeReady() || Date.now() - t0 >= ms) { clearInterval(id); resolve(jeReady()); }
        }, 250);
    });
}

// Details refused by Jellyfin Enhanced for this account (403: parental control, Seerr rights): the title is not shown.
// Other failure (timeout, Seerr error): it keeps a Reco+ card.
function jeRefused(it) {
    var a = api();
    return a.getJSON(a.getUrl('JellyfinEnhanced/jellyseerr/' + (it.MediaType === 'tv' ? 'tv' : 'movie') + '/' + encodeURIComponent(it.TmdbId)))
        .then(function () { return false; }, function (e) { return !!e && e.status === 403; });
}

// Jellyfin Enhanced details of a title, kept JE_DETAILS_MS (null: unreadable, asked again the next time)
function jeFetch(j, it) {
    var kept = jeDetails, k = keyOf(it), hit = kept[k];
    if (hit && Date.now() - hit.at < JE_DETAILS_MS) { return Promise.resolve(hit.det); }
    var f = it.MediaType === 'tv' ? j.jellyseerrAPI.fetchTvShowDetails : j.jellyseerrAPI.fetchMovieDetails;
    return Promise.resolve(f(it.TmdbId)).then(function (det) {
        if (det) { kept[k] = { at: Date.now(), det: det }; }
        return det;
    });
}

// Jellyfin Enhanced asks Seerr for a title without a language, and gets the original one when it has no translation, in
// its own script (Japanese, Korean, Russian…): the readable name found by the server (SeerrClient.Unread) goes on its card.
// Not for an interface in the title's own language.
var FOREIGN = /[\u0370-\u1dff\u2e80-\ud7ff\uf900-\ufaff\uff21-\uffdc]/;
function named(det, it) {
    var tv = it.MediaType === 'tv', name = tv ? det.name : det.title;
    var ui = (document.documentElement.getAttribute('lang') || '').split('-')[0].toLowerCase();
    var unread = FOREIGN.test(name || '') && name === (tv ? det.originalName : det.originalTitle) && ui !== det.originalLanguage;
    var own = { mediaType: it.MediaType };
    if (unread && it.Name) { own[tv ? 'name' : 'title'] = it.Name; }
    return Object.assign({}, det, own);
}

// Replaces each Reco+ card of `cards` (already shown) by Jellyfin Enhanced's, in its place, as soon as its details
// arrive; a title requested or available meanwhile, or refused to the account, leaves the row (gone); unreadable
// details keep the Reco+ card. Without Jellyfin Enhanced ready in time: nothing (the Reco+ cards stay).
export function upgradeCards(d, cards, shape, gone) {
    var own = cards.filter(function (c) { return c.classList.contains('recoplus-own') && c.__rpItem; });
    if (!own.length) { return Promise.resolve(); }
    var wait = typeof window.__recoPlusJeWaitMs === 'number' ? window.__recoPlusJeWaitMs : JE_WAIT_MS;
    return jeWait(wait).then(function (ok) {
        if (!ok) { return; }
        var j = je();
        return Promise.resolve(j.jellyseerrAPI.checkUserStatus()).then(function (st) {
            if (!st || !st.active) { return; }
            return pool(own, JE_PARALLEL, function (c) {
                var it = c.__rpItem;
                return jeFetch(j, it).then(null, function () { return null; }).then(function (det) {
                    if (!live(c)) { return; }
                    if (!det) {
                        return jeRefused(it).then(function (refused) {
                            if (refused) { drop(c); return; }
                            c.classList.remove('recoplus-own');
                            c.classList.add('recoplus-jemiss');
                        });
                    }
                    if (!stillProposable(det)) { drop(c); return; }
                    var jc = j.jellyseerrUI.createJellyseerrCard(named(det, it), !!st.active, !!st.userFound);
                    if (!jc) { c.classList.remove('recoplus-own'); c.classList.add('recoplus-jemiss'); return; }
                    jc.classList.add(EXT);
                    jc.setAttribute('data-rp-id', c.getAttribute('data-rp-id'));
                    jc.__rpAfter = it.After;
                    jc.__rpItem = it;
                    if (reasonOf(it)) { jc.title = reasonOf(it); }
                    fitShape(jc, shape, det.backdropPath || it.BackdropPath);
                    if (c.parentNode) { handFocus(c, function () { c.parentNode.replaceChild(jc, c); }, jc); }
                });
            });
        });
    });
    function drop(c) {
        if (!live(c)) { return; }   // the row was built again meanwhile
        handFocus(c, function () { c.parentNode.removeChild(c); }, c.nextElementSibling || c.previousElementSibling);
        if (gone) { gone(c); }
    }
}
