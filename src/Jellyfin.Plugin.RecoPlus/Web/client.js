/* Reco+ — script de l'accueil de l'interface web.
   - Rangées « Parce que tu as aimé … » : le titre générique déclaré à Home Screen Sections est remplacé par celui du compte.
   - Affichages : une carte d'une rangée Reco+ visible au moins une seconde, onglet au premier plan, compte connecté,
     est notée « vue » (une fois par jour) ; une carte ouverte est notée « ouverte ». Rien d'autre n'est envoyé.
   - Pourquoi ce titre : sur la fiche d'un titre ouvert depuis une rangée Reco+, une ligne discrète sous son nom (rien
     sur les cartes de l'accueil). La raison vient du serveur, dans la langue du compte.
   Titres hors bibliothèque (mode étendu) :
   - Home Screen Sections présent : chaque rangée Reco+ qui en reçoit (réglage par rangée : Seerr seul ou mélange) est
     recomposée selon le serveur, qui a décidé de la place de chaque titre ; la rangée garde sa taille.
   - Cartes Reco+ tout de suite (le serveur a tout ce qu'il faut) ; Jellyfin Enhanced présent et relié à Seerr : chacune
     est remplacée à sa place, dès que sa fiche arrive, par celle de Jellyfin Enhanced (fiche, bouton « Demander », état
     Seerr du moment : un titre demandé ou arrivé entre-temps quitte la rangée). Fiches gardées 10 minutes.
   - Sinon : cartes Reco+ (demande via /RecoPlus/Request), et sans HSS une rangée à part, sous la première.
   Tout le texte est inséré en textContent (aucun HTML venant du serveur). */
