// Tests of the settings page's State tab in a simulated DOM: node tests/client/configpage-state.test.mjs (jsdom required).
import assert from 'node:assert/strict';
import { test, wait, finish } from './harness.mjs';
import { status, open, PRESETS, cfg, FACETS } from './configpage.harness.mjs';

await test('status: the home rows tile says their number, the whole list on hover', async () => {
    const hss = '12 rangées déclarées (Pour toi · Tendances · Populaires) — à choisir et ordonner dans la configuration de Home Screen Sections';
    const { d } = await open(cfg, { '/RecoPlus/Status': { ...status, hss } });
    await wait(50);
    const tile = [...d.querySelectorAll('.rp-kpi')].find((x) => x.querySelector('span').textContent === 'Rangées d\'accueil');
    assert.equal(tile.querySelector('b').textContent, '12 rangées déclarées');
    assert.equal(tile.querySelector('b').getAttribute('title'), hss);
});

await test('status: effect of the recommendations (rates per row and per place, share of plays, without hindsight)', async () => {
    const c = (p7, s7, p30, f30) => ({ Proposed7: p7, Started7: s7, Proposed30: p30, Finished30: f30, StartRate: p7 ? s7 / p7 : null, FinishRate: p30 ? f30 / p30 : null });
    const Measure = { All: c(40, 6, 10, 2), ByRow: { PourToi: c(30, 5, 10, 2), ParceQue: c(10, 1, 0, 0), Perso8: c(0, 0, 0, 0), Perso9: c(4, 1, 0, 0) }, ByPosition: { '1-5': c(20, 4, 5, 1), '21+': c(20, 2, 5, 1) }, RecentStarts: 8, RecentFromReco: 3, RecentShare: 0.375, Days: 35.5 };
    const st = { ...status, engine: { UsersWithRecs: 1, Measure } };
    const { d } = await open(cfg, { '/RecoPlus/Status': st });
    await wait(50);
    const rows = [...d.querySelectorAll('#rpMeasure tr')].map((tr) => [...tr.children].map((x) => x.textContent));
    assert.deepEqual(rows[0], ['Groupe', 'Commencés sous 7 j', 'Finis sous 30 j']);
    assert.deepEqual(rows[1], ['Toutes rangées', '15,0 % (40)', '20,0 % (10)']);
    assert.deepEqual(rows.slice(2).map((r) => r[0]), ['Pour toi', 'Parce que tu as aimé…', 'section supprimée (Perso9)', 'Places 1-5', 'Places 21+']);
    assert.equal(rows.some((r) => /Perso8/.test(r[0])), false, 'a deleted section without a figure is not listed');
    assert.equal(rows[3][2], '—');                                     // no 30-day hindsight yet
    assert.match(d.getElementById('rpMeasure').textContent, /: 8, dont 3 proposées peu avant \(37,5 %\)\. Recul : 35,5 j/);

    const en = await open({ ...cfg, Language: 'English' }, { '/RecoPlus/I18n': { lang: 'en', dict: {} }, '/RecoPlus/Status': st });
    await wait(50);
    assert.match(en.d.getElementById('rpMeasure').textContent, /All rows.*15\.0 ?% \(40\).*Because you liked…/);

    // a preset section deleted since, and a half of the rest of the ranking: named by the server's default titles
    const gone = { ...Measure, ByRow: { Nouveautes: c(4, 1, 0, 0), Films: c(2, 0, 0, 0) } };
    const del = await open({ ...cfg, HomeSections: PRESETS.filter((x) => x.Id !== 'Nouveautes').map((x) => ({ ...x })) }, { '/RecoPlus/Status': { ...status, engine: { UsersWithRecs: 1, Measure: gone } } });
    await wait(50);
    const names = [...del.d.querySelectorAll('#rpMeasure tr')].map((tr) => tr.children[0].textContent);
    assert.ok(names.includes('Récemment ajoutés pour toi') && names.includes('Films pour toi'), names.join(' | '));

    const empty = await open(cfg, { '/RecoPlus/Status': { ...status, engine: { Measure: { All: c(0, 0, 0, 0), ByRow: {}, ByPosition: {}, RecentStarts: 0, RecentFromReco: 0, RecentShare: null, Days: 2 } } } });
    await wait(50);
    assert.match(empty.d.getElementById('rpMeasure').textContent, /Pas encore assez de recul \(2 j\)/);
    const none = await open(cfg);
    await wait(50);
    assert.equal(none.d.getElementById('rpMeasure').textContent, 'Disponible après le prochain calcul.');
});

