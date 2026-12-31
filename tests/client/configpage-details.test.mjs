// What the settings page says and keeps while it is used: answers to a click, greying, focus, counts:
// node tests/client/configpage-details.test.mjs (jsdom required).
import assert from 'node:assert/strict';
import { test, wait, finish } from './harness.mjs';
import { open, cfg, BASE, FR, PRESETS, chipsOf, chipTexts, setv, status, submit, typeToken } from './configpage.harness.mjs';

const $ = (d, id) => d.getElementById(id);
const card = (d, id) => d.querySelector(`#rpSections .rp-section[data-id="${id}"]`);
const whyOf = (d, id) => $(d, id).closest('.rp-field, .rp-factor').getAttribute('data-why') || '';
const tick = (d, id, on) => { $(d, id).checked = on; $(d, id).dispatchEvent(new d.defaultView.Event('change', { bubbles: true })); };
// the page reads the status at a fixed interval: here on demand, without waiting for it
const polled = () => {
    const calls = [];
    return { __hook: (w) => { const real = w.setInterval; w.setInterval = (f, ms) => { calls.push(f); return real.call(w, f, ms); }; }, next: async () => { calls.forEach((f) => f()); await wait(30); } };
};
const step = (d, label) => [...d.querySelectorAll('#rpSteps button')].find((b) => b.textContent === FR[label]);

await test('getting started: the answer to a click stays under it at the next readings, and so does the focus', async () => {
    const poll = polled(), st = { ...status, engine: { UsersWithRecs: 1 }, hssSetup: { Present: true, Enabled: false, InTable: 0, Declared: 8 } };
    const { d } = await open(cfg, { ...poll, '/RecoPlus/Status': st, '/RecoPlus/HomeSections/Setup': { added: -1, message: 'refusé : X' } });
    await wait(50);
    const b = step(d, 'Add them for me');
    b.focus();
    b.click();
    await wait(50);
    await poll.next();
    assert.match($(d, 'rpSteps').textContent, /refusé : X/);
    assert.equal(d.activeElement, b);
    assert.equal(b.disabled, false, 'it can be tried again');
});

await test('getting started: a first computation that fails at once can be run again', async () => {
    const poll = polled(), engine = { UsersWithRecs: 0, Running: false, LastError: 'boom' };
    let runs = 0;
    const { d } = await open(cfg, { ...poll, '/RecoPlus/Status': () => ({ ...status, engine: { ...engine } }), '/RecoPlus/Recompute': () => { runs++; return {}; } });
    await wait(50);
    for (let i = 0; i < 2; i++) {
        step(d, 'Run the computation').click();
        await wait(30);
        await poll.next();   // over between two readings: the list of steps is the same
    }
    assert.equal(runs, 2);
});

await test('calibration: a path unfolded stays open at the next status; going back does not need a report', async () => {
    const m = { method: 'ChoiceModel', name: 'Choice', gain: 0.5, cvDelta: 0.01, ciLow: 0, ciHigh: 0.02, sufficiency: 'ok', recommended: true, noChange: false, fitPath: [0, 0.01], cvPath: [0, 0.01], picked: 1 };
    const report = { current: { hit10: 0.1, hit20: 0.2, gain: 0.4, events: 9, accounts: 2 }, proposed: { hit10: 0.1, hit20: 0.2, gain: 0.5 }, methods: [m], steps: [], verdict: 'v', recommended: true };
    const poll = polled();
    const { d } = await open(cfg, { ...poll, '/RecoPlus/Status': { ...status, calibration: { running: false, at: '2026-12-20T10:00:00Z', report } } });
    await wait(50);
    d.querySelector('#rpCalReport details').open = true;
    await poll.next();
    assert.equal(d.querySelector('#rpCalReport details').open, true);

    const none = await open(cfg, { '/RecoPlus/Status': { ...status, canRollback: true } });
    await wait(50);
    assert.equal($(none.d, 'rpCalReportBox').style.display, 'none');
    assert.equal($(none.d, 'rpCalRollback').disabled, false);
    assert.equal($(none.d, 'rpCalRollback').closest('#rpCalReportBox'), null, 'shown without a report');
});

await test('calibration: « Stop » is available only while one runs', async () => {
    for (const running of [false, true]) {
        const { d } = await open(cfg, { '/RecoPlus/Status': { ...status, calibration: { running, progress: 10 } } });
        await wait(50);
        assert.equal($(d, 'rpCalCancel').disabled, !running);
    }
});

