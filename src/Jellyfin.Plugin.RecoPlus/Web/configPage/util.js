import { LANG, LOCALE, fixed, percent, t, tf } from './i18n.js';

var page = document.querySelector('#RecoPlusConfigPage');
// export: downloaded with the session's token (a plain link would have none)
function download(path, name, b, st) {
    b.disabled = true;
    st.textContent = t('preparing…');
    ApiClient.ajax({ type: 'GET', url: ApiClient.getUrl('RecoPlus/' + path), dataType: 'text' }).then(function (text) {
        var url = URL.createObjectURL(new Blob([text], { type: 'application/json' }));
        var a = el('a', { href: url, download: name + '-' + new Date().toISOString().slice(0, 10) + '.json' });
        document.body.appendChild(a); a.click(); a.remove();
        setTimeout(function () { URL.revokeObjectURL(url); }, 10000);
        st.textContent = tf('downloaded ({0} KB)', Math.round(text.length / 1024));
        b.disabled = false;
    }, function () { st.textContent = t('export failed'); b.disabled = false; });
}
// components shared with the users' page (palette, token field): ui.js, loaded once, in the version this page was built
// with (UI_STAMP, written by tools/web.py): an older copy already in the browser is replaced, and the address carries the
// version so that no cache answers with another one; if one still does, the page says so rather than half-building
var UI_STAMP = 'a0e094292ef0';
var UI_STALE = 'stale';
function loadUi() {
    if (window.RecoPlusUi && window.RecoPlusUi.stamp === UI_STAMP) { return Promise.resolve(); }
    return new Promise(function (resolve, reject) {
        var sc = document.createElement('script');
        sc.src = ApiClient.getUrl('RecoPlus/ui.js', { v: UI_STAMP });
        sc.onload = function () { if (window.RecoPlusUi && window.RecoPlusUi.stamp === UI_STAMP) { resolve(); } else { reject(new Error(UI_STALE)); } };
        sc.onerror = reject;
        document.head.appendChild(sc);
    });
}

// an element with its attributes and its text (never HTML): the shared one of ui.js, loaded before the page is built
function el(tag, attrs, text) { return window.RecoPlusUi.el(tag, attrs, text); }
function $(s) { return page.querySelector(s); }

// a setting control (checkbox, list, slider, field), built in the same place for the common settings and the
// section cards: one form per kind of setting (charter). The value, its reading and its writing stay with
// the caller. Returns { box, input, out } (out: the value shown by a slider).
// storage of this browser (level, developer mode, unfolded cards, collapsed boxes; never the configuration): it
// may be missing or refuse (private browsing, data cleared), the page then does without it for this visit
function stored(key) { try { return window.localStorage.getItem(key); } catch (e) { return null; } }
function store(key, v) { try { window.localStorage.setItem(key, v); } catch (e) { /* for this page only */ } }
// list of ids remembered by this browser: read once, rewritten at each change
function storedIds(key) {
    var list;
    try { list = JSON.parse(stored(key) || '[]'); } catch (e) { list = []; }
    list = Array.isArray(list) ? list.filter(function (x) { return typeof x === 'string'; }) : [];
    return {
        has: function (id) { return list.indexOf(id) >= 0; },
        set: function (id, on) { list = list.filter(function (x) { return x !== id; }); if (on) { list.push(id); } store(key, JSON.stringify(list)); }
    };
}
// number typed (decimal comma accepted); empty or unreadable: 0
function numberOf(text, type) {
    var x = type === 'num' ? parseFloat(String(text).replace(',', '.')) : parseInt(text, 10);
    return isNaN(x) ? 0 : x;
}

// checklists (accounts, genres): built when the data arrive, ticked from the configuration
// lists of names (accounts, genres): alphabetical order of the page's language, ignoring case
function sortByLabel(items) { return items.slice().sort(function (a, b) { return String(a.label).localeCompare(String(b.label), LOCALE, { sensitivity: 'base' }); }); }
function copy(x) { return JSON.parse(JSON.stringify(x)); }

function api(method, path, body) {
    // language sent with each call: the server's texts arrive in the page's language
    var url = 'RecoPlus/' + path + (path.indexOf('I18n') === 0 ? '' : (path.indexOf('?') >= 0 ? '&' : '?') + 'lang=' + LANG);
    return ApiClient.ajax({ type: method, url: ApiClient.getUrl(url), data: body ? JSON.stringify(body) : undefined, contentType: 'application/json', dataType: 'json' });
}
function pct(x) { return percent(fixed(x * 100, 1)); }
function when(s) { return s ? new Date(s).toLocaleString(LOCALE) : t('never'); }
function kpi(label, value, full) { var d = el('div', { 'class': 'rp-kpi' }); d.appendChild(el('span', {}, label)); d.appendChild(el('b', full ? { title: full } : {}, value)); return d; }

export { $, UI_STALE, api, copy, download, el, kpi, loadUi, numberOf, page, pct, sortByLabel, store, stored, storedIds, when };
