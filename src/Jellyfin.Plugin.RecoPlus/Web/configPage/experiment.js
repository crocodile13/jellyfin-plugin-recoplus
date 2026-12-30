import { control, lastCfg, sliderText } from './fields.js';
import { fixed, t, tf } from './i18n.js';
import { SECS, SF, secTitle } from './sections.js';
import { users } from './status.js';
import { tokenField } from './tokens.js';
import { $, api, el, pct, when } from './util.js';

// ---- settings test (experiment mode): each account gets one value of a section setting, the home activity says which
// value works best. The server draws, measures and compares (Experiment/*); this box starts, follows, stops, keeps a value
// and undoes it. The form is built once (never rewritten while typing); the state is redrawn when the results change.
// the settings a test may vary: Experiments.Setting, in the same order (checked by web.test.mjs)
var EXP_KEYS = ['TasteShare', 'Rotation', 'DiversityPercent', 'MixEvery', 'DiscoverySlots'];
var reload = null, agreed = null, results = null, weeksNeeded = {}, seen = null, drawn = null, reason = '', form = {};
function fieldOf(key) { return SF.filter(function (f) { return f[0] === key; })[0]; }
// a share is typed in percent on the page, 0 to 1 on the server
function isShare(f) { return f[2] === 'share'; }
function shown(f, x) { return isShare(f) || f[2] === 'pct' ? sliderText(f, x) : String(x); }
function settingName(key) { var f = fieldOf(key); return f ? t(f[1]) : key; }
function sectionNames(ids) {
    return (ids || []).map(function (id) { var c = SECS.filter(function (x) { return x.Id === id; })[0]; return c ? secTitle(c) : tf('deleted section ({0})', id); }).join(', ');
}

// the values typed for the chosen setting: bounds and unit of that setting (its section field), emptied when it changes
function valueBounds() {
    var f = fieldOf(form.setting.value);
    form.values.forEach(function (v, i) {
        v.input.value = '';
        v.input.min = isShare(f) ? 0 : f[5];
        v.input.max = isShare(f) ? 100 : f[6];
        v.input.step = isShare(f) ? 5 : f[4];
        v.box.querySelector('.inputLabel').textContent = isShare(f) || f[2] === 'pct' ? tf('Value {0} (%)', i + 1) : tf('Value {0}', i + 1);
    });
    estimate();
}
function typedValues() {
    var f = fieldOf(form.setting.value);
    return form.values.map(function (v) { return v.input.value.trim() === '' ? NaN : Number(v.input.value.replace(',', '.')); })
        .filter(function (x) { return isFinite(x); }).map(function (x) { return isShare(f) ? x / 100 : x; });
}
// the pace of the sections chosen (none: all of them): a section seldom seen takes much longer than the whole home screen
function readPace() {
    var ids = form.sections.__get().join(',');
    return api('GET', 'Experiment/Results?sections=' + encodeURIComponent(ids)).then(function (r) {
        if (form.sections.__get().join(',') !== ids) { return; }   // changed since: the next answer counts
        weeksNeeded = (r && r.weeksNeeded) || {};
        estimate();
    }, function () {
        if (form.sections.__get().join(',') !== ids) { return; }
        weeksNeeded = {};
        estimate();
    });
}
// time a test would take at this server's pace, by groups compared (values, plus the control group)
function estimate() {
    var groups = Math.max(2, typedValues().length + (+form.holdout.input.value > 0 ? 1 : 0)), w = weeksNeeded[String(Math.min(groups, 5))];
    var out = $('#rpExpEstimate');
    // a long test is a caution, never an error
    out.className = 'rp-result ' + (w > 12 ? 'warn' : 'mute');
    // the activity is forgotten after the days kept: a longer test would lose its start
    var keep = (lastCfg && lastCfg.ActivityDays) || 90, days = Math.ceil(w * 7);
    out.textContent = w === null || w === undefined ? t('No home activity measured yet: the time a test needs cannot be estimated.')
        : tf('At this server\'s pace, about {0, plural, one {# week} other {# weeks}} to see a difference of 20 %.', Math.max(1, Math.ceil(w)))
          + (days > keep ? ' ' + tf('The activity is kept {0} days (General tab): raise it to at least {1}, otherwise the start of the test is forgotten.', keep, days) : '');
}
// a test needs the activity measured per account, cards seen and opened (saved settings, as the server checks them)
function blocked() {
    var c = lastCfg || {};
    return c.TrackActivity && c.ActivityPerAccount !== false && c.ActivityShown !== false && c.ActivityOpens !== false ? ''
        : t('Turn on the home activity measurement first (General tab): cards seen and opened, account and title kept.');
}