await test('settings test: a stop that fails is said while the test runs', async () => {
    const Experiment = { Running: true, Id: 'x', Setting: 'DiversityPercent', Values: [50, 200], Sections: ['Tendances'], HoldoutPercent: 10, ByPeriod: false, PeriodDays: 7, Since: 1800000000, Until: 0, Before: [] };
    const { d } = await open({ ...cfg, TrackActivity: true, Experiment }, { '/RecoPlus/Experiment/Results': { results: null, weeksNeeded: {} }, '/RecoPlus/Experiment/Stop': () => Promise.reject(new Error('500')) });
    await wait(50);
    $(d, 'rpExpStop').click();
    await wait(50);
    assert.notEqual($(d, 'rpExpSay').textContent, '');
    assert.equal($(d, 'rpExpSay').closest('.rp-hidden'), null);
});

await test('save, recompute, preview: a computation that fails ends the wait with its error', async () => {
    const poll = polled(), engine = { UsersWithRecs: 1, LastFullRun: '2026-01-01T00:00:00Z', Running: false, LastError: null };
    const { d } = await open(cfg, { ...poll, '/RecoPlus/Status': () => ({ ...status, engine: { ...engine } }), '/RecoPlus/Recompute': {} });
    await wait(50);
    $(d, 'rpSavedRecompute').click();
    await wait(50);
    assert.equal($(d, 'rpPreviewWait').textContent, FR['Computing… the preview will show as soon as it is done.']);
    engine.LastError = 'boom';
    await poll.next();
    assert.match($(d, 'rpPreviewWait').textContent, /boom$/);
    assert.equal($(d, 'rpPreviewWait').getAttribute('role'), 'status', 'announced by a screen reader');
});

await test('preview: when an account cannot be shown, the rows of the one before do not stay under its name', async () => {
    let n = 0;
    const { d } = await open(cfg, { '/RecoPlus/Preview': () => (n++ ? Promise.reject(new Error('500')) : { cards: [{ Title: 'Rangée du premier', Cards: [] }] }) });
    await wait(50);
    $(d, 'rpPreviewBtn').click();
    await wait(30);
    assert.match($(d, 'rpPreviewCards').textContent, /Rangée du premier/);
    $(d, 'rpPreviewUser').selectedIndex = 1;
    $(d, 'rpPreviewBtn').click();
    await wait(30);
    assert.doesNotMatch($(d, 'rpPreviewCards').textContent, /Rangée du premier/);
    assert.equal($(d, 'rpPreviewWait').textContent, FR['call failed']);
});

await test('greying: a setting still used elsewhere stays free, one without effect says why', async () => {
    const lib = { ...cfg, UseTmdbLibrarySignal: true, ExtendedEnabled: false, Engine: { ...cfg.Engine, WTmdbAgreement: 0.5 }, HomeSections: PRESETS.map((x) => ({ ...x, Saga: false })) };
    const { d } = await open(lib);
    await wait(50);
    assert.equal(whyOf(d, 'rp_c_ExtendedPages'), '', 'also read to rank the library');
    assert.equal(whyOf(d, 'rp_e_SagaMax'), '', 'also read by the suggestions and the similar titles');
    assert.equal(whyOf(d, 'rp_c_TmdbLibraryAnchors'), '');
    tick(d, 'rp_c_UseTmdbLibrarySignal', false);
    assert.notEqual(whyOf(d, 'rp_c_TmdbLibraryAnchors'), '');
    assert.notEqual(whyOf(d, 'rp_c_ExtendedPages'), '');

    const own = { ...BASE, Id: 'Perso1' }, engine = { ...cfg.Engine, SectionDiversity: true, Diversity: 'Calibrated', Mmr: 0, CalibrationStrength: 0.5 };
    const cal = await open({ ...cfg, Engine: engine, HomeSections: [...PRESETS, own] });
    await wait(50);
    assert.equal($(cal.d, 'rp_s_Perso1_DiversityPercent').disabled, false, 'calibrated diversity does not need the other one');
    const zero = await open({ ...cfg, Engine: { ...engine, CalibrationStrength: 0 }, HomeSections: [...PRESETS, own] });
    await wait(50);
    assert.equal($(zero.d, 'rp_s_Perso1_DiversityPercent').disabled, true);

    const off = await open({ ...cfg, Enabled: false });
    await wait(50);
    assert.equal($(off.d, 'rp_c_Language').disabled, false, 'the pages keep their language');
    assert.equal($(off.d, 'rp_c_RowSize').disabled, true);
});

