// Section cards of the settings page: node tests/client/configpage-sections.test.mjs (jsdom required).
import assert from 'node:assert/strict';
import { test, wait, finish } from './harness.mjs';
import { open, PRESETS, cfg, sec, setv, chipTexts, submit } from './configpage.harness.mjs';

const why = (d, id, key) => { const f = sec(d, id, key).closest('.rp-field'); return f.classList.contains('rp-off') ? f.querySelector('.rp-why').textContent : ''; };

await test('anchored section of several rows: its number of rows, the liked titles numbered across the cards, saved; without anchoring, greyed with its reason', async () => {
    const secs = PRESETS.map((x) => (x.Id === 'ParceQue1' ? { ...x, AnchorRows: 3 } : x));
    const { d, saved } = await open({ ...cfg, HomeSections: secs });
    await wait(50);
    // a basic setting, in the anchoring box of an anchored card
    const rows = sec(d, 'ParceQue1', 'AnchorRows');
    assert.equal(rows.value, '3');
    assert.equal(why(d, 'ParceQue1', 'AnchorRows'), '');
    assert.ok(!rows.closest('.rp-field').hasAttribute('data-level'), 'basic level');
    assert.ok(rows.closest('.rp-subgroup').contains(sec(d, 'ParceQue1', 'Anchored')), 'with the anchoring');
    // the next anchored cards take the liked titles after its three
    assert.ok(chipTexts(d, 'ParceQue1').includes('ancrée : titres aimés n° 1 à 3'), chipTexts(d, 'ParceQue1').join(' | '));
    assert.ok(chipTexts(d, 'ParceQue2').includes('ancrée : titre aimé n° 4'));
    assert.ok(chipTexts(d, 'ParceQue3').includes('ancrée : titre aimé n° 5'));
    const third = d.querySelector('#rpSections .rp-section[data-id="ParceQue3"]');
    setv(d, rows, '2', 'input');
    assert.ok(chipTexts(d, 'ParceQue1').includes('ancrée : titres aimés n° 1 à 2'));
    assert.ok(chipTexts(d, 'ParceQue3').includes('ancrée : titre aimé n° 4'), chipTexts(d, 'ParceQue3').join(' | '));
    assert.equal(d.querySelector('#rpSections .rp-section[data-id="ParceQue3"]'), third, 'the other cards updated in place, not rebuilt');
    // not anchored: greyed, with the reason
    assert.match(why(d, 'Tendances', 'AnchorRows'), /non ancrée/);
    await submit(d);
    const got = Object.fromEntries(saved.at(-1).HomeSections.map((x) => [x.Id, x]));
    assert.equal(got.ParceQue1.AnchorRows, 2);
    assert.equal(got.Tendances.AnchorRows, 1, 'without effect: kept as it was');
});

await test('anchored section of several rows: switched off, it no longer takes liked titles from the cards after it', async () => {
    const secs = PRESETS.map((x) => (x.Id === 'ParceQue1' ? { ...x, AnchorRows: 3, Enabled: false } : x));
    const { d } = await open({ ...cfg, HomeSections: secs });
    await wait(50);
    assert.ok(chipTexts(d, 'ParceQue2').includes('ancrée : titre aimé n° 1'), chipTexts(d, 'ParceQue2').join(' | '));
});

await test('row size: a basic setting of every card (the maintainer looked for it there)', async () => {
    const { d } = await open(cfg);
    await wait(50);
    for (const id of PRESETS.map((x) => x.Id)) { assert.ok(!sec(d, id, 'Size').closest('[data-level]'), id); }
});

await test('add a section: every template adds a card of its kind (the template ids are the server\'s preset ids)', async () => {
    const { d } = await open(cfg);
    await wait(50);
    const from = d.getElementById('rpSectionFrom');
    const templates = [...from.options].map((o) => o.value);
    assert.ok(templates.length >= 9);
    for (const id of templates) {
        const before = d.querySelectorAll('#rpSections .rp-section').length;
        setv(d, from, id);
        d.getElementById('rpSectionAdd').click();
        const cards = d.querySelectorAll('#rpSections .rp-section');
        assert.equal(cards.length, before + 1, `template « ${id || 'blank'} » added no card`);
        if (id) { assert.ok(PRESETS.some((p) => p.Id === id), `template « ${id} » is not a preset`); }
    }
});

finish();
