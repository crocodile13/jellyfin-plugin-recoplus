// The home script in a simulated home page: what its tests share.
import { JSDOM } from 'jsdom';
import { repoText, track } from './harness.mjs';

export const SCRIPT = repoText('src/Jellyfin.Plugin.RecoPlus/Web/client.js');

export function ext(n) {
    return Array.from({ length: n }, (_, i) => ({ MediaType: i % 3 === 2 ? 'tv' : 'movie', TmdbId: 1000 + i, Name: 'Ext ' + i, Year: 2020, PosterPath: '/p' + i + '.jpg', Vote: 7.1, Because: 'Aimé ' + i }));
}

// Home page: a « Continue watching » section, then possibly the HSS « For you » section with `lib` cards.
// jeHttp: HTTP status returned by Jellyfin Enhanced's Seerr proxy for a detail page (200 by default)
export function page({ hssCards = 0, data, je = null, io = null, jeWait = 0, shape = 'Portrait', jeHttp = {}, lang = '' }) {
    const dom = new JSDOM('<!doctype html><html><head></head><body><div id="indexPage"><div id="homeTab" class="tabContent" data-index="0"><div class="sections"></div></div></div></body></html>', { runScripts: 'outside-only', pretendToBeVisual: true });
    const w = track(dom.window);
    if (lang) { w.document.documentElement.setAttribute('lang', lang); }   // language of the Jellyfin interface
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

// pages: what a title's detail page says besides (its name, the original one, its language)
// fail: 'null' (detail page not found, as JE after a 403) or 'reject' (error raised), for each listed title
export function jeStub({ active = true, userFound = true, status = {}, pages = {}, fail = { 1003: 'null' } } = {}) {
    const answer = (id, d) => (fail[id] === 'reject' ? Promise.reject(new Error('HTTP 403')) : Promise.resolve(fail[id] === 'null' ? null : d));
    const cnt = { n: 0 };
    return (w) => ({
        jellyseerrAPI: {
            get fetched() { return cnt.n; },
            checkUserStatus: () => Promise.resolve({ active, userFound }),
            fetchMovieDetails: (id) => { cnt.n++; return answer(id, { id, title: 'M' + id, backdropPath: '/b' + id + '.jpg', mediaInfo: status[id] ? { status: status[id] } : undefined, ...pages[id] }); },
            fetchTvShowDetails: (id) => { cnt.n++; return answer(id, { id, name: 'T' + id, backdropPath: '/b' + id + '.jpg', mediaInfo: status[id] ? { status: status[id] } : undefined, ...pages[id] }); },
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

export const keyOf = (it) => (it.MediaType === 'tv' ? 'tv' : 'movie') + ':' + it.TmdbId;
// composition like the server's at a fixed interval: card p (1, 2, …) is outside the library if p is a multiple of `every`
export function inter(size, items, every = 3) {
    const out = [];
    let e = 0;
    for (let p = 1; p <= size; p++) { out.push(p % every === 0 && e < items.length ? keyOf(items[e++]) : ''); }
    return out;
}
export const pour = (layout) => ({ RecoPlusPourToi: layout });
export const base = { enabled: true, homeRow: true, hss: true, rowSize: 6, canRequest: true, title: 'À découvrir', seerrUrl: 'https://seerr.example', items: ext(8), layouts: pour(inter(6, ext(8))) };

// simulated IntersectionObserver: the tests decide what is visible
export function ioStub() {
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
