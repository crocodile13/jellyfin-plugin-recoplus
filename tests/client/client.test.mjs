// Tests of the home script (extended mode) in a simulated DOM: node tests/client/client.test.mjs (jsdom required).
import assert from 'node:assert/strict';
import { JSDOM } from 'jsdom';
import { test, wait, finish, repoText, track } from './harness.mjs';

const SCRIPT = repoText('src/Jellyfin.Plugin.RecoPlus/Web/client.js');


function ext(n) {
    return Array.from({ length: n }, (_, i) => ({ MediaType: i % 3 === 2 ? 'tv' : 'movie', TmdbId: 1000 + i, Name: 'Ext ' + i, Year: 2020, PosterPath: '/p' + i + '.jpg', Vote: 7.1, Because: 'Aimé ' + i }));
}

// Home page: a « Continue watching » section, then possibly the HSS « For you » section with `lib` cards.
// jeHttp: HTTP status returned by Jellyfin Enhanced's Seerr proxy for a detail page (200 by default)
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
    // another HSS section (Movies, Series…) with n library cards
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

// fail: 'null' (detail page not found, as JE after a 403) or 'reject' (error raised), for each listed title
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
// composition like the server's at a fixed interval: card p (1, 2, …) is outside the library if p is a multiple of `every`
function inter(size, items, every = 3) {
    const out = [];
    let e = 0;
    for (let p = 1; p <= size; p++) { out.push(p % every === 0 && e < items.length ? keyOf(items[e++]) : ''); }
    return out;
}
const pour = (layout) => ({ RecoPlusPourToi: layout });
const base = { enabled: true, homeRow: true, hss: true, rowSize: 6, canRequest: true, title: 'À découvrir', seerrUrl: 'https://seerr.example', items: ext(8), layouts: pour(inter(6, ext(8))) };

await test('composition: library and outside the library in the server\'s order, size kept', async () => {
    const { w } = page({ data: { ...base, layouts: {} } });
    const c = (lib, layout, have, size) => Array.from(w.__recoPlusCompose(lib, layout, Object.fromEntries(have.map((k) => [k, 'E:' + k])), size));
    const lib = ['L0', 'L1', 'L2', 'L3', 'L4'];
    assert.deepEqual(c(lib, ['', 'a', '', 'b'], ['a', 'b'], 4), ['L0', 'E:a', 'L1', 'E:b']);
    assert.deepEqual(c(lib, ['', 'a', '', 'b'], ['b'], 4), ['L0', 'L1', 'E:b', 'L2'], 'titre écarté : la rangée se complète avec la bibliothèque');
    assert.deepEqual(c(lib, ['a', 'b', 'c'], ['a', 'c'], 5), ['E:a', 'E:c'], 'Seerr seul : jamais complétée par la bibliothèque');
    assert.deepEqual(c(['L0'], ['', '', 'a'], ['a'], 3), ['L0', 'E:a', ], 'moins de cartes de la bibliothèque que prévu (droits)');
    assert.deepEqual(c(lib, ['', '', '', '', '', 'a'], ['a'], 3), ['L0', 'L1', 'L2'], 'jamais plus que la taille');
});

