// The settings test box of the State tab (experiment mode): node tests/client/configpage-experiment.test.mjs (jsdom required).
import assert from 'node:assert/strict';
import { test, wait, finish } from './harness.mjs';
import { open, cfg, FR, setv, typeToken, status } from './configpage.harness.mjs';

const measured = { ...cfg, TrackActivity: true };
const NEEDED = { 2: 3.2, 3: 30.4, 4: 41, 5: 52 };
const results = (r) => ({ '/RecoPlus/Experiment/Results': { results: r, weeksNeeded: NEEDED } });
const $ = (d, id) => d.getElementById(id);

await test('settings test: shown in experimental mode only, inside the State tab', async () => {
    const { d } = await open(measured, results(null));
    await wait(50);
    const box = $(d, 'rpExperimentBox');
    assert.ok(box.closest('.rp-pane[data-pane="etat"]'));
    assert.ok(box.classList.contains('rp-is-exp'));
    assert.equal(box.querySelector('h3').textContent, 'Test de réglages expérimental');
    const page = d.getElementById('RecoPlusConfigPage');
    assert.ok(!page.classList.contains('rp-expmode'));
    setv(d, $(d, 'rpExp'), 'on');
    $(d, 'rpExp').checked = true;
    $(d, 'rpExp').dispatchEvent(new d.defaultView.Event('change', { bubbles: true }));
    assert.ok(page.classList.contains('rp-expmode'));
});

await test('settings test: without the activity measured per account, starting is greyed with its reason', async () => {
    const off = await open(cfg, results(null));
    await wait(50);
    assert.ok($(off.d, 'rpExpStart').disabled);
    assert.equal($(off.d, 'rpExpSay').textContent, FR['Turn on the home activity measurement first (General tab): cards seen and opened, account and title kept.']);
    const totals = await open({ ...measured, ActivityPerAccount: false }, results(null));
    await wait(50);
    assert.ok($(totals.d, 'rpExpStart').disabled, 'totals only: no account to credit');
    const on = await open(measured, results(null));
    await wait(50);
    assert.ok(!$(on.d, 'rpExpStart').disabled);
    assert.equal($(on.d, 'rpExpSay').textContent, '');
});

await test('settings test: the measurement turned on and saved frees the start at once, without a new computation', async () => {
    const { d } = await open({ ...cfg, ActivityDays: 90 }, results(null));
    await wait(50);
    assert.ok($(d, 'rpExpStart').disabled);
    $(d, 'rp_c_TrackActivity').checked = true;
    $(d, 'rp_c_TrackActivity').dispatchEvent(new d.defaultView.Event('change', { bubbles: true }));
    $(d, 'rpForm').dispatchEvent(new d.defaultView.Event('submit', { bubbles: true, cancelable: true }));
    await wait(80);
    assert.ok(!$(d, 'rpExpStart').disabled);
    assert.equal($(d, 'rpExpStart').title, '');
    assert.equal($(d, 'rpExpSay').textContent, '', 'the reason leaves with its cause');
});

await test('settings test: the form sends the setting, its values in the server\'s unit, the sections and the draw', async () => {
    const posted = [];
    const { d } = await open(measured, { ...results(null), '/RecoPlus/Experiment/Start': (o) => { posted.push(JSON.parse(o.data)); return { ok: true, message: 'test lancé : chaque compte est recalculé' }; } });
    await wait(50);
    // a share is typed in percent: 60 → 0.6; bounds of the setting's own field
    setv(d, $(d, 'rpExpSetting'), 'TasteShare');
    assert.equal(d.querySelector('label[for="rpExpValue1"]').textContent, 'Valeur 1 (%)');
    assert.deepEqual([$(d, 'rpExpValue1').min, $(d, 'rpExpValue1').max], ['0', '100']);
    setv(d, $(d, 'rpExpValue1'), '30', 'input');
    setv(d, $(d, 'rpExpValue2'), '90', 'input');
    typeToken(d, 'rpExpSections', 'Tendances');
    // two accounts on this server: each account takes the values in turn, every 7 days by default
    assert.equal($(d, 'rpExpBy').value, 'Period');
    assert.ok(!$(d, 'rpExpPeriod').closest('.inputContainer').classList.contains('rp-hidden'));
    $(d, 'rpExpStart').click();
    await wait(30);
    assert.deepEqual(posted, [{ Setting: 'TasteShare', Values: [0.3, 0.9], Sections: ['Tendances'], HoldoutPercent: 10, ByPeriod: true, PeriodDays: 7 }]);
    assert.equal($(d, 'rpExpSay').textContent, 'test lancé : chaque compte est recalculé');
    assert.ok($(d, 'rpExpSay').classList.contains('ok'));
    // another setting: the values typed are emptied (another unit), a whole number without « % »
    setv(d, $(d, 'rpExpSetting'), 'MixEvery');
    assert.equal($(d, 'rpExpValue1').value, '');
    assert.equal(d.querySelector('label[for="rpExpValue1"]').textContent, 'Valeur 1');
    assert.deepEqual([$(d, 'rpExpValue1').min, $(d, 'rpExpValue1').max], ['2', '20']);
    // one value per account: the period has no meaning, hidden
    setv(d, $(d, 'rpExpBy'), 'Account');
    assert.ok($(d, 'rpExpPeriod').closest('.inputContainer').classList.contains('rp-hidden'));
});

