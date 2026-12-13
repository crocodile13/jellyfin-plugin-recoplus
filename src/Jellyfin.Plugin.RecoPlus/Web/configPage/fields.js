import { BOLD, boldApply, boldLabel } from './boldness.js';
import { checkCountries, fillCountrySelects } from './countries.js';
import { applyWhen } from './greying.js';
import { dec, fixed, percent, quote, t, tf } from './i18n.js';
import { SECS, foldBoxes, mainSection, secTitle, sectionsFill, sectionsRead } from './sections.js';
import { F, fid, src } from './settings.js';
import { globalOptions, refreshTokens, tokenField } from './tokens.js';
import { $, el, numberOf, page } from './util.js';

var lastCfg = null;
// the configuration last loaded or saved (what "Save" compares with, the language before saving)
function setLastCfg(cfg) { lastCfg = cfg; }

// "{ROW}" = current title of the main section (the first active ranking section carrying the pinned titles)
function rowName() {
    var m = mainSection();
    return quote(m ? secTitle(m) : t('For you'));
}
function fillTpl(t) { return t.replace(/\{ROW\}/g, rowName()); }
function tpl(e, text, attr) {
    if (!/\{ROW\}/.test(String(text))) { if (attr) { e.setAttribute(attr, text); } else { e.textContent = text; } return e; }
    e.setAttribute(attr ? 'data-tpl-' + attr : 'data-tpl', text);
    return e;
}
function applyTpl() {
    page.querySelectorAll('[data-tpl]').forEach(function (e) { e.textContent = fillTpl(e.getAttribute('data-tpl')); });
    page.querySelectorAll('[data-tpl-aria-label]').forEach(function (e) { e.setAttribute('aria-label', fillTpl(e.getAttribute('data-tpl-aria-label'))); });
}
// Experimental settings: without a gain proven by a measurement (engine rule: "without a proven gain, off or neutral"),
// kept for whoever wants to try. A badge beside the label, the reason in the help bubble; removed from this list
// once measured (CLAUDE.md, charter: experimental settings). An experimental option of a list says it in its
// label ("(experimental)").
var EXPERIMENTAL = {
    SectionDiversity: 'bench of December 6, 2026: small differences, both ways',
    DiversityPercent: 'bench of December 6, 2026: small differences, both ways',
    QualityShare: 'awaiting a second TMDb survey to confirm the gain',
    KeepShare: 'awaiting a second TMDb survey to confirm the gain',
    WOrigin: 'on with a cautious weight, measured only on simulated accounts; to be reviewed on real histories',
    OtherVersionPercent: 'detection measured only on chosen cases (the test library has no remake); effect not yet measured on real histories',
    OtherVersionUnlessBetter: 'detection measured only on chosen cases (the test library has no remake); effect not yet measured on real histories',
};
function markExp(f, at) {
    if (EXPERIMENTAL[f[0]] && at) { at.appendChild(el('span', { 'class': 'rp-exp' }, t('experimental'))); }
}
// setting carrying the badge: hidden outside experimental mode (the card or the whole cell, fine settings included)
function tagExp(root) {
    root.querySelectorAll('.rp-exp').forEach(function (b) {
        var c = b.closest('.rp-factorcell') || b.closest('.rp-field');
        if (c) { c.classList.add('rp-is-exp'); }
    });
}
function control(f, id) {
    var type = f[2], box, input, out = null;
    if (type === 'bool') {
        box = el('div', { 'class': 'checkboxContainer' });
        var lab = el('label');
        input = el('input', { type: 'checkbox', is: 'emby-checkbox', id: id });
        lab.appendChild(input);
        lab.appendChild(tpl(el('span'), t(f[1])));
        box.appendChild(lab);
    } else if (type.indexOf('enum:') === 0) {
        box = el('div', { 'class': 'selectContainer' });
        box.appendChild(tpl(el('label', { 'class': 'selectLabel', 'for': id }), t(f[1])));
        input = el('select', { is: 'emby-select', id: id });
        type.substring(5).split(',').forEach(function (o) { var kv = o.split('='), opt = el('option', { value: kv[0] }, t(kv[1])); if (/\(experimental\)/.test(kv[1])) { opt.setAttribute('data-exp', '1'); } input.appendChild(opt); });
        box.appendChild(input);
    } else if (type === 'share' || type === 'pct') {
        box = el('div', { 'class': 'inputContainer' });
        box.classList.add('rp-slider');
        var head = el('div', { 'class': 'rp-slider-head' });
        head.appendChild(tpl(el('label', { 'class': 'inputLabel', 'for': id }), t(f[1])));
        out = el('output', { 'class': 'rp-slider-value', id: id + '_val', 'for': id });
        head.appendChild(out);
        box.appendChild(head);
        input = el('input', { type: 'range', id: id, step: f[4], min: f[5], max: f[6] });
        box.appendChild(input);
    } else {
        box = el('div', { 'class': 'inputContainer' });
        box.appendChild(tpl(el('label', { 'class': 'inputLabel', 'for': id }), t(f[1])));
        var a = { is: 'emby-input', id: id, type: type === 'text' ? 'text' : 'number' };
        if (type !== 'text') { a.step = f[4]; a.min = f[5]; a.max = f[6]; }
        input = el('input', a);
        box.appendChild(input);
    }
    markExp(f, type === 'bool' ? lab : box.querySelector('.selectLabel, .inputLabel'));
    return { box: box, input: input, out: out };
}
function tip(f) {
    var def = f[9] ? dec(t(f[9])) : '';
    var text = t(f[3]) + (def ? ' ' + (f[2] === 'factor' ? tf('Evaluated value (×1): {0}.', def) : tf('Default: {0}.', def)) : '')
        + (EXPERIMENTAL[f[0]] ? ' ' + tf('Experimental: {0}.', t(EXPERIMENTAL[f[0]])) : '');
    var b = tpl(el('span', { 'class': 'rp-tip', tabindex: '0', role: 'note' }, '?'), text, 'aria-label');
    b.appendChild(tpl(el('span', { 'class': 'rp-bubble' }), text));
    return b;
}

