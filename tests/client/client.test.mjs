// Tests du script client (mode étendu) dans un DOM simulé : node tests/client/client.test.mjs (jsdom requis).
import assert from 'node:assert/strict';
import { JSDOM } from 'jsdom';
import { readdirSync } from 'node:fs';
import { join } from 'node:path';
import { test, wait, finish, repoText, track, ROOT } from './harness.mjs';

const SCRIPT = repoText('src/Jellyfin.Plugin.RecoPlus/Web/client.js');


function ext(n) {
    return Array.from({ length: n }, (_, i) => ({ MediaType: i % 3 === 2 ? 'tv' : 'movie', TmdbId: 1000 + i, Name: 'Ext ' + i, Year: 2020, PosterPath: '/p' + i + '.jpg', Vote: 7.1, Because: 'Aimé ' + i }));
}

// Page d'accueil : une section « Reprendre », puis éventuellement la section HSS « Pour toi » avec `lib` cartes.
// jeHttp : statut HTTP renvoyé par le proxy Seerr de Jellyfin Enhanced pour une fiche (200 par défaut)
function page({ hssCards = 0, data, je = null, io = null, jeWait = 0, shape = 'Portrait', jeHttp = {} }) {
    const dom = new JSDOM('<!doctype html><html><head></head><body><div id="indexPage"><div id="homeTab" class="tabContent" data-index="0"><div class="sections"></div></div></div></body></html>', { runScripts: 'outside-only', pretendToBeVisual: true });
    const w = track(dom.window);
    const calls = { getJSON: 0, posts: [], je: [] };
    w.ApiClient = {
        getCurrentUserId: () => 'u1',
        getUrl: (p, q) => '/' + p + (q ? '?' + new w.URLSearchParams(q).toString() : ''),
        getJSON: (url) => {
            const m = /JellyfinEnhanced\/jellyseerr\/(tv|movie)\/(\d+)$/.exec(url);
            if (m) { calls.je.push(url); const st = jeHttp[m[2]] || 200; return st === 200 ? Promise.resolve({}) : Promise.reject({ status: st }); }
            calls.getJSON++;
            calls.urls = (calls.urls || []).concat(url);
            return Promise.resolve(JSON.parse(JSON.stringify(data)));
        },
        ajax: (o) => { calls.posts.push(o); return Promise.resolve({}); },
    };
    if (je) { w.JellyfinEnhanced = je(w); }
    if (io) { w.IntersectionObserver = io; }
    w.__recoPlusJeWaitMs = jeWait;
    w.__recoPlusScrollerMs = 0;
    const sections = w.document.querySelector('.sections');
    sections.innerHTML = '<div class="verticalSection ContinueWatchingNextUp section0"><div class="itemsContainer"><div class="card">r</div></div></div>';
    const fill = (n) => {
        let s = sections.querySelector('.RecoPlusPourToi');
        if (!s) {
            s = w.document.createElement('div');
            s.className = 'verticalSection RecoPlusPourToi section1';
            s.innerHTML = '<div is="emby-scroller"><div is="emby-itemscontainer" class="itemsContainer scrollSlider"></div></div>';
            sections.appendChild(s);
        }
        s.querySelector('.itemsContainer').innerHTML = Array.from({ length: n }, (_, i) => `<div class="card overflow${shape}Card" data-lib="${i}" data-id="${String(i).padStart(32, 'a')}">L${i}</div>`).join('');
    };
    // autre section HSS (Films, Séries…) avec n cartes de la bibliothèque
    const add = (cls, n) => {
        const s = w.document.createElement('div');
        s.className = 'verticalSection ' + cls + ' section9';
        s.innerHTML = '<div is="emby-scroller"><div is="emby-itemscontainer" class="itemsContainer scrollSlider">'
            + Array.from({ length: n }, (_, i) => `<div class="card overflowPortraitCard" data-id="${String(i).padStart(32, 'b')}">L${i}</div>`).join('') + '</div></div>';
        sections.appendChild(s);
        return s;
    };
    if (hssCards) { fill(hssCards); }
    w.eval(SCRIPT);
    const rowOf = (cls) => Array.from(sections.querySelectorAll('.' + cls + ' .itemsContainer > *')).map((c) => (c.classList.contains('recoplus-ext') ? 'E:' + (c.getAttribute('data-rp-id') || '').split(':').pop() : 'L'));
    const row = () => rowOf('RecoPlusPourToi');
    return { w, sections, calls, fill, row, rowOf, add };
}

// fail : 'null' (fiche introuvable, comme JE après un 403) ou 'reject' (erreur remontée), pour chaque titre listé
function jeStub({ active = true, userFound = true, status = {}, fail = { 1003: 'null' } } = {}) {
    const answer = (id, d) => (fail[id] === 'reject' ? Promise.reject(new Error('HTTP 403')) : Promise.resolve(fail[id] === 'null' ? null : d));
    const cnt = { n: 0 };
    return (w) => ({
        jellyseerrAPI: {
            get fetched() { return cnt.n; },
            checkUserStatus: () => Promise.resolve({ active, userFound }),
            fetchMovieDetails: (id) => { cnt.n++; return answer(id, { id, title: 'M' + id, backdropPath: '/b' + id + '.jpg', mediaInfo: status[id] ? { status: status[id] } : undefined }); },
            fetchTvShowDetails: (id) => { cnt.n++; return answer(id, { id, name: 'T' + id, backdropPath: '/b' + id + '.jpg', mediaInfo: status[id] ? { status: status[id] } : undefined }); },
        },
        jellyseerrUI: {
            created: [],
            createJellyseerrCard(item, a, u) {
                this.created.push({ item, a, u });
                const c = w.document.createElement('div');
                c.className = 'card overflowPortraitCard jellyseerr-card';
                c.dataset.tmdb = String(item.id);
                c.innerHTML = '<div class="cardBox"><div class="cardScalable"><div class="cardPadder cardPadder-overflowPortrait"></div><div class="cardImageContainer" data-je-poster="https://image.tmdb.org/t/p/w400/p.jpg"></div></div></div>';
                return c;
            },
        },
    });
}

