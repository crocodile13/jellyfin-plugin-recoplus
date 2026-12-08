import { countryOptions } from './countries.js';
import { LOCALE, t, tf } from './i18n.js';
import { SECS, facets, secTitle } from './sections.js';
import { users } from './status.js';
import { api, page } from './util.js';

var genres = [];
function loadGenres() { return api('GET', 'Genres').then(function (g) { genres = Array.isArray(g) ? g : []; refreshTokens(); }, function () { genres = []; }); }
// token field: the shared component of ui.js (also in the users' page), with the texts of this page
function tokenField(o) { return window.RecoPlusUi.tokenField(o, { t: t, tf: tf, locale: LOCALE }); }
// suggestions of the exclusions everywhere: genres and tags of the library
function globalOptions(k) {
    if (k === 'ActivitySections') { return SECS.map(function (c) { return { value: c.Id, label: secTitle(c) }; }); }
    if (k === 'ExcludedUsers' || k === 'ActivityAccounts') { return users.map(function (u) { return { value: String(u.id).replace(/-/g, ''), label: u.name }; }); }
    if (k === 'Region') { return [{ value: '*', label: t('international (no country favored)') }].concat(countryOptions()); }
    // genres: all those of the library (RecoPlus/Genres) and the most frequent (RecoPlus/Facets), without duplicates
    var list = k === 'ExcludedTags' ? (facets && facets.tags) || [] : ((facets && facets.genres) || []).concat(genres);
    var seen = {};
    return list.filter(function (x) { var l = String(x).toLowerCase(); return seen[l] ? false : (seen[l] = true); }).map(function (x) { return { value: x, label: x }; });
}
function refreshTokens() { page.querySelectorAll('.rp-tokens').forEach(function (x) { if (x.__refresh) { x.__refresh(); } }); }

export { genres, globalOptions, loadGenres, refreshTokens, tokenField };
