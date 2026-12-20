import { checkCountries } from './countries.js';
import { wireExperiment } from './experiment.js';
import { build, fill, lastCfg, read, setLastCfg, tagExp } from './fields.js';
import { fieldChanged } from './greying.js';
import { loadLanguage, t, tf, translateDom } from './i18n.js';
import { logPoll, logRefilter, logs } from './log.js';
import { devStored, levelStored, setDev, setExp, setLevel } from './modes.js';
import { renderCards } from './preview.js';
import { BULK, bulkMode } from './section-bulk.js';
import { renderSections, secAdd, secReset } from './section-cards.js';
import { SAVED_KIND, SECS, loadBlank, loadFacets, loadPresets } from './sections.js';
import { F, SOURCE_NAMES, SOURCE_ORDER, fid } from './settings.js';
import { recomputeAndPreview, refresh } from './status.js';
import { globalOptions, loadGenres, tokenField } from './tokens.js';
import { $, UI_STALE, api, download, el, loadUi, numberOf, page, stored } from './util.js';

var pluginId = '6b1f3c52-8d0e-4f7a-9c41-2e5d7a90c3b8';
var timer = null;
page.addEventListener('change', fieldChanged);
page.addEventListener('input', fieldChanged);
page.addEventListener('input', checkCountries);
function load() {
    Dashboard.showLoadingMsg();
    ApiClient.getPluginConfiguration(pluginId).then(function (cfg) { fill(cfg); Dashboard.hideLoadingMsg(); });
    loadGenres();
    loadFacets();
    loadPresets();
    loadBlank();
    refresh();
}
function say(id, ok, text) { var e = $('#' + id); e.className = 'rp-result ' + (ok === null ? 'mute' : (ok ? 'ok' : 'ko')); e.textContent = text; }

// tabs, as those of Jellyfin's dashboard (MUI, the ARIA tabs pattern): only the open tab in the Tab order, the arrows
// (and Home, End) move between the tabs shown, Enter or Space opens one
function openTab(b) {
    page.querySelectorAll('.rp-tab').forEach(function (x) { var on = x === b; x.classList.toggle('on', on); x.setAttribute('aria-selected', String(on)); x.tabIndex = on ? 0 : -1; });
    page.querySelectorAll('.rp-pane').forEach(function (p) { p.classList.toggle('on', p.getAttribute('data-pane') === b.getAttribute('data-tab')); });
    var formTab = ['general', 'accueil', 'moteur', 'seerr', 'etendu', 'notif'].indexOf(b.getAttribute('data-tab')) >= 0;
    $('#rpSaveBar').style.display = formTab ? '' : 'none';
}
page.querySelectorAll('.rp-tab').forEach(function (b) {
    b.setAttribute('role', 'tab');
    b.addEventListener('click', function () { openTab(b); });
});
page.querySelector('.rp-tablist').addEventListener('keydown', function (e) {
    var shown = Array.prototype.filter.call(page.querySelectorAll('.rp-tab'), function (x) { return getComputedStyle(x).display !== 'none'; });
    var i = shown.indexOf(document.activeElement), to = { ArrowRight: i + 1, ArrowLeft: i - 1, Home: 0, End: shown.length - 1 }[e.key];
    if (i < 0 || to === undefined) { return; }
    e.preventDefault();
    shown[(to + shown.length) % shown.length].focus();
});
openTab(page.querySelector('.rp-tab.on'));
// help bubble: Escape closes the one shown (pointer over it or keyboard focus) until the pointer or the focus leaves it,
// as the dashboard's do (WCAG 1.4.13: shown content can be dismissed without moving)
page.addEventListener('keydown', function (e) {
    if (e.key === 'Escape') { page.querySelectorAll('.rp-tip:hover, .rp-tip:focus').forEach(function (x) { x.classList.add('rp-tip-shut'); }); }
});
['mouseout', 'focusout'].forEach(function (ev) {
    page.addEventListener(ev, function (e) {
        var tipEl = e.target && e.target.closest && e.target.closest('.rp-tip');
        if (tipEl && !tipEl.contains(e.relatedTarget)) { tipEl.classList.remove('rp-tip-shut'); }
    });
});
$('#rpSaveBar').style.display = 'none';
$('#rpExp').addEventListener('change', function () { setExp($('#rpExp').checked); });
setExp(stored('recoplus.exp') === '1');
$('#rpDev').addEventListener('change', function () { setDev($('#rpDev').checked); });
setDev(devStored());
$('#rpLevel').addEventListener('change', function () { setLevel($('#rpLevel').value); });
setLevel(levelStored());
$('#rpLogLevel').addEventListener('change', logRefilter);
$('#rpLogFilter').addEventListener('input', logRefilter);
$('#rpLogPause').addEventListener('click', function () {
    logs.paused = !logs.paused;
    $('#rpLogPause').querySelector('span').textContent = t(logs.paused ? 'Resume' : 'Pause');
    if (!logs.paused) { logPoll(); }
});
$('#rpLogClear').addEventListener('click', function () { $('#rpLog').innerHTML = ''; });
page.querySelector('.rp-tab[data-tab="journal"]').addEventListener('click', logPoll);

