import { checkCountries, fillCountrySelects } from './countries.js';
import { renderExperiment } from './experiment.js';
import { statusTouch } from './fields.js';
import { comma, dec, fixed, percent, t, tf } from './i18n.js';
import { sectionsWhen } from './section-cards.js';
import { SECS, TITLES, preset, secTitle } from './sections.js';
import { refreshTokens } from './tokens.js';
import { otherVersion } from './form.js';
import { $, api, el, kpi, page, pct, sortByLabel, when } from './util.js';

var users = [];
// 10. country code: known to the server (list received with the status), otherwise said under the field, without greying it (to fix)
var COUNTRIES = null;

// effect of the recommendations: rates per row and per place, share of plays coming from a suggestion
// name of a section of the Status tab tables: its title, otherwise the default title of a preset section deleted since
// (the server's preset), of a half of the rest of the ranking or of the « Because » row of old; otherwise it was
// deleted since (its figures stay in the lookback)
var HALVES = { Films: 'Movies', Series: 'Series' };   // section identifier of a half → its title in TITLES
function sectionOf(id) { return SECS.filter(function (x) { return x.Id === id; })[0] || preset(id) || (id === 'ParceQue' ? { Anchored: true } : null); }
function sectionName(id) {
    var sc = sectionOf(id);
    if (HALVES[id]) { return t(TITLES[HALVES[id]]); }
    return sc ? secTitle(sc) : tf('deleted section ({0})', id);
}
function renderMeasure(m) {
    var box = $('#rpMeasure'); box.innerHTML = '';
    if (!m || !m.All || !(m.All.Proposed7 || m.All.Proposed30 || m.RecentStarts)) {
        box.appendChild(el('p', { 'class': 'mute' }, m ? tf('Not enough hindsight yet ({0} d): the first rates arrive 7 days after the first recommendations.', dec(String(m.Days || 0).replace('.', ','))) : t('Available after the next computation.')));
        return;
    }
    function rate(r, n) { return r === null || r === undefined ? '—' : pct(r) + ' (' + n + ')'; }
    var tb = el('table', { 'class': 'rp-table' });
    var rows = [[t('Group'), t('Started within 7 d'), t('Finished within 30 d')], [t('All rows'), rate(m.All.StartRate, m.All.Proposed7), rate(m.All.FinishRate, m.All.Proposed30)]];
    Object.keys(m.ByRow || {}).forEach(function (k) { 
        var c = m.ByRow[k], start = rate(c.StartRate, c.Proposed7), finish = rate(c.FinishRate, c.Proposed30);
        // a deleted section without a figure yet says nothing
        if (HALVES[k] || sectionOf(k) || start !== '—' || finish !== '—') { rows.push([sectionName(k), start, finish]); }
    });
    ['1-5', '6-10', '11-20', '21+'].forEach(function (k) { var c = (m.ByPosition || {})[k]; if (c) { rows.push([tf('Positions {0}', k), rate(c.StartRate, c.Proposed7), rate(c.FinishRate, c.Proposed30)]); } });
    rows.forEach(function (row, i) { var tr = el('tr'); row.forEach(function (c) { tr.appendChild(el(i === 0 ? 'th' : 'td', {}, c)); }); tb.appendChild(tr); });
    box.appendChild(tb);
    box.appendChild(el('p', { 'class': 'mute' }, (m.RecentShare === null || m.RecentShare === undefined ? t('No title started in the last 30 days.')
        : tf('Titles started in the last 30 days: {0}, of which {1} were recommended shortly before ({2}).', m.RecentStarts, m.RecentFromReco, pct(m.RecentShare)))
        + ' ' + tf('Hindsight: {0} d. In brackets: titles counted.', dec(String(m.Days || 0).replace('.', ',')))));
}

