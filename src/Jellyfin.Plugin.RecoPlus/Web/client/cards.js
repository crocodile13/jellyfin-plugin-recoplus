// The cards of titles outside the library: their shape, and Reco+'s own (without Jellyfin Enhanced).
import { api, el } from './dom.js';
import { TX, keyOf, refresh, track } from './account.js';
import { eventOf } from './activity.js';

export var EXT = 'recoplus-ext';

// Why this title is offered (reason given by the server; older answers: the original liked title)
export function reasonOf(it) {
    return it.Reason || (it.Because ? TX.because.replace('{0}', it.Because) : '');
}

// ---- shape: that of the row (HSS shows the rows of plugins in landscape)

function isTmdbPath(p) { return !!p && /^\/[A-Za-z0-9._-]+$/.test(p); }

export function shapeOf(container) {
    var isLib = function (c) { return c.classList && c.classList.contains('card') && !c.classList.contains(EXT); };
    var ref = container && Array.prototype.find.call(container.children, isLib);
    // row without any card of the library ("Upcoming"): the shape of the other Reco+ rows
    if (!ref) { ref = Array.prototype.find.call(document.querySelectorAll('.verticalSection[class*="RecoPlus"] .itemsContainer > .card'), isLib); }
    var m = ref && /(?:^|\s)overflow(\w+)Card(?:\s|$)/.exec(ref.className);
    return m ? m[1] : 'Portrait';
}

// Gives a card (Jellyfin Enhanced's or Reco+'s) the wanted shape; in landscape, the TMDb backdrop rather than the poster
export function fitShape(card, shape, backdrop) {
    if (!shape || shape === 'Portrait') { return card; }
    card.classList.remove('overflowPortraitCard');
    card.classList.add('overflow' + shape + 'Card');
    var pad = card.querySelector('.cardPadder');
    if (pad) { pad.classList.remove('cardPadder-overflowPortrait'); pad.classList.add('cardPadder-overflow' + shape); }
    var img = card.querySelector('.cardImageContainer');
    if (img && shape === 'Backdrop' && isTmdbPath(backdrop)) {
        var url = 'https://image.tmdb.org/t/p/w780' + backdrop;
        if (img.dataset && img.dataset.jePoster) { img.dataset.jePoster = url; } else { img.style.backgroundImage = 'url("' + url + '")'; }
    } else if (img) {
        img.classList.add('recoplus-whole');   // no backdrop: the whole poster, not cropped
    }
    return card;
}

// ---- Reco+ cards

// page of the title: Seerr's if its public address is set (the title can be requested there), otherwise TMDb's.
// Always a link: a Jellyfin card (.card, .cardContent) promises a click by its cursor, it must keep that promise
function titleLink(d, it) {
    var path = (it.MediaType === 'tv' ? 'tv' : 'movie') + '/' + encodeURIComponent(it.TmdbId);
    return (d.seerrUrl && /^https?:\/\//i.test(d.seerrUrl) ? d.seerrUrl : 'https://www.themoviedb.org') + '/' + path;
}

// focus given back, unless it went elsewhere meanwhile
function refocus(e) {
    var at = document.activeElement;
    if (e && (!at || at === document.body || at.disabled)) { e.focus({ preventScroll: true }); }
}

function request(btn, it) {
    var a = api();
    var card = btn.closest('.card'), said = card.querySelector('.recoplus-said');
    // recorded once accepted, as the card was at the click (another one may replace it meanwhile) and for that account
    var asked = eventOf('request', card), mine = track, focused = document.activeElement === btn;
    said.textContent = '';
    btn.disabled = true;   // a disabled button loses the focus: given back below, a remote control would start from the top
    btn.textContent = '…';
    a.ajax({
        type: 'POST',
        url: a.getUrl('RecoPlus/Request'),
        data: JSON.stringify({ MediaType: it.MediaType, TmdbId: it.TmdbId }),
        contentType: 'application/json',
        dataType: 'json'
    }).then(function () {
        btn.textContent = TX.requested;
        if (asked) { mine.events.push(asked); }
        if (focused) { refocus(card.querySelector('a')); }
        refresh();
    }, function (e) {
        btn.disabled = false;
        if (focused) { refocus(btn); }
        btn.textContent = TX.request;
        said.textContent = TX.failed;
        // the server's reason (quota reached, Seerr unavailable…), in the account's language
        return e && typeof e.json === 'function' ? e.json().then(function (m) { if (m && m.message) { said.textContent = TX.failed + ' (' + m.message + ')'; } }, function () { /* no reason given */ }) : null;
    });
}

function ownCard(d, it, shape) {
    var c = el('div', 'card overflowPortraitCard card-hoverable ' + EXT + ' recoplus-own');
    c.setAttribute('data-rp-id', 'tmdb:' + keyOf(it));
    c.__rpAfter = it.After;
    c.__rpItem = it;
    var box = el('div', 'cardBox cardBox-bottompadded');
    var sc = el('div', 'cardScalable');
    sc.appendChild(el('div', 'cardPadder cardPadder-overflowPortrait'));
    // a real link: keyboard, new tab, screen reader
    var img = el('a', 'cardImageContainer coveredImage cardContent');
    img.href = titleLink(d, it);
    img.target = '_blank';
    img.rel = 'noopener noreferrer';
    img.setAttribute('aria-label', it.Name || '');
    if (isTmdbPath(it.PosterPath)) { img.style.backgroundImage = 'url("https://image.tmdb.org/t/p/w300' + it.PosterPath + '")'; }
    img.title = reasonOf(it) || it.Name || '';
    sc.appendChild(img);
    box.appendChild(sc);
    box.appendChild(el('div', 'cardText cardTextCentered cardText-first', it.Name || ''));
    var sub = (it.Year ? it.Year : '') + (it.Vote ? ' · ★ ' + Number(it.Vote).toFixed(1) : '') + (it.MediaType === 'tv' ? ' · ' + TX.series : '');
    box.appendChild(el('div', 'cardText cardTextCentered cardText-secondary', sub));
    if (d.canRequest) {
        var b = el('button', 'raised emby-button recoplus-request', TX.request);
        b.type = 'button';
        b.addEventListener('click', function (ev) { ev.stopPropagation(); request(b, it); });
        box.appendChild(b);
        var said = el('div', 'cardText cardTextCentered recoplus-said');
        said.setAttribute('role', 'status');
        box.appendChild(said);
    }
    c.appendChild(box);
    return fitShape(c, shape, it.BackdropPath);
}

// Reco+ cards of these titles, at once (replaced later by Jellyfin Enhanced's, upgradeCards)
export function buildCards(d, shape, subset) {
    return (subset || d.items || []).map(function (it) { return ownCard(d, it, shape); });
}
