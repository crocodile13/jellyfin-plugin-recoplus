// Token fields of the settings page (several free or suggested values), one component for every list filter:
// node tests/client/configpage-tokens.test.mjs (jsdom required).
import assert from 'node:assert/strict';
import { test, wait, finish } from './harness.mjs';
import { EN, cfg, sec, open, reveal, chipsOf, removeChip, typeToken, submit, FACETS, cardIds } from './configpage.harness.mjs';

await test('tokens: typing character by character then Enter, suggestions, removal by click and Backspace, unknown value kept', async () => {
    const { d, w, saved } = await open(cfg, FACETS);
    await wait(50);
    reveal(d, 'PourToi');
    const id = 'rp_s_PourToi_Genres';
    const opts = () => [...d.querySelectorAll('#' + id + '_dl option')].map((x) => x.value);
    assert.deepEqual(opts(), ['Animation', 'Drame'], 'propositions : les genres de la bibliothèque');
    // nothing is added while typing, even when the text equals a suggestion
    typeToken(d, id, 'Dram', null);
    assert.deepEqual(chipsOf(d, id), []);
    d.getElementById(id).value = '';
    typeToken(d, id, 'drame');
    assert.deepEqual(chipsOf(d, id), ['Drame'], 'Entrée ajoute, sous le nom de la proposition');
    assert.equal(d.getElementById(id).value, '', 'champ vidé');
    assert.deepEqual(opts(), ['Animation'], 'une valeur choisie n\'est plus proposée');
    typeToken(d, id, 'DRAME');
    assert.deepEqual(chipsOf(d, id), ['Drame'], 'doublon ignoré (casse comprise)');
    typeToken(d, id, 'Policier nordique');
    assert.deepEqual(chipsOf(d, id), ['Drame', 'Policier nordique'], 'valeur inconnue gardée telle quelle, ordre de saisie');
    // Backspace in the empty field: the last token goes
    d.getElementById(id).dispatchEvent(new w.KeyboardEvent('keydown', { key: 'Backspace', bubbles: true, cancelable: true }));
    assert.deepEqual(chipsOf(d, id), ['Drame']);
    // ×: removed, the focus comes back to the field; a named button
    const x = d.querySelector('#' + id + '_chips .rp-chip-x');
    assert.equal(x.getAttribute('aria-label'), 'Retirer Drame');
    removeChip(d, id, 'Drame');
    assert.deepEqual(chipsOf(d, id), []);
    assert.equal(d.activeElement, d.getElementById(id));
    // suggestion chosen in the browser's list: added at once
    const inp = d.getElementById(id);
    inp.value = 'Animation';
    inp.dispatchEvent(new w.InputEvent('input', { bubbles: true, inputType: 'insertReplacementText' }));
    assert.deepEqual(chipsOf(d, id), ['Animation']);
    // text left when leaving the field: added (nothing lost on save)
    typeToken(d, 'rp_s_PourToi_ExcludeTags', 'witch', null);
    d.getElementById('rp_s_PourToi_ExcludeTags').dispatchEvent(new w.Event('change', { bubbles: true }));
    assert.deepEqual(chipsOf(d, 'rp_s_PourToi_ExcludeTags'), ['witch']);
    // library: chosen by its name, stored by its identifier
    typeToken(d, 'rp_s_PourToi_Libraries', 'anime');
    assert.deepEqual(chipsOf(d, 'rp_s_PourToi_Libraries'), ['Anime']);
    // excluded everywhere: genres and tags, two separate fields
    typeToken(d, 'rp_l_ExcludedTags', 'zombie');
    assert.deepEqual(chipsOf(d, 'rp_l_ExcludedTags'), ['zombie']);
    assert.deepEqual(chipsOf(d, 'rp_l_ExcludedGenres'), ['Documentaire', 'Western']);
    assert.equal(saved.length, 0, 'Entrée n\'envoie jamais le formulaire');
    await submit(d);
    assert.equal(saved.length, 1);
    const pt = saved[0].HomeSections.find((s) => s.Id === 'PourToi');
    assert.deepEqual([pt.Genres, pt.ExcludeTags, pt.Libraries], [['Animation'], ['witch'], ['lib2']]);
    assert.deepEqual([saved[0].Lists.ExcludedGenres, saved[0].Lists.ExcludedTags], [['documentaire', 'Western'], ['zombie']]);
    // read back: the same tokens
    const again = await open(saved[0], FACETS);
    await wait(50);
    assert.deepEqual(chipsOf(again.d, id), ['Animation']);
    assert.deepEqual(chipsOf(again.d, 'rp_s_PourToi_Libraries'), ['Anime']);
    assert.deepEqual(chipsOf(again.d, 'rp_l_ExcludedTags'), ['zombie']);
});

await test('tokens: each list filter has « Include » and « Exclude », named with their filter, in each card', async () => {
    const { d } = await open(cfg, FACETS);
    await wait(50);
    const pairs = [['Genres', 'ExcludeGenres', 'Genres'], ['Tags', 'ExcludeTags', 'Étiquettes et mots-clés'], ['Libraries', 'ExcludeLibraries', 'Bibliothèques'],
        ['People', 'ExcludePeople', 'Personnes'], ['Studios', 'ExcludeStudios', 'Studios ou chaînes'], ['Countries', 'ExcludeCountries', 'Pays de production'],
        ['Languages', 'ExcludeLanguages', 'Langue originale']];
    for (const card of cardIds(d)) {
        for (const [inc, exc, name] of pairs) {
            const a = sec(d, card, inc), b = sec(d, card, exc);
            assert.ok(a && b, card + ' ' + inc);
            assert.equal(a.closest('.rp-filterpair'), b.closest('.rp-filterpair'), 'les deux champs ensemble');
            const names = (e) => e.getAttribute('aria-labelledby').split(' ').map((x) => d.getElementById(x).textContent).join(' ');
            assert.equal(names(a), name + ' Inclure (au moins un)');
            assert.equal(names(b), name + ' Exclure');
            assert.ok(d.querySelector('label[for="' + a.id + '"]'), 'libellé visible');
        }
    }
    // genres and tags: two distinct filters, never a single field
    assert.notEqual(sec(d, 'PourToi', 'Genres').closest('.rp-filterpair'), sec(d, 'PourToi', 'Tags').closest('.rp-filterpair'));
    assert.deepEqual([...d.querySelectorAll('#rp_s_PourToi_Languages_dl option')].map((x) => x.value).length, 2, 'langues proposées');
});

await test('tokens: English page (labels, removal button)', async () => {
    const { d } = await open({ ...cfg, Language: 'English' }, { ...FACETS, '/RecoPlus/I18n': { lang: 'en', dict: {} } });
    await wait(50);
    assert.equal(d.querySelector('label[for="rp_s_PourToi_Genres"]').textContent, EN['Inclure (au moins un)']);
    assert.equal(d.querySelector('label[for="rp_s_PourToi_ExcludeGenres"]').textContent, EN['Exclure']);
    assert.equal(d.querySelector('label[for="rp_l_ExcludedTags"]').textContent, EN['Étiquettes et mots-clés exclus partout']);
    const x = d.querySelector('#rp_l_ExcludedGenres_chips .rp-chip-x');
    assert.equal(x.getAttribute('aria-label'), EN['Retirer {0}'].replace('{0}', 'Documentaire'));
});

finish();
