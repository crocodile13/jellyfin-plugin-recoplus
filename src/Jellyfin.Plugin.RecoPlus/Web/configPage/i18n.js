import { $, api, page } from './util.js';

// ---- language: the English text is the key; the server gives the chosen language (plugin setting, otherwise the
// Jellyfin interface language) and the dictionary English key → language (empty in English). A key may carry a
// context ("on|feminine", French agreement), dropped when shown in English
var LANG = 'en', DICT = {};
var CLIENT_LANG = document.documentElement.getAttribute('lang') || navigator.language || '';
var LOCALE = 'en-US';
function t(s) { return Object.prototype.hasOwnProperty.call(DICT, s) && DICT[s] ? DICT[s] : String(s).replace(/\|[a-z-]+$/, ''); }
// template translated then filled: tf('… {0} …', x)
// a plural of ICU form « {0, plural, one {# account} other {# accounts}} »: French 0 and 1 singular, the others 1 only;
// # = the number (the same rule as the server, Texts.Plurals)
function plural(s, a) {
    return s.replace(/\{(\d{1,2}), plural, one \{([^{}]{0,200})\} other \{([^{}]{0,200})\}\}/g, function (m, i, one, other) {
        var x = a[+i + 1];
        if (x === undefined) { return m; }
        var n = Number(x), single = LANG === 'fr' ? n === 0 || n === 1 : n === 1;
        return (single ? one : other).replace(/#/g, String(x));
    });
}
function tf(s) { var a = arguments; return plural(t(s), a).replace(/\{(\d+)\}/g, function (m, i) { var x = a[+i + 1]; return x === undefined ? m : String(x); }); }
// numbers: decimal comma and "50 %" in French, German and Spanish; point and "50%" in English
function comma() { return LANG !== 'en'; }
function dec(s) { return comma() ? String(s) : String(s).replace(/(\d),(\d)/g, '$1.$2'); }
function fixed(x, d) { var s = Number(x).toFixed(d); return comma() ? s.replace('.', ',') : s; }
function percent(s) { return comma() ? s + ' %' : s + '%'; }
// quoted title: « … » in French, „…“ in German, «…» in Spanish, “…” in English
function quote(s) { return LANG === 'fr' ? '« ' + s + ' »' : LANG === 'de' ? '„' + s + '“' : LANG === 'es' ? '«' + s + '»' : '“' + s + '”'; }
// texts of the page (text nodes, title, placeholder, aria-label, {ROW} templates): translated once, before build()
function translateDom(root) {
    if (LANG === 'en') { return; }
    var walker = document.createTreeWalker(root, NodeFilter.SHOW_TEXT, { acceptNode: function (n) { var p = n.parentNode && n.parentNode.nodeName; return p === 'SCRIPT' || p === 'STYLE' ? NodeFilter.FILTER_REJECT : NodeFilter.FILTER_ACCEPT; } });
    var n, nodes = [];
    while ((n = walker.nextNode())) { nodes.push(n); }
    nodes.forEach(function (x) {
        var raw = x.nodeValue, key = raw.trim(), at = raw.indexOf(key);
        if (key && t(key) !== key) { x.nodeValue = raw.slice(0, at) + t(key) + raw.slice(at + key.length); }
    });
    root.querySelectorAll('[title],[placeholder],[aria-label],[data-tpl]').forEach(function (e) {
        ['title', 'placeholder', 'aria-label', 'data-tpl'].forEach(function (a) { var v = e.getAttribute(a); if (v && t(v) !== v) { e.setAttribute(a, t(v)); } });
    });
}
function loadLanguage() {
    return api('GET', 'I18n?lang=' + encodeURIComponent(CLIENT_LANG)).then(function (r) {
        if (r && /^(fr|en|de|es)$/.test(r.lang)) { LANG = r.lang; DICT = r.dict || {}; }
    }, function () { /* server unreachable: English */ }).then(function () {
        // region of the browser when it goes with the language (de-AT, es-MX, en-GB…), otherwise the default one
        LOCALE = new RegExp('^' + LANG + '(-|$)', 'i').test(CLIENT_LANG) ? CLIENT_LANG : { fr: 'fr-FR', en: 'en-US', de: 'de-DE', es: 'es-ES' }[LANG];
        page.setAttribute('lang', LANG);
        // wiki documentation: French pages "…-fr", English otherwise
        if (LANG === 'fr') { $('#rpLinkDocs').setAttribute('href', $('#rpLinkDocs').getAttribute('href') + '/Accueil-fr'); }
    });
}

export { LANG, LOCALE, comma, dec, fixed, loadLanguage, percent, quote, t, tf, translateDom };