await test('settings test: a refusal is said with the server\'s reason, nothing else changes', async () => {
    const { d, calls } = await open(measured, { ...results(null), '/RecoPlus/Experiment/Start': () => ({ ok: false, message: 'saisissez 2 à 4 valeurs, ou une seule avec un groupe témoin' }) });
    await wait(50);
    const before = calls.filter((u) => u.startsWith('/RecoPlus/Experiment/Results')).length;
    $(d, 'rpExpStart').click();
    await wait(30);
    assert.equal($(d, 'rpExpSay').textContent, 'saisissez 2 à 4 valeurs, ou une seule avec un groupe témoin');
    assert.ok($(d, 'rpExpSay').classList.contains('ko'));
    assert.equal(calls.filter((u) => u.startsWith('/RecoPlus/Experiment/Results')).length, before, 'nothing read again');
});

await test('settings test: the time it would take at this server\'s pace, by groups compared', async () => {
    const { d } = await open(measured, results(null));
    await wait(50);
    setv(d, $(d, 'rpExpSetting'), 'DiversityPercent');
    setv(d, $(d, 'rpExpValue1'), '50', 'input');
    setv(d, $(d, 'rpExpValue2'), '200', 'input');
    // two values and a control group of 10 %: three groups, 30.4 weeks → 31, said as a caution
    assert.match($(d, 'rpExpEstimate').textContent, /environ 31 semaines pour voir une différence de 20 %\. L'activité est gardée 90 jours \(onglet Général\) : montez-la à 213 au moins/);
    assert.ok($(d, 'rpExpEstimate').classList.contains('warn'));
    setv(d, $(d, 'rpExpHoldout'), '0', 'input');
    assert.match($(d, 'rpExpEstimate').textContent, /environ 4 semaines pour voir une différence de 20 %\.$/);   // within the days kept
    assert.ok($(d, 'rpExpEstimate').classList.contains('mute'));
    const none = await open(measured, { '/RecoPlus/Experiment/Results': { results: null, weeksNeeded: { 2: null, 3: null, 4: null, 5: null } } });
    await wait(50);
    assert.equal($(none.d, 'rpExpEstimate').textContent, FR['No home activity measured yet: the time a test needs cannot be estimated.']);
    assert.ok($(none.d, 'rpExpEstimate').classList.contains('mute'), 'nothing measured yet is not an error');
});

await test('settings test: the time it takes is that of the sections chosen', async () => {
    const seldom = { 2: 40, 3: 60, 4: 80, 5: 99 };
    const { d, calls } = await open(measured, { '/RecoPlus/Experiment/Results': (o) => ({ results: null, weeksNeeded: /sections=Tendances/.test(o.url) ? seldom : NEEDED }) });
    await wait(50);
    setv(d, $(d, 'rpExpHoldout'), '0', 'input');
    assert.match($(d, 'rpExpEstimate').textContent, /environ 4 semaines/);
    typeToken(d, 'rpExpSections', 'Tendances');
    await wait(30);
    assert.ok(calls.some((u) => u.includes('Experiment/Results') && u.includes('sections=Tendances')));
    assert.match($(d, 'rpExpEstimate').textContent, /environ 40 semaines/);
});

await test('settings test: an old answer that fails does not erase the time of the sections chosen since', async () => {
    const { d } = await open(measured, { '/RecoPlus/Experiment/Results': (o) => (/sections=Tendances(&|$)/.test(o.url)
        ? new Promise((_, no) => setTimeout(() => no(new Error('504')), 150)) : { results: null, weeksNeeded: NEEDED }) });
    await wait(50);
    setv(d, $(d, 'rpExpHoldout'), '0', 'input');
    typeToken(d, 'rpExpSections', 'Tendances');
    await wait(10);
    typeToken(d, 'rpExpSections', 'À venir');
    await wait(40);
    assert.match($(d, 'rpExpEstimate').textContent, /environ 4 semaines/);
    await wait(200);
    assert.match($(d, 'rpExpEstimate').textContent, /environ 4 semaines/);
});

const running = { ...measured, Experiment: { Running: true, Id: 'x', Setting: 'DiversityPercent', Values: [50, 200], Sections: ['Tendances'], HoldoutPercent: 10, ByPeriod: false, PeriodDays: 7, Since: 1800000000, Until: 0, Before: [] } };
const variants = [
    { variant: -1, value: null, accounts: 3, exposure: 40, gain: 4, rate: 0.1, stdError: 0.05, probBest: 0.05 },
    { variant: 0, value: 50, accounts: 12, exposure: 300, gain: 24, rate: 0.08, stdError: 0.02, probBest: 0.15 },
    { variant: 1, value: 200, accounts: 11, exposure: 280, gain: 42, rate: 0.15, stdError: 0.02, probBest: 0.8 },
];

await test('settings test: while it runs, a table per value, the time left, stop and keep the likely best', async () => {
    const posted = [];
    const answer = (o) => { posted.push(o.url.split('?lang')[0].split('&lang')[0]); return { ok: true, message: 'ok' }; };
    const { d } = await open(running, { ...results({ days: 10, weeksLeft: 2.2, variants }), '/RecoPlus/Experiment/Stop': answer, '/RecoPlus/Experiment/Adopt': answer });
    await wait(60);
    assert.ok($(d, 'rpExpForm').classList.contains('rp-hidden'), 'no second test while one runs');
    assert.match($(d, 'rpExpState').textContent, /En cours depuis le .+ : Force de la diversité dans Tendances\./);
    const rows = [...d.querySelectorAll('#rpExpResults tr')].map((tr) => [...tr.children].map((x) => x.textContent));
    assert.deepEqual(rows, [
        ['Valeur', 'Comptes', 'Gain par carte vue', 'Chance d\'être la meilleure'],
        ['groupe témoin (réglages actuels)', '3', '0,100', '5,0 %'],
        ['50 %', '12', '0,080', '15,0 %'],
        ['200 %', '11', '0,150', '80,0 %'],
    ]);
    assert.match($(d, 'rpExpState').textContent, /Encore environ 3 semaines pour conclure\./);
    $(d, 'rpExpStop').click();
    assert.equal($(d, 'rpExpAdopt').textContent, 'Garder 200 %');
    $(d, 'rpExpAdopt').click();
    await wait(30);
    assert.deepEqual(posted, ['/RecoPlus/Experiment/Stop', '/RecoPlus/Experiment/Adopt?variant=1']);
});

await test('settings test: stopped, its results stay; a value kept can be put back', async () => {
    const stopped = { ...running, Experiment: { ...running.Experiment, Running: false, Until: 1800900000 } };
    const { d } = await open(stopped, results({ days: 10, weeksLeft: 0, variants }));
    await wait(60);
    assert.ok(!$(d, 'rpExpForm').classList.contains('rp-hidden'), 'a new test can be started');
    assert.match($(d, 'rpExpState').textContent, /Arrêté le .+ : Force de la diversité dans Tendances\./);
    assert.match($(d, 'rpExpState').textContent, /Assez d'activité, et aucune valeur ne fait nettement mieux que toutes les autres\.(?! *:)/, '80 % is no conclusion, and says nothing of the current settings');
    assert.equal($(d, 'rpExpStop'), null);
    const clear = variants.map((v) => ({ ...v, probBest: v.variant === 1 ? 0.97 : 0.015 }));
    const c = await open(stopped, results({ days: 10, weeksLeft: 0, variants: clear }));
    await wait(60);
    assert.match($(c.d, 'rpExpState').textContent, /Assez d'activité pour conclure : le mieux est 200 %\./);
    assert.ok($(d, 'rpExpAdopt'));
    const posted = [];
    const kept = { ...stopped, Experiment: { ...stopped.Experiment, Before: [{ Section: 'Tendances', Value: 100 }] } };
    const k = await open(kept, { ...results({ days: 10, weeksLeft: 0, variants }), '/RecoPlus/Experiment/Undo': (o) => { posted.push(o.url); return { ok: true, message: 'ok' }; } });
    await wait(60);
    assert.equal($(k.d, 'rpExpAdopt'), null, 'one value kept at a time');
    $(k.d, 'rpExpUndo').click();
    await wait(30);
    assert.equal(posted.length, 1);
    // no result yet: said, no table
    const fresh = await open(running, results(null));
    await wait(60);
    assert.equal($(fresh.d, 'rpExpResults'), null);
    assert.match($(fresh.d, 'rpExpState').textContent, /Pas encore de résultat/);
});

await test('settings test: the results are read again only after a new full computation, not at each status', async () => {
    let engine = { UsersWithRecs: 1, LastFullRun: '2026-12-20T10:00:00Z' };
    const { calls } = await open(running, { ...results({ days: 1, weeksLeft: null, variants }), '/RecoPlus/Status': () => ({ ...status, engine }) });
    await wait(60);
    const reads = () => calls.filter((u) => u.startsWith('/RecoPlus/Experiment/Results')).length;
    assert.equal(reads(), 1);
    await wait(5300);   // the next status (every 5 s), same computation
    assert.equal(reads(), 1);
    engine = { ...engine, LastFullRun: '2026-12-20T11:00:00Z' };
    await wait(5300);   // a new full computation: read again
    assert.equal(reads(), 2);
});

finish();