await test('HSS + Jellyfin Enhanced: JE cards mixed in, requested/available titles dismissed', async () => {
    const items = ext(8);
    const p = page({ hssCards: 10, data: { ...base, rowSize: 10, layouts: pour(inter(10, items, 2)) }, je: jeStub({ status: { 1001: 2, 1004: 5 } }) });
    await wait(700);
    // 1001 (pending) and 1004 (available) dismissed, replaced by the next library titles; 1003 without a JE page kept (Reco+ card)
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

await test('no duplicate when the page changes, reinsertion when HSS reloads the row', async () => {
    const p = page({ hssCards: 6, data: base, je: jeStub() });
    await wait(700);
    const n1 = p.sections.querySelectorAll('.recoplus-ext').length;
    assert.equal(n1, 2);
    assert.equal(p.row().length, 6);
    p.sections.appendChild(p.w.document.createElement('div'));
    await wait(700);
    assert.equal(p.sections.querySelectorAll('.recoplus-ext').length, n1);
    p.fill(6); // HSS rewrites the row
    await wait(700);
    assert.equal(p.sections.querySelectorAll('.recoplus-ext').length, 2);
    assert.equal(p.row().length, 6);
    assert.equal(p.calls.getJSON, 1, 'réponse serveur gardée en cache');
});

await test('free mix: each title at the place the server decided, the row keeps its size', async () => {
    const p = page({ hssCards: 6, data: { ...base, layouts: pour(['', 'movie:1000', '', '', '', 'movie:1001']) }, je: jeStub() });
    await wait(700);
    assert.deepEqual(p.row(), ['L', 'E:1000', 'L', 'L', 'L', 'E:1001']);
    p.sections.appendChild(p.w.document.createElement('div'));
    await wait(700);
    assert.equal(p.sections.querySelectorAll('.recoplus-ext').length, 2, 'pas de doublon');
});

await test('nothing to show: the row is no longer processed again at each page change', async () => {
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
    p.fill(4); // new HSS render → composed again, with the pages kept (not asked again for 10 minutes)
    await wait(700);
    assert.equal(p.w.JellyfinEnhanced.jellyseerrAPI.fetched, n, 'fiches gardées');
    assert.equal(p.sections.querySelectorAll('.recoplus-ext').length, 0);
    assert.equal(p.row().length, 4, 'bibliothèque intacte');
});

await test('arrived requests on top: never preceded by a title outside the library', async () => {
    const p = page({ hssCards: 6, data: { ...base, layouts: pour(['', '', '', '', 'movie:1000', '']) }, je: jeStub() });
    await wait(700);
    assert.deepEqual(p.row(), ['L', 'L', 'L', 'L', 'E:1000', 'L']);
});

await test('several rows: each gets its titles, Seerr only replaces the library', async () => {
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

await test('row without any library title (Upcoming, trending already watched): filled outside the library, unhidden, shaped like the others', async () => {
    const items = ext(4);
    const layouts = { RecoPlusPourToi: ['', '', ''], RecoPlusAVenir: ['movie:1000', 'movie:1001'], RecoPlusTendances: [] };
    const p = page({ hssCards: 3, shape: 'Backdrop', data: { ...base, rowSize: 3, items, layouts } });
    // Home Screen Sections creates the section of a row without items, empty and hidden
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
    // back on the home screen: jellyfin-web reloads the row in the same container (cards placed are erased, section hidden
    // by HSS); it must be redone (integration of 1.7.0: « Upcoming » lost when leaving the home screen and coming back)
    avenir.querySelector('.itemsContainer').innerHTML = '';
    avenir.classList.add('hide');
    await wait(900);
    assert.deepEqual(p.rowOf('RecoPlusAVenir'), ['E:1000', 'E:1001'], 'rangée refaite au retour');
    assert.equal(avenir.classList.contains('hide'), false, 'démasquée au retour');
});

await test('cards at once: Reco+\'s first, then each replaced in place by Jellyfin Enhanced\'s as soon as its page arrives', async () => {
    // pages arriving out of order and slowly (the second before the first)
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

await test('Seerr only without any title to show: the row keeps the library', async () => {
    const items = ext(2);
    const p = page({ hssCards: 3, data: { ...base, items, layouts: pour(['movie:1000', 'movie:1001']) }, je: jeStub({ status: { 1000: 5, 1001: 2 } }) });
    await wait(700);
    assert.deepEqual(p.row(), ['L', 'L', 'L']);
});

await test('without Jellyfin Enhanced: Reco+ cards with a Request button', async () => {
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

await test('Jellyfin Enhanced not linked to Seerr: Reco+ cards', async () => {
    const p = page({ hssCards: 4, data: { ...base, layouts: pour(inter(4, ext(8), 2)) }, je: jeStub({ active: false }) });
    await wait(700);
    const cards = p.sections.querySelectorAll('.RecoPlusPourToi .recoplus-ext');
    assert.equal(cards.length, 2);
    assert.ok(cards[0].querySelector('button'));
    assert.equal(p.w.JellyfinEnhanced.jellyseerrUI.created.length, 0);
});

await test('without Home Screen Sections: a single separate row, under the first one', async () => {
    const p = page({ data: { ...base, hss: false, layouts: {} } });
    await wait(700);
    p.sections.appendChild(p.w.document.createElement('div'));
    await wait(700);
    const rows = p.sections.querySelectorAll('#recoplus-extended-row');
    assert.equal(rows.length, 1);
    assert.equal(p.sections.children[1].id, 'recoplus-extended-row');
    assert.equal(rows[0].querySelectorAll('.recoplus-ext').length, 8);
    // Jellyfin's row scroller, like its own (sections/recentlyAdded.ts); jsdom does not enable it: native fallback
    const scroller = rows[0].querySelector('[is="emby-scroller"]');
    assert.ok(scroller && scroller.querySelector(':scope > .itemsContainer.scrollSlider'));
    assert.ok(scroller.classList.contains('recoplus-scrollrow'), 'défileur de Jellyfin absent : défilement natif');
    // the script's stylesheet: native scrolling with its bar (the only way with a mouse without Jellyfin's arrows), no colour
    const sheet = [...p.w.document.querySelectorAll('style')].map((x) => x.textContent).join('\n');
    assert.match(sheet, /\.recoplus-scrollrow\{overflow-x:auto/);
    assert.doesNotMatch(sheet, /scrollbar-width:none|#[0-9a-fA-F]{3,8}\b|rgba?\(|color:/);
    // Jellyfin's hand cursor (.card) only on what is clickable in a Reco+ card: the poster (link) and the button
    assert.match(sheet, /\.card\.recoplus-own\{cursor:default\}/);
});

// Contract with jellyfin-web (homesections.js, 12.2 to 12.4): when leaving the Home tab, pause() on each
// .itemsContainer without checking it exists; when coming back, resume() only if it exists. Every .itemsContainer the
// script creates must support it (issue #123: « t.value.pause is not a function »).
function jellyfinPause(sections) { for (const e of sections.querySelectorAll('.itemsContainer')) { e.pause(); } }
function jellyfinResume(sections) { for (const e of sections.querySelectorAll('.itemsContainer')) { if (e.resume) { e.resume({}); } } }

await test('jellyfin-web contract: leave the home screen then come back, with and without Home Screen Sections', async () => {
    for (const data of [{ ...base, hss: false, layouts: {} }, base]) {
        const p = page({ hssCards: data.hss ? 6 : 0, data });
        await wait(700);
        p.sections.appendChild(p.w.document.createElement('div'));
        await wait(700);
        const ours = [...p.sections.querySelectorAll('.itemsContainer')].filter((c) => c.querySelector('.recoplus-ext'));
        assert.ok(ours.length > 0, 'des rangées avec des cartes Reco+');
        // the bench's .itemsContainer are Jellyfin's (emby-itemscontainer, which has pause()): only the script's count
        p.sections.querySelectorAll('.itemsContainer').forEach((c) => { if (!c.closest('#recoplus-extended-row')) { c.pause = () => {}; } });
        assert.doesNotThrow(() => jellyfinPause(p.sections));
        assert.doesNotThrow(() => jellyfinResume(p.sections));
    }
});

await test('poster of a Reco+ card: always a link, to the Seerr page, otherwise to TMDb\'s', async () => {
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
    // without a public Seerr address (or one that is not http): the TMDb page, never a card that leads nowhere
    for (const seerrUrl of ['', 'javascript:alert(1)']) {
        const t = await poster({ seerrUrl });
        assert.equal(t.tagName, 'A');
        assert.equal(t.getAttribute('href'), 'https://www.themoviedb.org/movie/1000');
    }
});

await test('no row with titles outside the library: nothing is added', async () => {
    const p = page({ hssCards: 6, data: { ...base, homeRow: false, layouts: {} }, je: jeStub() });
    await wait(700);
    assert.equal(p.sections.querySelectorAll('.recoplus-ext').length, 0);
    const q = page({ data: { ...base, hss: false, homeRow: false, layouts: {} } });
    await wait(700);
    assert.equal(q.sections.querySelectorAll('#recoplus-extended-row').length, 0, 'pas de rangée à part non plus');
});

await test('poster refused if the path is not a TMDb path', async () => {
    const items = [{ ...ext(1)[0], PosterPath: '/x.jpg") ; background:url(https://evil' }];
    const p = page({ hssCards: 3, data: { ...base, items, layouts: pour(inter(3, items, 2)) } });
    await wait(700);
    const img = p.sections.querySelector('.recoplus-ext .cardImageContainer');
    assert.equal(img.style.backgroundImage, '');
});

// simulated IntersectionObserver: the tests decide what is visible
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

await test('« Because you liked … » rows: each one of the section renamed for the account, its cards outside the library placed', async () => {
    const id = 'RecoPlusParceQue1_2';   // second row of an anchored section
    const p = page({ data: { ...base, homeRow: false, rowTitles: { [id]: 'Parce que tu as aimé Dune', 'bad id': 'x' }, layouts: { [id]: inter(6, base.items) }, rowSizes: { [id]: 6 } } });
    const s = Object.assign(p.w.document.createElement('div'), { className: 'verticalSection ' + id + ' section2' });
    s.innerHTML = '<div class="sectionTitleContainer"><h2 class="sectionTitle">Parce que tu as aimé…</h2></div><div class="itemsContainer"></div>';
    p.sections.appendChild(s); await wait(700);
    assert.equal(s.querySelector('.sectionTitle').textContent, 'Parce que tu as aimé Dune');
    assert.equal(s.querySelector('.sectionTitle').children.length, 0, 'texte seul, aucun HTML');
    assert.ok(s.querySelector('.recoplus-ext'), 'its titles outside the library');
});

await test('impressions: card visible at least 1 s in a Reco+ row, once a day; opened = reset', async () => {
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
    IO.show(cards[1], 0);          // off screen before 1 s: not seen
    await wait(900);
    IO.show(cards[0], 0);
    IO.show(cards[0]);             // seen again the same day: not sent again
    await wait(1100);
    cards[2].dispatchEvent(new p.w.MouseEvent('click', { bubbles: true }));
    await wait(20);
    const posts = p.calls.posts.filter((o) => o.url === '/RecoPlus/Impressions');
    assert.equal(posts.length, 1);
    assert.deepEqual(JSON.parse(posts[0].data), { Shown: ['a'.repeat(31) + '0'], Opened: ['a'.repeat(31) + '2'], Events: [] }, 'mesure de l\'activité coupée : aucun événement');
});

await test('home activity (measurement on): the row, place and kind of each card seen or opened, without the titles shown if those are off', async () => {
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

await test('impressions off: nothing is observed nor sent', async () => {
    const IO = ioStub();
    const p = page({ hssCards: 3, data: { ...base, homeRow: false, layouts: {}, track: false }, io: IO });
    await wait(700);
    assert.equal(IO.watched().length, 0);
    p.sections.querySelector('.RecoPlusPourToi .card').dispatchEvent(new p.w.MouseEvent('click', { bubbles: true }));
    await wait(20);
    assert.equal(p.calls.posts.length, 0);
});

await test('card identifiers: Jellyfin (with or without dashes) and TMDb only', async () => {
    const p = page({ data: { ...base, homeRow: false } });
    const mk = (attrs) => { const c = p.w.document.createElement('div'); Object.entries(attrs).forEach(([k, v]) => c.setAttribute(k, v)); return c; };
    assert.equal(p.w.__recoPlusCardId(mk({ 'data-id': '0123456789ABCDEF0123456789abcdef' })), '0123456789abcdef0123456789abcdef');
    assert.equal(p.w.__recoPlusCardId(mk({ 'data-id': '01234567-89ab-cdef-0123-456789abcdef' })), '0123456789abcdef0123456789abcdef');
    assert.equal(p.w.__recoPlusCardId(mk({ 'data-rp-id': 'tmdb:tv:42' })), 'tmdb:tv:42');
    assert.equal(p.w.__recoPlusCardId(mk({ 'data-id': '../../x' })), null);
});

await test('landscape row (HSS): Jellyfin Enhanced cards in the same format, with the background image', async () => {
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

await test('landscape row without Jellyfin Enhanced: Reco+ cards in the row\'s format', async () => {
    const items = ext(2).map((x, i) => ({ ...x, BackdropPath: i === 0 ? '/bd.jpg' : null }));
    const p = page({ hssCards: 6, data: { ...base, items, layouts: pour(inter(6, items)) }, shape: 'Backdrop' });
    await wait(700);
    const c = [...p.sections.querySelectorAll('.RecoPlusPourToi .recoplus-ext')];
    assert.equal(c.length, 2);
    assert.ok(c.every((x) => x.classList.contains('overflowBackdropCard')));
    assert.match(c[0].querySelector('.cardImageContainer').style.backgroundImage, /w780\/bd\.jpg/);
    assert.ok(c[1].querySelector('.cardImageContainer').classList.contains('recoplus-whole'), 'sans image de fond : affiche entière');
});

await test('Jellyfin Enhanced loaded afterwards: its cards replace Reco+\'s', async () => {
    const p = page({ hssCards: 6, data: base, jeWait: 300 });
    await wait(1000);
    assert.ok(p.sections.querySelector('.RecoPlusPourToi .recoplus-own'), 'd\'abord les cartes de secours');
    p.w.JellyfinEnhanced = jeStub()(p.w);
    p.sections.appendChild(p.w.document.createElement('div'));   // the home screen moves: checked again
    await wait(1200);
    assert.equal(p.sections.querySelectorAll('.RecoPlusPourToi .recoplus-own').length, 0);
    assert.ok(p.sections.querySelectorAll('.RecoPlusPourToi .jellyseerr-card').length > 0);
});

await test('Jellyfin Enhanced 12.17: its Seerr module asked from its loader, then its cards', async () => {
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

await test('Jellyfin Enhanced without Seerr: nothing asked from its loader, Reco+ cards', async () => {
    let asked = 0;
    const p = page({ hssCards: 6, data: base, je: () => ({ pluginConfig: { JellyseerrEnabled: false }, loader: { ensure() { asked++; return Promise.resolve(); } } }), jeWait: 300 });
    await wait(1000);
    assert.equal(asked, 0);
    assert.ok(p.sections.querySelector('.RecoPlusPourToi .recoplus-own'));
});

await test('Jellyfin Enhanced awaited a few moments before falling back on Reco+ cards', async () => {
    const p = page({ hssCards: 6, data: base, jeWait: 2000 });
    setTimeout(() => { p.w.JellyfinEnhanced = jeStub()(p.w); }, 500);
    await wait(1500);
    assert.equal(p.sections.querySelectorAll('.RecoPlusPourToi .recoplus-own').length, 0);
    assert.ok(p.sections.querySelectorAll('.RecoPlusPourToi .jellyseerr-card').length > 0);
});

await test('Jellyfin Enhanced refuses every Seerr page (403): Reco+ cards in their place, without a loop', async () => {
    const fail = Object.fromEntries(ext(8).map((x, i) => [x.TmdbId, i % 2 ? 'reject' : 'null']));
    const items = ext(8);
    const p = page({ hssCards: 6, data: { ...base, items, layouts: pour(['', 'movie:1000', 'movie:1001', '', '', '']) }, je: jeStub({ fail }) });
    await wait(700);
    assert.deepEqual(p.row(), ['L', 'E:1000', 'E:1001', 'L', 'L', 'L']);   // 6 cards, like the HSS row
    assert.equal(p.w.JellyfinEnhanced.jellyseerrUI.created.length, 0);
    const before = p.sections.querySelector('.recoplus-ext');
    p.sections.appendChild(p.w.document.createElement('div'));
    await wait(700);
    assert.equal(p.sections.querySelector('.recoplus-ext'), before, 'cartes gardées : pas de remplacement en boucle');
    assert.equal(p.sections.querySelectorAll('.recoplus-ext').length, 2);
});

await test('page refused to the account by Jellyfin Enhanced (403, parental control): title dismissed, no Reco+ card', async () => {
    const fail = { 1000: 'null', 1001: 'null', 1002: 'reject' };
    const p = page({ hssCards: 10, data: { ...base, rowSize: 10, items: ext(4), layouts: pour(inter(10, ext(4), 2)) }, je: jeStub({ fail }), jeHttp: { 1000: 403, 1001: 504, 1002: 403 } });
    await wait(700);
    // 1000 and 1002 refused (403) → dismissed; 1001 (timeout) → Reco+ card; 1003 → JE card
    assert.deepEqual(p.row().filter((x) => x !== 'L'), ['E:1001', 'E:1003']);
    assert.ok(p.sections.querySelector('[data-rp-id="tmdb:movie:1001"]').classList.contains('recoplus-jemiss'));
    assert.equal(p.calls.je.length, 3, 'raison du refus lue seulement pour les fiches manquantes');
});

await test('reason shown: the server\'s, otherwise « Because you liked … » (default texts in English)', async () => {
    const items = ext(2).map((it, i) => ({ ...it, Reason: i === 0 ? 'De Hayao Miyazaki' : '' }));
    const p = page({ hssCards: 4, data: { ...base, items, layouts: pour(inter(4, items, 2)) } });
    await wait(700);
    const imgs = [...p.sections.querySelectorAll('.RecoPlusPourToi .recoplus-ext .cardImageContainer')];
    assert.equal(imgs[0].title, 'De Hayao Miyazaki');
    assert.equal(imgs[1].title, 'Because you liked Aimé 1');
});

await test('language: the Jellyfin interface\'s sent to the server, the server\'s texts used', async () => {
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

await test('dashboard menu: the Reco+ entry keeps Jellyfin\'s Material « style » icon, intact', async () => {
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

await test('page of a title opened from a Reco+ row: a discreet line says why; nothing from elsewhere, nothing on the cards', async () => {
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
    details(other);   // opened from elsewhere (search, library): nothing
    await wait(700);
    assert.equal(w.document.querySelectorAll('.recoplus-reason').length, 0);
});

finish();