// events of the fields built by build()
// erase data per account (or of all); export the activity
function wireActivity() {
    var accounts = tokenField({ id: 'rpEraseAccounts', label: t('Accounts'), empty: t('none'),
        options: function () { return globalOptions('ExcludedUsers'); } });
    $('#rpEraseAccountsBox').appendChild(accounts);
    var all = $('#rpEraseAll');
    all.addEventListener('change', function () { $('#rpEraseAccounts').disabled = all.checked; });
    $('#rpErase').addEventListener('click', function () {
        var kinds = [['rpEraseActivity', 'activity'], ['rpEraseImpressions', 'impressions'], ['rpEraseLedger', 'ledger'], ['rpEraseHistory', 'history']]
            .filter(function (x) { return $('#' + x[0]).checked; }).map(function (x) { return x[1]; });
        var ids = accounts.__get(), st = $('#rpActivityState');
        if (!kinds.length || (!all.checked && !ids.length)) { st.textContent = t('Choose accounts and at least one kind of data.'); return; }
        var who = all.checked ? t('all accounts') : tf('{0, plural, one {# account} other {# accounts}}', ids.length);
        if (!window.confirm(tf('Erase this data for {0}? It cannot be undone.', who))) { return; }
        api('POST', 'Activity/Erase', { All: all.checked, Accounts: ids, Kinds: kinds }).then(function (r) {
            st.textContent = (r && r.message) || '';
            accounts.__set([]);
            refresh();
        }, function () { st.textContent = t('Erasure failed.'); });
    });
    $('#rpActivityExport').addEventListener('click', function () { download('Activity/Export', 'reco-activity', $('#rpActivityExport'), $('#rpActivityState')); });
}
// calibration tab: method and settings saved as soon as they change, run, export, apply or roll back
function wireCalibration() {
    // calibration method: saved as soon as it changes; warning if the history is not enough
    var calData = null;
    function calWarn() {
        var m = $('#rpCalMethod').value, box = $('#rpCalData');
        if (!calData) { box.textContent = ''; return; }
        var d = (calData.methods || {})[m];
        box.className = 'rp-result ' + (d && d.level === 'sufficient' ? 'ok' : (d && d.level === 'borderline' ? 'mute' : 'ko'));
        box.textContent = d ? (d.level === 'sufficient' ? '✔ ' : '⚠ ') + tf('Current history: {0}', d.message) : '';
        Array.prototype.forEach.call($('#rpCalMethod').options, function (o) {
            var x = (calData.methods || {})[o.value];
            if (o.__base === undefined) { o.__base = o.textContent; }
            o.textContent = o.__base + (x ? tf(' — history {0}', x.label || t(x.level)) : '');
        });
    }
    function calLoad() {
        api('GET', 'Calibration/Data').then(function (d) { calData = d; calWarn(); }, function () { calData = null; calWarn(); });
    }
    $('#rpCalMethod').addEventListener('change', function () {
        var v = $('#rpCalMethod').value;
        calWarn();
        ApiClient.getPluginConfiguration(pluginId).then(function (cfg) { cfg.CalibrationMethod = v; if (lastCfg) { lastCfg.CalibrationMethod = v; } return ApiClient.updatePluginConfiguration(pluginId, cfg); });
    });
    page.querySelector('.rp-tab[data-tab="calibrage"]').addEventListener('click', calLoad);
    $('#rpCalStart').addEventListener('click', function () { api('POST', 'Calibration/Start').then(refresh, refresh); });
    // calibration settings: saved as soon as they change (only them: the rest of the form is not touched)
    function calibValue(f) {
        var e = $('#' + fid(f));
        return f[2] === 'int' || f[2] === 'num' ? numberOf(e.value, f[2]) : e.value;
    }
    page.querySelectorAll('[data-fields="calib"] input, [data-fields="calib"] select').forEach(function (e) {
        e.addEventListener('change', function () {
            var st = $('#rpCalOptState');
            ApiClient.getPluginConfiguration(pluginId).then(function (cfg) {
                F.filter(function (f) { return f[7] === 'calib'; }).forEach(function (f) {
                    cfg[f[0]] = calibValue(f);
                    if (lastCfg) { lastCfg[f[0]] = cfg[f[0]]; }
                });
                return ApiClient.updatePluginConfiguration(pluginId, cfg);
            }).then(function () { st.textContent = t('saved'); }, function () { st.textContent = t('saving failed'); });
        });
    });
    $('#rpCalExport').addEventListener('click', function () { download('Calibration/Export', 'reco-calibration', $('#rpCalExport'), $('#rpCalExportState')); });
    $('#rpCalCancel').addEventListener('click', function () { api('POST', 'Calibration/Cancel').then(refresh, refresh); });
    $('#rpCalApply').addEventListener('click', function () {
        var msg = $('#rpCalApply').__recommended
            ? t('Apply the proposed settings? (the current ones are kept so you can go back)')
            : t('These settings are NOT recommended (no gain, uncertain or negligible). Apply them anyway? (the current ones are kept so you can go back)');
        if (confirm(msg)) { api('POST', 'Calibration/Apply').then(load, load); }
    });
    $('#rpCalRollback').addEventListener('click', function () { api('POST', 'Calibration/Rollback').then(load, load); });
}
function wire() {
    wireActivity();
    wireExperiment(load);
    // sections: a new one from a template (at the end, so the least priority), or the default ones
    $('#rpSectionAdd').addEventListener('click', secAdd);
    $('#rpBulk').addEventListener('click', function () { bulkMode(!BULK); });
    $('#rpSectionsReset').addEventListener('click', secReset);
    // A single "Save": settings + secrets typed
    var langBefore = 'System';
    $('#rpForm').addEventListener('submit', function (ev) {
        ev.preventDefault();
        Dashboard.showLoadingMsg();
        var secrets = [['SeerrApiKey', '#rpSeerrKey'], ['WebhookUrl', '#rpHookUrl'], ['WebhookToken', '#rpHookToken']]
            .filter(function (p) { return $(p[1]).value; });
        var chain = Promise.resolve();
        // the Seerr key and the webhook token are bound to the address typed with them (never sent to another one)
        var forUrl = { SeerrApiKey: '#rp_c_SeerrUrl', WebhookToken: '#rpHookUrl' };
        secrets.forEach(function (p) { chain = chain.then(function () { return api('POST', 'Secret', { Name: p[0], Value: $(p[1]).value, For: forUrl[p[0]] ? $(forUrl[p[0]]).value : '' }); }); });
        chain.then(function () { return ApiClient.getPluginConfiguration(pluginId); })
            .then(function (cfg) { langBefore = cfg.Language || 'System'; read(cfg); setLastCfg(cfg); return ApiClient.updatePluginConfiguration(pluginId, cfg); })
            .then(function (r) {
                secrets.forEach(function (p) { $(p[1]).value = ''; });
                Dashboard.processPluginConfigurationUpdateResult(r);
                if ((lastCfg.Language || 'System') !== langBefore) { window.location.reload(); return; }   // new language: page rebuilt
                $('#rpSaved').classList.remove('rp-hidden');   // the logical next step: recompute and see the effect
                SECS.forEach(function (c) { SAVED_KIND[c.Id] = c.Kind; });
                renderSections();
                refresh();
            })
            .catch(function () { Dashboard.hideLoadingMsg(); Dashboard.alert(t('Could not save.')); });
        return false;
    });

    // Tests: with what is typed, without saving anything
    $('#rpSeerrTest').addEventListener('click', function () {
        say('rpSeerrTestResult', null, t('testing…'));
        api('POST', 'TestSeerr', { Url: $('#rp_c_SeerrUrl').value, ApiKey: $('#rpSeerrKey').value })
            .then(function (r) { say('rpSeerrTestResult', r.ok, (r.ok ? '✔ ' : '✖ ') + r.message + (r.ok ? t(' — remember to Save.') : '')); },
                  function () { say('rpSeerrTestResult', false, '✖ ' + t('call failed')); });
    });
    $('#rpHookTest').addEventListener('click', function () {
        say('rpHookTestResult', null, t('sending…'));
        api('POST', 'TestWebhook', { Kind: $('#rp_c_Webhook').value, Url: $('#rpHookUrl').value, Token: $('#rpHookToken').value })
            .then(function (r) { say('rpHookTestResult', !!r.ok, r.message); }, function () { say('rpHookTestResult', false, t('call failed')); });
    });
    $('#rpSeerrKeyClear').addEventListener('click', function () {
        if (confirm(t('Clear the saved Seerr key?'))) { api('POST', 'Secret', { Name: 'SeerrApiKey', Value: '' }).then(refresh); }
    });
    $('#rpHookClear').addEventListener('click', function () {
        if (confirm(t('Clear the saved URL and token?'))) {
            api('POST', 'Secret', { Name: 'WebhookUrl', Value: '' }).then(function () { return api('POST', 'Secret', { Name: 'WebhookToken', Value: '' }); }).then(refresh);
        }
    });

    $('#rpRecompute').addEventListener('click', function () { api('POST', 'Recompute').then(refresh, refresh); });
    $('#rpSavedRecompute').addEventListener('click', recomputeAndPreview);
    $('#rpRecheck').addEventListener('click', function () { api('POST', 'Checks').then(refresh, refresh); });
    $('#rpEngineReset').addEventListener('click', function () {
        if (confirm(t('Reset engine settings to defaults? (the current ones are kept to roll back; the General and Home tabs do not change)'))) { api('POST', 'Engine/Reset').then(load, load); }
    });
    wireCalibration();
    $('#rpPreviewBtn').addEventListener('click', function () {
        api('GET', 'Preview?userId=' + encodeURIComponent($('#rpPreviewUser').value)).then(function (r) {
            renderCards(r.cards || []);
            // rows Home Screen Sections does not show to this account: they are neither on its home screen nor here
            var hid = $('#rpPreviewHidden'), hr = r.hiddenRows || [];
            hid.hidden = !hr.length;
            hid.textContent = hr.length ? tf('Home Screen Sections does not show these rows to this account: {0}. They are unticked in its home settings (user menu → Modular Home), or missing from the Home Screen Sections table.', hr.join(', ')) : '';
            var st = r.sources || {}, tb = $('#rpPreviewSources'), keys = Object.keys(st);
            tb.innerHTML = '';
            $('#rpPreviewSourcesBox').classList.toggle('rp-hidden', !keys.length);
            if (keys.length) {
                var head = el('tr'); ['Source', 'Found', 'Detailed', 'Suggested', 'On the home page'].forEach(function (h) { head.appendChild(el('th', {}, t(h))); }); tb.appendChild(head);
                SOURCE_ORDER.filter(function (k) { return st[k]; }).concat(keys.filter(function (k) { return SOURCE_ORDER.indexOf(k) < 0; })).forEach(function (k) {
                    var s = st[k], tr = el('tr');
                    [SOURCE_NAMES[k] ? t(SOURCE_NAMES[k]) : k, s.Found, s.Detailed, s.Proposed, s.Placed === null || s.Placed === undefined ? '—' : s.Placed]
                        .forEach(function (x) { tr.appendChild(el('td', {}, String(x))); });
                    tb.appendChild(tr);
                });
            }
        });
    });
}

// startup: the language first (the texts built depend on it), then the page; pageshow waits
var ready = Promise.all([loadLanguage(), loadUi()]).then(function () { translateDom(page); build(); tagExp(page); wire(); }, function (e) {
    // shared components unreadable (server unreachable) or of another version (a cache that kept them across an update,
    // a server still running the previous one): said, rather than a half-built page (ui.js, hence el, may be the part missing)
    var form = page.querySelector('#rpForm');
    var p = document.createElement('p');
    p.className = 'rp-badcode ko';
    p.textContent = e && e.message === UI_STALE
        ? t('Page components are from another version of Reco+: reload the page. If this persists, restart Jellyfin, or empty the cache of the proxy in front of it.')
        : t('Page components could not be loaded: reload the page.');
    if (form) { form.before(p); }
});
page.__rpReady = ready;
page.addEventListener('pageshow', function () {
    ready.then(function () { load(); clearInterval(timer); timer = setInterval(refresh, 5000); clearInterval(logs.timer); logs.timer = setInterval(logPoll, 2000); });
});
page.addEventListener('pagehide', function () { clearInterval(timer); clearInterval(logs.timer); });

export { ready };
