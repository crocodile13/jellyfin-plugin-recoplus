// The settings page between the server and the administrator (loading, saving, what is typed and not saved yet):
// node tests/client/configpage-form.test.mjs (jsdom required).
import assert from 'node:assert/strict';
import { test, wait, finish } from './harness.mjs';
import { open, cfg, FR, PRESETS, chipsOf, removeChip, sec, setv, status, submit, typeToken } from './configpage.harness.mjs';

const $ = (d, id) => d.getElementById(id);
const save = (d) => d.querySelector('#rpSaveBar [type="submit"]');
const LOST = FR['The settings changed and not saved will be lost.'];
// answers of Jellyfin's configuration routes, call by call: first(n) gives what to do instead of answering at once
const slowly = (instead) => ({ __hook: (w) => {
    const real = w.ApiClient.getPluginConfiguration;
    let n = 0;
    w.ApiClient.getPluginConfiguration = () => instead(n++, real);
} });

await test('the first reading of the settings fails: said, nothing can be saved, and trying again restores the page', async () => {
    const { d, saved } = await open({ ...cfg, SeerrUrl: 'http://seerr:5055' }, slowly((n, real) => (n ? real() : Promise.reject(new Error('503')))));
    await wait(50);
    assert.match($(d, 'rpNotLoaded').textContent, new RegExp('^' + FR['The settings could not be read: nothing can be saved until they are.']));
    assert.equal(save(d).disabled, true);
    d.getElementById('rpForm').dispatchEvent(new d.defaultView.Event('submit', { bubbles: true, cancelable: true }));
    await wait(50);
    assert.equal(saved.length, 0, 'a blank form never replaces the settings');
    $(d, 'rpNotLoaded').querySelector('button').click();
    await wait(50);
    assert.equal($(d, 'rpNotLoaded'), null);
    assert.equal(save(d).disabled, false);
    await submit(d);
    assert.equal(saved[0].SeerrUrl, 'http://seerr:5055');
    assert.equal(saved[0].HomeSections.length, PRESETS.length);
});

await test('a slow server: Save waits for the settings to be shown', async () => {
    let answer;
    const { d, saved } = await open(cfg, slowly((n, real) => (n ? real() : new Promise((r) => { answer = () => real().then(r); }))));
    await wait(30);
    assert.equal(save(d).disabled, true);
    d.getElementById('rpForm').dispatchEvent(new d.defaultView.Event('submit', { bubbles: true, cancelable: true }));
    await wait(30);
    answer();
    await wait(50);
    assert.equal(saved.length, 0);
    assert.equal(save(d).disabled, false);
});

await test('two saves in a row send a secret once and never erase it; one typed during a save stays', async () => {
    const posts = [], answers = [];
    const { d, saved } = await open(cfg, { '/RecoPlus/Secret': (o) => { const b = JSON.parse(o.data); posts.push(b.Name + '=' + b.Value); return new Promise((r) => { answers.push(r); }); } });
    await wait(50);
    $(d, 'rpHookUrl').value = 'https://ntfy.example/topic';
    $(d, 'rpHookToken').value = 'first';
    const form = $(d, 'rpForm'), send = () => form.dispatchEvent(new d.defaultView.Event('submit', { bubbles: true, cancelable: true }));
    send();
    assert.equal(save(d).disabled, true, 'busy');
    send();
    $(d, 'rpHookToken').value = 'second';
    for (let i = 0; i < 2; i++) { await wait(20); answers[i]({}); }
    await wait(50);
    assert.deepEqual(posts, ['WebhookUrl=https://ntfy.example/topic', 'WebhookToken=first']);
    assert.equal(saved.length, 1);
    assert.equal($(d, 'rpHookUrl').value, '', 'sent: emptied');
    assert.equal($(d, 'rpHookToken').value, 'second', 'typed meanwhile: kept for the next save');
    assert.equal(save(d).disabled, false);
});

await test('an action that reads the settings again says what is not saved would be lost, and only then', async () => {
    const measured = { ...cfg, TrackActivity: true, ActivityDays: 90 };
    const answers = { '/RecoPlus/Status': { ...status, canRollback: true }, '/RecoPlus/Experiment/Start': { ok: true, message: 'ok' }, '/RecoPlus/Experiment/Results': { results: null, weeksNeeded: {} } };
    for (const [button, question] of [['rpEngineReset', true], ['rpCalRollback', false], ['rpExpStart', false]]) {
        const { d, w, calls } = await open(measured, answers);
        await wait(80);
        const asked = [], done = () => calls.filter((u) => /Engine\/Reset|Calibration\/Rollback|Experiment\/Start/.test(u)).length;
        w.confirm = (m) => { asked.push(m); return false; };
        $(d, button).click();
        assert.equal(asked.length, question ? 1 : 0, button + ': nothing changed, its own question only');
        assert.ok(!asked.join('').includes(LOST), button);
        await wait(50);   // without a question the action ran and read the settings again
        const before = done();
        setv(d, sec(d, 'PourToi', 'Title'), 'Mon titre', 'input');
        $(d, button).click();
        assert.ok(asked.at(-1).endsWith(LOST), button);
        await wait(30);
        assert.equal(done(), before, button + ': refused, nothing sent');
        assert.equal(sec(d, 'PourToi', 'Title').value, 'Mon titre', button + ': the edit stays');
        await submit(d);
        asked.length = 0;
        $(d, button).click();
        assert.ok(!asked.join('').includes(LOST), button + ': saved, nothing left to lose');
        await wait(50);
    }
});