const keyOf = (it) => (it.MediaType === 'tv' ? 'tv' : 'movie') + ':' + it.TmdbId;
// composition comme celle du serveur à intervalle fixe : la carte p (1, 2, …) est hors bibliothèque si p est un multiple de `every`
function inter(size, items, every = 3) {
    const out = [];
    let e = 0;
    for (let p = 1; p <= size; p++) { out.push(p % every === 0 && e < items.length ? keyOf(items[e++]) : ''); }
    return out;
}
const pour = (layout) => ({ RecoPlusPourToi: layout });
const base = { enabled: true, homeRow: true, hss: true, rowSize: 6, canRequest: true, title: 'À découvrir', seerrUrl: 'https://seerr.example', items: ext(8), layouts: pour(inter(6, ext(8))) };

await test('no HTML is ever inserted from a string in any page or script (only emptied)', () => {
    // text from outside (titles, logs, server messages) goes in through textContent: a string parsed as HTML would run
    // what it carries; emptying an element (innerHTML = '') parses nothing
    const web = 'src/Jellyfin.Plugin.RecoPlus/Web';
    const files = readdirSync(join(ROOT, web), { recursive: true }).filter((f) => /\.(js|html)$/.test(f));
    assert.ok(files.length >= 4);
    for (const f of files) {
        const src = repoText(web + '/' + f);
        assert.doesNotMatch(src, /insertAdjacentHTML|outerHTML\s*=|document\.write|createContextualFragment|DOMParser/, f);
        for (const m of src.matchAll(/\.innerHTML\s*(\+?=)\s*([^;\n]*)/g)) {
            assert.equal(m[1] + ' ' + m[2].trim(), "= ''", `${f}: innerHTML ${m[1]} ${m[2].trim()}`);
        }
    }
});

await test('composition : bibliothèque et hors bibliothèque dans l\'ordre du serveur, taille gardée', async () => {
    const { w } = page({ data: { ...base, layouts: {} } });
    const c = (lib, layout, have, size) => Array.from(w.__recoPlusCompose(lib, layout, Object.fromEntries(have.map((k) => [k, 'E:' + k])), size));
    const lib = ['L0', 'L1', 'L2', 'L3', 'L4'];
    assert.deepEqual(c(lib, ['', 'a', '', 'b'], ['a', 'b'], 4), ['L0', 'E:a', 'L1', 'E:b']);
    assert.deepEqual(c(lib, ['', 'a', '', 'b'], ['b'], 4), ['L0', 'L1', 'E:b', 'L2'], 'titre écarté : la rangée se complète avec la bibliothèque');
    assert.deepEqual(c(lib, ['a', 'b', 'c'], ['a', 'c'], 5), ['E:a', 'E:c'], 'Seerr seul : jamais complétée par la bibliothèque');
    assert.deepEqual(c(['L0'], ['', '', 'a'], ['a'], 3), ['L0', 'E:a', ], 'moins de cartes de la bibliothèque que prévu (droits)');
    assert.deepEqual(c(lib, ['', '', '', '', '', 'a'], ['a'], 3), ['L0', 'L1', 'L2'], 'jamais plus que la taille');
});

await test('HSS + Jellyfin Enhanced : cartes JE mélangées, titres demandés/disponibles écartés', async () => {
    const items = ext(8);
    const p = page({ hssCards: 10, data: { ...base, rowSize: 10, layouts: pour(inter(10, items, 2)) }, je: jeStub({ status: { 1001: 2, 1004: 5 } }) });
    await wait(700);
    // 1001 (en attente) et 1004 (disponible) écartés, remplacés par les titres suivants de la bibliothèque ; 1003 sans fiche JE gardé (carte Reco+)
    assert.deepEqual(p.row(), ['L', 'E:1000', 'L', 'L', 'E:1002', 'L', 'E:1003', 'L', 'L', 'L']);
    const miss = p.sections.querySelector('[data-rp-id="tmdb:movie:1003"]');
    assert.ok(miss.classList.contains('recoplus-jemiss') && !miss.classList.contains('recoplus-own'));
    assert.ok(miss.querySelector('button'), 'bouton Demander de Reco+');
    const created = p.w.JellyfinEnhanced.jellyseerrUI.created;
    assert.equal(created[0].item.mediaType, 'movie');
    assert.equal(created.find((c) => c.item.id === 1002).item.mediaType, 'tv');
    assert.equal(created[0].a, true);
    assert.equal(created[0].u, true);
    assert.equal(p.w.JellyfinEnhanced.jellyseerrAPI.fetched, 5, 'seulement les titres de la rangée');
});