function buildForm() {
    var box = $('#rpExpForm');
    var setting = control(['ExpSetting', 'Setting tested', 'enum:' + EXP_KEYS.map(function (k) { return k + '=' + fieldOf(k)[1]; }).join(',')], 'rpExpSetting');
    box.appendChild(setting.box);
    form.setting = setting.input;
    var row = el('div', { 'class': 'rp-row' });
    form.values = [1, 2, 3, 4].map(function (i) { var v = control(['ExpValue' + i, tf('Value {0}', i), 'int', '', 1, 0, 0], 'rpExpValue' + i); row.appendChild(v.box); return v; });
    box.appendChild(row);
    box.appendChild(el('p', { 'class': 'mute' }, t('2 to 4 values; one value alone is compared with the control group. An empty field is not used.')));
    form.sections = tokenField({ id: 'rpExpSections', label: t('Sections tested'), empty: t('none'), onChange: readPace,
        options: function () { return SECS.map(function (c) { return { value: c.Id, label: secTitle(c) }; }); } });
    box.appendChild(form.sections);
    form.holdout = control(['ExpHoldout', 'Control group (current settings)', 'pct', '', 5, 0, 50], 'rpExpHoldout');
    form.holdout.input.value = 10;
    form.holdout.out.textContent = sliderText(['', '', 'pct'], 10);
    box.appendChild(form.holdout.box);
    form.by = control(['ExpBy', 'Draw', 'enum:Account=one value per account for the whole test,Period=each account takes the values in turn'], 'rpExpBy');
    box.appendChild(form.by.box);
    form.period = control(['ExpPeriod', 'Change of value every (days)', 'int', '', 1, 1, 60], 'rpExpPeriod');
    form.period.input.value = 7;
    box.appendChild(form.period.box);
    var start = el('button', { is: 'emby-button', type: 'button', 'class': 'raised button-submit', id: 'rpExpStart' }, t('Start the test'));
    box.appendChild(start);
    box.appendChild(el('span', { 'class': 'rp-result', id: 'rpExpEstimate' }));
    box.after(el('p', { 'class': 'rp-result', id: 'rpExpSay', role: 'status' }));   // not in the form: a running test hides it

    form.setting.addEventListener('change', valueBounds);
    form.values.forEach(function (v) { v.input.addEventListener('input', estimate); });
    form.holdout.input.addEventListener('input', function () { form.holdout.out.textContent = sliderText(['', '', 'pct'], form.holdout.input.value); estimate(); });
    form.by.input.addEventListener('change', function () { form.byChosen = true; form.period.box.classList.toggle('rp-hidden', form.by.input.value !== 'Period'); });
    start.addEventListener('click', function () {
        act('Start', {
            Setting: form.setting.value, Values: typedValues(), Sections: form.sections.__get(), HoldoutPercent: +form.holdout.input.value,
            ByPeriod: form.by.input.value === 'Period', PeriodDays: +form.period.input.value || 7,
        });
    });
    valueBounds();
}
// draw by account with enough accounts to share them out (about 20), otherwise each account compares the values in turn
function defaultDraw() {
    var active = (users || []).filter(function (u) { return u.ready; }).length;
    form.by.input.value = active >= 20 ? 'Account' : 'Period';
    form.period.box.classList.toggle('rp-hidden', form.by.input.value !== 'Period');
}

// an action on the server; the configuration is read again (the test, the sections' values) and the results with it
function act(what, body, question) {
    if (!agreed(question)) { return; }
    var say = $('#rpExpSay');
    say.className = 'rp-result mute';
    say.textContent = '';
    api('POST', 'Experiment/' + what, body).then(function (r) {
        say.className = 'rp-result ' + (r && r.ok ? 'ok' : 'ko');
        say.textContent = (r && r.message) || '';
        if (r && r.ok) { seen = null; reload(); }
    }, function () { say.className = 'rp-result ko'; say.textContent = t('call failed'); });
}

// enough activity seen: one value does best, or the best ones cannot be told apart (which says nothing of the current
// settings: they may do worse than both, or not be compared at all)
function conclusion(variants, f) {
    var top = variants.slice().sort(function (a, b) { return b.probBest - a.probBest; })[0];
    return top.probBest < 0.95 ? t('Enough activity, and no value clearly does better than all the others.')
        : tf('Enough activity to conclude: {0} does best.', top.variant < 0 ? t('control group (current settings)') : shown(f, top.value));
}

