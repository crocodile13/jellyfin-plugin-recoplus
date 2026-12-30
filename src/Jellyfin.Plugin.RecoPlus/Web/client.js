/* Reco+ — home screen script of the web interface.
   - "Because you liked …" rows: the generic title declared to Home Screen Sections is replaced by the account's one.
   - Impressions: a card of a Reco+ row visible for at least one second, tab in the foreground, account signed in, is
     recorded as "seen" (once a day); a card opened is recorded as "opened". Nothing else is sent.
   - Why this title: on the page of a title opened from a Reco+ row, a discreet line under its name (nothing on the
     cards of the home screen). The reason comes from the server, in the account's language.
   Titles outside the library (extended mode):
   - Home Screen Sections present: each Reco+ row that gets some (setting per row: Seerr only or mix) is rebuilt as
     the server says, which decided the place of each title; the row keeps its size.
   - Reco+ cards at once (the server has everything needed); Jellyfin Enhanced present and linked to Seerr: each is
     replaced in its place, as soon as its details arrive, by Jellyfin Enhanced's (details, "Request" button, current
     Seerr state: a title requested or arrived meanwhile leaves the row). Details kept 10 minutes.
   - Otherwise: Reco+ cards (request through /RecoPlus/Request), and without HSS a separate row, under the first one.
   All the text is inserted as textContent (no HTML from the server). */
