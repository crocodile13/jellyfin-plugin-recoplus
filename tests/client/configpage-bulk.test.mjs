// Editing several sections together on the settings page: node tests/client/configpage-bulk.test.mjs (jsdom required).
import assert from 'node:assert/strict';
import { test, wait, finish } from './harness.mjs';
import { open, PRESETS, cfg, setv, removeChip, typeToken, submit } from './configpage.harness.mjs';

await test('edit several sections: select all or one by one, each setting says unchanged or changed, only changes applied, tokens added and removed, leaving with pending changes asks', async () => {
    const secs = PRESETS.map((x) => (x.Id === 'Tendances' ? { ...x, ExcludeGenres: ['Horreur'] } : x));
    const { d, w, saved } = await open({ ...cfg, HomeSections: secs });
    await wait(50);
    const pick = (id) => d.getElementById(`rp_s_${id}_pick`);
    const all = () => d.getElementById('rpBulkAll');
    const state = (k) => d.querySelector(`#rpBulkHost [data-key="${k}"] .rp-bulkstate`);
    const applyBtn = () => [...d.querySelectorAll('#rpBulkHost button')].find((b) => b.textContent === 'Appliquer aux sections choisies');
    assert.equal(pick('PourToi'), null, 'no choice box outside the mode');
    assert.equal(all(), null);
    d.getElementById('rpBulk').click();
    assert.equal(d.getElementById('rpBulk').hasAttribute('aria-pressed'), false, 'an action button whose label says the action, not a toggle');
    assert.equal(d.getElementById('rpBulk').textContent, 'Terminer la modification groupée');
    assert.ok(!d.getElementById('rpBulk').classList.contains('button-submit'), 'leaving the mode is not the main action: no accent colour');
    // one "select all" box instead of shortcuts
    assert.equal(d.querySelectorAll('#rpBulkPick button').length, 0, 'no shortcut buttons');
    assert.equal(all().checked, false);
    assert.equal(all().indeterminate, false);
    assert.match(d.querySelector('#rpBulkPick [role="status"]').textContent, new RegExp(`^0 sections choisies sur ${secs.length}$`));
    // in choice mode, a card is only a line to tick: its title (name of the box) and its summary, without its tools
    const pickLabel = pick('PourToi').closest('label');
    assert.equal(pickLabel.querySelector('.rp-section-name').textContent, d.querySelector('#rpSections [data-id="PourToi"] .rp-section-name').textContent);
    assert.ok(d.querySelector('#rpSections [data-id="PourToi"] .rp-section-chips .rp-badge'));
    assert.equal(d.querySelectorAll('#rpSections .rp-move, #rpSections .rp-toggle, #rpSections button.raised, #rpSections [id$="_Enabled"]').length, 0);
    // a single one ticked: the editor waits, said as plain help text (not framed like a card)
    pick('PourToi').click();
    assert.equal(all().indeterminate, true, 'some chosen: mixed');
    assert.equal(d.querySelector('#rpBulkHost .rp-section'), null);
    assert.match(d.querySelector('#rpBulkHost p.fieldDescription').textContent, /au moins deux/);
    // select all, then none
    all().click();
    assert.equal(all().checked, true);
    assert.equal(d.querySelectorAll('#rpSections input[id$="_pick"]:checked').length, secs.length);
    all().click();
    assert.equal(d.querySelectorAll('#rpSections input[id$="_pick"]:checked').length, 0);
    const lists = ['Tendances', 'Populaires', 'Meilleurs', 'Sorties', 'AVenir'];
    lists.forEach((id) => pick(id).click());
    assert.match(d.getElementById('rp_bulk_title').textContent, /^Modifier 5 sections/);
    assert.equal(d.getElementById('rp_s_bulk_Title'), null, 'the title stays specific to each section');
    // nothing changed yet: every setting says so, nothing to apply or cancel
    const states = [...d.querySelectorAll('#rpBulkHost .rp-bulkstate')];
    assert.ok(states.length > 10);
    assert.ok(states.every((x) => x.textContent === 'inchangé'));
    assert.equal(applyBtn().disabled, true);
    // different values: said, without choosing one; chosen then put back: unchanged again
    assert.equal(d.getElementById('rp_s_bulk_MinTmdbRating').placeholder, 'valeurs différentes');
    const content = d.getElementById('rp_s_bulk_Content');
    assert.equal(content.value, '');
    setv(d, content, 'Mix', 'change');
    assert.equal(state('Content').textContent, 'modifié');
    assert.equal(applyBtn().disabled, false);
    setv(d, content, '', 'change');
    assert.equal(state('Content').textContent, 'inchangé', '"different values" chosen again: unchanged');
    assert.equal(applyBtn().disabled, true);
    // token present in one only: dotted; add and remove
    const chip = [...d.querySelectorAll('#rp_s_bulk_ExcludeGenres_chips .rp-chip')].find((x) => x.textContent.startsWith('Horreur'));
    assert.ok(chip.classList.contains('rp-chip-partial'));
    assert.match(chip.querySelector('span').title, /1 sections sur 5/);
    removeChip(d, 'rp_s_bulk_ExcludeGenres', 'Horreur');
    assert.equal(state('ExcludeGenres').textContent, 'modifié', 'a token removed alone (a click, no typing) is a change');
    typeToken(d, 'rp_s_bulk_ExcludeGenres', 'Animation');
    setv(d, d.getElementById('rp_s_bulk_Size'), '15', 'input');
    assert.equal(state('Size').textContent, 'modifié');
    assert.ok(state('Size').classList.contains('rp-bulkstate-on'));
    assert.equal(state('MinTmdbRating').textContent, 'inchangé');
    applyBtn().click();
    // applied: said, and the editor shows the new common values, all unchanged again
    assert.match(d.querySelector('#rpBulkHost .rp-bulkdone[role="status"]').textContent, /^Appliqué à 5 sections/);
    assert.equal(d.getElementById('rp_s_bulk_Size').value, '15');
    assert.ok([...d.querySelectorAll('#rpBulkHost .rp-bulkstate')].every((x) => x.textContent === 'inchangé'));
    assert.equal(applyBtn().disabled, true);
    await submit(d);
    const got = Object.fromEntries(saved[0].HomeSections.map((x) => [x.Id, x]));
    lists.forEach((id) => {
        assert.equal(got[id].Size, 15, id);
        assert.ok(got[id].ExcludeGenres.includes('Animation'), id);
        assert.ok(!got[id].ExcludeGenres.includes('Horreur'), id);
    });
    assert.deepEqual([got.Tendances.MinTmdbRating, got.Populaires.MinTmdbRating, got.AVenir.MinTmdbRating], [6, 6.5, 0], 'not touched: each keeps its own');
    assert.deepEqual([got.Tendances.Content, got.AVenir.Content], ['Mix', 'Seerr'], 'chosen then put back: not applied');
    assert.equal(got.PourToi.Size, 0, 'a section not chosen does not change');
    // leaving with a change not applied asks first; refused, the mode stays
    setv(d, d.getElementById('rp_s_bulk_Size'), '20', 'input');
    const asked = [];
    w.confirm = (m) => { asked.push(m); return false; };
    d.getElementById('rpBulk').click();
    assert.equal(asked.length, 1);
    assert.ok(all(), 'refused: still in the mode');
    w.confirm = () => true;
    d.getElementById('rpBulk').click();
    assert.equal(pick('PourToi'), null);
    assert.equal(d.getElementById('rpBulkHost').children.length, 0);
    assert.ok(d.querySelector('#rpSections [data-id="PourToi"] .rp-toggle'), 'the card tools come back');
    await submit(d);
    assert.equal(saved.at(-1).HomeSections.find((x) => x.Id === 'Tendances').Size, 15, 'left without applying: the change is dropped');
});

await test('edit several sections: a token removed alone, by a click, is applied', async () => {
    const secs = PRESETS.map((x) => (x.Id === 'Tendances' || x.Id === 'Populaires' ? { ...x, ExcludeGenres: ['Horreur'] } : x));
    const { d, saved } = await open({ ...cfg, HomeSections: secs });
    await wait(50);
    d.getElementById('rpBulk').click();
    ['Tendances', 'Populaires'].forEach((id) => d.getElementById(`rp_s_${id}_pick`).click());
    removeChip(d, 'rp_s_bulk_ExcludeGenres', 'Horreur');
    [...d.querySelectorAll('#rpBulkHost button')].find((b) => b.textContent === 'Appliquer aux sections choisies').click();
    await submit(d);
    const got = Object.fromEntries(saved[0].HomeSections.map((x) => [x.Id, x]));
    assert.deepEqual([got.Tendances.ExcludeGenres, got.Populaires.ExcludeGenres], [[], []]);
});

finish();