// Factor: switch + strength. Saved value = evaluated value × strength, or 0 if off.
var LEVELS = [[0.45, 'much weakened'], [0.85, 'weakened'], [1.15, 'normal'], [1.75, 'strengthened'], [99, 'much strengthened']];
function multText(m) {
    for (var i = 0; i < LEVELS.length; i++) { if (m < LEVELS[i][0]) { return '×' + fixed(m, 2) + ' · ' + t(LEVELS[i][1]); } }
    return '';
}
function factorUi(f) {
    var id = fid(f), row = el('div', { 'class': 'rp-field rp-factor' });
    var lab = el('label', { 'class': 'checkboxContainer' });
    lab.appendChild(el('input', { type: 'checkbox', is: 'emby-checkbox', id: id + '_on' }));
    lab.appendChild(tpl(el('span'), t(f[1])));
    markExp(f, lab);
    var range = el('input', { type: 'range', id: id, min: '0.25', max: String(f[6]), step: '0.05', value: '1', 'aria-label': tf('Strength: {0}', t(f[1])) });
    var m = el('span', { 'class': 'rp-mult' });
    var sync = function () {
        var on = $('#' + id + '_on').checked;
        range.disabled = !on;
        row.classList.toggle('off', !on);
        // factor off: its slider and its value are inactive (screen readers, contrast), not its switch
        if (on) { m.removeAttribute('aria-disabled'); } else { m.setAttribute('aria-disabled', 'true'); }
        m.textContent = on ? multText(parseFloat(range.value)) : t('off');
    };
    row.__sync = sync;
    row.appendChild(lab); row.appendChild(range); row.appendChild(m); row.appendChild(tip(f));
    // only a user action changes the saved value (the slider rounds to the 0.05 step)
    lab.querySelector('input').addEventListener('change', function () { row.__touched = true; sync(); });
    range.addEventListener('input', function () { row.__touched = true; sync(); });
    return row;
}

