// The account signed in: what the server answers for it, and what is kept while it is there.
import { api } from './dom.js';

// texts of the interface, replaced by the server's (in the chosen language) from the first answer on
export var TX = { request: 'Request', requested: '✓ requested', failed: 'Request failed', series: 'series', because: 'Because you liked {0}', title: 'Discover for you' };

var TTL = 5 * 60 * 1000;
var RETRY_MS = 30 * 1000;   // pause after an answer that failed: the page changes all the time (clock of the player)

// What is kept for the account signed in: the server's answer, Jellyfin Enhanced's details, the cards it saw and
// opened. Another account in the same tab starts from nothing: neither shown to it nor recorded under its name.
var account = null, cache;
export var jeDetails, track;

export function signedIn() {
    var a = api(), uid = (a && a.getCurrentUserId && a.getCurrentUserId()) || null;
    if (uid !== account || !cache) {
        account = uid;
        cache = { at: 0, data: null, pending: null, retry: 0 };
        jeDetails = {};
        // on: titles shown (engine factor); kinds: kinds recorded for the home activity measurement (empty: off, the default)
        track = { on: false, kinds: [], day: '', sent: {}, shown: [], opened: [], events: [] };
    }
    return uid;
}

export function load() {
    var a = api(), uid = signedIn(), mine = cache;
    if (!uid) { return Promise.resolve(null); }
    if (mine.data && Date.now() - mine.at < TTL) { return Promise.resolve(mine.data); }
    if (mine.pending) { return mine.pending; }
    if (Date.now() < mine.retry) { return Promise.resolve(null); }
    // language of the Jellyfin interface (lang attribute set by the web interface), otherwise the browser's; the server
    // applies the plugin's language setting and renders every text in the chosen language
    var lang = document.documentElement.getAttribute('lang') || navigator.language || '';
    mine.pending = a.getJSON(a.getUrl('RecoPlus/Extended', { lang: lang })).then(function (d) {
        signedIn();
        if (mine !== cache) { return load(); }   // another account signed in meanwhile: its own answer
        if (d && d.texts) { TX = d.texts; }
        if (d && d.report) { report(a, uid); }
        mine.at = Date.now(); mine.data = d; mine.pending = null;
        return d;
    }, function () {
        mine.pending = null;
        signedIn();
        if (mine !== cache) { return load(); }
        mine.retry = Date.now() + RETRY_MS;
        return null;
    });
    return mine.pending;
}

// Milliseconds before the server may be asked again after an answer that failed; 0: now
export function pause() { return cache ? Math.max(0, cache.retry - Date.now()) : 0; }

// The kept answer is out of date (a title was just requested): asked again at the next display
export function refresh() { cache.at = 0; }

// a title outside the library, as the server names it in the composition of a row
export function keyOf(it) { return (it.MediaType === 'tv' ? 'tv' : 'movie') + ':' + it.TmdbId; }

// Country of the account (dates of new releases): time zone and languages of the browser, nothing else, once per
// session and per account; the server checks each value
var reported = {};
function report(a, uid) {
    if (reported[uid]) { return; }
    reported[uid] = true;
    var zone = '';
    try { zone = Intl.DateTimeFormat().resolvedOptions().timeZone || ''; } catch (e) { /* browser without Intl */ }
    var langs = (navigator.languages && navigator.languages.length ? navigator.languages : [navigator.language || '']).slice(0, 4);
    a.ajax({ type: 'POST', url: a.getUrl('RecoPlus/Client'), data: JSON.stringify({ TimeZone: zone, Languages: langs, Ui: document.documentElement.getAttribute('lang') || '' }), contentType: 'application/json' })
        .then(null, function () { /* lost: sent again at the next session */ });
}