await test('aucun doublon quand la page change, réinsertion quand HSS recharge la rangée', async () => {
    const p = page({ hssCards: 6, data: base, je: jeStub() });
    await wait(700);
    const n1 = p.sections.querySelectorAll('.recoplus-ext').length;
    assert.equal(n1, 2);
    assert.equal(p.row().length, 6);
    p.sections.appendChild(p.w.document.createElement('div'));
    await wait(700);
    assert.equal(p.sections.querySelectorAll('.recoplus-ext').length, n1);
    p.fill(6); // HSS réécrit la rangée
    await wait(700);
    assert.equal(p.sections.querySelectorAll('.recoplus-ext').length, 2);
    assert.equal(p.row().length, 6);
    assert.equal(p.calls.getJSON, 1, 'réponse serveur gardée en cache');
});

await test('mélange libre : chaque titre à la place décidée par le serveur, la rangée garde sa taille', async () => {
    const p = page({ hssCards: 6, data: { ...base, layouts: pour(['', 'movie:1000', '', '', '', 'movie:1001']) }, je: jeStub() });
    await wait(700);
    assert.deepEqual(p.row(), ['L', 'E:1000', 'L', 'L', 'L', 'E:1001']);
    p.sections.appendChild(p.w.document.createElement('div'));
    await wait(700);
    assert.equal(p.sections.querySelectorAll('.recoplus-ext').length, 2, 'pas de doublon');
});

await test('rien à montrer : la rangée n\'est plus retraitée à chaque changement de page', async () => {
    const items = ext(2);
    const p = page({ hssCards: 4, data: { ...base, items, layouts: pour(['', '', 'movie:1000', 'movie:1001']) }, je: jeStub({ status: { 1000: 5, 1001: 5 } }) });
    await wait(700);
    const n = p.w.JellyfinEnhanced.jellyseerrAPI.fetched;
    assert.equal(n, 2);
    assert.equal(p.sections.querySelectorAll('.recoplus-ext').length, 0);
    assert.equal(p.row().length, 4, 'bibliothèque intacte');
    p.sections.appendChild(p.w.document.createElement('div'));
    await wait(700);
    assert.equal(p.w.JellyfinEnhanced.jellyseerrAPI.fetched, n, 'fiches non relues');
    p.fill(4); // nouveau rendu HSS → recomposée, avec les fiches gardées (pas redemandées pendant 10 minutes)
    await wait(700);
    assert.equal(p.w.JellyfinEnhanced.jellyseerrAPI.fetched, n, 'fiches gardées');
    assert.equal(p.sections.querySelectorAll('.recoplus-ext').length, 0);
    assert.equal(p.row().length, 4, 'bibliothèque intacte');
});

await test('demandes arrivées en tête : jamais précédées d\'un titre hors bibliothèque', async () => {
    const p = page({ hssCards: 6, data: { ...base, layouts: pour(['', '', '', '', 'movie:1000', '']) }, je: jeStub() });
    await wait(700);
    assert.deepEqual(p.row(), ['L', 'L', 'L', 'L', 'E:1000', 'L']);
});

await test('plusieurs rangées : chacune reçoit ses titres, Seerr seul remplace la bibliothèque', async () => {
    const items = ext(6);
    const layouts = {
        RecoPlusPourToi: ['', 'movie:1000', '', ''],
        RecoPlusFilms: ['movie:1001', 'movie:1003', 'movie:1004'],   // Seerr seul
        RecoPlusSeries: ['', 'tv:1002', '', 'tv:1005'],
        'bad id': ['movie:1000'],
    };
    const p = page({ hssCards: 4, data: { ...base, rowSize: 4, items, layouts }, je: jeStub({ fail: {} }) });
    p.add('RecoPlusFilms', 6);
    p.add('RecoPlusSeries', 4);
    p.add('RecoPlusNouveautes', 4);
    await wait(900);
    assert.deepEqual(p.row(), ['L', 'E:1000', 'L', 'L']);
    assert.deepEqual(p.rowOf('RecoPlusFilms'), ['E:1001', 'E:1003', 'E:1004'], 'Seerr seul : plus aucune carte de la bibliothèque');
    assert.deepEqual(p.rowOf('RecoPlusSeries'), ['L', 'E:1002', 'L', 'E:1005']);
    assert.deepEqual(p.rowOf('RecoPlusNouveautes'), ['L', 'L', 'L', 'L'], 'rangée sans composition : intacte');
    assert.equal(p.sections.querySelectorAll('.recoplus-ext').length, 6, 'chaque titre une seule fois');
});