(function () {
    'use strict';
    // texts of the interface, replaced by the server's (in the chosen language) from the first answer on
    var TX = { request: 'Request', requested: '✓ requested', failed: 'Request failed', series: 'series', because: 'Because you liked {0}', title: 'Discover for you' };
    if (window.__recoPlusClient) { return; }
    window.__recoPlusClient = true;

    var ROW_ID = 'recoplus-extended-row';
    var EXT = 'recoplus-ext';
    var SECTION_PREFIX = 'RecoPlus';
    var ROW = /^RecoPlus[A-Za-z0-9]{1,40}(?:_[0-9]{1,2}(?:Films|Series)?)?$/;   // a section of ours: HomeRows.IsRowId on the server
    var SEEN_MS = 1000, FLUSH_MS = 15000;
    var JE_WAIT_MS = 6000;
    var JE_DETAILS_MS = 10 * 60 * 1000;   // Jellyfin Enhanced details kept for the session (back to the home screen without waiting)
    var JE_PARALLEL = 8;
    var SCROLLER_MS = 1500;   // time left to jellyfin-web to activate the scroller of the separate row
    var TTL = 5 * 60 * 1000;

    function api() { return window.ApiClient; }
    function je() { return window.JellyfinEnhanced; }

    function el(tag, cls, text) {
        var e = document.createElement(tag);
        if (cls) { e.className = cls; }
        if (text !== undefined) { e.textContent = text; }
        return e;
    }

    // What is kept for the account signed in: the server's answer, Jellyfin Enhanced's details, the cards it saw and
    // opened. Another account in the same tab starts from nothing: neither shown to it nor recorded under its name.
    var account = null, cache, jeDetails, track;
    function signedIn() {
        var a = api(), uid = (a && a.getCurrentUserId && a.getCurrentUserId()) || null;
        if (uid !== account || !cache) {
            account = uid;
            cache = { at: 0, data: null, pending: null };
            jeDetails = {};
            // on: titles shown (engine factor); kinds: kinds recorded for the home activity measurement (empty: off, the default)
            track = { on: false, kinds: [], day: '', sent: {}, shown: [], opened: [], events: [] };
        }
        return uid;
    }

    function load() {
        var a = api(), uid = signedIn(), mine = cache;
        if (!uid) { return Promise.resolve(null); }
        if (mine.data && Date.now() - mine.at < TTL) { return Promise.resolve(mine.data); }
        if (mine.pending) { return mine.pending; }
        // language of the Jellyfin interface (lang attribute set by the web interface), otherwise the browser's; the server
        // applies the plugin's language setting and renders every text in the chosen language
        var lang = document.documentElement.getAttribute('lang') || navigator.language || '';
        mine.pending = a.getJSON(a.getUrl('RecoPlus/Extended', { lang: lang })).then(function (d) {
            signedIn();
            if (mine !== cache) { return load(); }   // another account signed in meanwhile: its own answer
            if (d && d.texts) { TX = d.texts; }
            if (d && d.report) { report(a, uid); }
            mine.at = Date.now(); mine.data = d; mine.pending = null;
            return d;
        }, function () { mine.pending = null; signedIn(); return mine !== cache ? load() : null; });
        return mine.pending;
    }

    // Country of the account (dates of new releases): time zone and languages of the browser, nothing else, once per
    // session and per account; the server checks each value
    var reported = {};
    function report(a, uid) {
        if (reported[uid]) { return; }
        reported[uid] = true;
        var zone = '';
        try { zone = Intl.DateTimeFormat().resolvedOptions().timeZone || ''; } catch (e) { /* browser without Intl */ }
        var langs = (navigator.languages && navigator.languages.length ? navigator.languages : [navigator.language || '']).slice(0, 4);
        a.ajax({ type: 'POST', url: a.getUrl('RecoPlus/Client'), data: JSON.stringify({ TimeZone: zone, Languages: langs, Ui: document.documentElement.getAttribute('lang') || '' }), contentType: 'application/json' })
            .then(null, function () { /* lost: sent again at the next session */ });
    }

    // ---- Jellyfin Enhanced cards

    function jeReady() {
        var j = je();
        return !!(j && j.jellyseerrUI && typeof j.jellyseerrUI.createJellyseerrCard === 'function'
            && j.jellyseerrAPI && typeof j.jellyseerrAPI.checkUserStatus === 'function'
            && typeof j.jellyseerrAPI.fetchMovieDetails === 'function' && typeof j.jellyseerrAPI.fetchTvShowDetails === 'function');
    }

    // Why this title is offered (reason given by the server; older answers: the original liked title)
    function reasonOf(it) {
        return it.Reason || (it.Because ? TX.because.replace('{0}', it.Because) : '');
    }

    // Seerr: 2 pending, 3 processing, 4 partially available, 5 available, 6 blacklisted
    function stillProposable(details) {
        var s = details && details.mediaInfo ? details.mediaInfo.status : 0;
        return !(s >= 2 && s <= 6);
    }

    // fn on each item, `size` at a time; one that fails does not stop the others
    function pool(items, size, fn) {
        var next = 0;
        function worker() {
            if (next >= items.length) { return Promise.resolve(); }
            return Promise.resolve(fn(items[next++])).then(null, function () { /* the next one */ }).then(worker);
        }
        var ws = [];
        for (var k = 0; k < Math.min(size, items.length); k++) { ws.push(worker()); }
        return Promise.all(ws);
    }

    // Jellyfin Enhanced (12.17 and later) only loads its Seerr module on its own pages: we ask its public loader
    // for it (JE.loader.ensure), once, if it is linked to Seerr. Without a loader or without Seerr: nothing.
    var jeAsked = false;
    function jeLoad() {
        var j = je();
        if (jeAsked || jeReady() || !j || !j.loader || typeof j.loader.ensure !== 'function') { return; }
        if (j.pluginConfig && !j.pluginConfig.JellyseerrEnabled) { return; }
        jeAsked = true;
        try { Promise.resolve(j.loader.ensure(['seerr-api', 'seerr'])).catch(function () {}); } catch (e) { /* loader of another shape: Reco+ cards */ }
    }

    // Waits for Jellyfin Enhanced (it loads its modules afterwards): up to 6 s, otherwise Reco+ cards (replaced as soon as it arrives)
    function jeWait(ms) {
        jeLoad();
        if (jeReady()) { return Promise.resolve(true); }
        return new Promise(function (resolve) {
            var t0 = Date.now();
            var id = setInterval(function () {
                jeLoad();
                if (jeReady() || Date.now() - t0 >= ms) { clearInterval(id); resolve(jeReady()); }
            }, 250);
        });
    }

    // ---- shape of the cards: that of the row (HSS shows the rows of plugins in landscape)

    function isTmdbPath(p) { return !!p && /^\/[A-Za-z0-9._-]+$/.test(p); }

    function shapeOf(container) {
        var isLib = function (c) { return c.classList && c.classList.contains('card') && !c.classList.contains(EXT); };
        var ref = container && Array.prototype.find.call(container.children, isLib);
        // row without any card of the library ("Upcoming"): the shape of the other Reco+ rows
        if (!ref) { ref = Array.prototype.find.call(document.querySelectorAll('.verticalSection[class*="RecoPlus"] .itemsContainer > .card'), isLib); }
        var m = ref && /(?:^|\s)overflow(\w+)Card(?:\s|$)/.exec(ref.className);
        return m ? m[1] : 'Portrait';
    }

    // Gives a card (Jellyfin Enhanced's or Reco+'s) the wanted shape; in landscape, the TMDb backdrop rather than the poster
    function fitShape(card, shape, backdrop) {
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

    // Details refused by Jellyfin Enhanced for this account (403: parental control, Seerr rights): the title is not shown.
    // Other failure (timeout, Seerr error): it keeps a Reco+ card.
    function jeRefused(it) {
        var a = api();
        return a.getJSON(a.getUrl('JellyfinEnhanced/jellyseerr/' + (it.MediaType === 'tv' ? 'tv' : 'movie') + '/' + encodeURIComponent(it.TmdbId)))
            .then(function () { return false; }, function (e) { return !!e && e.status === 403; });
    }

    // Jellyfin Enhanced details of a title, kept JE_DETAILS_MS (null: unreadable, asked again the next time)
    function jeFetch(j, it) {
        var kept = jeDetails, k = keyOf(it), hit = kept[k];
        if (hit && Date.now() - hit.at < JE_DETAILS_MS) { return Promise.resolve(hit.det); }
        var f = it.MediaType === 'tv' ? j.jellyseerrAPI.fetchTvShowDetails : j.jellyseerrAPI.fetchMovieDetails;
        return Promise.resolve(f(it.TmdbId)).then(function (det) {
            if (det) { kept[k] = { at: Date.now(), det: det }; }
            return det;
        });
    }

    // Replaces each Reco+ card of `cards` (already shown) by Jellyfin Enhanced's, in its place, as soon as its details
    // arrive; a title requested or available meanwhile, or refused to the account, leaves the row (gone); unreadable
    // details keep the Reco+ card. Without Jellyfin Enhanced ready in time: nothing (the Reco+ cards stay).
    function upgradeCards(d, cards, shape, gone) {
        var own = cards.filter(function (c) { return c.classList.contains('recoplus-own') && c.__rpItem; });
        if (!own.length) { return Promise.resolve(); }
        var wait = typeof window.__recoPlusJeWaitMs === 'number' ? window.__recoPlusJeWaitMs : JE_WAIT_MS;
        return jeWait(wait).then(function (ok) {
            if (!ok) { return; }
            var j = je();
            return Promise.resolve(j.jellyseerrAPI.checkUserStatus()).then(function (st) {
                if (!st || !st.active) { return; }
                return pool(own, JE_PARALLEL, function (c) {
                    var it = c.__rpItem;
                    return jeFetch(j, it).then(null, function () { return null; }).then(function (det) {
                        if (!c.isConnected) { return; }
                        if (!det) {
                            return jeRefused(it).then(function (refused) {
                                if (refused) { drop(c); return; }
                                c.classList.remove('recoplus-own');
                                c.classList.add('recoplus-jemiss');
                            });
                        }
                        if (!stillProposable(det)) { drop(c); return; }
                        var jc = j.jellyseerrUI.createJellyseerrCard(Object.assign({}, det, { mediaType: it.MediaType }), !!st.active, !!st.userFound);
                        if (!jc) { c.classList.remove('recoplus-own'); c.classList.add('recoplus-jemiss'); return; }
                        jc.classList.add(EXT);
                        jc.setAttribute('data-rp-id', c.getAttribute('data-rp-id'));
                        jc.__rpAfter = it.After;
                        jc.__rpItem = it;
                        if (reasonOf(it)) { jc.title = reasonOf(it); }
                        fitShape(jc, shape, det.backdropPath || it.BackdropPath);
                        if (c.parentNode) { c.parentNode.replaceChild(jc, c); }
                    });
                });
            });
        });
        function drop(c) {
            if (c.parentNode) { c.parentNode.removeChild(c); }
            if (gone) { gone(c); }
        }
    }

    // ---- Reco+ cards (without Jellyfin Enhanced)

    // page of the title: Seerr's if its public address is set (the title can be requested there), otherwise TMDb's.
    // Always a link: a Jellyfin card (.card, .cardContent) promises a click by its cursor, it must keep that promise
    function titleLink(d, it) {
        var path = (it.MediaType === 'tv' ? 'tv' : 'movie') + '/' + encodeURIComponent(it.TmdbId);
        return (d.seerrUrl && /^https?:\/\//i.test(d.seerrUrl) ? d.seerrUrl : 'https://www.themoviedb.org') + '/' + path;
    }

    function request(btn, it) {
        var a = api();
        note('request', btn.closest ? btn.closest('.card') : null);
        btn.disabled = true;
        btn.textContent = '…';
        a.ajax({
            type: 'POST',
            url: a.getUrl('RecoPlus/Request'),
            data: JSON.stringify({ MediaType: it.MediaType, TmdbId: it.TmdbId }),
            contentType: 'application/json',
            dataType: 'json'
        }).then(function () {
            btn.textContent = TX.requested;
            cache.at = 0;
        }, function () {
            btn.disabled = false;
            btn.textContent = TX.request;
            btn.title = TX.failed;
        });
    }

    function ownCard(d, it, shape) {
        var c = el('div', 'card overflowPortraitCard card-hoverable ' + EXT + ' recoplus-own');
        c.setAttribute('data-rp-id', 'tmdb:' + (it.MediaType === 'tv' ? 'tv' : 'movie') + ':' + it.TmdbId);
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
        }
        c.appendChild(box);
        return fitShape(c, shape, it.BackdropPath);
    }

    // Reco+ cards of these titles, at once (replaced later by Jellyfin Enhanced's, upgradeCards)
    function buildCards(d, shape, subset) {
        return (subset || d.items || []).map(function (it) { return ownCard(d, it, shape); });
    }

    // ---- Home Screen Sections rows with titles outside the library

    function keyOf(it) { return (it.MediaType === 'tv' ? 'tv' : 'movie') + ':' + it.TmdbId; }

    // Final order of a row: "" = the next card of the library, "movie:123" = this title outside the library
    // (absent if it was set aside). A row that keeps library titles is completed with the next ones if a title outside
    // the library is missing; a Seerr-only row is not. Never more than `size` cards.
    function compose(lib, layout, byKey, size) {
        var seq = [], li = 0, hasLib = false;
        layout.forEach(function (t) {
            if (!t) { hasLib = true; if (li < lib.length) { seq.push(lib[li++]); } return; }
            if (byKey[t]) { seq.push(byKey[t]); }
        });
        while (hasLib && seq.length < size && li < lib.length) { seq.push(lib[li++]); }
        return seq.slice(0, Math.max(0, size | 0));
    }

    var EMPTY_ROW = {};   // mark of a processed row that had no card of the library

    function mix(container, d, layout, size) {
        var isCard = function (c) { return c.classList.contains('card') && !c.classList.contains(EXT); };
        var shape = shapeOf(container);
        // a title that leaves the row (requested meanwhile, refused to the account): the next library card takes its
        // place, if the row keeps some; a row left without any card gets the library's back
        var refill = function () {
            if (!container.isConnected) { return; }
            var n = (container.__recoPlusSpare || []).shift();
            if (n) { container.appendChild(n); }
            if (!container.querySelector('.card')) { (container.__recoPlusRemoved || []).forEach(function (l) { container.appendChild(l); }); }
        };
        var upgrade = function (cards) {
            container.__recoPlusUpgrading = true;
            upgradeCards(d, cards, shape, refill).then(null, function () { /* Reco+ cards kept */ }).then(function () {
                container.__recoPlusUpgrading = false;
                // Jellyfin Enhanced not ready in time: a single other attempt when it is (check, at the next
                // update of the page or in 10 s)
                container.__recoPlusJeTried = jeReady();
                if (!container.__recoPlusJeTried && container.querySelector('.recoplus-own')) { setTimeout(check, 10000); }
            });
        };
        // row already built whose Reco+ cards still wait for Jellyfin Enhanced, now ready
        if (container.__recoPlusDoneFor && !container.__recoPlusUpgrading && !container.__recoPlusJeTried && jeReady()
            && container.querySelector('.recoplus-own')) {
            upgrade(Array.prototype.slice.call(container.querySelectorAll('.recoplus-own')));
            return;
        }
        var first = Array.prototype.find.call(container.children, isCard);
        // row without any library title: Home Screen Sections creates it hidden; it lives on its titles outside the library
        var marker = first || EMPTY_ROW;
        if (!first && !layout.some(function (t) { return !!t; })) { return; }
        // already processed for this rendering of HSS (even if no title found its place): nothing to redo. A row without any
        // library title has no first card that changes when jellyfin-web reloads it in the same container (back on the
        // home screen): it is done only if the cards placed there are still there, otherwise it stayed empty and hidden
        var done = container.__recoPlusDoneFor === marker && (first || !container.__recoPlusPlaced);
        if (done || container.querySelector('.' + EXT)) { return; }
        var wanted = {};
        layout.forEach(function (t) { if (t) { wanted[t] = true; } });
        var ext = buildCards(d, shape, (d.items || []).filter(function (it) { return wanted[keyOf(it)]; }));
        var lib = Array.prototype.filter.call(container.children, isCard);
        container.__recoPlusDoneFor = lib[0] || EMPTY_ROW;
        container.__recoPlusPlaced = 0;
        container.__recoPlusJeTried = false;
        if (!ext.length) { return; }
        var byKey = {};
        ext.forEach(function (c) { byKey[(c.getAttribute('data-rp-id') || '').replace(/^tmdb:/, '')] = c; });
        var seq = compose(lib, layout, byKey, size || d.rowSize || lib.length);
        var spare = lib.filter(function (l) { return seq.indexOf(l) < 0; });
        spare.forEach(function (l) { l.remove(); });   // taken out of the row (kept to fill a place left free)
        container.__recoPlusSpare = layout.some(function (t) { return !t; }) ? spare.slice() : [];
        container.__recoPlusRemoved = spare;
        seq.forEach(function (n) { container.appendChild(n); });
        container.__recoPlusPlaced = ext.filter(function (c) { return seq.indexOf(c) >= 0; }).length;
        var section = container.closest('.verticalSection');
        if (section && seq.length) { section.classList.remove('hide'); }
        upgrade(ext.filter(function (c) { return seq.indexOf(c) >= 0; }));
    }

    // ---- separate row (without Home Screen Sections)

    function standalone(sections, d) {
        var cards = buildCards(d, 'Portrait');
        if (!cards.length || document.getElementById(ROW_ID)) { return; }
        var sec = el('div', 'verticalSection');
        sec.id = ROW_ID;
        var head = el('div', 'sectionTitleContainer sectionTitleContainer-cards padded-left');
        head.appendChild(el('h2', 'sectionTitle sectionTitle-cards', d.title || TX.title));
        sec.appendChild(head);
        // the scroller of Jellyfin's rows (same classes as its own, sections/recentlyAdded.ts): arrows on a
        // computer, wheel, drag, focus centered on a TV; jellyfin-web activates it by itself ("is" attribute)
        var scroller = el('div', 'padded-top-focusscale padded-bottom-focusscale');
        scroller.setAttribute('is', 'emby-scroller');
        scroller.setAttribute('data-centerfocus', 'true');
        // not "emby-itemscontainer": multiple selection, context menu and refresh assume titles of the
        // library. Jellyfin still calls pause() on each .itemsContainer when leaving the Home tab
        // (homeSections.pause, without checking it exists; resume() checks): an empty pause (issue #123)
        var row = el('div', 'itemsContainer scrollSlider focuscontainer-x');
        row.pause = function () {};
        cards.forEach(function (c) { row.appendChild(c); });
        scroller.appendChild(row);
        sec.appendChild(scroller);
        var first = sections.firstElementChild;
        if (first && first.nextSibling) { sections.insertBefore(sec, first.nextSibling); } else { sections.appendChild(sec); }
        // Jellyfin's scroller missing (not activated in time, other version): native scrolling, visible bar
        setTimeout(function () { if (!scroller.scroller) { scroller.classList.add('recoplus-scrollrow'); } }, typeof window.__recoPlusScrollerMs === 'number' ? window.__recoPlusScrollerMs : SCROLLER_MS);
        upgradeCards(d, cards, 'Portrait', null).then(null, function () { /* Reco+ cards kept */ });
    }

    function homeSections() {
        return document.querySelector('#homeTab .sections, #indexPage .tabContent[data-index="0"] .sections');
    }

    // ---- titles of the "Because you liked …" rows

    function renameRows(d) {
        var t = d && d.rowTitles;
        if (!t) { return; }
        Object.keys(t).forEach(function (id) {
            if (!ROW.test(id)) { return; }
            var h = document.querySelector('.verticalSection.' + id + ' .sectionTitle');
            if (h && h.textContent !== t[id]) { h.textContent = t[id]; }
        });
    }

    // ---- impressions (seen on screen / opened)

    var timers = new WeakMap(), io = null;

    // home activity: the row, the place in the row and whether the title is outside the library; the server dates
    // the event and adds the settings of the section
    function note(kind, card) {
        if (track.kinds.indexOf(kind) < 0 || !card) { return; }
        var sec = recoSection(card), id = cardId(card);
        if (!sec || !id) { return; }
        var row = sec.id === ROW_ID ? 'Extended' : '';
        for (var i = 0; !row && i < sec.classList.length; i++) {
            var c = sec.classList[i];
            if (c.indexOf(SECTION_PREFIX) === 0 && c.length > SECTION_PREFIX.length) { row = c.slice(SECTION_PREFIX.length); }
        }
        var pos = Array.prototype.indexOf.call(sec.querySelectorAll('.card'), card) + 1;
        if (row && pos > 0) { track.events.push({ Kind: kind, Item: id, Row: row, Pos: pos, Ext: card.classList.contains('recoplus-ext') }); }
    }

    function today() { return new Date().toISOString().slice(0, 10); }

    function cardId(card) {
        var id = card.getAttribute('data-rp-id') || card.getAttribute('data-id') || '';
        return /^(?:[0-9a-fA-F]{32}|[0-9a-fA-F-]{36}|tmdb:(?:movie|tv):[0-9]{1,9})$/.test(id) ? id.replace(/-/g, '').toLowerCase() : null;
    }

    function recoSection(node) {
        var s = node && node.closest ? node.closest('.verticalSection') : null;
        if (!s) { return null; }
        if (s.id === ROW_ID) { return s; }
        for (var i = 0; i < s.classList.length; i++) {
            if (s.classList[i].indexOf(SECTION_PREFIX) === 0) { return s; }
        }
        return null;
    }

    function markShown(card) {
        var id = cardId(card);
        if (!id || !signedIn() || (!track.on && !track.kinds.length)) { return; }
        var d = today();
        if (track.day !== d) { track.day = d; track.sent = {}; }
        if (track.sent[id]) { return; }
        track.sent[id] = true;
        if (track.on) { track.shown.push(id); }
        note('shown', card);
    }

    function flush() {
        var a = api();
        if (!signedIn() || (!track.shown.length && !track.opened.length && !track.events.length)) { return; }
        var body = { Shown: track.shown.splice(0, 100), Opened: track.opened.splice(0, 100), Events: track.events.splice(0, 200) };
        a.ajax({ type: 'POST', url: a.getUrl('RecoPlus/Impressions'), data: JSON.stringify(body), contentType: 'application/json' })
            .then(null, function () { /* lost: no matter */ });
    }

    function watchCards() {
        if ((!track.on && !track.kinds.length) || typeof IntersectionObserver !== 'function') { return; }
        io = io || new IntersectionObserver(function (entries) {
            entries.forEach(function (e) {
                var card = e.target;
                clearTimeout(timers.get(card));
                if (e.isIntersecting && e.intersectionRatio >= 0.5) {
                    timers.set(card, setTimeout(function () {
                        if (document.visibilityState === 'visible' && card.isConnected) { markShown(card); }
                    }, SEEN_MS));
                }
            });
        }, { threshold: [0, 0.5, 1] });
        var cards = document.querySelectorAll('.verticalSection[class*="' + SECTION_PREFIX + '"] .card, #' + ROW_ID + ' .card');
        Array.prototype.forEach.call(cards, function (c) {
            if (c.__rpObserved || !recoSection(c)) { return; }
            c.__rpObserved = true;
            io.observe(c);
        });
    }

    document.addEventListener('click', function (ev) {
        var card = ev.target && ev.target.closest ? ev.target.closest('.card') : null;
        if (!card || !recoSection(card)) { return; }
        var id = cardId(card);
        if (!id) { return; }
        remember(id);
        signedIn();
        if (track.on) { track.opened.push(id); }
        note('open', card);
        flush();
    }, true);

    // ---- why this title (page of the title opened from a Reco+ row)

    var FROM_KEY = 'recoplus.from', FROM_MS = 30 * 60 * 1000;
    function remember(id) {
        try { window.sessionStorage.setItem(FROM_KEY, JSON.stringify({ id: id, at: Date.now() })); } catch (e) { /* storage unavailable */ }
    }
    function cameFrom() {
        try { var f = JSON.parse(window.sessionStorage.getItem(FROM_KEY) || 'null'); return f && Date.now() - f.at < FROM_MS ? f.id : null; } catch (e) { return null; }
    }
    function detailsId() {
        var m = /[?&]id=([0-9a-fA-F-]{32,36})(?:&|$)/.exec(window.location.hash || '') || /[?&]id=([0-9a-fA-F-]{32,36})(?:&|$)/.exec(window.location.search || '');
        return /details/i.test((window.location.hash || '') + (window.location.pathname || '')) && m ? m[1].replace(/-/g, '').toLowerCase() : null;
    }
    function detailsReason(d) {
        var id = detailsId();
        var old = document.querySelector('.recoplus-reason');
        var why = id && id === cameFrom() && d && d.reasons ? d.reasons[id] : null;
        if (!why) { if (old && old.getAttribute('data-rp-for') !== id) { old.remove(); } return; }
        var name = document.querySelector('.itemDetailPage:not(.hide) .itemName, #itemDetailPage:not(.hide) .itemName, .detailPagePrimaryContainer .itemName');
        if (!name || (old && old.getAttribute('data-rp-for') === id && old.isConnected)) { return; }
        if (old) { old.remove(); }
        var line = el('div', 'recoplus-reason', why);   // text from the server, inserted as plain text
        line.setAttribute('data-rp-for', id);
        name.insertAdjacentElement('afterend', line);
    }
    document.addEventListener('visibilitychange', function () { if (document.visibilityState === 'hidden') { flush(); } });
    setInterval(flush, FLUSH_MS);

    var busy = false;
    function check() {
        if (busy) { return; }
        if (detailsId()) { load().then(detailsReason); return; }   // page of a title: the reason only
        var sections = homeSections();
        if (!sections || !sections.children.length) { return; }
        busy = true;
        load().then(function (d) {
            busy = false;
            if (!d) { return; }
            detailsReason(d);
            renameRows(d);
            track.on = !!d.track;
            track.kinds = Array.isArray(d.activity) ? d.activity : [];
            watchCards();
            if (!d.enabled || !d.items || !d.items.length) { return; }
            if (d.hss) {
                Object.keys(d.layouts || {}).forEach(function (id) {
                    var layout = d.layouts[id];
                    if (!ROW.test(id) || !Array.isArray(layout)) { return; }
                    var c = document.querySelector('.verticalSection.' + id + ' .itemsContainer');
                    if (c) { mix(c, d, layout, (d.rowSizes || {})[id]); }
                });
            } else if (d.homeRow && !document.getElementById(ROW_ID)) {
                var s = homeSections();
                if (s && s.children.length) { standalone(s, d); }
            }
        }, function () { busy = false; });
    }

    window.__recoPlusCompose = compose; // for the tests
    window.__recoPlusCardId = cardId;
    window.__recoPlusFitShape = fitShape;

    // a single sheet for all the script sets on the home screen and the title pages: layout only, no color
    // (those of Jellyfin's theme apply); only the image of a card, a datum, stays in its style attribute
    var style = el('style');
    style.textContent = [
        '.recoplus-scrollrow{overflow-x:auto;overflow-y:hidden}',
        '.recoplus-scrollrow>.itemsContainer{display:flex;flex-wrap:nowrap}',
        '.cardImageContainer.recoplus-whole{background-size:contain;background-repeat:no-repeat;background-position:center}',
        // Jellyfin's .card shows a hand over the whole card (its own open everywhere): on a Reco+ card, only
        // the poster (link) and the Request button are clickable, they keep theirs
        '.card.recoplus-own{cursor:default}',
        '.recoplus-request{display:block;margin:.3em auto 0;padding:.3em .9em;font-size:.85em}',
        '.recoplus-reason{font-size:.9em;opacity:.6;margin:.25em 0 .4em}'
    ].join('\n');
    (document.head || document.documentElement).appendChild(style);

    var scheduled = false;
    new MutationObserver(function () {
        if (scheduled) { return; }
        scheduled = true;
        setTimeout(function () { scheduled = false; check(); }, 400);
    }).observe(document.documentElement, { childList: true, subtree: true });
    // as soon as the script loads: the account's list and Jellyfin Enhanced's Seerr module are asked at once,
    // without waiting for the first display of the home screen
    load();
    jeLoad();
    setTimeout(check, 0); // home screen already shown when the script loads
})();