await test('a calibration setting changed is saved alone', async () => {
    const { d, saved } = await open({ ...cfg, CalibrationFolds: 7 });
    await wait(50);
    const field = d.querySelector('[data-fields="calib"] input[type="text"], [data-fields="calib"] input[type="number"], [data-fields="calib"] select');
    const before = JSON.parse(JSON.stringify(cfg));
    field.dispatchEvent(new d.defaultView.Event('change', { bubbles: true }));
    await wait(50);
    const changed = Object.keys(saved[0]).filter((k) => k !== 'CalibrationFolds' && JSON.stringify(saved[0][k]) !== JSON.stringify(before[k]));
    assert.deepEqual(changed.filter((k) => 'rp_c_' + k !== field.id), []);
});

await test('settings lost: the whole form saved makes them the administrator\'s, a calibration setting alone does not', async () => {
    const { d, saved } = await open({ ...cfg, SettingsLost: true });
    await wait(50);
    const field = d.querySelector('[data-fields="calib"] select, [data-fields="calib"] input[type="number"]');
    field.dispatchEvent(new d.defaultView.Event('change', { bubbles: true }));
    await wait(50);
    assert.equal(saved.at(-1).SettingsLost, true);
    await submit(d);
    assert.deepEqual([saved.length, saved.at(-1).SettingsLost], [2, false]);
});

await test('editing several sections: changes not applied follow the choice of sections, and Save asks to apply them', async () => {
    const secs = PRESETS.map((x) => (x.Id === 'Sorties' ? { ...x, ExcludeGenres: ['Horreur'] } : x));
    const { d, w, saved } = await open({ ...cfg, HomeSections: secs });
    await wait(50);
    $(d, 'rpBulk').click();
    ['Tendances', 'Populaires'].forEach((id) => $(d, `rp_s_${id}_pick`).click());
    setv(d, $(d, 'rp_s_bulk_Size'), '15', 'input');
    typeToken(d, 'rp_s_bulk_ExcludeGenres', 'Animation');
    $(d, 'rp_s_Sorties_pick').click();
    assert.equal($(d, 'rp_s_bulk_Size').value, '15', 'a third section ticked: the change is still there');
    assert.deepEqual(chipsOf(d, 'rp_s_bulk_ExcludeGenres').map((x) => x.replace(/ .*/, '')).sort(), ['Animation', 'Horreur']);
    const asked = [];
    w.confirm = (m) => { asked.push(m); return false; };
    await submit(d);
    assert.deepEqual([asked[0], saved.length], [FR['The changes made to the chosen sections are not applied yet. Apply them and save?'], 0]);
    assert.equal($(d, 'rp_s_bulk_Size').value, '15');
    w.confirm = () => true;
    await submit(d);
    const got = Object.fromEntries(saved[0].HomeSections.map((x) => [x.Id, x]));
    assert.deepEqual(['Tendances', 'Populaires', 'Sorties', 'Meilleurs'].map((id) => got[id].Size), [15, 15, 15, 0]);
    assert.deepEqual([got.Tendances.ExcludeGenres, got.Sorties.ExcludeGenres], [['Animation'], ['Horreur', 'Animation']]);
    // cancelled: dropped for good, even once another section is ticked
    setv(d, $(d, 'rp_s_bulk_Size'), '20', 'input');
    removeChip(d, 'rp_s_bulk_ExcludeGenres', 'Animation');
    [...d.querySelectorAll('#rpBulkHost button')].find((b) => b.textContent === FR.Cancel).click();
    $(d, 'rp_s_Meilleurs_pick').click();
    assert.ok([...d.querySelectorAll('#rpBulkHost .rp-bulkstate')].every((x) => x.textContent === FR.unchanged));
});

await test('request delays: greyed only when neither requests nor watchlists use them', async () => {
    const why = async (engine, more) => {
        const { d } = await open({ ...cfg, SeerrEnabled: true, UseSeerrWatchlist: true, ...more, Engine: { ...cfg.Engine, ...engine } });
        await wait(50);
        return ['RequestHalfLifeDays', 'RequestMaxDays'].map((k) => !!$(d, 'rp_e_' + k).closest('.rp-field').getAttribute('data-why'));
    };
    assert.deepEqual(await why({ RequestWeight: 0.6, WatchlistWeight: 0 }), [false, false]);
    assert.deepEqual(await why({ RequestWeight: 0, WatchlistWeight: 0.4 }), [false, false]);
    assert.deepEqual(await why({ RequestWeight: 0, WatchlistWeight: 0 }), [false, true], 'the half-life still brings a requested title back little by little');
    assert.deepEqual(await why({ RequestWeight: 0.6, WatchlistWeight: 0.4 }, { SeerrEnabled: false }), [true, true]);
});

finish();
