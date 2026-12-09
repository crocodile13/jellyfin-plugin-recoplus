import { t, tf } from './i18n.js';
import { renderSections, secBody, secChanged } from './section-cards.js';
import { SECS, SF, secTitle, sfShows } from './sections.js';
import { $, el } from './util.js';

// Edit several sections: cards are ticked (one by one, or all at once), an editor shows the settings they all
// have (common value, or "different values"). Each setting says whether it is unchanged or changed; only what
// changed is applied, to all of them, and only on a click on "Apply" (then Save, like the rest). Token filters:
// add or remove, never replace. Leaving the mode with changes not applied asks first.
var BULK = null;   // null: mode off; otherwise { ids: ticked sections, dirty: changes not applied, done: sections just applied }
var BULK_SKIP = ['Title', 'TitleMovies', 'TitleSeries'];   // specific to each section: not edited together
function bulkPick(ids, on) {
    BULK.ids = BULK.ids.filter(function (x) { return ids.indexOf(x) < 0; });
    if (on) { BULK.ids = BULK.ids.concat(ids); }
    renderSections();
}
function bulkMode(on) {
    if (!on && BULK && BULK.dirty && !window.confirm(t('Leave without applying the changes made to the chosen sections?'))) { return; }
    BULK = on ? { ids: [] } : null;
    $('#rpBulk').querySelector('span').textContent = on ? t('Finish editing together') : t('Edit several sections');
    renderSections();
}
// "Select all": checked when every section is, mixed when some are; a click selects all, or none when all were
function bulkAll(bar) {
    var n = SECS.filter(function (c) { return BULK.ids.indexOf(c.Id) >= 0; }).length;
    var box = el('div', { 'class': 'checkboxContainer' }), lab = el('label');
    var cb = el('input', { type: 'checkbox', is: 'emby-checkbox', id: 'rpBulkAll' });
    cb.checked = n > 0 && n === SECS.length;
    cb.indeterminate = n > 0 && n < SECS.length;
    cb.addEventListener('change', function () { BULK.ids = cb.checked ? SECS.map(function (c) { return c.Id; }) : []; renderSections(); });
    lab.appendChild(cb);
    lab.appendChild(el('span', {}, t('Select all')));
    box.appendChild(lab);
    bar.appendChild(box);
    bar.appendChild(el('span', { 'class': 'fieldDescription', role: 'status' }, tf('{0} of {1} sections chosen', n, SECS.length)));
}
function same(a, b) { return JSON.stringify(a) === JSON.stringify(b); }
function lowSet(list) { return (list || []).map(function (x) { return String(x).toLowerCase(); }).sort(); }
// The chosen sections seen as one virtual section: a setting's common value, otherwise nothing (said "different values"
// on screen); a token filter holds every token present, with how many sections have each. start: the values shown first.
function bulkModel(picked) {
    var V = { Id: 'bulk', __bulk: true, __partial: {} }, start = {}, differ = {};
    SF.forEach(function (f) {
        var k = f[0], vals = picked.map(function (c) { return c[k]; });
        if (f[2] === 'tokens') {
            var counts = {}, union = [];
            vals.forEach(function (list) { (list || []).forEach(function (x) { var l = String(x).toLowerCase(); if (!counts[l]) { counts[l] = 0; union.push(x); } counts[l]++; }); });
            V[k] = union.slice();
            start[k] = union.slice();
            V.__partial[k] = { counts: counts, total: picked.length };
            return;
        }
        var common = vals.every(function (v) { return same(v, vals[0]); });
        V[k] = common ? vals[0] : undefined;
        start[k] = V[k];
        if (!common) { differ[k] = true; }
    });
    return { V: V, start: start, differ: differ };
}
// The changed settings written into each chosen section: a value replaces theirs; a token filter only gains the tokens
// added and loses those removed, the others each section had stay.
function bulkApply(picked, M, keys) {
    var low = function (list) { return (list || []).map(function (x) { return String(x).toLowerCase(); }); };
    keys.forEach(function (k) {
        var f = SF.filter(function (x) { return x[0] === k; })[0];
        if (f[2] !== 'tokens') {
            picked.forEach(function (c) { c[k] = JSON.parse(JSON.stringify(M.V[k])); });
            return;
        }
        var now = M.V[k] || [], removed = low(M.start[k]).filter(function (x) { return low(now).indexOf(x) < 0; });
        var added = now.filter(function (x) { return low(M.start[k]).indexOf(String(x).toLowerCase()) < 0; });
        picked.forEach(function (c) {
            var list = (c[k] || []).filter(function (x) { return removed.indexOf(String(x).toLowerCase()) < 0; });
            added.forEach(function (x) { if (low(list).indexOf(String(x).toLowerCase()) < 0) { list.push(x); } });
            c[k] = list;
        });
    });
}
// A setting whose chosen sections differ says so in its field, without choosing one of their values: a mixed checkbox,
// a first option of the list, a slider's value text, an empty field's placeholder.
function showDifferent(body, differ) {
    Object.keys(differ).forEach(function (k) {
        var e = body.querySelector('#rp_s_bulk_' + k);
        if (!e) { return; }
        if (e.type === 'checkbox') { e.indeterminate = true; }
        else if (e.tagName === 'SELECT') { var o = el('option', { value: '' }, t('different values')); e.insertBefore(o, e.firstChild); e.value = ''; }
        else if (e.type === 'range') { var out = body.querySelector('#rp_s_bulk_' + k + '_val'); if (out) { out.textContent = t('different'); } }
        else { e.value = ''; e.placeholder = t('different values'); }
    });
}
function renderBulk() {
    var host = $('#rpBulkHost'), bar = $('#rpBulkPick');
    if (!host || !bar) { return; }
    host.innerHTML = '';
    bar.innerHTML = '';
    if (!BULK) { return; }
    bulkAll(bar);
    var picked = SECS.filter(function (c) { return BULK.ids.indexOf(c.Id) >= 0; });
    BULK.dirty = false;
    if (picked.length < 2) {
        host.appendChild(el('p', { 'class': 'fieldDescription' }, t('Tick at least two sections to edit them together.')));
        return;
    }
    var box = el('div', { 'class': 'rp-section rp-bulk', role: 'region', 'aria-labelledby': 'rp_bulk_title' });
    var head = el('div', { 'class': 'rp-section-head' });
    head.appendChild(el('div', { 'class': 'rp-section-title rp-section-name', id: 'rp_bulk_title' }, tf('Edit {0} sections: {1}', picked.length, picked.map(secTitle).join(' · '))));
    box.appendChild(head);
    host.appendChild(box);
    var M = bulkModel(picked), V = M.V, start = M.start, differ = M.differ;
    var body = el('div', { 'class': 'rp-section-body' });
    secBody(V, body, function (f) { return BULK_SKIP.indexOf(f[0]) < 0 && picked.every(function (c) { return sfShows(c, f); }); });
    box.appendChild(body);
    showDifferent(body, differ);
    var changed = function (k) {
        var f = SF.filter(function (x) { return x[0] === k; })[0];
        if (!f) { return false; }
        return f[2] === 'tokens' ? !same(lowSet(V[k]), lowSet(start[k])) : V[k] !== undefined && !same(V[k], start[k]);
    };
    // each setting says whether "Apply" will change it
    var states = {};
    body.querySelectorAll('[data-key]').forEach(function (h) {
        var k = h.getAttribute('data-key'), lab = h.querySelector('.selectLabel, .inputLabel, .checkboxContainer label, label');
        if (!lab || states[k]) { return; }
        states[k] = lab.appendChild(el('span', { 'class': 'rp-bulkstate' }, t('unchanged')));
    });
    var apply = el('button', { is: 'emby-button', type: 'button', 'class': 'raised button-submit' });
    apply.appendChild(el('span', {}, t('Apply to the chosen sections')));
    var cancel = el('button', { is: 'emby-button', type: 'button', 'class': 'raised' }); cancel.appendChild(el('span', {}, t('Cancel')));
    var refresh = function () {
        var dirty = Object.keys(states).filter(changed);
        Object.keys(states).forEach(function (k) {
            var on = dirty.indexOf(k) >= 0;
            states[k].textContent = on ? t('changed') : t('unchanged');
            states[k].classList.toggle('rp-bulkstate-on', on);
        });
        BULK.dirty = dirty.length > 0;
        apply.disabled = cancel.disabled = !BULK.dirty;
        return dirty;
    };
    // every change of the virtual section (a field, a token added or removed) says what "Apply" will change
    V.__changed = function () {
        var note = box.querySelector('.rp-bulkdone');
        if (note) { note.remove(); }
        refresh();
    };
    // a field of different values emptied again (or "different values" chosen again): left unchanged
    ['input', 'change'].forEach(function (ev) {
        body.addEventListener(ev, function (e) {
            var h = e.target.closest && e.target.closest('[data-key]'), k = h && h.getAttribute('data-key');
            if (k && differ[k] && (e.target.tagName === 'SELECT' || e.target.type === 'text' || e.target.type === 'number') && e.target.value === '') { V[k] = undefined; refresh(); }
        });
    });
    apply.addEventListener('click', function () {
        bulkApply(picked, M, refresh());
        BULK.done = picked.length;
        secChanged(null, 'all');
    });
    cancel.addEventListener('click', function () { renderSections(); });
    var row = el('div', { 'class': 'rp-row' });
    row.appendChild(apply);
    row.appendChild(cancel);
    box.appendChild(row);
    if (BULK.done) {
        box.appendChild(el('p', { 'class': 'fieldDescription rp-bulkdone', role: 'status' }, tf('Applied to {0} sections: Save to keep it.', BULK.done)));
        BULK.done = 0;
    }
    refresh();
}

export { BULK, bulkMode, bulkPick, renderBulk };
