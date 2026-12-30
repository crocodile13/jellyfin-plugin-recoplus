// The home script in use: rows that empty, keyboard focus, requests, a server that fails.
import assert from 'node:assert/strict';
import { JSDOM } from 'jsdom';
import { finish, test, track, wait } from './harness.mjs';
import { SCRIPT, base, ext, inter, jeStub, page, pour } from './client.harness.mjs';

const emptyRow = (p, cls) => {
    const s = p.w.document.createElement('div');
    s.className = 'verticalSection ' + cls + ' section7 hide';
    s.innerHTML = '<h2 class="sectionTitle">Upcoming</h2><div class="itemsContainer"></div>';
    p.sections.appendChild(s);
    return s;
};
const leave = (w) => {
    Object.defineProperty(w.document, 'visibilityState', { value: 'hidden', configurable: true });
    w.document.dispatchEvent(new w.Event('visibilitychange'));
};

for (const mode of ['requested', 'refused']) {
    await test('a row whose titles are all ' + mode + ' is built once, then hidden again', async () => {
        const refused = mode === 'refused';
        const p = page({ hssCards: 3, data: { ...base, items: ext(2), layouts: { RecoPlusAVenir: ['movie:1000', 'movie:1001'] } },
            je: jeStub(refused ? { fail: { 1000: 'null', 1001: 'null' } } : { status: { 1000: 2, 1001: 5 } }), jeHttp: refused ? { 1000: 403, 1001: 403 } : {} });
        const s = emptyRow(p, 'RecoPlusAVenir');
        let added = 0;
        new p.w.MutationObserver((m) => m.forEach((x) => { added += [...x.addedNodes].filter((n) => n.classList && n.classList.contains('recoplus-ext')).length; })).observe(s, { childList: true, subtree: true });
        await wait(2500);
        assert.equal(added, 2);
        assert.equal(s.querySelectorAll('.card').length, 0);
        assert.ok(s.classList.contains('hide'));
        assert.ok(p.calls.je.length <= 2);
    });
}

await test('a row emptied of its titles comes back with the next ones the server gives', async () => {
    const data = { ...base, items: ext(3), layouts: { RecoPlusAVenir: ['movie:1000'] } };
    const p = page({ hssCards: 3, data, je: jeStub({ status: { 1000: 2 } }) });
    const s = emptyRow(p, 'RecoPlusAVenir');
    await wait(900);
    assert.ok(s.classList.contains('hide'));
    data.layouts = { RecoPlusAVenir: ['movie:1001'] };
    const now = p.w.Date.now;
    p.w.Date.now = () => now() + 6 * 60 * 1000;   // the kept answer is too old
    p.sections.appendChild(p.w.document.createElement('span'));
    await wait(900);
    assert.deepEqual(p.rowOf('RecoPlusAVenir'), ['E:1001']);
    assert.ok(!s.classList.contains('hide'));
});

await test('composing a row leaves the focus on the library card that has it', async () => {
    const p = page({ hssCards: 6, data: base });
    await wait(700);
    p.fill(6);
    const card = p.sections.querySelector('.RecoPlusPourToi .card');
    card.setAttribute('tabindex', '0');
    card.focus();
    await wait(700);
    assert.ok(p.row().some((x) => x.startsWith('E:')));
    assert.equal(p.w.document.activeElement, card);
});

await test('the focus follows a card replaced by Jellyfin Enhanced\'s, or that leaves the row', async () => {
    const p = page({ hssCards: 6, data: base, jeWait: 1500 });
    await wait(700);
    const own = [...p.sections.querySelectorAll('.recoplus-own')];
    const kept = own.find((c) => c.__rpItem.TmdbId === 1000), stub = jeStub({ fail: {} })(p.w);
    const make = stub.jellyseerrUI.createJellyseerrCard.bind(stub.jellyseerrUI);
    stub.jellyseerrUI.createJellyseerrCard = (...a) => { const c = make(...a); c.setAttribute('tabindex', '0'); return c; };
    kept.querySelector('a').focus();
    p.w.JellyfinEnhanced = stub;
    await wait(900);
    assert.equal(p.w.document.activeElement.getAttribute('data-rp-id'), 'tmdb:movie:1000');
    assert.ok(!p.w.document.activeElement.classList.contains('recoplus-own'));

    const q = page({ hssCards: 6, data: base, jeWait: 1500 });
    await wait(700);
    [...q.sections.querySelectorAll('.RecoPlusPourToi .card')].forEach((c) => { if (!c.classList.contains('recoplus-ext')) { c.setAttribute('tabindex', '0'); } });
    q.sections.querySelector('[data-rp-id="tmdb:movie:1000"] a').focus();
    q.w.JellyfinEnhanced = jeStub({ status: { 1000: 5 }, fail: {} })(q.w);
    await wait(900);
    assert.ok(!q.sections.querySelector('[data-rp-id="tmdb:movie:1000"]'));
    assert.notEqual(q.w.document.activeElement, q.w.document.body);
});

await test('a title requested with Jellyfin Enhanced\'s button leaves the row at the next display', async () => {
    const status = {};
    const p = page({ hssCards: 6, data: base, je: jeStub({ status }) });
    await wait(700);
    assert.ok(p.row().includes('E:1000'));
    p.sections.querySelector('[data-rp-id="tmdb:movie:1000"]').click();
    status[1000] = 2;
    p.fill(6);
    await wait(900);
    assert.ok(!p.row().includes('E:1000'));
});

