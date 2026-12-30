// The home script when another account signs in without the page being loaded again: nothing passes from one to the other.
import assert from 'node:assert/strict';
import { test, wait, finish } from './harness.mjs';
import { page, jeStub, base, ioStub } from './client.harness.mjs';

await test('another account in the same tab: what the previous one saw is neither recorded under its name nor held against it', async () => {
    const IO = ioStub();
    const p = page({ hssCards: 3, data: { ...base, homeRow: false, layouts: {}, track: true, activity: ['shown'] }, io: IO });
    const hide = () => {   // the page goes to the background: what was seen is sent at once
        Object.defineProperty(p.w.document, 'visibilityState', { value: 'hidden', configurable: true });
        p.w.document.dispatchEvent(new p.w.Event('visibilitychange'));
        Object.defineProperty(p.w.document, 'visibilityState', { value: 'visible', configurable: true });
        return p.calls.posts.filter((o) => o.url === '/RecoPlus/Impressions').map((o) => JSON.parse(o.data));
    };
    await wait(700);
    const card = p.sections.querySelector('.RecoPlusPourToi .card');
    IO.show(card);
    await wait(1100);
    p.w.ApiClient.getCurrentUserId = () => 'u2';
    assert.deepEqual(hide(), [], 'what the first account saw, sent by the second');
    p.sections.appendChild(p.w.document.createElement('div'));   // the second account's home screen
    await wait(700);
    assert.equal(p.calls.getJSON, 2, 'its own answer');
    IO.show(card, 0);
    IO.show(card);
    await wait(1100);
    const sent = hide();
    assert.deepEqual([sent.length, sent[0].Shown.length, sent[0].Events.length], [1, 1, 1], 'the same title, seen by the second');
});

await test('another account signed in before the answer: its own titles, none of the first one\'s', async () => {
    const p = page({ data: base });
    const answers = [];
    const of = (name) => ({ ...base, items: base.items.map((it) => ({ ...it, Name: name })) });
    p.w.ApiClient.getJSON = () => new Promise((ok) => answers.push(ok));
    // Reco+'s answer is kept from the first load: a third account asks again
    p.w.ApiClient.getCurrentUserId = () => 'u3';
    p.fill(6);
    await wait(700);
    p.w.ApiClient.getCurrentUserId = () => 'u4';
    answers[0](of('Third'));
    await wait(50);
    assert.equal(answers.length, 2, 'asked for the account signed in');
    assert.equal(p.sections.querySelectorAll('.recoplus-ext').length, 0);
    answers[1](of('Fourth'));
    await wait(50);
    const names = Array.from(p.sections.querySelectorAll('.recoplus-ext .cardText-first')).map((e) => e.textContent);
    assert.deepEqual(names, ['Fourth', 'Fourth']);
});

await test('Jellyfin Enhanced\'s details read by one account do not get past its refusal to another', async () => {
    const jeHttp = {};
    const fail = {};
    const p = page({ hssCards: 6, data: base, je: jeStub({ fail }), jeHttp });
    await wait(700);
    assert.deepEqual(p.row(), ['L', 'L', 'E:1000', 'L', 'L', 'E:1001']);
    p.w.ApiClient.getCurrentUserId = () => 'u2';
    fail[1000] = 'null';
    jeHttp[1000] = 403;
    p.fill(6);
    await wait(700);
    assert.ok(p.row().includes('E:1001') && !p.row().includes('E:1000'), 'refused to the second account');
});

await finish();