// fine settings of a factor (group "fx_Factor"): under it, at the expert level except those tuned often
var FX_LEVEL = { AbandonWeight: '2', RequestWeight: '2' };
// share, dose (slider): value shown beside the label, as a percentage
function sliderText(f, x) {
    var n = Number(x);
    if (!isFinite(n)) { return ''; }
    return f[2] === 'pct' ? percent(String(Math.round(n))) : percent(String(Math.round(n * 100)));
}
function build() {
    // factors first, each in its cell with the room for its fine settings, filled afterwards
    F.forEach(function (f) {
        if (f[2] !== 'factor') { return; }
        var cell = el('div', { 'class': 'rp-factorcell' });
        cell.appendChild(factorUi(f));
        if (F.some(function (x) { return x[7] === 'fx_' + f[0]; })) {
            cell.appendChild(el('div', { 'class': 'rp-grid rp-src-adv', 'data-level': FX_LEVEL[f[0]] || '3', 'data-fields': 'fx_' + f[0] }));
        }
        page.querySelector('[data-fields="' + f[7] + '"]').appendChild(cell);
    });
    F.forEach(function (f) {
        var host = page.querySelector('[data-fields="' + f[7] + '"]');
        var id = fid(f), type = f[2], wrap = el('div', { 'class': 'rp-field' }), inner;
        if (type === 'factor') { return; }
        if (type === 'tokens' || type === 'countries') {
            wrap.appendChild(tokenField({ id: id, label: t(f[1]), empty: type === 'countries' && f[9] ? dec(t(f[9])) : '', options: (function (k) { return function () { return globalOptions(k); }; })(f[0]),
                onChange: function () { wrap.__touched = true; if (type === 'countries') { checkCountries(); touch(id); } } }));
            if (f[3]) { wrap.appendChild(tip(f)); }
            host.appendChild(wrap);
            return;
        }
        if (type === 'slider') {
            inner = el('div', { 'class': 'inputContainer' });
            inner.classList.add('rp-slider');
            inner.appendChild(tpl(el('label', { 'class': 'inputLabel', 'for': id }), t(f[1])));
            inner.appendChild(el('input', { type: 'range', id: id, step: f[4], min: f[5], max: f[6] }));
            var ends = el('div', { 'class': 'rp-slider-ends' });
            ends.appendChild(el('span', null, t('cautious')));
            ends.appendChild(el('output', { id: id + '_lbl' }));
            ends.appendChild(el('span', null, t('bold')));
            inner.appendChild(ends);
        } else if (type === 'share' || type === 'pct') {
            var cs = control(f, id);
            inner = cs.box;
            // only a user action changes the saved value (the slider rounds to its step)
            cs.input.addEventListener('input', (function (ff, w, o, r) { return function () { w.__touched = true; o.textContent = sliderText(ff, r.value); }; })(f, wrap, cs.out, cs.input));
        } else if (type === 'country') {
            // a country among those the server knows (list received with the status); empty = the default value
            inner = el('div', { 'class': 'selectContainer' });
            inner.appendChild(tpl(el('label', { 'class': 'selectLabel', 'for': id }), t(f[1])));
            inner.appendChild(el('select', { is: 'emby-select', id: id, 'data-default': dec(t(f[9])) }));
        } else {
            var cg = control(f, id);
            inner = cg.box;
            if (type === 'text' && f[9]) { cg.input.placeholder = dec(t(f[9])); }   // empty field = default value, shown as a placeholder
        }
        wrap.appendChild(inner);
        if (f[3]) { wrap.appendChild(tip(f)); }
        host.appendChild(wrap);
    });
    foldBoxes();
    $('#rp_c_ExtendedBoldness').addEventListener('input', function () { boldApply(); boldLabel(); });
    BOLD.forEach(function (b) { $('#rp_c_' + b[0]).addEventListener('input', boldLabel); });
    applyTpl();
}
// Settings without effect in the current configuration: greyed, with the reason (their value is kept and saved).
// A reason common to a whole box is said once, at the top of the box.
var EL = {};
function byId(id) { return Object.prototype.hasOwnProperty.call(EL, id) ? EL[id] : (EL[id] = $('#' + id)); }
// ---- reactivity (signals of ui.js): each field is a signal (a version, bumped when it changes), read by v() and
// on(); the sections and the status received are signals too. A rule that reads them through these readers is
// rerun by itself when one changes: what to refresh is derived, never listed by hand.
var FIELD_SIG = {};
function sig() { return window.RecoPlusUi && window.RecoPlusUi.signals; }
function fieldSig(id) { var S = sig(); return S ? (FIELD_SIG[id] || (FIELD_SIG[id] = S.signal('field:' + id, 0))) : null; }
function touch(id) { var x = fieldSig(id); if (x) { x.set(x.peek() + 1); } }
function touchAll() { var S = sig(); if (S) { S.batch(function () { Object.keys(FIELD_SIG).forEach(touch); }); } }
var SECS_SIG = null, STATUS_SIG = null;
function sharedSignals(S) { SECS_SIG = SECS_SIG || S.signal('sections', 0); STATUS_SIG = STATUS_SIG || S.signal('countries', 0); }
function secsRead() { if (SECS_SIG) { SECS_SIG.get(); } return SECS; }
function secsTouch() { if (SECS_SIG) { SECS_SIG.set(SECS_SIG.peek() + 1); } }
function statusTouch() { if (STATUS_SIG) { STATUS_SIG.set(STATUS_SIG.peek() + 1); } }
function v(id) { var x = fieldSig(id); if (x) { x.get(); } var e = byId(id); return e ? e.value : null; }
function on(id) { var x = fieldSig(id); if (x) { x.get(); } var e = byId(id); return !!(e && e.checked); }
var BY = {};
F.forEach(function (f) { BY[f[0]] = f; });
function fOf(name) { return BY[name]; }
function idOf(name) { var f = fOf(name); return f ? fid(f) : ''; }
// a countries field is read from its tokens, not its value: its signal is read here (v() is not called)
function val(name) { var f = fOf(name); if (f && f[2] === 'countries') { var x = fieldSig(fid(f)); if (x) { x.get(); } return countriesOf(byId(fid(f))); } return v(idOf(name)); }
// value of a country token field: the one received as long as it is not touched, otherwise the tokens separated by commas
function countriesOf(e) {
    var holder = e && e.closest('.rp-field');
    if (!holder) { return ''; }
    return holder.__touched ? e.closest('.rp-tokens').__get().join(',') : (holder.__orig || '');
}
function sw(name) { var f = fOf(name); return !!f && on(fid(f) + (f[2] === 'factor' ? '_on' : '')); }
function num(name) { return numberOf(val(name) || '0', 'num'); }
function fill(cfg) {
    setLastCfg(cfg);
    F.forEach(function (f) {
        var e = $('#' + fid(f)), v = src(cfg, f)[f[0]];
        if (f[2] === 'tokens') {
            var list = Array.isArray(v) ? v : [];
            if (f[0] === 'ExcludedUsers' || f[0] === 'ActivityAccounts') { list = list.map(function (x) { return String(x).replace(/-/g, ''); }); }
            e.closest('.rp-tokens').__set(list);
            return;
        }
        if (f[2] === 'countries') {
            // "*" or codes separated by commas; the notation received is kept as it is as long as it is not touched
            var holder = e.closest('.rp-field');
            holder.__orig = v == null ? '' : String(v);
            holder.__touched = false;
            e.closest('.rp-tokens').__set(holder.__orig.split(/[\s,;]+/).filter(Boolean));
            return;
        }
        if (f[2] === 'country') { e.__value = e.__orig = v == null ? '' : String(v); fillCountrySelects(); return; }
        if (f[2] === 'factor') {
            var w = Number(v), on = isFinite(w) && w > 0;
            $('#' + fid(f) + '_on').checked = on;
            var ratio = on ? w / f[10] : 1;
            // a value outside the slider (calibration, older configuration) widens it: never silently truncated
            e.max = String(Math.max(f[6], Math.ceil(ratio * 20) / 20));
            e.min = String(Math.min(0.25, Math.floor(ratio * 20) / 20 || 0.25));
            e.value = String(on ? ratio : 1);
            var fr = e.closest('.rp-factor');
            fr.__orig = on ? w : 0;
            fr.__touched = false;
            e.closest('.rp-factor').__sync();
            return;
        }
        if (f[2] === 'share' || f[2] === 'pct') {
            var sw0 = e.closest('.rp-field');
            sw0.__orig = v === null || v === undefined ? NaN : Number(v);
            sw0.__touched = false;
            e.value = isFinite(sw0.__orig) ? String(sw0.__orig) : e.value;
            $('#' + fid(f) + '_val').textContent = sliderText(f, isFinite(sw0.__orig) ? sw0.__orig : e.value);
            return;
        }
        if (f[2] === 'bool') { e.checked = v === undefined || v === null ? /^on(\|feminine)?$/.test(f[9] || '') : !!v; }   // absent: its default
        else if (f[2].indexOf('enum:') === 0 && (v === null || v === undefined)) { e.selectedIndex = 0; }   // setting absent: default value (the first)
        else { e.value = v === null || v === undefined ? '' : v; }
    });
    $('#rpCalMethod').value = cfg.CalibrationMethod || 'ChoiceModel';
    refreshTokens();
    applyTpl();
    sectionsFill(cfg);
    applyWhen();
    applyTpl();
    boldLabel();
}

