import { STATUS_SIG, idOf, touch, v, val } from './fields.js';
import { LANG, tf } from './i18n.js';
import { F, fid } from './settings.js';
import { COUNTRIES } from './status.js';
import { $, el, sortByLabel } from './util.js';

function countryName(c) { try { var n = new Intl.DisplayNames([LANG], { type: 'region' }).of(c); return n && n !== c ? n + ' (' + c + ')' : c; } catch (e) { return c; } }
function countryOptions() { return (COUNTRIES || []).map(function (c) { return { value: c, label: countryName(c) }; }); }
// country lists: filled when the server's list arrives; the chosen value is kept, even unknown
function fillCountrySelects() {
    F.forEach(function (f) {
        if (f[2] !== 'country') { return; }
        var sel = $('#' + fid(f)), cur = sel.__value !== undefined ? sel.__value : sel.value;
        sel.innerHTML = '';
        sel.appendChild(el('option', { value: '' }, sel.getAttribute('data-default')));
        var opts = sortByLabel(countryOptions());
        if (cur && !opts.some(function (o) { return o.value === String(cur).toUpperCase(); })) { opts.unshift({ value: cur, label: cur }); }
        opts.forEach(function (o) { sel.appendChild(el('option', { value: o.value }, o.label)); });
        sel.value = cur && opts.some(function (o) { return o.value === cur; }) ? cur : String(cur || '').toUpperCase();
        sel.__value = undefined;
        touch(sel.id);   // value written without an event
    });
}
function countryOk(v) { v = String(v || '').trim().toUpperCase(); return !!v && !!COUNTRIES && COUNTRIES.indexOf(v) >= 0; }
// country notation: "*" (international) or codes separated by commas; returns the unknown codes
function badCodes(v) {
    v = String(v || '').trim();
    if (!v || v === '*' || /^international$/i.test(v) || !COUNTRIES) { return []; }
    return v.split(/[\s,;]+/).filter(function (c) { return c && !countryOk(c); });
}
function specOk(v) { if (STATUS_SIG) { STATUS_SIG.get(); } v = String(v || '').trim(); return !!v && !!COUNTRIES && badCodes(v).length === 0; }
function checkCountries() {
    ['Region', 'RegionFallback', 'RatingCountry'].forEach(function (name) {
        var id = idOf(name), input = id && $('#' + id);
        if (!input) { return; }
        var holder = input.closest('.rp-field'), note = holder && holder.querySelector(':scope > .rp-badcode');
        var v = String(val(name) || '').trim();
        var codes = name === 'Region' ? badCodes(v) : (!!COUNTRIES && v && !countryOk(v) ? [v] : []);
        var bad = codes.length > 0;
        if (bad && !note) { note = el('div', { 'class': 'rp-badcode ko' }); holder.appendChild(note); }
        if (note) { note.textContent = bad ? tf('Unknown country code: {0} (two ISO letters, e.g. US, GB, CA, FR).', codes.join(', ')) : ''; note.classList.toggle('rp-hidden', !bad); }
    });
}

export { checkCountries, countryOptions, fillCountrySelects, specOk };
