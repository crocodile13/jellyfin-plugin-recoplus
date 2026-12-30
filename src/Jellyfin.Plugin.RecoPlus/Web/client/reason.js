// Why this title: a line on the page of a title opened from a Reco+ row.
import { el, live } from './dom.js';

var FROM_KEY = 'recoplus.from', FROM_MS = 30 * 60 * 1000;
export function remember(id) {
    try { window.sessionStorage.setItem(FROM_KEY, JSON.stringify({ id: id, at: Date.now() })); } catch (e) { /* storage unavailable */ }
}
function cameFrom() {
    try { var f = JSON.parse(window.sessionStorage.getItem(FROM_KEY) || 'null'); return f && Date.now() - f.at < FROM_MS ? f.id : null; } catch (e) { return null; }
}
export function detailsId() {
    var m = /[?&]id=([0-9a-fA-F-]{32,36})(?:&|$)/.exec(window.location.hash || '') || /[?&]id=([0-9a-fA-F-]{32,36})(?:&|$)/.exec(window.location.search || '');
    return /details/i.test((window.location.hash || '') + (window.location.pathname || '')) && m ? m[1].replace(/-/g, '').toLowerCase() : null;
}
export function detailsReason(d) {
    var id = detailsId();
    var old = document.querySelector('.recoplus-reason');
    var why = id && id === cameFrom() && d && d.reasons ? d.reasons[id] : null;
    if (!why) { if (old && old.getAttribute('data-rp-for') !== id) { old.remove(); } return; }
    var name = document.querySelector('.itemDetailPage:not(.hide) .itemName, #itemDetailPage:not(.hide) .itemName, .detailPagePrimaryContainer .itemName');
    if (!name || (old && old.getAttribute('data-rp-for') === id && live(old))) { return; }
    if (old) { old.remove(); }
    var line = el('div', 'recoplus-reason', why);   // text from the server, inserted as plain text
    line.setAttribute('data-rp-for', id);
    name.insertAdjacentElement('afterend', line);
}
