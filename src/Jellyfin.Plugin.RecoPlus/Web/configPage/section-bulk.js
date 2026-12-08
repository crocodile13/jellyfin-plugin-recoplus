import { on, v } from './fields.js';
import { t, tf } from './i18n.js';
import { renderSections, secBody, secChanged } from './section-cards.js';
import { SECS, SF, secTitle, sfShows } from './sections.js';
import { $, el } from './util.js';

// Edit several sections: cards are ticked, an editor shows the settings they all have (common
// value, or "different values"); only what is touched is applied, to all of them, and only on a click on
// "Apply" (then Save, like the rest). Token filters: add or remove, never replace.
var BULK = null;   // null: mode off; otherwise { ids: ticked sections }
var BULK_SKIP = ['Title', 'TitleMovies', 'TitleSeries'];   // specific to each section: not edited together
var BULK_SETS = [['All', function () { return true; }], ['Current lists', function (c) { return c.Source === 'List'; }],
    ['Ranking', function (c) { return c.Source === 'Ranking'; }], ['Anchored', function (c) { return !!c.Anchored; }], ['None', function () { return false; }]];
function bulkPick(ids, on) {
    BULK.ids = BULK.ids.filter(function (x) { return ids.indexOf(x) < 0; });
    if (on) { BULK.ids = BULK.ids.concat(ids); }
    renderSections();
}
function bulkMode(on) {
    BULK = on ? { ids: [] } : null;
    $('#rpBulk').setAttribute('aria-pressed', on ? 'true' : 'false');
    $('#rpBulk').querySelector('span').textContent = on ? t('Finish editing together') : t('Edit several sections');
    renderSections();
}
function renderBulk() {
    var host = $('#rpBulkHost'), bar = $('#rpBulkPick');
    if (!host || !bar) { return; }
    host.innerHTML = '';
    bar.innerHTML = '';
    if (!BULK) { return; }
    // choice shortcuts
    bar.appendChild(el('span', { 'class': 'mute' }, t('Choose:')));
    BULK_SETS.forEach(function (x) {
        var b = el('button', { type: 'button', 'class': 'rp-linkbtn' }, t(x[0]));
        b.addEventListener('click', function () { BULK.ids = SECS.filter(x[1]).map(function (c) { return c.Id; }); renderSections(); });
        bar.appendChild(b);
    });
    var picked = SECS.filter(function (c) { return BULK.ids.indexOf(c.Id) >= 0; });
    var box = el('div', { 'class': 'rp-section rp-bulk', role: 'region', 'aria-labelledby': 'rp_bulk_title' });
    var head = el('div', { 'class': 'rp-section-head' });
    head.appendChild(el('div', { 'class': 'rp-section-title rp-section-name', id: 'rp_bulk_title' }, picked.length < 2
        ? t('Tick at least two sections to edit them together.')
        : tf('Edit {0} sections: {1}', picked.length, picked.map(secTitle).join(' · '))));
    box.appendChild(head);
    host.appendChild(box);
    if (picked.length < 2) { return; }
    // virtual section: common value, otherwise nothing (and "different values" on screen); tokens: all those present
    var V = { Id: 'bulk', __bulk: true }, partial = {}, initial = {}, differ = {}, touched = {};
    SF.forEach(function (f) {
        var k = f[0], vals = picked.map(function (c) { return c[k]; });
        if (f[2] === 'tokens') {
            var counts = {}, union = [];
            vals.forEach(function (list) { (list || []).forEach(function (x) { var l = String(x).toLowerCase(); if (!counts[l]) { counts[l] = 0; union.push(x); } counts[l]++; }); });
            V[k] = union.slice();
            initial[k] = union.slice();
            partial[k] = { counts: counts, total: picked.length };
            return;
        }
        var same = vals.every(function (v) { return JSON.stringify(v) === JSON.stringify(vals[0]); });
        V[k] = same ? vals[0] : undefined;
        if (!same) { differ[k] = true; }
    });
    V.__partial = partial;
    var body = el('div', { 'class': 'rp-section-body' });
    secBody(V, body, function (f) { return BULK_SKIP.indexOf(f[0]) < 0 && picked.every(function (c) { return sfShows(c, f); }); });
    box.appendChild(body);
    // different values: said, without choosing one
    Object.keys(differ).forEach(function (k) {
        var e = body.querySelector('#rp_s_bulk_' + k);
        if (!e) { return; }
        if (e.type === 'checkbox') { e.indeterminate = true; }
        else if (e.tagName === 'SELECT') { var o = el('option', { value: '' }, t('different values')); e.insertBefore(o, e.firstChild); e.value = ''; }
        else if (e.type === 'range') { var out = body.querySelector('#rp_s_bulk_' + k + '_val'); if (out) { out.textContent = t('different'); } }
        else { e.value = ''; e.placeholder = t('different values'); }
    });
    ['input', 'change'].forEach(function (ev) {
        body.addEventListener(ev, function (e) { var h = e.target.closest && e.target.closest('[data-key]'); if (h) { touched[h.getAttribute('data-key')] = true; } });
    });
    var apply = el('button', { is: 'emby-button', type: 'button', 'class': 'raised' });
    apply.classList.add('button-submit'); apply.appendChild(el('span', {}, t('Apply to the chosen sections')));
    var cancel = el('button', { is: 'emby-button', type: 'button', 'class': 'raised' }); cancel.appendChild(el('span', {}, t('Cancel')));
    apply.addEventListener('click', function () {
        Object.keys(touched).forEach(function (k) {
            var f = SF.filter(function (x) { return x[0] === k; })[0];
            if (!f) { return; }
            if (f[2] === 'tokens') {
                var low = function (list) { return list.map(function (x) { return String(x).toLowerCase(); }); };
                var now = V[k] || [], removed = low(initial[k]).filter(function (x) { return low(now).indexOf(x) < 0; });
                var added = now.filter(function (x) { return low(initial[k]).indexOf(String(x).toLowerCase()) < 0; });
                picked.forEach(function (c) {
                    var list = (c[k] || []).filter(function (x) { return removed.indexOf(String(x).toLowerCase()) < 0; });
                    added.forEach(function (x) { if (low(list).indexOf(String(x).toLowerCase()) < 0) { list.push(x); } });
                    c[k] = list;
                });
            } else if (V[k] !== undefined) {
                picked.forEach(function (c) { c[k] = JSON.parse(JSON.stringify(V[k])); });
            }
        });
        secChanged(null, 'all');
    });
    cancel.addEventListener('click', function () { renderSections(); });
    var row = el('div', { 'class': 'rp-row' });
    row.appendChild(apply);
    row.appendChild(cancel);
    box.appendChild(row);
}

export { BULK, bulkMode, bulkPick, renderBulk };