function read(cfg) {
    F.forEach(function (f) {
        var dst = src(cfg, f);
        var e = $('#' + fid(f));
        if (f[2] === 'tokens') { dst[f[0]] = e.closest('.rp-tokens').__get(); return; }
        if (f[2] === 'countries') { dst[f[0]] = countriesOf(e); return; }
        // same country as the one received ("fr" shown "FR"): the value received, as it is
        if (f[2] === 'country') { dst[f[0]] = e.__orig !== undefined && e.value === String(e.__orig).toUpperCase() ? e.__orig : e.value; return; }
        if (f[2] === 'factor') {
            var row = e.closest('.rp-factor');
            var on = $('#' + fid(f) + '_on').checked;
            dst[f[0]] = !on ? 0 : (!row.__touched && row.__orig > 0 ? row.__orig : Math.round(f[10] * parseFloat(e.value) * 10000) / 10000);
            return;
        }
        if (f[2] === 'share' || f[2] === 'pct') {
            var sw1 = e.closest('.rp-field');
            var x = !sw1.__touched && isFinite(sw1.__orig) ? sw1.__orig : parseFloat(e.value);
            dst[f[0]] = isNaN(x) ? 0 : (f[2] === 'pct' ? Math.round(x) : x);
            return;
        }
        if (f[2] === 'bool') { dst[f[0]] = e.checked; }
        else if (f[2].indexOf('enum:') === 0 && /^\d+$/.test(e.value)) { dst[f[0]] = parseInt(e.value, 10); }
        else if (f[2] === 'int' || f[2] === 'slider' || f[2] === 'num') { dst[f[0]] = numberOf(e.value, f[2] === 'num' ? 'num' : 'int'); }
        else { dst[f[0]] = String(e.value).trim(); }
    });
    sectionsRead(cfg);
}

export { STATUS_SIG, applyTpl, build, control, fOf, fill, idOf, lastCfg, num, on, read, secsRead, secsTouch, setLastCfg, sharedSignals, sig, sliderText, statusTouch, sw, tagExp, tip, touch, touchAll, v, val };