// home activity: per section, per range of places and per set of settings (fingerprint)
function renderActivity(a) {
    var box = $('#rpActivity'); box.innerHTML = '';
    if (!a || !a.All) { box.appendChild(el('p', { 'class': 'mute' }, t('No activity measured (measurement off, or nothing yet since it was turned on).'))); return; }
    function rate(r) { return r === null || r === undefined ? '—' : pct(r); }
    var tb = el('table', { 'class': 'rp-table' });
    var rows = [[t('Group'), t('Seen'), t('Opened'), t('Open rate'), t('Requests'), t('Started'), t('Finished')]];
    function line(name, c) { rows.push([name, String(c.Shown), String(c.Opened), rate(c.OpenRate), String(c.Requested), String(c.Started), String(c.Finished)]); }
    line(t('All sections'), a.All);
    Object.keys(a.BySection || {}).forEach(function (k) { line(sectionName(k), a.BySection[k]); });
    ['1-5', '6-10', '11-20', '21+'].forEach(function (k) { if ((a.ByPosition || {})[k]) { line(tf('Positions {0}', k), a.ByPosition[k]); } });
    Object.keys(a.BySettings || {}).forEach(function (k) { var p = k.split(' · '); line(tf('{0}, settings {1}', sectionName(p[0]), p[1] || '—'), a.BySettings[k]); });
    rows.forEach(function (row, i) { var tr = el('tr'); row.forEach(function (c) { tr.appendChild(el(i === 0 ? 'th' : 'td', {}, c)); }); tb.appendChild(tr); });
    box.appendChild(tb);
    box.appendChild(el('p', { 'class': 'mute' }, tf('Accounts: {0}. Span: {1} d. Settings: their details are in the export.', a.Accounts, dec(String(a.Days || 0).replace('.', ',')))));
}
function alertBox(box, title, text) {
    var d = el('div', { 'class': 'rp-alert' });
    d.appendChild(el('b', {}, title));
    d.appendChild(el('span', {}, text));
    box.appendChild(d);
    return d;
}
// the engine at a glance: one tile per fact (computation, accounts, sources, home rows, users page)
function renderKpis(s) {
    var e = s.engine || {}, k = $('#rpKpis'); k.innerHTML = '';
    k.appendChild(kpi(t('Full computation'), e.Running ? t('running…') : when(e.LastFullRun) + (e.LastFullRunSeconds ? ' (' + dec(String(e.LastFullRunSeconds).replace('.', ',')) + ' s)' : '')));
    k.appendChild(kpi(t('Accounts ready'), String(e.UsersWithRecs)));
    k.appendChild(kpi(t('Last account computation'), when(e.LastUserRun)));
    k.appendChild(kpi('Playback Reporting', e.PlaybackReporting));
    k.appendChild(kpi('Seerr', e.Seerr));
    k.appendChild(kpi('Jellyfin Enhanced', e.JellyfinEnhanced || '—'));
    k.appendChild(kpi(t('TMDb agreement (library)'), e.TmdbLibrary || '—'));
    k.appendChild(kpi(t('Current lists (TMDb)'), e.TmdbLists || '—'));
    // HSS rows: the number only (the list of titles would make an endless column), the whole list on hover
    k.appendChild(kpi(t('Home rows'), String(s.hss || '').replace(/\s*\(.*$/, ''), s.hss));
    k.appendChild(kpi(t('User page'), s.userPage || '—'));
}
// the report as it came: drawn once, not at each status read (a path unfolded in it stays so)
var calShown = null;
function renderCalibration(s) {
    var cal = s.calibration || {};
    $('#rpCalState').textContent = cal.running ? tf('running: {0}', percent(dec(String(cal.progress).replace('.', ',')))) : (cal.error ? tf('error: {0}', cal.error) : (cal.at ? tf('last result: {0}', when(cal.at)) : t('never run')));
    $('#rpCalReportBox').style.display = cal.report ? '' : 'none';
    $('#rpCalApply').disabled = !(cal.report && !cal.running && !(cal.report.methods || []).every(function (m) { return m.noChange; }));
    $('#rpCalApply').__recommended = !!(cal.report && cal.report.recommended);
    $('#rpCalCancel').disabled = !cal.running;
    $('#rpCalRollback').disabled = !s.canRollback;
    var key = JSON.stringify([cal.report, cal.running, cal.at]);
    if (key !== calShown) { calShown = key; renderReport(cal, $('#rpCalReport')); }
}
function renderReport(cal, rep) {
    rep.innerHTML = '';
    if (!cal.report) { return; }
    var r = cal.report, g0 = r.current.gain || 1;
    var rel = function (x) { return percent((x >= 0 ? '+' : '') + fixed(100 * x / g0, 1)); };
    if (cal.running) { rep.appendChild(el('p', { 'class': 'mute' }, tf('Result of the previous computation ({0}): a new computation is running.', when(cal.at)))); }
    var tb = el('table');
    [['', t('Ranking quality'), t('Found in the top 10'), t('top 20')],
     [t('Current settings'), fixed(r.current.gain || 0, 4), pct(r.current.hit10), pct(r.current.hit20)],
     [t('Proposed settings'), fixed(r.proposed.gain || 0, 4) + ' (' + rel((r.proposed.gain || 0) - (r.current.gain || 0)) + ')', pct(r.proposed.hit10), pct(r.proposed.hit20)]].forEach(function (row, i) {
        var tr = el('tr'); row.forEach(function (c) { tr.appendChild(el(i === 0 ? 'th' : 'td', {}, c)); }); tb.appendChild(tr);
    });
    rep.appendChild(tb);
    rep.appendChild(el('p', { 'class': 'mute' }, tf('{0} cases across {1} accounts at computation time. Ranking quality = mean of 1/log2(1 + rank of the adopted title), weighted (richer history = more weight, accounts balanced). All differences are relative to the current settings; “cross-validation” = learned without one group of accounts, measured on that group, for each group', r.current.events, r.current.accounts)
        + (r.folds ? tf(' ({0} groups)', r.folds) : '') + (r.minGain ? tf('; minimum gain to recommend: {0}', percent(fixed(100 * r.minGain, 1))) : '') + '.'));
    rep.appendChild(el('p', { 'class': r.recommended ? 'ok' : '' }, r.verdict));
    if (r.methods && r.methods.length) {
        var mt = el('table');
        [[t('Method'), t('On history'), t('Cross-validation'), t('95% CI'), t('History'), '']].concat(r.methods.map(function (m) {
            var tag = (m.method === r.method ? t('kept') : '') + (m.recommended ? ' ✔' : '');
            if (m.noChange) { return [m.name, ((m.cvPath || []).length > 1 ? t('no step holds up in cross-validation') : t('no change learned')), '—', '—', t(m.sufficiency), tag]; }
            return [m.name, rel((m.gain || 0) - (r.current.gain || 0)), rel(m.cvDelta), '[' + rel(m.ciLow) + (comma() ? ' ; ' : ', ') + rel(m.ciHigh) + ']', t(m.sufficiency), tag];
        })).forEach(function (row, i) { var tr = el('tr'); row.forEach(function (c) { tr.appendChild(el(i === 0 ? 'th' : 'td', {}, c)); }); mt.appendChild(tr); });
        rep.appendChild(mt);
        // path of each method: what it gains on the history and what remains of it in cross-validation
        r.methods.forEach(function (m) {
            var n = (m.cvPath || []).length;
            if (n < 2) { return; }
            var det = el('details', { 'class': 'rp-dev' });   // detail for development
            det.appendChild(el('summary', {}, tf(n > 2 ? '{0}: path ({1} steps, kept: {2})' : '{0}: path ({1} step, kept: {2})', m.name, n - 1, m.picked ? m.picked : t('none|feminine'))));
            var pt = el('table');
            [[t('Step'), t('On history'), t('Cross-validation')]].concat(m.cvPath.map(function (cv, i) {
                return [(i === 0 ? t('current') : String(i)) + (i === m.picked ? ' ◀' : ''), rel(m.fitPath[i] || 0), rel(cv)];
            })).forEach(function (row, i) { var tr = el('tr'); row.forEach(function (c) { tr.appendChild(el(i === 0 ? 'th' : 'td', {}, c)); }); pt.appendChild(tr); });
            det.appendChild(pt);
            rep.appendChild(det);
        });
    }
    if (r.steps && r.steps.length) {
        var ul = el('ul'); r.steps.forEach(function (st) { ul.appendChild(el('li', {}, st.Parameter + ' → ' + st.Value)); });
        rep.appendChild(el('div', { 'class': 'mute' }, t('Proposed changes:'))); rep.appendChild(ul);
    }
}
function renderStatus(s) {
    lastStatus = s;
    // countries: only when the list changed. The status is read every 5 s, and redoing each token field (sorted
    // suggestion list of each filter of each section) kept a whole core busy on a real library
    if (Array.isArray(s.countries) && JSON.stringify(s.countries) !== countriesSeen) {
        countriesSeen = JSON.stringify(s.countries);
        COUNTRIES = s.countries; fillCountrySelects(); refreshTokens(); checkCountries(); statusTouch(); sectionsWhen();
    }
    renderHealth(s);
    previewAwaited(s.engine || {});
    $('#rpVersion').textContent = tf('version {0}', s.version);
    var al = $('#rpAlerts'); al.innerHTML = '';
    if (otherVersion(s.version)) {
        alertBox(al, '⚠ ' + t('This page is from another version of Reco+'), t('Reload it: nothing can be saved until then. If this persists, empty the cache of the proxy in front of Jellyfin.')).classList.add('rp-alert-big');
    }
    // missing plugins first, larger (a part set up cannot work), then the server's alerts
    (s.dependencies || []).forEach(function (a) { alertBox(al, '⚠ ' + a.Title, a.Message).classList.add('rp-alert-big'); });
    (s.alerts || []).forEach(function (a) { alertBox(al, '⚠ ' + a.Title, a.Message); });
    var e = s.engine || {};
    renderKpis(s);
    if (e.LastError) { alertBox(al, t('Last computation error'), e.LastError); }
    renderMeasure(e.Measure);
    renderActivity(e.Activity);
    renderExperiment(s);
    var ct = $('#rpChecks'); ct.innerHTML = '';
    var mbe = (s.checks || []).filter(function (c) { return /Media Bar/.test(c.check); })[0];
    $('#rpReplaceState').textContent = mbe ? tf('Media Bar Enhanced: {0}.', mbe.detail) : '';
    (s.checks || []).forEach(function (c) { var tr = el('tr'); tr.appendChild(el('td', { 'class': c.ok ? 'ok' : 'ko' }, c.ok ? '✔' : '✖')); tr.appendChild(el('td', {}, c.check)); tr.appendChild(el('td', { 'class': 'mute' }, c.detail)); ct.appendChild(tr); });
    Object.keys(s.disabled || {}).forEach(function (n) { var tr = el('tr'); tr.appendChild(el('td', { 'class': 'ko' }, '⏻')); tr.appendChild(el('td', {}, tf('Disabled: {0}', n))); tr.appendChild(el('td', { 'class': 'mute' }, s.disabled[n])); ct.appendChild(tr); });
    $('#rpSeerrKeyState').textContent = s.secrets.seerrApiKey;
    $('#rpHookUrlState').textContent = s.secrets.webhookUrl;
    $('#rpHookTokenState').textContent = s.secrets.webhookToken;

    renderCalibration(s);

    var sel = $('#rpPreviewUser'), cur = sel.value; sel.innerHTML = '';
    sortByLabel((s.users || []).map(function (u) { return { u: u, label: u.name }; })).forEach(function (x) { var u = x.u; sel.appendChild(el('option', { value: u.id }, u.name + (u.ready ? '' : ' ' + t('(no list)')))); });
    if (cur) { sel.value = cur; }

    var names = (s.users || []).map(function (u) { return u.id + u.name; }).join('|');
    if (names !== users.map(function (u) { return u.id + u.name; }).join('|')) { users = s.users || []; refreshTokens(); }
}

var countriesSeen = null;
function refresh() {
    // browser tab hidden: nothing to read again (the status comes back on return, at the next read)
    if (document.hidden) { return Promise.resolve(); }
    return api('GET', 'Status').then(renderStatus).catch(function () { $('#rpVersion').textContent = t('(status unavailable)'); });
}

// status at a glance and getting started: each point says what is missing and offers to do it
var lastStatus = null, waitPreview = null;
function goTab(name) { page.querySelector('.rp-tab[data-tab="' + name + '"]').click(); }
function step(list, state, text, label, action) {
    list.push({ state: state, text: text, label: label, action: action });
}
function stepItem(x) {
    var li = el('li');
    li.appendChild(el('b', { 'class': x.state === 'ok' ? 'ok' : x.state === 'warn' ? 'ko' : 'mute' }, x.state === 'ok' ? '✔' : x.state === 'warn' ? '⚠' : 'ℹ'));
    li.appendChild(el('span', { 'class': 'rp-step-text' }, x.text));
    if (x.label) {
        var b = el('button', { type: 'button', 'class': 'raised emby-button' }, x.label), out = el('span', { 'class': 'rp-result mute', role: 'status' });
        b.addEventListener('click', function () { x.action(b, out); });
        li.appendChild(b);
        li.appendChild(out);
    }
    return li;
}
var stepsShown = null;
function renderHealth(s) {
    var e = s.engine || {}, list = [];
    var total = (s.users || []).length, ready = (s.users || []).filter(function (u) { return u.ready; }).length;
    if (e.Running) { step(list, 'info', t('Computing…')); }
    else if (!e.UsersWithRecs) {
        step(list, 'warn', t('No recommendations yet: run the first computation.'), t('Run the computation'), function (b, out) {
            b.disabled = true; api('POST', 'Recompute').then(function () { b.disabled = false; out.textContent = t('started'); refresh(); }, function () { b.disabled = false; });
        });
    } else { step(list, 'ok', tf('Recommendations ready: {0, plural, one {# account} other {# accounts}} out of {1}.', ready, total)); }
    if (e.LastError) { step(list, 'warn', t('The last computation failed: see “Last computation error” above.')); }
    var optional = /Home Screen Sections|Jellyfin Enhanced|Media Bar|LocalRecs/;
    var bad = (s.checks || []).filter(function (c) { return !c.ok && !optional.test(c.check); }).length + Object.keys(s.disabled || {}).length;
    if (bad) { step(list, 'warn', tf('{0, plural, one {# hook} other {# hooks}} to look at: see “Compatibility and dependencies” below.', bad)); }
    else { step(list, 'ok', t('Every Jellyfin hook is in place.')); }
    var h = s.hssSetup || {};
    var addRows = function (b, out) {
        b.disabled = true;
        api('POST', 'HomeSections/Setup').then(function (r) { b.disabled = false; out.textContent = r.message; refresh(); }, function () { b.disabled = false; out.textContent = t('call failed'); });
    };
    if (!h.Present) { step(list, 'warn', t('Home Screen Sections not installed: the sections of the Home tab are not shown (see the warning at the top of the page).')); }
    else if (!h.Enabled || !h.InTable) { step(list, 'warn', t('The Reco+ rows are not in Home Screen Sections: nothing shows on the home screen.'), t('Add them for me'), addRows); }
    else if (h.InTable < h.Declared) { step(list, 'info', tf('{0} Reco+ rows out of {1} in Home Screen Sections.', h.InTable, h.Declared), t('Add the others'), addRows); }
    else { step(list, 'ok', tf('{0} Reco+ rows in Home Screen Sections: each account picks its own.', h.InTable)); }
    if (!s.seerrEnabled) { step(list, 'info', t('Seerr not connected: library titles only (optional).'), t('Connect Seerr'), function () { goTab('seerr'); }); }
    // not read yet: null on the server, absent here (Jellyfin leaves the null values out of its answers)
    else if (s.seerrOk === null || s.seerrOk === undefined) { step(list, 'info', t('Seerr will be read at the next computation.')); }
    else if (!s.seerrOk) { step(list, 'warn', t('Seerr is not responding: titles outside the library and requests are paused.'), t('Check'), function () { goTab('seerr'); }); }
    else { step(list, 'ok', t('Seerr connected.')); }
    var warn = list.filter(function (x) { return x.state === 'warn'; }).length, key = JSON.stringify(list);
    // the same steps as at the last read: left as they are (the focus, the answer to a click)
    if (key !== stepsShown) {
        stepsShown = key;
        $('#rpSteps').innerHTML = '';
        list.forEach(function (x) { $('#rpSteps').appendChild(stepItem(x)); });
    }
    $('#rpHealth').classList.toggle('warn', warn > 0);
    $('#rpHealthHead').textContent = warn ? tf('{0, plural, one {# point} other {# points}} to look at', warn) : t('Everything works');
}
// "Recompute now and see the preview": the preview refreshes at the end of the computation, or says that it failed
function recomputeAndPreview() {
    var e = (lastStatus && lastStatus.engine) || {};
    waitPreview = { last: e.LastFullRun, error: e.LastError };
    $('#rpSaved').classList.add('rp-hidden');
    sayWait(t('Computing… the preview will show as soon as it is done.'));
    goTab('apercu');
    api('POST', 'Recompute').then(refresh, function () { waitPreview = null; sayWait(t('call failed')); });
}
function sayWait(text) {
    $('#rpPreviewWait').textContent = text;
}
function previewAwaited(e) {
    if (!waitPreview || e.Running) { return; }
    if (e.LastError && e.LastError !== waitPreview.error) { waitPreview = null; sayWait(t('Last computation error') + ' — ' + e.LastError); return; }
    if (!e.LastFullRun || e.LastFullRun === waitPreview.last) { return; }
    waitPreview = null;
    sayWait('');
    $('#rpPreviewBtn').click();
}

export { COUNTRIES, recomputeAndPreview, refresh, sayWait, users };