(function () {
    'use strict';
    // textes de l'interface, remplacés par ceux du serveur (dans la langue retenue) dès la première réponse
    var TX = { request: 'Request', requested: '✓ requested', failed: 'Request failed', series: 'series', because: 'Because you liked {0}', title: 'Discover for you' };
    if (window.__recoPlusClient) { return; }
    window.__recoPlusClient = true;

    var ROW_ID = 'recoplus-extended-row';
    var EXT = 'recoplus-ext';
    var SECTION_PREFIX = 'RecoPlus';
    var SEEN_MS = 1000;
    var FLUSH_MS = 15000;
    var JE_WAIT_MS = 6000;
    var JE_DETAILS_MS = 10 * 60 * 1000;   // fiches Jellyfin Enhanced gardées pour la session (retour à l'accueil sans attente)
    var JE_PARALLEL = 8;
    var SCROLLER_MS = 1500;   // délai laissé à jellyfin-web pour activer le défileur de la rangée à part
    var TTL = 5 * 60 * 1000;
    var cache = { at: 0, user: null, data: null, pending: null };

    function api() { return window.ApiClient; }
    function je() { return window.JellyfinEnhanced; }

    function el(tag, cls, text) {
        var e = document.createElement(tag);
        if (cls) { e.className = cls; }
        if (text !== undefined) { e.textContent = text; }
        return e;
    }

    function load() {
        var a = api();
        if (!a || !a.getCurrentUserId || !a.getCurrentUserId()) { return Promise.resolve(null); }
        var uid = a.getCurrentUserId();
        if (cache.data && cache.user === uid && Date.now() - cache.at < TTL) { return Promise.resolve(cache.data); }
        if (cache.pending) { return cache.pending; }
        // langue de l'interface Jellyfin (attribut lang posé par l'interface web), sinon celle du navigateur ; le serveur
        // applique le réglage de langue du plugin et rend tous les textes dans la langue retenue
        var lang = document.documentElement.getAttribute('lang') || navigator.language || '';
        cache.pending = a.getJSON(a.getUrl('RecoPlus/Extended', { lang: lang })).then(function (d) {
            if (d && d.texts) { TX = d.texts; }
            if (d && d.report) { report(a, uid); }
            cache = { at: Date.now(), user: uid, data: d, pending: null };
            return d;
        }, function () { cache.pending = null; return null; });
        return cache.pending;
    }

    // Pays du compte (dates des nouvelles sorties) : fuseau horaire et langues du navigateur, rien d'autre, une fois par
    // session et par compte ; le serveur vérifie chaque valeur
    var reported = {};
    function report(a, uid) {
        if (reported[uid]) { return; }
        reported[uid] = true;
        var zone = '';
        try { zone = Intl.DateTimeFormat().resolvedOptions().timeZone || ''; } catch (e) { /* navigateur sans Intl */ }
        var langs = (navigator.languages && navigator.languages.length ? navigator.languages : [navigator.language || '']).slice(0, 4);
        a.ajax({ type: 'POST', url: a.getUrl('RecoPlus/Client'), data: JSON.stringify({ TimeZone: zone, Languages: langs, Ui: document.documentElement.getAttribute('lang') || '' }), contentType: 'application/json' })
            .then(null, function () { /* perdu : renvoyé à la prochaine session */ });
    }

    // ---- cartes Jellyfin Enhanced

    function jeReady() {
        var j = je();
        return !!(j && j.jellyseerrUI && typeof j.jellyseerrUI.createJellyseerrCard === 'function'
            && j.jellyseerrAPI && typeof j.jellyseerrAPI.checkUserStatus === 'function'
            && typeof j.jellyseerrAPI.fetchMovieDetails === 'function' && typeof j.jellyseerrAPI.fetchTvShowDetails === 'function');
    }

    // Pourquoi ce titre est proposé (raison donnée par le serveur ; anciennes réponses : le titre aimé d'origine)
    function reasonOf(it) {
        return it.Reason || (it.Because ? TX.because.replace('{0}', it.Because) : '');
    }

    // Seerr : 2 en attente, 3 en cours, 4 partiellement disponible, 5 disponible, 6 sur liste noire
    function stillProposable(details) {
        var s = details && details.mediaInfo ? details.mediaInfo.status : 0;
        return !(s >= 2 && s <= 6);
    }

    function pool(items, size, fn) {
        var out = new Array(items.length);
        var next = 0;
        function worker() {
            if (next >= items.length) { return Promise.resolve(); }
            var i = next++;
            return Promise.resolve(fn(items[i])).then(function (r) { out[i] = r; }, function () { out[i] = null; }).then(worker);
        }
        var ws = [];
        for (var k = 0; k < Math.min(size, items.length); k++) { ws.push(worker()); }
        return Promise.all(ws).then(function () { return out; });
    }

    // Jellyfin Enhanced (12.17 et après) ne charge son module Seerr que sur ses propres pages : on le lui demande par son
    // chargeur public (JE.loader.ensure), une fois, s'il est relié à Seerr. Sans chargeur ou sans Seerr : rien.
    var jeAsked = false;
    function jeLoad() {
        var j = je();
        if (jeAsked || jeReady() || !j || !j.loader || typeof j.loader.ensure !== 'function') { return; }
        if (j.pluginConfig && !j.pluginConfig.JellyseerrEnabled) { return; }
        jeAsked = true;
        try { Promise.resolve(j.loader.ensure(['seerr-api', 'seerr'])).catch(function () {}); } catch (e) { /* chargeur d'une autre forme : cartes Reco+ */ }
    }

    // Attend Jellyfin Enhanced (il charge ses modules après coup) : jusqu'à 6 s, sinon cartes Reco+ (remplacées dès qu'il arrive)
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

    // ---- forme des cartes : celle de la rangée (HSS affiche les rangées de plugins en paysage)

    function isTmdbPath(p) { return !!p && /^\/[A-Za-z0-9._-]+$/.test(p); }

    function shapeOf(container) {
        var isLib = function (c) { return c.classList && c.classList.contains('card') && !c.classList.contains(EXT); };
        var ref = container && Array.prototype.find.call(container.children, isLib);
        // rangée sans carte de la bibliothèque (« À venir ») : la forme des autres rangées Reco+
        if (!ref) { ref = Array.prototype.find.call(document.querySelectorAll('.verticalSection[class*="RecoPlus"] .itemsContainer > .card'), isLib); }
        var m = ref && /(?:^|\s)overflow(\w+)Card(?:\s|$)/.exec(ref.className);
        return m ? m[1] : 'Portrait';
    }

    // Met une carte (de Jellyfin Enhanced ou de Reco+) à la forme voulue ; en paysage, l'image de fond TMDb plutôt que l'affiche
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
            img.classList.add('recoplus-whole');   // pas d'image de fond : l'affiche entière, sans la rogner
        }
        return card;
    }

    // Fiche refusée par Jellyfin Enhanced pour ce compte (403 : contrôle parental, droits Seerr) : le titre n'est pas montré.
    // Autre échec (délai, erreur de Seerr) : il garde une carte Reco+.
    function jeRefused(it) {
        var a = api();
        return a.getJSON(a.getUrl('JellyfinEnhanced/jellyseerr/' + (it.MediaType === 'tv' ? 'tv' : 'movie') + '/' + encodeURIComponent(it.TmdbId)))
            .then(function () { return false; }, function (e) { return !!e && e.status === 403; });
    }

    // fiche Jellyfin Enhanced d'un titre, gardée JE_DETAILS_MS (null : illisible, redemandée la fois suivante)
    var jeDetails = {};
    function jeFetch(j, it) {
        var k = keyOf(it), hit = jeDetails[k];
        if (hit && Date.now() - hit.at < JE_DETAILS_MS) { return Promise.resolve(hit.det); }
        var f = it.MediaType === 'tv' ? j.jellyseerrAPI.fetchTvShowDetails : j.jellyseerrAPI.fetchMovieDetails;
        return Promise.resolve(f(it.TmdbId)).then(function (det) {
            if (det) { jeDetails[k] = { at: Date.now(), det: det }; }
            return det;
        });
    }

    // Remplace chaque carte Reco+ de `cards` (déjà affichées) par celle de Jellyfin Enhanced, à sa place, dès que sa fiche
    // arrive ; un titre demandé ou disponible entre-temps, ou refusé au compte, quitte la rangée (gone) ; une fiche
    // illisible garde la carte Reco+. Sans Jellyfin Enhanced prêt à temps : rien (les cartes Reco+ restent).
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

    // ---- cartes Reco+ (sans Jellyfin Enhanced)

    function poster(p) {
        return isTmdbPath(p) ? 'https://image.tmdb.org/t/p/w300' + p : '';
    }

    // page du titre : celle de Seerr si son adresse publique est réglée (on peut y demander le titre), sinon celle de TMDb.
    // Toujours un lien : une carte de Jellyfin (.card, .cardContent) promet un clic par son curseur, elle doit le tenir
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
        // un vrai lien : clavier, nouvel onglet, lecteur d'écran
        var img = el('a', 'cardImageContainer coveredImage cardContent');
        img.href = titleLink(d, it);
        img.target = '_blank';
        img.rel = 'noopener noreferrer';
        img.setAttribute('aria-label', it.Name || '');
        var p = poster(it.PosterPath);
        if (p) { img.style.backgroundImage = 'url("' + p + '")'; }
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

    // cartes Reco+ de ces titres, tout de suite (remplacées ensuite par celles de Jellyfin Enhanced, upgradeCards)
    function buildCards(d, shape, subset) {
        return (subset || d.items || []).map(function (it) { return ownCard(d, it, shape); });
    }

    // ---- rangées Home Screen Sections avec titres hors bibliothèque

    function keyOf(it) { return (it.MediaType === 'tv' ? 'tv' : 'movie') + ':' + it.TmdbId; }

    // Ordre final d'une rangée : « » = la carte suivante de la bibliothèque, « movie:123 » = ce titre hors bibliothèque
    // (absent s'il a été écarté). Une rangée qui garde des titres de la bibliothèque se complète avec les suivants si un
    // titre hors bibliothèque manque ; une rangée Seerr seule, non. Jamais plus de `size` cartes.
    function compose(lib, layout, byKey, size) {
        var seq = [], li = 0, hasLib = false;
        layout.forEach(function (t) {
            if (!t) { hasLib = true; if (li < lib.length) { seq.push(lib[li++]); } return; }
            if (byKey[t]) { seq.push(byKey[t]); }
        });
        while (hasLib && seq.length < size && li < lib.length) { seq.push(lib[li++]); }
        return seq.slice(0, Math.max(0, size | 0));
    }

    var EMPTY_ROW = {};   // repère d'une rangée traitée qui n'avait aucune carte de la bibliothèque

    function mix(container, d, layout, size) {
        var isCard = function (c) { return c.classList.contains('card') && !c.classList.contains(EXT); };
        var shape = shapeOf(container);
        // un titre qui quitte la rangée (demandé entre-temps, refusé au compte) : la carte de la bibliothèque suivante prend
        // sa place, si la rangée en garde ; une rangée qui n'a plus aucune carte retrouve celles de la bibliothèque
        var refill = function () {
            if (!container.isConnected) { return; }
            var n = (container.__recoPlusSpare || []).shift();
            if (n) { container.appendChild(n); }
            if (!container.querySelector('.card')) { (container.__recoPlusRemoved || []).forEach(function (l) { container.appendChild(l); }); }
        };
        var upgrade = function (cards) {
            container.__recoPlusUpgrading = true;
            upgradeCards(d, cards, shape, refill).then(null, function () { /* cartes Reco+ gardées */ }).then(function () {
                container.__recoPlusUpgrading = false;
                // Jellyfin Enhanced pas prêt à temps : une seule autre tentative quand il le sera (check, à la prochaine
                // mise à jour de la page ou dans 10 s)
                container.__recoPlusJeTried = jeReady();
                if (!container.__recoPlusJeTried && container.querySelector('.recoplus-own')) { setTimeout(check, 10000); }
            });
        };
        // rangée déjà composée dont des cartes Reco+ attendent encore Jellyfin Enhanced, maintenant prêt
        if (container.__recoPlusDoneFor && !container.__recoPlusUpgrading && !container.__recoPlusJeTried && jeReady()
            && container.querySelector('.recoplus-own')) {
            upgrade(Array.prototype.slice.call(container.querySelectorAll('.recoplus-own')));
            return;
        }
        var first = Array.prototype.find.call(container.children, isCard);
        // rangée sans titre de la bibliothèque : Home Screen Sections la crée masquée ; elle vit de ses titres hors bibliothèque
        var marker = first || EMPTY_ROW;
        if (!first && !layout.some(function (t) { return !!t; })) { return; }
        // déjà traitée pour ce rendu de HSS (même si aucun titre n'a trouvé sa place) : rien à refaire. Une rangée sans titre de
        // la bibliothèque n'a pas de première carte qui change quand jellyfin-web la recharge dans le même conteneur (retour
        // sur l'accueil) : elle n'est faite que si les cartes posées y sont encore, sinon elle restait vide et masquée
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
        spare.forEach(function (l) { l.remove(); });   // sortis de la rangée (gardés pour combler une place libérée)
        container.__recoPlusSpare = layout.some(function (t) { return !t; }) ? spare.slice() : [];
        container.__recoPlusRemoved = spare;
        seq.forEach(function (n) { container.appendChild(n); });
        container.__recoPlusPlaced = ext.filter(function (c) { return seq.indexOf(c) >= 0; }).length;
        var section = container.closest('.verticalSection');
        if (section && seq.length) { section.classList.remove('hide'); }
        upgrade(ext.filter(function (c) { return seq.indexOf(c) >= 0; }));
    }

    // ---- rangée à part (sans Home Screen Sections)

    function standalone(sections, d) {
        var cards = buildCards(d, 'Portrait');
        if (!cards.length || document.getElementById(ROW_ID)) { return; }
        var sec = el('div', 'verticalSection');
        sec.id = ROW_ID;
        var head = el('div', 'sectionTitleContainer sectionTitleContainer-cards padded-left');
        head.appendChild(el('h2', 'sectionTitle sectionTitle-cards', d.title || TX.title));
        sec.appendChild(head);
        // le défileur des rangées de Jellyfin (mêmes classes que les siennes, sections/recentlyAdded.ts) : flèches sur
        // ordinateur, molette, glisser, focus centré sur une TV ; jellyfin-web l'active de lui-même (attribut « is »)
        var scroller = el('div', 'padded-top-focusscale padded-bottom-focusscale');
        scroller.setAttribute('is', 'emby-scroller');
        scroller.setAttribute('data-centerfocus', 'true');
        // pas « emby-itemscontainer » : sélection multiple, menu contextuel et rafraîchissement supposent des titres de
        // la bibliothèque. Jellyfin appelle pourtant pause() sur chaque .itemsContainer en quittant l'onglet Accueil
        // (homeSections.pause, sans vérifier qu'elle existe ; resume() vérifie) : une pause vide (ticket #123)
        var row = el('div', 'itemsContainer scrollSlider focuscontainer-x');
        row.pause = function () {};
        cards.forEach(function (c) { row.appendChild(c); });
        scroller.appendChild(row);
        sec.appendChild(scroller);
        var first = sections.firstElementChild;
        if (first && first.nextSibling) { sections.insertBefore(sec, first.nextSibling); } else { sections.appendChild(sec); }
        // défileur de Jellyfin absent (pas activé à temps, autre version) : défilement natif, barre visible
        setTimeout(function () { if (!scroller.scroller) { scroller.classList.add('recoplus-scrollrow'); } }, typeof window.__recoPlusScrollerMs === 'number' ? window.__recoPlusScrollerMs : SCROLLER_MS);
        upgradeCards(d, cards, 'Portrait', null).then(null, function () { /* cartes Reco+ gardées */ });
    }

    function homeSections() {
        return document.querySelector('#homeTab .sections, #indexPage .tabContent[data-index="0"] .sections');
    }

    // ---- titres des rangées « Parce que tu as aimé … »

    function renameRows(d) {
        var t = d && d.rowTitles;
        if (!t) { return; }
        Object.keys(t).forEach(function (id) {
            if (!/^RecoPlus[A-Za-z0-9]+$/.test(id)) { return; }
            var h = document.querySelector('.verticalSection.' + id + ' .sectionTitle');
            if (h && h.textContent !== t[id]) { h.textContent = t[id]; }
        });
    }

    // ---- affichages (vu à l'écran / ouvert)

    // on : titres montrés (facteur du moteur) ; kinds : sortes notées pour la mesure de l'activité (vide : coupée, le défaut)
    var track = { on: false, kinds: [], day: '', sent: {}, shown: [], opened: [], events: [], timers: new WeakMap(), io: null };

    // activité de l'accueil : la rangée, la place dans la rangée et si le titre est hors bibliothèque ; le serveur date
    // l'événement et y joint les réglages de la section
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
        if (!id) { return; }
        var d = today();
        if (track.day !== d) { track.day = d; track.sent = {}; }
        if (track.sent[id]) { return; }
        track.sent[id] = true;
        if (track.on) { track.shown.push(id); }
        note('shown', card);
    }

    function flush() {
        var a = api();
        if (!a || (!track.shown.length && !track.opened.length && !track.events.length)) { return; }
        var body = { Shown: track.shown.splice(0, 100), Opened: track.opened.splice(0, 100), Events: track.events.splice(0, 200) };
        a.ajax({ type: 'POST', url: a.getUrl('RecoPlus/Impressions'), data: JSON.stringify(body), contentType: 'application/json' })
            .then(null, function () { /* perdu : sans importance */ });
    }

    function observer() {
        if (track.io || typeof IntersectionObserver !== 'function') { return track.io; }
        track.io = new IntersectionObserver(function (entries) {
            entries.forEach(function (e) {
                var card = e.target;
                var t = track.timers.get(card);
                if (t) { clearTimeout(t); track.timers.delete(card); }
                if (e.isIntersecting && e.intersectionRatio >= 0.5) {
                    track.timers.set(card, setTimeout(function () {
                        track.timers.delete(card);
                        if (document.visibilityState === 'visible' && card.isConnected) { markShown(card); }
                    }, SEEN_MS));
                }
            });
        }, { threshold: [0, 0.5, 1] });
        return track.io;
    }

    function watchCards() {
        if (!track.on && !track.kinds.length) { return; }
        var io = observer();
        if (!io) { return; }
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
        if (track.on) { track.opened.push(id); }
        note('open', card);
        flush();
    }, true);

    // ---- pourquoi ce titre (fiche du titre ouvert depuis une rangée Reco+)

    var FROM_KEY = 'recoplus.from', FROM_MS = 30 * 60 * 1000;
    function remember(id) {
        try { window.sessionStorage.setItem(FROM_KEY, JSON.stringify({ id: id, at: Date.now() })); } catch (e) { /* stockage indisponible */ }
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
        var line = el('div', 'recoplus-reason', why);   // texte du serveur, inséré en texte brut
        line.setAttribute('data-rp-for', id);
        name.insertAdjacentElement('afterend', line);
    }
    document.addEventListener('visibilitychange', function () { if (document.visibilityState === 'hidden') { flush(); } });
    setInterval(flush, FLUSH_MS);

    var busy = false;
    function check() {
        if (busy) { return; }
        if (detailsId()) { load().then(detailsReason); return; }   // fiche d'un titre : la raison seulement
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
                    if (!/^RecoPlus[A-Za-z0-9]+$/.test(id) || !Array.isArray(layout)) { return; }
                    var c = document.querySelector('.verticalSection.' + id + ' .itemsContainer');
                    if (c) { mix(c, d, layout, (d.rowSizes || {})[id]); }
                });
            } else if (d.homeRow && !document.getElementById(ROW_ID)) {
                var s = homeSections();
                if (s && s.children.length) { standalone(s, d); }
            }
        }, function () { busy = false; });
    }

    window.__recoPlusCompose = compose; // pour les tests
    window.__recoPlusCardId = cardId;
    window.__recoPlusFitShape = fitShape;

    // une seule feuille pour tout ce que le script pose sur l'accueil et les fiches : de la mise en page, aucune couleur
    // (celles du thème de Jellyfin s'appliquent) ; seule l'image d'une carte, une donnée, reste dans son attribut style
    var style = el('style');
    style.textContent = [
        '.recoplus-scrollrow{overflow-x:auto;overflow-y:hidden}',
        '.recoplus-scrollrow>.itemsContainer{display:flex;flex-wrap:nowrap}',
        '.cardImageContainer.recoplus-whole{background-size:contain;background-repeat:no-repeat;background-position:center}',
        // .card de Jellyfin montre une main sur toute la carte (les siennes s'ouvrent partout) : sur une carte Reco+, seuls
        // l'affiche (lien) et le bouton Demander sont cliquables, ils gardent la leur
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
    // dès le chargement du script : la liste du compte et le module Seerr de Jellyfin Enhanced sont demandés tout de suite,
    // sans attendre le premier affichage de l'accueil
    load();
    jeLoad();
    setTimeout(check, 0); // accueil déjà affiché au chargement du script
})();
