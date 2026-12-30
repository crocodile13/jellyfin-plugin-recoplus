import { fill, lastCfg, read, setLastCfg } from './fields.js';
import { t } from './i18n.js';
import { BULK } from './section-bulk.js';
import { SAVED_KIND, SECS } from './sections.js';
import { F } from './settings.js';
import { $, api, copy, el, page } from './util.js';

// The form between the server and the administrator: saved only once it shows the configuration (a form left blank by a
// slow or failed reading would otherwise replace every setting by nothing), one save at a time, and nothing typed is
// dropped without a word.
var pluginId = '6b1f3c52-8d0e-4f7a-9c41-2e5d7a90c3b8';
var loaded = false, saving = false, outdated = false, kept = '', asked = 0;
// secrets: where each is typed, and the address the Seerr key and the webhook token are bound to (never sent to another one)
var SECRETS = [['SeerrApiKey', '#rpSeerrKey', '#rp_c_SeerrUrl'], ['WebhookUrl', '#rpHookUrl', ''], ['WebhookToken', '#rpHookToken', '#rpHookUrl']];

// what Save would write, the calibration's settings aside (saved on their own as soon as they change)
function written(cfg) {
    read(cfg);
    F.forEach(function (f) { if (f[7] === 'calib') { delete cfg[f[0]]; } });
    delete cfg.CalibrationMethod;
    return JSON.stringify(cfg);
}
function unsaved() {
    return loaded && (written(copy(lastCfg)) !== kept || !!(BULK && BULK.dirty) || SECRETS.some(function (x) { return $(x[1]).value; }));
}
// before an action that reads the configuration again: its own question, and what would be lost
function agreed(question) {
    var lost = unsaved() ? t('The settings changed and not saved will be lost.') : '';
    return !(question || lost) || window.confirm([question, lost].filter(Boolean).join(' '));
}
function state() {
    $('#rpSaveBar').querySelector('[type="submit"]').disabled = !loaded || saving || outdated;
}
// the server runs another version than this page (left open across an update): its settings are not the ones shown here
function otherVersion(server) {
    outdated = !!server && server !== page.getAttribute('data-version');
    state();
    return outdated;
}
function notLoaded(on) {
    var box = $('#rpNotLoaded');
    if (!on) { if (box) { box.remove(); } return; }
    if (box) { return; }
    box = el('p', { 'class': 'rp-badcode ko', id: 'rpNotLoaded', role: 'alert' }, t('The settings could not be read: nothing can be saved until they are.') + ' ');
    var again = el('button', { is: 'emby-button', type: 'button', 'class': 'raised' }, t('Try again'));
    again.addEventListener('click', loadForm);
    box.appendChild(again);
    $('#rpForm').before(box);
}
function loadForm() {
    var mine = ++asked;   // the last reading asked is the one shown
    loaded = false;
    state();
    Dashboard.showLoadingMsg();
    return ApiClient.getPluginConfiguration(pluginId).then(function (cfg) {
        if (mine !== asked) { return; }
        fill(cfg);
        kept = written(copy(cfg));
        loaded = true;
        notLoaded(false);
    }).catch(function () { if (mine === asked) { notLoaded(true); } }).then(function () { if (mine === asked) { state(); Dashboard.hideLoadingMsg(); } });
}
// the settings and the secrets typed; done(languageChanged) once written
function saveForm(done) {
    if (!loaded || saving || outdated) { return; }
    if (BULK && BULK.dirty && BULK.apply) {
        if (!window.confirm(t('The changes made to the chosen sections are not applied yet. Apply them and save?'))) { return; }
        BULK.apply();
    }
    saving = true;
    state();
    Dashboard.showLoadingMsg();
    var typed = SECRETS.map(function (x) { return { name: x[0], field: $(x[1]), value: $(x[1]).value, address: x[2] ? $(x[2]).value : '' }; }).filter(function (x) { return x.value; });
    var before = 'System', now = '';
    typed.reduce(function (chain, x) {
        return chain.then(function () { return api('POST', 'Secret', { Name: x.name, Value: x.value, For: x.address }); });
    }, Promise.resolve()).then(function () { return ApiClient.getPluginConfiguration(pluginId); }).then(function (cfg) {
        before = cfg.Language || 'System';
        read(cfg);
        cfg.SettingsLost = false;   // the whole form was seen and saved: these settings are the administrator's
        setLastCfg(cfg);
        now = written(copy(cfg));
        return ApiClient.updatePluginConfiguration(pluginId, cfg);
    }).then(function (r) {
        kept = now;
        typed.forEach(function (x) { if (x.field.value === x.value) { x.field.value = ''; } });   // retyped meanwhile: kept
        SECS.forEach(function (c) { SAVED_KIND[c.Id] = c.Kind; });
        Dashboard.processPluginConfigurationUpdateResult(r);
        done((lastCfg.Language || 'System') !== before);
    }).catch(function () { Dashboard.hideLoadingMsg(); Dashboard.alert(t('Could not save.')); })
        .then(function () { saving = false; state(); });
}

export { agreed, loadForm, otherVersion, pluginId, saveForm };