function renderState() {
    var x = (lastCfg && lastCfg.Experiment) || null, box = $('#rpExpState'), running = !!(x && x.Running);
    box.innerHTML = '';
    $('#rpExpForm').classList.toggle('rp-hidden', running);
    var why = running ? '' : blocked();
    $('#rpExpStart').disabled = !!why || running;
    $('#rpExpStart').title = why;
    var say = $('#rpExpSay');
    if (why || say.textContent === reason) { say.className = 'rp-result mute'; say.textContent = why; }
    reason = why;
    if (!x || !x.Since) { return; }
    var f = fieldOf(x.Setting) || ['', '', 'int'];
    box.appendChild(el('p', {}, running
        ? tf('Running since {0}: {1} in {2}.', when(x.Since * 1000), settingName(x.Setting), sectionNames(x.Sections))
        : tf('Stopped on {0}: {1} in {2}.', when(x.Until * 1000), settingName(x.Setting), sectionNames(x.Sections))));
    var r = results;
    if (r && r.variants && r.variants.length) {
        var tb = el('table', { 'class': 'rp-table', id: 'rpExpResults' });
        [[t('Value'), t('Accounts'), t('Gain per card seen'), t('Chance of being the best')]].concat(r.variants.map(function (v) {
            return [v.variant < 0 ? t('control group (current settings)') : shown(f, v.value), String(v.accounts), fixed(v.rate, 3), pct(v.probBest)];
        })).forEach(function (row, i) { var tr = el('tr'); row.forEach(function (c) { tr.appendChild(el(i === 0 ? 'th' : 'td', {}, c)); }); tb.appendChild(tr); });
        box.appendChild(tb);
        box.appendChild(el('p', { 'class': 'mute' }, r.weeksLeft === null || r.weeksLeft === undefined ? t('Not enough activity yet to estimate the time left.')
            : r.weeksLeft === 0 ? conclusion(r.variants, f)
            : tf('About {0, plural, one {# more week} other {# more weeks}} to conclude.', Math.ceil(r.weeksLeft))));
    } else {
        box.appendChild(el('p', { 'class': 'mute' }, t('No result yet: they come with the cards the accounts see, at the next full computation.')));
    }
    var row = el('div', { 'class': 'rp-row' });
    function button(id, label, onClick) { var b = el('button', { is: 'emby-button', type: 'button', 'class': 'raised', id: id }, label); b.addEventListener('click', onClick); row.appendChild(b); }
    if (running) { button('rpExpStop', t('Stop the test'), function () { act('Stop'); }); }
    var best = r && (r.variants || []).filter(function (v) { return v.variant >= 0; }).sort(function (a, b) { return b.probBest - a.probBest; })[0];
    if (best && !(x.Before && x.Before.length)) {
        button('rpExpAdopt', tf('Keep {0}', shown(f, best.value)), function () {
            act('Adopt?variant=' + best.variant, undefined,
                tf('Write {0} into “{1}” of {2}, and stop the test? The current values are kept so you can go back.', shown(f, best.value), settingName(x.Setting), sectionNames(x.Sections)));
        });
    }
    if (x.Before && x.Before.length) { button('rpExpUndo', t('Put the previous values back'), function () { act('Undo'); }); }
    box.appendChild(row);
}

// called with each status (every 5 s): the results are read again only after a new full computation or an action, the
// state redrawn only when they, the saved test or the measurement it needs change; the draw follows the number of accounts until it is chosen
function renderExperiment(s) {
    if (!form.byChosen) { defaultDraw(); }
    var c = lastCfg || {}, run = (s.engine && s.engine.LastFullRun) || '', test = JSON.stringify([c.Experiment || null, c.ActivityDays, blocked()]);
    if (run !== seen) {
        seen = run;
        drawn = test;
        api('GET', 'Experiment/Results').then(function (r) {
            results = (r && r.results) || null;
            if (form.sections.__get().length) { readPace(); } else { weeksNeeded = (r && r.weeksNeeded) || {}; estimate(); }
            renderState();
        }, function () { results = null; renderState(); });
    } else if (test !== drawn) {
        drawn = test;
        estimate();
        renderState();
    }
}
function wireExperiment(load, ask) {
    reload = load;
    agreed = ask;
    buildForm();
}

export { EXP_KEYS, renderExperiment, wireExperiment };
