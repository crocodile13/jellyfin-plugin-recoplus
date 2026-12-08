import { t, tf } from './i18n.js';
import { $, api, el, page } from './util.js';

// live log
var LV = { VRB: 0, DBG: 1, INF: 2, WRN: 3, ERR: 4, FTL: 5 };
var logs = { cursor: null, all: false, paused: false, busy: false, timer: null };
function logVisible() {
    var p = page.querySelector('.rp-pane[data-pane="journal"]');
    return page.classList.contains('rp-devmode') && p && p.classList.contains('on') && document.visibilityState !== 'hidden';
}
function logFilter(d) {
    var min = $('#rpLogLevel').value, q = $('#rpLogFilter').value.trim().toLowerCase();
    d.classList.toggle('rp-hidden', !((!min || (LV[d.__lv] || 0) >= LV[min]) && (!q || d.__txt.indexOf(q) >= 0)));
}
function logRow(e) {
    var d = el('div', { 'class': 'rp-logline lv-' + e.l });
    var cat = String(e.c || ''), i = cat.lastIndexOf('.');
    d.appendChild(el('span', { 'class': 'mute' }, e.t + ' '));
    d.appendChild(el('b', {}, e.l + ' '));
    d.appendChild(el('span', { 'class': 'mute' }, (i >= 0 ? cat.slice(i + 1) : cat) + ' '));
    d.appendChild(document.createTextNode(String(e.m || '')));
    d.__lv = e.l; d.__txt = (cat + ' ' + e.m).toLowerCase();
    logFilter(d);
    return d;
}
function logPoll() {
    if (!logVisible() || logs.paused || logs.busy) { return; }
    var all = $('#rpLogAll').checked;
    if (all !== logs.all) { logs.all = all; logs.cursor = null; $('#rpLog').innerHTML = ''; }
    logs.busy = true;
    api('GET', 'Logs?all=' + all + (logs.cursor ? '&cursor=' + encodeURIComponent(logs.cursor) : '')).then(function (r) {
        logs.busy = false;
        if (all !== logs.all) { return; }
        logs.cursor = r.cursor || logs.cursor;
        var box = $('#rpLog'), stick = box.scrollTop + box.clientHeight >= box.scrollHeight - 30;
        (r.entries || []).forEach(function (e) { box.appendChild(logRow(e)); });
        while (box.children.length > 2000) { box.removeChild(box.firstChild); }
        if (stick) { box.scrollTop = box.scrollHeight; }
        $('#rpLogState').textContent = r.error || (r.file ? tf('{0} — {1} entries', r.file, box.children.length) : t('no log file'));
    }, function () { logs.busy = false; $('#rpLogState').textContent = t('log unavailable'); });
}
function logRefilter() { Array.prototype.forEach.call($('#rpLog').children, logFilter); }

export { logPoll, logRefilter, logs };