await test('rangée sans aucun titre de la bibliothèque (À venir, tendance déjà vue) : remplie hors bibliothèque, démasquée, à la forme des autres', async () => {
    const items = ext(4);
    const layouts = { RecoPlusPourToi: ['', '', ''], RecoPlusAVenir: ['movie:1000', 'movie:1001'], RecoPlusTendances: [] };
    const p = page({ hssCards: 3, shape: 'Backdrop', data: { ...base, rowSize: 3, items, layouts } });
    // Home Screen Sections crée la section d'une rangée sans élément, vide et masquée
    const empty = (cls) => {
        const s = p.w.document.createElement('div');
        s.className = 'verticalSection ' + cls + ' section7 hide';
        s.innerHTML = '<div is="emby-scroller"><div is="emby-itemscontainer" class="itemsContainer scrollSlider"></div></div>';
        p.sections.appendChild(s);
        return s;
    };
    const avenir = empty('RecoPlusAVenir');
    const sorties = empty('RecoPlusTendances');
    await wait(900);
    assert.deepEqual(p.rowOf('RecoPlusAVenir'), ['E:1000', 'E:1001']);
    assert.equal(avenir.classList.contains('hide'), false, 'démasquée');
    assert.ok(avenir.querySelector('.recoplus-ext').className.includes('overflowBackdropCard'), 'forme des autres rangées Reco+');
    assert.deepEqual(p.rowOf('RecoPlusTendances'), [], 'rien à placer : intacte');
    assert.equal(sorties.classList.contains('hide'), true, 'rien à montrer : reste masquée');
    // retour sur l'accueil : jellyfin-web recharge la rangée dans le même conteneur (cartes posées effacées, section masquée
    // par HSS) ; elle doit être refaite (intégration de 1.7.0 : « À venir » perdue en quittant l'accueil puis en y revenant)
    avenir.querySelector('.itemsContainer').innerHTML = '';
    avenir.classList.add('hide');
    await wait(900);
    assert.deepEqual(p.rowOf('RecoPlusAVenir'), ['E:1000', 'E:1001'], 'rangée refaite au retour');
    assert.equal(avenir.classList.contains('hide'), false, 'démasquée au retour');
});

await test('cartes tout de suite : celles de Reco+ d\'abord, puis chacune remplacée à sa place par Jellyfin Enhanced dès que sa fiche arrive', async () => {
    // fiches qui arrivent dans le désordre et lentement (la seconde avant la première)
    let release = {};
    const slow = (w) => {
        const j = jeStub()(w);
        j.jellyseerrAPI.fetchMovieDetails = (id) => new Promise((res) => { release[id] = () => res({ id, title: 'M' + id, backdropPath: '/b' + id + '.jpg' }); });
        return j;
    };
    const p = page({ hssCards: 6, data: { ...base, items: ext(2), layouts: pour(['', 'movie:1000', '', 'movie:1001', '', '']) }, je: slow });
    await wait(500);
    assert.deepEqual(p.row(), ['L', 'E:1000', 'L', 'E:1001', 'L', 'L'], 'rangée complète avant toute fiche');
    assert.equal(p.sections.querySelectorAll('.recoplus-own').length, 2, 'cartes Reco+ en attendant');
    release[1001]();
    await wait(50);
    const own = p.sections.querySelectorAll('.RecoPlusPourToi .recoplus-own');
    assert.equal(own.length, 1);
    assert.equal(own[0].getAttribute('data-rp-id'), 'tmdb:movie:1000', 'la seconde remplacée seule, à sa place');
    assert.ok(p.sections.querySelector('[data-rp-id="tmdb:movie:1001"]').classList.contains('jellyseerr-card'));
    release[1000]();
    await wait(50);
    assert.deepEqual(p.row(), ['L', 'E:1000', 'L', 'E:1001', 'L', 'L'], 'même ordre après remplacement');
    assert.equal(p.sections.querySelectorAll('.recoplus-own').length, 0);
});

await test('Seerr seul sans aucun titre montrable : la rangée garde la bibliothèque', async () => {
    const items = ext(2);
    const p = page({ hssCards: 3, data: { ...base, items, layouts: pour(['movie:1000', 'movie:1001']) }, je: jeStub({ status: { 1000: 5, 1001: 2 } }) });
    await wait(700);
    assert.deepEqual(p.row(), ['L', 'L', 'L']);
});

await test('sans Jellyfin Enhanced : cartes Reco+ avec bouton Demander', async () => {
    const p = page({ hssCards: 4, data: { ...base, layouts: pour(inter(4, ext(8), 2)) } });
    await wait(700);
    const cards = p.sections.querySelectorAll('.RecoPlusPourToi .recoplus-ext');
    assert.equal(cards.length, 2);
    const btn = cards[0].querySelector('button');
    assert.equal(btn.textContent, 'Request');
    btn.click();
    await wait(50);
    assert.equal(p.calls.posts.length, 1);
    assert.deepEqual(JSON.parse(p.calls.posts[0].data), { MediaType: 'movie', TmdbId: 1000 });
    assert.equal(btn.textContent, '✓ requested');
});

await test('Jellyfin Enhanced non relié à Seerr : cartes Reco+', async () => {
    const p = page({ hssCards: 4, data: { ...base, layouts: pour(inter(4, ext(8), 2)) }, je: jeStub({ active: false }) });
    await wait(700);
    const cards = p.sections.querySelectorAll('.RecoPlusPourToi .recoplus-ext');
    assert.equal(cards.length, 2);
    assert.ok(cards[0].querySelector('button'));
    assert.equal(p.w.JellyfinEnhanced.jellyseerrUI.created.length, 0);
});