await test('greying: a factor greyed for a reason stays so when the settings are read again', async () => {
    const { d, w } = await open({ ...cfg, SeerrEnabled: false, Engine: { ...cfg.Engine, RequestWeight: 0.6 } });
    await wait(50);
    assert.equal($(d, 'rp_e_RequestWeight').disabled, true);
    $(d, 'RecoPlusConfigPage').dispatchEvent(new w.Event('pageshow'));
    await wait(50);
    assert.equal($(d, 'rp_e_RequestWeight').disabled, true);
});

await test('sections: a card no longer anchored gives its rank to the next ones', async () => {
    const { d } = await open(cfg);
    await wait(50);
    const rank = (id) => chipTexts(d, id).at(-1), first = rank('ParceQue1'), second = rank('ParceQue2');
    assert.notEqual(first, second);
    tick(d, 'rp_s_ParceQue1_Anchored', false);
    assert.equal(rank('ParceQue2'), first);
    assert.equal(rank('ParceQue3'), second);
});

await test('sections: after a duplicate or a deletion the keyboard goes on from a card', async () => {
    const { d, w } = await open(cfg);
    w.confirm = () => true;
    await wait(50);
    d.querySelector('.rp-tab[data-tab="accueil"]').click();   // a hidden button takes no focus
    const press = (id, label) => { const b = [...card(d, id).querySelectorAll('button')].find((x) => x.textContent === FR[label]); b.focus(); b.click(); return d.activeElement.closest('.rp-section'); };
    const copy = press('Tendances', 'Duplicate');
    assert.equal(copy, card(d, 'Tendances').nextElementSibling);
    const after = copy.nextElementSibling.getAttribute('data-id');
    assert.equal(press(copy.getAttribute('data-id'), 'Delete').getAttribute('data-id'), after);
});

await test('sections: the settings announced at the next level are those it will show', async () => {
    const { d } = await open(cfg);
    await wait(50);
    setv(d, $(d, 'rpLevel'), '2', 'change');
    const said = () => +/\((\d+)\)/.exec(card(d, 'Tendances').querySelector('.rp-levelhint').textContent)[1];
    const expert = [...card(d, 'Tendances').querySelectorAll('.rp-field[data-level="3"]')], hidden = expert.filter((x) => x.classList.contains('rp-is-exp')).length;
    assert.ok(hidden > 0, 'an experimental one among them, otherwise this proves nothing');
    assert.equal(said(), expert.length - hidden);
    tick(d, 'rpExp', true);
    assert.equal(said(), expert.length);
});

await test('several sections: a token held by some of them, typed, goes to all', async () => {
    const { d, saved } = await open({ ...cfg, HomeSections: PRESETS.map((x) => (x.Id === 'Tendances' ? { ...x, ExcludeGenres: ['Horreur'] } : x)) });
    await wait(50);
    $(d, 'rpBulk').click();
    ['Tendances', 'Populaires'].forEach((id) => $(d, `rp_s_${id}_pick`).click());
    const apply = () => [...d.querySelectorAll('#rpBulkHost button')].find((b) => b.textContent === FR['Apply to the chosen sections']);
    assert.equal(apply().disabled, true);
    typeToken(d, 'rp_s_bulk_ExcludeGenres', 'Horreur');
    assert.equal(chipsOf(d, 'rp_s_bulk_ExcludeGenres').length, 1);
    assert.equal(d.querySelector('#rp_s_bulk_ExcludeGenres_chips .rp-chip-partial'), null);
    assert.equal(apply().disabled, false);
    apply().click();
    await submit(d);
    ['Tendances', 'Populaires'].forEach((id) => assert.deepEqual(saved[0].HomeSections.find((x) => x.Id === id).ExcludeGenres, ['Horreur'], id));
});

await test('country: an unknown code is said even when the settings arrive after the list of countries', async () => {
    const late = { __hook: (w) => { const f = w.ApiClient.getPluginConfiguration; w.ApiClient.getPluginConfiguration = () => new Promise((r) => setTimeout(() => f().then(r), 50)); } };
    const { d } = await open({ ...cfg, Region: 'UK' }, { '/RecoPlus/Status': { ...status, countries: ['FR', 'GB'] }, ...late });
    await wait(150);
    assert.match(d.querySelector('.rp-badcode').textContent, /UK/);
});

finish();
