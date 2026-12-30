import { t, tf } from './i18n.js';
import { renderSections, secBody, secChanged } from './section-cards.js';
import { SECS, SF, secTitle, sfShows } from './sections.js';
import { $, copy, el } from './util.js';

// Edit several sections: cards are ticked (one by one, or all at once), an editor shows the settings they all
// have (common value, or "different values"). Each setting says whether it is unchanged or changed; only what
// changed is applied, to all of them, and only on a click on "Apply" (then Save, like the rest). Token filters:
// add or remove, never replace. Leaving the mode with changes not applied asks first.
// null: mode off; otherwise { ids: ticked sections, pending: changes not applied, by setting (kept when the choice of
// sections changes), dirty: there are some, apply: writes them (null without an editor), done: sections just applied }
var BULK = null;
var BULK_SKIP = ['Title', 'TitleMovies', 'TitleSeries'];   // specific to each section: not edited together
function bulkPick(ids, on) {
    BULK.ids = BULK.ids.filter(function (x) { return ids.indexOf(x) < 0; });
    if (on) { BULK.ids = BULK.ids.concat(ids); }
    renderSections();
}
function bulkMode(on) {
    if (!on && BULK && BULK.dirty && !window.confirm(t('Leave without applying the changes made to the chosen sections?'))) { return; }
    BULK = on ? { ids: [], pending: {} } : null;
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
// The chosen sections seen as one virtual section: a setting's common value, otherwise nothing (said "different values"
// on screen); a token filter holds every token present, with how many sections have each. start: the values shown first.
function bulkModel(picked) {
    var V = { Id: 'bulk', __bulk: true, __partial: {} }, start = {}, differ = {}, some = {};
    SF.forEach(function (f) {
        var k = f[0], vals = picked.map(function (c) { return c[k]; });
        if (f[2] === 'tokens') {
            var counts = {}, union = [];
            vals.forEach(function (list) { (list || []).forEach(function (x) { var l = String(x).toLowerCase(); if (!counts[l]) { counts[l] = 0; union.push(x); } counts[l]++; }); });
            V[k] = union.slice();
            start[k] = union.slice();
            V.__partial[k] = { counts: counts, total: picked.length };
            // held by only some sections at first: typed again, a token goes to all of them
            some[k] = union.filter(function (x) { return counts[String(x).toLowerCase()] < picked.length; });
            return;
        }
        var common = vals.every(function (v) { return same(v, vals[0]); });
        V[k] = common ? vals[0] : undefined;
        start[k] = V[k];
        if (!common) { differ[k] = true; }
    });
    return { V: V, start: start, differ: differ, some: some };
}
function low(list) { return (list || []).map(function (x) { return String(x).toLowerCase(); }); }
function without(list, others) { var o = low(others); return (list || []).filter(function (x) { return o.indexOf(String(x).toLowerCase()) < 0; }); }
function isTokens(k) { return SF.some(function (f) { return f[0] === k && f[2] === 'tokens'; }); }
// A change not applied yet, and the same change put back on the sections chosen now
function bulkChange(M, k) {
    if (!isTokens(k)) { return { value: M.V[k] }; }
    var part = M.V.__partial[k], spread = M.some[k].filter(function (x) { return part.counts[String(x).toLowerCase()] === part.total; });
    return { added: without(M.V[k], without(M.start[k], spread)), removed: without(M.start[k], M.V[k]) };
}
function bulkAgain(M, pending) {
    Object.keys(pending).forEach(function (k) {
        var p = pending[k];
        M.V[k] = p.added ? without(M.V[k], p.removed.concat(p.added)).concat(p.added) : p.value;
        (p.added || []).forEach(function (x) { M.V.__partial[k].counts[String(x).toLowerCase()] = M.V.__partial[k].total; });
        delete M.differ[k];
    });
}
// The changed settings written into each chosen section: a value replaces theirs; a token filter only gains the tokens
// added and loses those removed, the others each section had stay.
function bulkApply(picked, M, keys) {
    keys.forEach(function (k) {
        var p = bulkChange(M, k);
        picked.forEach(function (c) {
            if (!p.added) { c[k] = JSON.parse(JSON.stringify(p.value)); return; }
            var list = without(c[k], p.removed);
            c[k] = list.concat(without(p.added, list));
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
// each setting says whether "Apply" will change it: its label, by setting
function stateLabels(body) {
    var states = {};
    body.querySelectorAll('[data-key]').forEach(function (h) {
        var k = h.getAttribute('data-key'), lab = h.querySelector('.selectLabel, .inputLabel, .checkboxContainer label, label');
        if (!lab || states[k]) { return; }
        states[k] = lab.appendChild(el('span', { 'class': 'rp-bulkstate' }, t('unchanged')));
    });
    return states;
}
function renderBulk() {
    var host = $('#rpBulkHost'), bar = $('#rpBulkPick');
    if (!host || !bar) { return; }
    host.innerHTML = '';
    bar.innerHTML = '';
    if (!BULK) { return; }
    bulkAll(bar);
    var picked = SECS.filter(function (c) { return BULK.ids.indexOf(c.Id) >= 0; });
    BULK.dirty = Object.keys(BULK.pending).length > 0;
    BULK.apply = null;
    if (picked.length < 2) {
        host.appendChild(el('p', { 'class': 'fieldDescription' }, t('Tick at least two sections to edit them together.')));
        return;
    }
    var box = el('div', { 'class': 'rp-section rp-bulk', role: 'region', 'aria-labelledby': 'rp_bulk_title' });
    var head = el('div', { 'class': 'rp-section-head' });
    head.appendChild(el('div', { 'class': 'rp-section-title rp-section-name', id: 'rp_bulk_title' }, tf('Edit {0} sections: {1}', picked.length, picked.map(secTitle).join(' · '))));
    box.appendChild(head);
    host.appendChild(box);
    var M = bulkModel(picked), V = M.V, start = M.start, differ = copy(M.differ);
    bulkAgain(M, BULK.pending);
    var body = el('div', { 'class': 'rp-section-body' });
    secBody(V, body, function (f) { return BULK_SKIP.indexOf(f[0]) < 0 && picked.every(function (c) { return sfShows(c, f); }); });
    box.appendChild(body);
    showDifferent(body, M.differ);
    var changed = function (k) {
        var f = SF.filter(function (x) { return x[0] === k; })[0];
        if (!f) { return false; }
        var p = bulkChange(M, k);
        return p.added ? p.added.length + p.removed.length > 0 : V[k] !== undefined && !same(V[k], start[k]);
    };
    var states = stateLabels(body);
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
        BULK.pending = {};
        dirty.forEach(function (k) { BULK.pending[k] = bulkChange(M, k); });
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
    BULK.apply = function () {
        bulkApply(picked, M, refresh());
        BULK.pending = {};
        BULK.done = picked.length;
        secChanged(null, 'all');
    };
    apply.addEventListener('click', BULK.apply);
    cancel.addEventListener('click', function () { BULK.pending = {}; renderSections(); });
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