await test('sans Home Screen Sections : une seule rangée à part, sous la première', async () => {
    const p = page({ data: { ...base, hss: false, layouts: {} } });
    await wait(700);
    p.sections.appendChild(p.w.document.createElement('div'));
    await wait(700);
    const rows = p.sections.querySelectorAll('#recoplus-extended-row');
    assert.equal(rows.length, 1);
    assert.equal(p.sections.children[1].id, 'recoplus-extended-row');
    assert.equal(rows[0].querySelectorAll('.recoplus-ext').length, 8);
    // le défileur des rangées de Jellyfin, comme les siennes (sections/recentlyAdded.ts) ; jsdom ne l'active pas : repli natif
    const scroller = rows[0].querySelector('[is="emby-scroller"]');
    assert.ok(scroller && scroller.querySelector(':scope > .itemsContainer.scrollSlider'));
    assert.ok(scroller.classList.contains('recoplus-scrollrow'), 'défileur de Jellyfin absent : défilement natif');
    // la feuille du script : défilement natif avec sa barre (seul moyen à la souris sans les flèches de Jellyfin), aucune couleur
    const sheet = [...p.w.document.querySelectorAll('style')].map((x) => x.textContent).join('\n');
    assert.match(sheet, /\.recoplus-scrollrow\{overflow-x:auto/);
    assert.doesNotMatch(sheet, /scrollbar-width:none|#[0-9a-fA-F]{3,8}\b|rgba?\(|color:/);
    // la main de Jellyfin (.card) seulement sur ce qui est cliquable d'une carte Reco+ : l'affiche (lien) et le bouton
    assert.match(sheet, /\.card\.recoplus-own\{cursor:default\}/);
});

// Contrat avec jellyfin-web (homesections.js, 12.2 à 12.4) : en quittant l'onglet Accueil, pause() sur chaque
// .itemsContainer sans vérifier qu'elle existe ; en y revenant, resume() seulement si elle existe. Tout .itemsContainer que
// crée le script doit le supporter (ticket #123 : « t.value.pause is not a function »).
function jellyfinPause(sections) { for (const e of sections.querySelectorAll('.itemsContainer')) { e.pause(); } }
function jellyfinResume(sections) { for (const e of sections.querySelectorAll('.itemsContainer')) { if (e.resume) { e.resume({}); } } }

await test('contrat jellyfin-web : quitter l\'accueil puis y revenir, avec et sans Home Screen Sections', async () => {
    for (const data of [{ ...base, hss: false, layouts: {} }, base]) {
        const p = page({ hssCards: data.hss ? 6 : 0, data });
        await wait(700);
        p.sections.appendChild(p.w.document.createElement('div'));
        await wait(700);
        const ours = [...p.sections.querySelectorAll('.itemsContainer')].filter((c) => c.querySelector('.recoplus-ext'));
        assert.ok(ours.length > 0, 'des rangées avec des cartes Reco+');
        // les .itemsContainer du banc sont ceux de Jellyfin (emby-itemscontainer, qui a pause()) : seuls ceux du script comptent
        p.sections.querySelectorAll('.itemsContainer').forEach((c) => { if (!c.closest('#recoplus-extended-row')) { c.pause = () => {}; } });
        assert.doesNotThrow(() => jellyfinPause(p.sections));
        assert.doesNotThrow(() => jellyfinResume(p.sections));
    }
});

await test('affiche d\'une carte Reco+ : toujours un lien, vers la page Seerr, sinon vers celle de TMDb', async () => {
    const poster = async (data) => {
        const p = page({ data: { ...base, hss: false, layouts: {}, ...data } });
        await wait(700);
        p.sections.appendChild(p.w.document.createElement('div'));
        await wait(700);
        return p.sections.querySelector('#recoplus-extended-row .recoplus-own .cardImageContainer');
    };
    const a = await poster({});
    assert.equal(a.tagName, 'A');
    assert.equal(a.getAttribute('href'), 'https://seerr.example/movie/1000');
    assert.equal(a.target, '_blank');
    assert.match(a.rel, /noopener/);
    assert.ok(a.getAttribute('aria-label'));
    // sans adresse publique de Seerr (ou une adresse qui n'est pas http) : la page TMDb, jamais une carte qui ne mène nulle part
    for (const seerrUrl of ['', 'javascript:alert(1)']) {
        const t = await poster({ seerrUrl });
        assert.equal(t.tagName, 'A');
        assert.equal(t.getAttribute('href'), 'https://www.themoviedb.org/movie/1000');
    }
});

await test('aucune rangée avec des titres hors bibliothèque : rien n\'est ajouté', async () => {
    const p = page({ hssCards: 6, data: { ...base, homeRow: false, layouts: {} }, je: jeStub() });
    await wait(700);
    assert.equal(p.sections.querySelectorAll('.recoplus-ext').length, 0);
    const q = page({ data: { ...base, hss: false, homeRow: false, layouts: {} } });
    await wait(700);
    assert.equal(q.sections.querySelectorAll('#recoplus-extended-row').length, 0, 'pas de rangée à part non plus');
});

await test('affiche refusée si le chemin n\'est pas un chemin TMDb', async () => {
    const items = [{ ...ext(1)[0], PosterPath: '/x.jpg") ; background:url(https://evil' }];
    const p = page({ hssCards: 3, data: { ...base, items, layouts: pour(inter(3, items, 2)) } });
    await wait(700);
    const img = p.sections.querySelector('.recoplus-ext .cardImageContainer');
    assert.equal(img.style.backgroundImage, '');
});

// IntersectionObserver simulé : les tests décident de ce qui est visible
function ioStub() {
    const all = [];
    class IO {
        constructor(cb) { this.cb = cb; this.els = []; all.push(this); }
        observe(e) { this.els.push(e); }
        unobserve() {}
        disconnect() {}
    }
    IO.show = (el, ratio = 1) => all.forEach((o) => { if (o.els.includes(el)) { o.cb([{ target: el, isIntersecting: ratio > 0, intersectionRatio: ratio }]); } });
    IO.watched = () => all.flatMap((o) => o.els);
    return IO;
}

await test('rangées « Parce que tu as aimé … » renommées pour le compte', async () => {
    const p = page({ data: { ...base, homeRow: false, rowTitles: { RecoPlusParceQue1: 'Parce que tu as aimé Dune', 'bad id': 'x' } } });
    const s = p.w.document.createElement('div');
    s.className = 'verticalSection RecoPlusParceQue1 section2';
    s.innerHTML = '<div class="sectionTitleContainer"><h2 class="sectionTitle sectionTitle-cards">Parce que tu as aimé…</h2></div>';
    p.sections.appendChild(s);
    await wait(700);
    assert.equal(s.querySelector('.sectionTitle').textContent, 'Parce que tu as aimé Dune');
    assert.equal(s.querySelector('.sectionTitle').children.length, 0, 'texte seul, aucun HTML');
});

await test('affichages : carte visible au moins 1 s dans une rangée Reco+, une fois par jour ; ouverte = remise à zéro', async () => {
    const IO = ioStub();
    const p = page({ hssCards: 3, data: { ...base, homeRow: false, layouts: {}, track: true }, io: IO });
    await wait(700);
    const other = p.sections.querySelector('.ContinueWatchingNextUp .card');
    const cards = Array.from(p.sections.querySelectorAll('.RecoPlusPourToi .card'));
    assert.equal(IO.watched().length, 3, 'seules les cartes Reco+ sont observées');
    assert.ok(!IO.watched().includes(other));
    IO.show(cards[0]);
    IO.show(cards[1]);
    await wait(300);
    IO.show(cards[1], 0);          // sortie de l'écran avant 1 s : pas vue
    await wait(900);
    IO.show(cards[0], 0);
    IO.show(cards[0]);             // revue le même jour : pas renvoyée
    await wait(1100);
    cards[2].dispatchEvent(new p.w.MouseEvent('click', { bubbles: true }));
    await wait(20);
    const posts = p.calls.posts.filter((o) => o.url === '/RecoPlus/Impressions');
    assert.equal(posts.length, 1);
    assert.deepEqual(JSON.parse(posts[0].data), { Shown: ['a'.repeat(31) + '0'], Opened: ['a'.repeat(31) + '2'], Events: [] }, 'mesure de l\'activité coupée : aucun événement');
});

await test('activité de l\'accueil (mesure active) : la rangée, la place et la sorte de chaque carte vue ou ouverte, sans les titres montrés si ceux-ci sont coupés', async () => {
    const IO = ioStub();
    const p = page({ hssCards: 3, data: { ...base, homeRow: false, layouts: {}, track: false, activity: ['open', 'shown'] }, io: IO });
    await wait(700);
    const cards = Array.from(p.sections.querySelectorAll('.RecoPlusPourToi .card'));
    assert.equal(IO.watched().length, 3, 'observées pour la mesure, même titres montrés coupés');
    IO.show(cards[1]);
    await wait(1100);
    cards[2].dispatchEvent(new p.w.MouseEvent('click', { bubbles: true }));
    await wait(20);
    const body = JSON.parse(p.calls.posts.filter((o) => o.url === '/RecoPlus/Impressions')[0].data);
    assert.deepEqual(body.Shown, []);
    assert.deepEqual(body.Opened, []);
    assert.deepEqual(body.Events, [
        { Kind: 'shown', Item: 'a'.repeat(31) + '1', Row: 'PourToi', Pos: 2, Ext: false },
        { Kind: 'open', Item: 'a'.repeat(31) + '2', Row: 'PourToi', Pos: 3, Ext: false },
    ]);
});

await test('affichages coupés : rien n\'est observé ni envoyé', async () => {
    const IO = ioStub();
    const p = page({ hssCards: 3, data: { ...base, homeRow: false, layouts: {}, track: false }, io: IO });
    await wait(700);
    assert.equal(IO.watched().length, 0);
    p.sections.querySelector('.RecoPlusPourToi .card').dispatchEvent(new p.w.MouseEvent('click', { bubbles: true }));
    await wait(20);
    assert.equal(p.calls.posts.length, 0);
});

await test('identifiants de carte : Jellyfin (avec ou sans tirets) et TMDb seulement', async () => {
    const p = page({ data: { ...base, homeRow: false } });
    const mk = (attrs) => { const c = p.w.document.createElement('div'); Object.entries(attrs).forEach(([k, v]) => c.setAttribute(k, v)); return c; };
    assert.equal(p.w.__recoPlusCardId(mk({ 'data-id': '0123456789ABCDEF0123456789abcdef' })), '0123456789abcdef0123456789abcdef');
    assert.equal(p.w.__recoPlusCardId(mk({ 'data-id': '01234567-89ab-cdef-0123-456789abcdef' })), '0123456789abcdef0123456789abcdef');
    assert.equal(p.w.__recoPlusCardId(mk({ 'data-rp-id': 'tmdb:tv:42' })), 'tmdb:tv:42');
    assert.equal(p.w.__recoPlusCardId(mk({ 'data-id': '../../x' })), null);
});

await test('rangée en paysage (HSS) : cartes Jellyfin Enhanced au même format, avec l\'image de fond', async () => {
    const p = page({ hssCards: 6, data: base, je: jeStub(), shape: 'Backdrop' });
    await wait(700);
    const ext = [...p.sections.querySelectorAll('.RecoPlusPourToi .recoplus-ext')];
    assert.ok(ext.length > 0);
    ext.forEach((c) => {
        assert.ok(c.classList.contains('overflowBackdropCard') && !c.classList.contains('overflowPortraitCard'));
        assert.ok(c.querySelector('.cardPadder-overflowBackdrop'));
        assert.match(c.querySelector('.cardImageContainer').dataset.jePoster, /^https:\/\/image\.tmdb\.org\/t\/p\/w780\/b\d+\.jpg$/);
    });
});

await test('rangée en paysage sans Jellyfin Enhanced : cartes Reco+ au format de la rangée', async () => {
    const items = ext(2).map((x, i) => ({ ...x, BackdropPath: i === 0 ? '/bd.jpg' : null }));
    const p = page({ hssCards: 6, data: { ...base, items, layouts: pour(inter(6, items)) }, shape: 'Backdrop' });
    await wait(700);
    const c = [...p.sections.querySelectorAll('.RecoPlusPourToi .recoplus-ext')];
    assert.equal(c.length, 2);
    assert.ok(c.every((x) => x.classList.contains('overflowBackdropCard')));
    assert.match(c[0].querySelector('.cardImageContainer').style.backgroundImage, /w780\/bd\.jpg/);
    assert.ok(c[1].querySelector('.cardImageContainer').classList.contains('recoplus-whole'), 'sans image de fond : affiche entière');
});

await test('Jellyfin Enhanced chargé après coup : ses cartes remplacent celles de Reco+', async () => {
    const p = page({ hssCards: 6, data: base, jeWait: 300 });
    await wait(1000);
    assert.ok(p.sections.querySelector('.RecoPlusPourToi .recoplus-own'), 'd\'abord les cartes de secours');
    p.w.JellyfinEnhanced = jeStub()(p.w);
    p.sections.appendChild(p.w.document.createElement('div'));   // l'accueil bouge : nouvelle vérification
    await wait(1200);
    assert.equal(p.sections.querySelectorAll('.RecoPlusPourToi .recoplus-own').length, 0);
    assert.ok(p.sections.querySelectorAll('.RecoPlusPourToi .jellyseerr-card').length > 0);
});

await test('Jellyfin Enhanced 12.17 : son module Seerr demandé à son chargeur, puis ses cartes', async () => {
    const full = jeStub();
    const lazy = (w) => {
        const asked = [];
        const j = { pluginConfig: { JellyseerrEnabled: true }, asked, loader: { ensure(ids) { asked.push(...ids); Object.assign(j, full(w)); return Promise.resolve(); } } };
        return j;
    };
    const p = page({ hssCards: 6, data: base, je: lazy, jeWait: 2000 });
    await wait(1200);
    assert.deepEqual(p.w.JellyfinEnhanced.asked, ['seerr-api', 'seerr'], 'demandé une fois');
    assert.equal(p.sections.querySelectorAll('.RecoPlusPourToi .recoplus-own').length, 0);
    assert.ok(p.sections.querySelectorAll('.RecoPlusPourToi .jellyseerr-card').length > 0);
});

await test('Jellyfin Enhanced sans Seerr : rien demandé à son chargeur, cartes Reco+', async () => {
    let asked = 0;
    const p = page({ hssCards: 6, data: base, je: () => ({ pluginConfig: { JellyseerrEnabled: false }, loader: { ensure() { asked++; return Promise.resolve(); } } }), jeWait: 300 });
    await wait(1000);
    assert.equal(asked, 0);
    assert.ok(p.sections.querySelector('.RecoPlusPourToi .recoplus-own'));
});

await test('Jellyfin Enhanced attendu quelques instants avant de se rabattre sur les cartes Reco+', async () => {
    const p = page({ hssCards: 6, data: base, jeWait: 2000 });
    setTimeout(() => { p.w.JellyfinEnhanced = jeStub()(p.w); }, 500);
    await wait(1500);
    assert.equal(p.sections.querySelectorAll('.RecoPlusPourToi .recoplus-own').length, 0);
    assert.ok(p.sections.querySelectorAll('.RecoPlusPourToi .jellyseerr-card').length > 0);
});

await test('Jellyfin Enhanced refuse toutes les fiches Seerr (403) : cartes Reco+ à leur place, sans boucle', async () => {
    const fail = Object.fromEntries(ext(8).map((x, i) => [x.TmdbId, i % 2 ? 'reject' : 'null']));
    const items = ext(8);
    const p = page({ hssCards: 6, data: { ...base, items, layouts: pour(['', 'movie:1000', 'movie:1001', '', '', '']) }, je: jeStub({ fail }) });
    await wait(700);
    assert.deepEqual(p.row(), ['L', 'E:1000', 'E:1001', 'L', 'L', 'L']);   // 6 cartes, comme la rangée de HSS
    assert.equal(p.w.JellyfinEnhanced.jellyseerrUI.created.length, 0);
    const before = p.sections.querySelector('.recoplus-ext');
    p.sections.appendChild(p.w.document.createElement('div'));
    await wait(700);
    assert.equal(p.sections.querySelector('.recoplus-ext'), before, 'cartes gardées : pas de remplacement en boucle');
    assert.equal(p.sections.querySelectorAll('.recoplus-ext').length, 2);
});

await test('fiche refusée au compte par Jellyfin Enhanced (403, contrôle parental) : titre écarté, pas de carte Reco+', async () => {
    const fail = { 1000: 'null', 1001: 'null', 1002: 'reject' };
    const p = page({ hssCards: 10, data: { ...base, rowSize: 10, items: ext(4), layouts: pour(inter(10, ext(4), 2)) }, je: jeStub({ fail }), jeHttp: { 1000: 403, 1001: 504, 1002: 403 } });
    await wait(700);
    // 1000 et 1002 refusés (403) → écartés ; 1001 (délai) → carte Reco+ ; 1003 → carte JE
    assert.deepEqual(p.row().filter((x) => x !== 'L'), ['E:1001', 'E:1003']);
    assert.ok(p.sections.querySelector('[data-rp-id="tmdb:movie:1001"]').classList.contains('recoplus-jemiss'));
    assert.equal(p.calls.je.length, 3, 'raison du refus lue seulement pour les fiches manquantes');
});

await test('raison affichée : celle du serveur, sinon « Because you liked … » (textes par défaut en anglais)', async () => {
    const items = ext(2).map((it, i) => ({ ...it, Reason: i === 0 ? 'De Hayao Miyazaki' : '' }));
    const p = page({ hssCards: 4, data: { ...base, items, layouts: pour(inter(4, items, 2)) } });
    await wait(700);
    const imgs = [...p.sections.querySelectorAll('.RecoPlusPourToi .recoplus-ext .cardImageContainer')];
    assert.equal(imgs[0].title, 'De Hayao Miyazaki');
    assert.equal(imgs[1].title, 'Because you liked Aimé 1');
});

await test('langue : celle de l\'interface Jellyfin envoyée au serveur, textes du serveur utilisés', async () => {
    const texts = { request: 'Request', requested: '✓ requested', failed: 'Request failed', series: 'series', because: 'Because you liked {0}', title: 'Discover for you' };
    const items = ext(3).map((it) => ({ ...it, Reason: '' }));
    const p = page({ hssCards: 4, data: { ...base, texts, items, layouts: pour(inter(4, items, 2)) } });
    await wait(700);
    assert.match(p.calls.urls[0], /RecoPlus\/Extended\?lang=/, 'langue envoyée');
    const cards = [...p.sections.querySelectorAll('.RecoPlusPourToi .recoplus-ext')];
    assert.equal(cards[0].querySelector('button').textContent, 'Request');
    assert.equal(cards[0].querySelector('.cardImageContainer').title, 'Because you liked Aimé 0');
    cards[0].querySelector('button').click();
    await wait(50);
    assert.equal(cards[0].querySelector('button').textContent, '✓ requested');
});

await test('menu du tableau de bord : l\'entrée Reco+ garde l\'icône Material « style » de Jellyfin, intacte', async () => {
    const p = page({ hssCards: 0, data: { ...base } });
    const d = p.w.document;
    const nav = d.createElement('nav');
    nav.innerHTML = '<a href="#/configurationpage?name=RecoPlus"><div class="MuiListItemIcon-root"><span class="material-icons MuiIcon-root">style</span></div><span>Reco+</span></a>';
    d.body.appendChild(nav);
    await wait(700);
    const icon = nav.querySelector('.material-icons');
    assert.equal(icon.textContent, 'style');
    assert.deepEqual([...icon.attributes].map((a) => a.name), ['class'], 'aucun attribut ajouté');
    assert.ok(![...d.querySelectorAll('style')].some((x) => /icon\.svg|mask:/.test(x.textContent)), 'aucune règle qui remplace l\'icône');
});

await test('fiche d\'un titre ouvert depuis une rangée Reco+ : une ligne discrète dit pourquoi ; rien venant d\'ailleurs, rien sur les cartes', async () => {
    const id = 'a'.repeat(31) + '0', other = 'c'.repeat(32);
    const dom = new JSDOM('<!doctype html><html><body><div id="indexPage"><div id="homeTab" class="tabContent" data-index="0"><div class="sections">'
        + '<div class="verticalSection RecoPlusPourToi section1"><div class="itemsContainer"><div class="card" data-id="' + id + '"><span>Kiki</span></div></div></div>'
        + '</div></div></div></body></html>', { url: 'http://localhost/web/#/home', runScripts: 'outside-only', pretendToBeVisual: true });
    const w = track(dom.window);
    w.ApiClient = {
        getCurrentUserId: () => 'u1',
        getUrl: (p) => '/' + p,
        getJSON: () => Promise.resolve({ enabled: false, items: [], reasons: { [id]: 'Parce que tu as aimé Spirited Away <b>!</b>' } }),
        ajax: () => Promise.resolve({}),
    };
    w.eval(SCRIPT);
    await wait(100);
    assert.equal(w.document.querySelectorAll('.recoplus-reason').length, 0, 'rien sur les cartes de l\'accueil');
    w.document.querySelector('.card span').click();
    const details = (itemId) => {
        w.location.hash = '#/details?id=' + itemId + '&serverId=s';
        w.document.body.insertAdjacentHTML('beforeend', '<div class="itemDetailPage"><div class="detailPagePrimaryContainer"><h1 class="itemName">Titre</h1></div></div>');
    };
    details(id);
    await wait(700);
    const line = w.document.querySelector('.recoplus-reason');
    assert.ok(line, 'raison sous le nom');
    assert.equal(line.textContent, 'Parce que tu as aimé Spirited Away <b>!</b>', 'texte brut, jamais du HTML');
    assert.equal(line.previousElementSibling.className, 'itemName');
    w.document.querySelector('.itemDetailPage').remove();
    details(other);   // ouvert depuis ailleurs (recherche, bibliothèque) : rien
    await wait(700);
    assert.equal(w.document.querySelectorAll('.recoplus-reason').length, 0);
});

finish();
