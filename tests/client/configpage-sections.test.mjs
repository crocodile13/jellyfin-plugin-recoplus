// Section cards of the settings page: node tests/client/configpage-sections.test.mjs (jsdom required).
import assert from 'node:assert/strict';
import { test, wait, finish } from './harness.mjs';
import { open, PRESETS, cfg, sec, setv, chipTexts, submit, cardIds } from './configpage.harness.mjs';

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

// a change within one card rebuilds that card alone: rebuilding them all (1.7.1) lagged and, as Jellyfin upgraded the
// components of the cards above, scrolled the page once the lag was over ("Source of titles", 2026-12-09)
await test('section cards: a change rebuilds only its card, the rest updated in place', async () => {
    const { d } = await open({ ...cfg, Language: 'English' }, { '/RecoPlus/I18n': { lang: 'en', dict: {} } });
    await wait(30);
    const nodes = () => new Map([...d.querySelectorAll('#rpSections .rp-section')].map((c) => [c.getAttribute('data-id'), c]));
    const before = nodes();
    // a setting that changes the settings shown (source): its card only
    setv(d, sec(d, 'Tendances', 'Source'), 'Ranking');
    const after = nodes();
    assert.notEqual(after.get('Tendances'), before.get('Tendances'), 'the changed card is rebuilt');
    const rebuilt = [...before.keys()].filter((id) => id !== 'Tendances' && after.get(id) !== before.get(id));
    assert.deepEqual(rebuilt, [], 'the other cards are the same nodes');
    // a setting that only greys others (content, anchoring) or the switch: the card stays the same node, updated in place
    // (what is rebuilt is derived from what the card shows, never from a hand list)
    const pt = nodes().get('PourToi');
    setv(d, sec(d, 'PourToi', 'Content'), 'Local');
    const an = sec(d, 'PourToi', 'Anchored'); an.checked = true; an.dispatchEvent(new d.defaultView.Event('change', { bubbles: true }));
    const sw = d.getElementById('rp_s_PourToi_Enabled'); sw.checked = false; sw.dispatchEvent(new d.defaultView.Event('change', { bubbles: true }));
    assert.equal(nodes().get('PourToi'), pt, 'content, anchoring and the switch rebuild nothing');
    assert.ok(pt.classList.contains('rp-cs-off'), 'switched off in place');
    assert.ok(sec(d, 'PourToi', 'OrderBy').disabled, 'anchoring greys the order in place');
    // a shape that shows other settings (split: the titles of the two halves): rebuilt
    assert.equal(sec(d, 'PourToi', 'TitleMovies'), null);
    setv(d, sec(d, 'PourToi', 'Kind'), 'Split');
    assert.notEqual(nodes().get('PourToi'), pt, 'a split card shows its halves\' titles: rebuilt');
    assert.ok(sec(d, 'PourToi', 'TitleMovies'));
    // turning an anchored section off: the next ones' rank follows in their summary, their cards untouched
    assert.ok(chipTexts(d, 'ParceQue2').includes('anchored: liked title #2'));
    const pq2 = nodes().get('ParceQue2');
    const on = d.getElementById('rp_s_ParceQue1_Enabled'); on.checked = false; on.dispatchEvent(new d.defaultView.Event('change', { bubbles: true }));
    assert.ok(chipTexts(d, 'ParceQue2').includes('anchored: liked title #1'), chipTexts(d, 'ParceQue2').join(' | '));
    assert.equal(nodes().get('ParceQue2'), pq2);
    // a move: the card passes its neighbor, nothing rebuilt; possible moves and anchored ranks follow
    const ids = cardIds(d), kept = nodes();
    d.querySelector('#rpSections .rp-section[data-id="ParceQue2"] button[data-move="-1"]').click();
    const moved = cardIds(d), at = ids.indexOf('ParceQue2');
    assert.deepEqual(moved.slice(at - 1, at + 1), ['ParceQue2', ids[at - 1]]);
    assert.deepEqual([...nodes()].filter(([id, n]) => kept.get(id) !== n).map(([id]) => id), [], 'no card rebuilt by a move');
    assert.ok(d.querySelector('#rpSections .rp-section[data-id="' + moved[0] + '"] button[data-move="-1"]').disabled, 'first card cannot move up');
    assert.ok(!d.querySelector('#rpSections .rp-section[data-id="' + moved[1] + '"] button[data-move="-1"]').disabled);
    const card = d.querySelector('#rpSections .rp-section[data-id="ParceQue2"]');
    assert.equal(card.querySelector('button[data-move="-1"]').getAttribute('aria-label'), 'Move up: ' + card.querySelector('.rp-section-name').textContent);
});