await test('a refused request says so on the card, with the reason, and counts neither a request nor an opening', async () => {
    const p = page({ hssCards: 4, data: { ...base, canRequest: true, activity: ['open', 'request'], track: true, layouts: pour(inter(4, ext(8), 2)) } });
    await wait(700);
    const sent = [];
    let accept = false;
    p.w.ApiClient.ajax = (o) => {
        sent.push([o.url, JSON.parse(o.data)]);
        return o.url !== '/RecoPlus/Request' || accept ? Promise.resolve({}) : Promise.reject({ status: 502, json: () => Promise.resolve({ message: 'quota reached' }) });
    };
    const card = p.sections.querySelector('.recoplus-own'), b = card.querySelector('button'), said = card.querySelector('[role="status"]');
    assert.equal(said.textContent, '');
    b.click();
    await wait(50);
    assert.match(said.textContent, /failed.*quota reached/);
    assert.ok(!b.disabled);
    accept = true;
    b.click();
    await wait(50);
    assert.equal(said.textContent, '');
    leave(p.w);
    const events = sent.filter((x) => x[0] === '/RecoPlus/Impressions').flatMap((x) => x[1].Events.map((e) => e.Kind));
    assert.deepEqual(events, ['request']);
    assert.ok(sent.every((x) => !(x[1].Opened || []).length));
});

await test('a server that fails is not asked again each time the page changes', async () => {
    const p = page({ hssCards: 3, data: base });
    await wait(500);
    let n = 0;
    p.w.ApiClient.getCurrentUserId = () => 'u9';
    p.w.ApiClient.getJSON = () => { n++; return Promise.reject({ status: 500 }); };
    const clock = p.w.document.createElement('span');
    p.w.document.body.appendChild(clock);
    for (let i = 0; i < 12; i++) { clock.textContent = String(i); await wait(200); }
    assert.equal(n, 1);
});

await test('the reason of a title is written once, even in a browser without Node.isConnected', async () => {
    const id = 'a'.repeat(32);
    const dom = new JSDOM('<!doctype html><body><div class="itemDetailPage"><h1 class="itemName">T</h1></div></body>', { url: 'http://localhost/web/#/details?id=' + id, runScripts: 'outside-only', pretendToBeVisual: true });
    const w = track(dom.window);
    delete w.Node.prototype.isConnected;
    w.sessionStorage.setItem('recoplus.from', JSON.stringify({ id, at: Date.now() }));
    w.ApiClient = { getCurrentUserId: () => 'u', getUrl: (x) => '/' + x, getJSON: () => Promise.resolve({ reasons: { [id]: 'why' } }), ajax: () => Promise.resolve({}) };
    let n = 0;
    new w.MutationObserver((m) => m.forEach((x) => { n += x.addedNodes.length; })).observe(w.document.querySelector('.itemDetailPage'), { childList: true });
    w.eval(SCRIPT);
    await wait(1800);
    assert.equal(n, 1);
});

await test('a request answered after Jellyfin Enhanced replaced the card is still recorded', async () => {
    const p = page({ hssCards: 4, jeWait: 3000, data: { ...base, canRequest: true, activity: ['request'], track: true, layouts: pour(inter(4, ext(8), 2)) } });
    await wait(700);
    const events = [];
    p.w.ApiClient.ajax = (o) => {
        if (o.url === '/RecoPlus/Impressions') { events.push(...JSON.parse(o.data).Events); }
        return new Promise((ok) => setTimeout(() => ok({}), o.url === '/RecoPlus/Request' ? 900 : 0));
    };
    const card = p.sections.querySelector('.recoplus-own'), id = card.getAttribute('data-rp-id');
    card.querySelector('button').click();
    p.w.JellyfinEnhanced = jeStub({ fail: {} })(p.w);
    await wait(1300);
    assert.ok(!card.isConnected, 'replaced before the answer');
    leave(p.w);
    assert.deepEqual(events.map((e) => [e.Kind, e.Item, e.Row]), [['request', id, 'PourToi']]);
});

await test('the button of a refused request gets the focus back, unless the account went elsewhere', async () => {
    const p = page({ hssCards: 4, data: { ...base, canRequest: true, layouts: pour(inter(4, ext(8), 2)) } });
    await wait(700);
    p.w.ApiClient.ajax = () => new Promise((_, no) => setTimeout(() => no({ status: 502 }), 30));
    const b = p.sections.querySelector('.recoplus-own button'), link = p.sections.querySelectorAll('.recoplus-own a')[1];
    b.focus();
    b.click();
    b.blur();   // what a browser does with a disabled button, not jsdom
    await wait(60);
    assert.equal(p.w.document.activeElement, b);
    b.click();
    link.focus();
    await wait(60);
    assert.equal(p.w.document.activeElement, link);
});

await test('a row emptied for one account is made again for the next one in the same tab', async () => {
    const jeHttp = { 1000: 403 }, fail = { 1000: 'null' };
    const p = page({ hssCards: 3, data: { ...base, items: ext(2), layouts: { RecoPlusAVenir: ['movie:1000'] } }, je: jeStub({ fail }), jeHttp });
    const s = emptyRow(p, 'RecoPlusAVenir');
    await wait(900);
    assert.deepEqual([p.rowOf('RecoPlusAVenir').length, s.classList.contains('hide')], [0, true]);
    p.w.ApiClient.getCurrentUserId = () => 'u2';
    delete jeHttp[1000];
    delete fail[1000];
    p.fill(3);
    await wait(900);
    assert.deepEqual(p.rowOf('RecoPlusAVenir'), ['E:1000']);
    assert.ok(!s.classList.contains('hide'));
});

finish();