await test('getting started: what is missing is said and done in one click (HSS rows, first computation, Seerr)', async () => {
    const posted = [];
    const st = { ...status, engine: { UsersWithRecs: 0 }, hssSetup: { Present: true, Enabled: false, InTable: 0, Declared: 7 }, seerrEnabled: false, seerrOk: false, checks: [] };
    const { d } = await open(cfg, { '/RecoPlus/Status': st, '/RecoPlus/HomeSections/Setup': (o) => { posted.push(o.url); return { added: 7, message: '7 rangées Reco+ ajoutées à Home Screen Sections' }; },
        '/RecoPlus/Recompute': (o) => { posted.push(o.url); return {}; } });
    await wait(80);
    assert.match(d.getElementById('rpHealthHead').textContent, /^2 points à regarder$/);
    // one point: the singular (French: 0 and 1 are singular)
    const one = await open(cfg, { '/RecoPlus/Status': { ...st, hssSetup: { Present: true, Enabled: true, InTable: 7, Declared: 7 } } });
    await wait(80);
    assert.match(one.d.getElementById('rpHealthHead').textContent, /^1 point à regarder$/);
    const steps = [...d.querySelectorAll('#rpSteps li')];
    const hss = steps.find((li) => /Home Screen Sections/.test(li.textContent));
    assert.match(hss.textContent, /rien n'apparaît sur l'accueil/);
    hss.querySelector('button').click();
    await wait(30);
    assert.ok(posted.some((u) => u.includes('HomeSections/Setup')));
    assert.match(hss.textContent, /7 rangées Reco\+ ajoutées/);
    steps.find((li) => /premier calcul/.test(li.textContent)).querySelector('button').click();
    await wait(30);
    assert.ok(posted.some((u) => u.includes('Recompute')));
    assert.ok(steps.some((li) => /Seerr non relié/.test(li.textContent) && li.querySelector('button')), 'Seerr : facultatif, avec un lien');

    const ok = await open(cfg, { '/RecoPlus/Status': { ...status, engine: { UsersWithRecs: 2 }, hssSetup: { Present: true, Enabled: true, InTable: 7, Declared: 7 }, seerrEnabled: true, seerrOk: true, checks: [] } });
    await wait(80);
    assert.equal(ok.d.getElementById('rpHealthHead').textContent, 'Tout fonctionne');
    assert.ok(!ok.d.getElementById('rpHealth').classList.contains('warn'));
});

await test('Seerr not read yet since the server started: said as such, neither connected nor failing', async () => {
    const st = { ...status, engine: { UsersWithRecs: 2 }, hssSetup: { Present: true, Enabled: true, InTable: 7, Declared: 7 }, seerrEnabled: true, checks: [] };
    for (const [seerrOk, head, text] of [[null, 'Tout fonctionne', /Seerr sera lu au prochain calcul/], [false, '1 point à regarder', /Seerr ne répond pas/]]) {
        const { d } = await open(cfg, { '/RecoPlus/Status': { ...st, seerrOk } });
        await wait(80);
        assert.equal(d.getElementById('rpHealthHead').textContent, head);
        assert.match(d.getElementById('rpSteps').textContent, text);
    }
});

await test('a page left open across an update says so on every tab and does not save; quotation marks keep their words', async () => {
    const { d, saved } = await open(cfg, { '/RecoPlus/Status': { ...status, version: '99.0.0.0' } });
    await wait(50);
    assert.match(d.querySelector('#rpAlerts .rp-alert-big').textContent, /autre version de Reco\+.*Rechargez-la/);
    assert.equal(d.querySelector('#rpSaveBar [type="submit"]').disabled, true);
    d.getElementById('rpForm').dispatchEvent(new d.defaultView.Event('submit', { bubbles: true, cancelable: true }));
    await wait(30);
    assert.equal(saved.length, 0);
    assert.doesNotMatch(d.querySelector('.rp-pane[data-pane="accueil"]').textContent, /« | »/);

    const same = await open(cfg);
    await wait(50);
    assert.equal(same.d.querySelector('#rpAlerts .rp-alert-big'), null);
    assert.equal(same.d.querySelector('#rpSaveBar [type="submit"]').disabled, false);
});