await test('saga rule per section: in its card with the already seen, saved for that section only; the grouping size greyed when no section applies it', async () => {
    const { d, saved } = await open(cfg);
    await wait(50);
    const cb = sec(d, 'Sorties', 'Saga');
    assert.ok(cb.checked, 'on by default, as before 1.8.0');
    assert.equal(cb.closest('.rp-field').getAttribute('data-level'), '3', 'expert, as the common setting was');
    const sub = cb.closest('.rp-subgroup');
    assert.equal(d.getElementById(sub.getAttribute('aria-labelledby')).textContent, 'Déjà vu et sagas');
    assert.equal(d.getElementById('rp_e_Saga'), null, 'no longer a common setting (Engine tab)');
    // off in « New releases » only: saved there, the other sections keep it
    cb.checked = false;
    cb.dispatchEvent(new d.defaultView.Event('change', { bubbles: true }));
    await submit(d);
    const got = Object.fromEntries(saved.at(-1).HomeSections.map((x) => [x.Id, x.Saga]));
    assert.equal(got.Sorties, false);
    assert.ok(Object.entries(got).filter(([id]) => id !== 'Sorties').every(([, v]) => v !== false), JSON.stringify(got));
    // the thematic grouping size has an effect while an active section applies the rule
    const max = () => { const f = d.getElementById('rp_e_SagaMax').closest('.rp-field'); return f.classList.contains('rp-off') ? f.querySelector('.rp-why').textContent : ''; };
    assert.equal(max(), '');
    const off = await open({ ...cfg, HomeSections: PRESETS.map((x) => ({ ...x, Saga: x.Enabled === false })) });
    await wait(50);
    const maxOff = () => { const f = off.d.getElementById('rp_e_SagaMax').closest('.rp-field'); return f.classList.contains('rp-off') ? f.querySelector('.rp-why').textContent : ''; };
    assert.match(maxOff(), /aucune section n'applique la règle de saga/, 'only sections switched off apply it: no effect');
    const one = sec(off.d, 'PourToi', 'Saga');
    one.checked = true;
    one.dispatchEvent(new off.d.defaultView.Event('change', { bubbles: true }));
    await wait(10);
    assert.equal(maxOff(), '', 'a section applies it again: refreshed at once');
});

await test('watched long ago per section: only in the cards of a list of the moment, years greyed until it is on, saved for that section only', async () => {
    const { d, saved } = await open(cfg);
    await wait(50);
    assert.equal(d.getElementById('rp_c_ListsLongAgoWatched'), null, 'no longer a common setting');
    assert.equal(sec(d, 'PourToi', 'LongAgoWatched'), null, 'no list of the moment: no meaning, not shown');
    const on = sec(d, 'Sorties', 'LongAgoWatched');
    assert.ok(!on.checked, 'off by default, as before 1.8.0');
    assert.equal(on.closest('.rp-subgroup'), sec(d, 'Sorties', 'Saga').closest('.rp-subgroup'), 'with the saga rule, in the already seen');
    assert.match(why(d, 'Sorties', 'LongAgoYears'), /seulement si un titre vu peut revenir/);
    on.checked = true;
    on.dispatchEvent(new d.defaultView.Event('change', { bubbles: true }));
    await wait(10);
    assert.equal(why(d, 'Sorties', 'LongAgoYears'), '', 'refreshed at once');
    setv(d, sec(d, 'Sorties', 'LongAgoYears'), '6', 'input');
    await submit(d);
    const got = Object.fromEntries(saved.at(-1).HomeSections.map((x) => [x.Id, [x.LongAgoWatched, x.LongAgoYears]]));
    assert.deepEqual(got.Sorties, [true, 6]);
    assert.deepEqual(got.Tendances, [false, 3], 'another list keeps its own');
});

await test('marked titles per section: in every card with the already seen, basic level, saved for that section only', async () => {
    const { d, saved } = await open(cfg);
    await wait(50);
    assert.equal(d.getElementById('rp_c_ProposeMarked'), null, 'no longer a common setting');
    for (const id of ['PourToi', 'Sorties', 'ParceQue1']) {
        const cb = sec(d, id, 'ProposeMarked');
        assert.ok(cb && !cb.checked, id + ': off by default, as before 1.8.0');
        assert.ok(!cb.closest('.rp-field').hasAttribute('data-level'), id + ': basic level');
        assert.equal(cb.closest('.rp-subgroup'), sec(d, id, 'Saga').closest('.rp-subgroup'), id + ': with the already seen');
    }
    const cb = sec(d, 'Suite', 'ProposeMarked');
    cb.checked = true;
    cb.dispatchEvent(new d.defaultView.Event('change', { bubbles: true }));
    await submit(d);
    const on = saved.at(-1).HomeSections.filter((x) => x.ProposeMarked).map((x) => x.Id);
    assert.deepEqual(on, ['Suite']);
});

await test('another version of a watched title: experimental, in the already seen, its exception greyed at 0 %, saved for one section', async () => {
    const { d, saved } = await open(cfg);
    await wait(50);
    const share = sec(d, 'PourToi', 'OtherVersionPercent'), unless = sec(d, 'PourToi', 'OtherVersionUnlessBetter');
    assert.equal(share.value, '0', '0 % by default: as before');
    assert.ok(unless.checked, 'the exception on by default');
    assert.equal(share.closest('.rp-subgroup'), sec(d, 'PourToi', 'Saga').closest('.rp-subgroup'), 'with the already seen');
    assert.ok(share.closest('.rp-field').querySelector('.rp-exp') && unless.closest('.rp-field').querySelector('.rp-exp'), 'experimental');
    assert.match(why(d, 'PourToi', 'OtherVersionUnlessBetter'), /aucune autre version reculée/);
    setv(d, share, '60', 'input');
    await wait(10);
    assert.equal(why(d, 'PourToi', 'OtherVersionUnlessBetter'), '', 'refreshed at once');
    await submit(d);
    const got = Object.fromEntries(saved.at(-1).HomeSections.map((x) => [x.Id, x.OtherVersionPercent]));
    assert.equal(got.PourToi, 60);
    assert.ok(Object.entries(got).every(([id, v]) => id === 'PourToi' || v === 0), JSON.stringify(got));
});

finish();