await test('missing plugins: a large warning at the top of each tab; separate row without HSS', async () => {
    const dependencies = [{ Key: 'hss', Title: 'Home Screen Sections n\'est pas installé', Message: 'Les sections de l\'onglet Accueil n\'apparaissent pas.' }];
    const st = { ...status, dependencies, alerts: [{ Title: 'Seerr', Message: 'injoignable' }], hssSetup: { Present: false, Declared: 7 } };
    const { d } = await open({ ...cfg, ExtendedEnabled: true, StandaloneRow: false }, { '/RecoPlus/Status': st });
    await wait(80);
    const boxes = [...d.querySelectorAll('#rpAlerts .rp-alert')];
    assert.equal(boxes.length, 2);
    assert.ok(boxes[0].classList.contains('rp-alert-big'), 'le plugin manquant d\'abord, en grand');
    assert.match(boxes[0].textContent, /Home Screen Sections n'est pas installé/);
    assert.ok(!boxes[1].classList.contains('rp-alert-big'), 'les alertes du serveur ensuite, à leur taille');
    assert.ok(!d.getElementById('rpAlerts').closest('.rp-pane'), 'hors des onglets : visible de chacun');
    const hss = [...d.querySelectorAll('#rpSteps li')].find((li) => /Home Screen Sections/.test(li.textContent));
    assert.equal(hss.querySelector('b').textContent, '⚠', 'HSS absent : un point à regarder, plus une simple information');
    // separate row off (new installation): its title is greyed with the reason, and comes back on with it
    const title = d.getElementById('rp_c_ExtendedTitle').closest('.rp-field');
    assert.ok(title.classList.contains('rp-off'));
    assert.match(title.querySelector('.rp-why').textContent, /rangée à part coupée/);
    const sw = d.getElementById('rp_c_StandaloneRow');
    assert.equal(sw.checked, false);
    sw.checked = true;
    sw.dispatchEvent(new d.defaultView.Event('change', { bubbles: true }));
    assert.ok(!title.classList.contains('rp-off'));
});

await test('after Save: recompute and see the preview, shown at the end of the computation', async () => {
    let last = '2026-01-01T00:00:00Z', running = false;
    const previews = [];
    const { d } = await open(cfg, {
        '/RecoPlus/Status': () => ({ ...status, engine: { UsersWithRecs: 1, LastFullRun: last, Running: running } }),
        '/RecoPlus/Recompute': () => { running = true; return {}; },
        '/RecoPlus/Preview': (o) => { previews.push(o.url); return { items: ['Spirited Away'], rows: {}, extended: [] }; },
    });
    await wait(50);
    d.getElementById('rpForm').requestSubmit();
    await wait(50);
    const bar = d.getElementById('rpSaved');
    assert.ok(!bar.classList.contains('rp-hidden'), 'bandeau après enregistrement');
    d.getElementById('rpSavedRecompute').click();
    await wait(30);
    assert.ok(d.querySelector('.rp-pane[data-pane="apercu"]').classList.contains('on'));
    assert.notEqual(d.getElementById('rpPreviewWait').textContent, '', 'calcul en cours annoncé');
    assert.equal(previews.length, 0);
    running = false; last = '2026-01-02T00:00:00Z';
    await wait(5600);   // the next status (every 5 s) sees the end of the computation
    assert.equal(d.getElementById('rpPreviewWait').textContent, '');
    assert.equal(previews.length, 1, 'aperçu affiché une fois le calcul fini');
});

await test('status read every 5 s: the token fields are not redone when nothing changed', async () => {
    // an open idle page took a whole core on a real library (each reread rebuilt the suggestion list of every filter of
    // every section)
    const { d } = await open(cfg, { ...FACETS, '/RecoPlus/Status': { ...status, countries: ['BE', 'FR', 'GB'] } });
    await wait(100);
    let calls = 0;
    d.querySelectorAll('.rp-tokens').forEach((x) => { const f = x.__refresh; x.__refresh = () => { calls++; f(); }; });
    await wait(5300);
    assert.equal(calls, 0, 'aucun champ à jetons refait par la relecture de l\'état');
});

finish();
