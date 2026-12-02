// Tests de la page de configuration dans un DOM simulé : node tests/client/configpage.test.mjs (jsdom requis).
import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { dirname, join } from 'node:path';
import assert from 'node:assert/strict';
import { JSDOM } from 'jsdom';

const here = dirname(fileURLToPath(import.meta.url));
const root = join(here, '../..');
const HTML = readFileSync(join(root, 'src/Jellyfin.Plugin.RecoPlus/Web/configPage.html'), 'utf8');
// bloc <script> de la page et page sans code, lus par l'analyseur HTML de jsdom (qui n'exécute rien par défaut), jamais par
// une expression régulière sur du HTML
const PAGE_SCRIPT = new JSDOM(HTML).window.document.querySelector('script').textContent;
function pageWithoutCode() {
    const d = new JSDOM(HTML);
    d.window.document.querySelectorAll('script, style').forEach((e) => e.remove());
    return d;
}
const csProps = (file) => new Set([...readFileSync(join(root, file), 'utf8').matchAll(/public\s+[\w<>?.,\s]+?\s+(\w+)\s*\{\s*get;\s*set;/g)].map((m) => m[1]));
const PROPS = {
    c: csProps('src/Jellyfin.Plugin.RecoPlus/Configuration/PluginConfiguration.cs'),
    e: csProps('src/RecoPlus.Engine/Settings.cs'),
    l: csProps('src/RecoPlus.Engine/ListPolicy.cs'),
};
const wait = (ms) => new Promise((r) => setTimeout(r, ms));
let failures = 0;
async function test(name, fn) {
    try { await fn(); console.log('ok   ' + name); } catch (e) { failures++; console.log('ÉCHEC ' + name + '\n     ' + (e.stack || e)); }
}

const users = [{ id: 'aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa', name: 'alice', ready: true }, { id: 'bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb', name: 'bob', ready: false }];
const status = { version: '1.0.3.0', engine: { UsersWithRecs: 1 }, alerts: [], checks: [], disabled: {}, hss: 'ok', secrets: { seerrApiKey: 'non défini', webhookUrl: 'non défini', webhookToken: 'non défini' }, calibration: {}, canRollback: false, users };

async function open(cfg, extra) {
    const dom = new JSDOM(HTML, { runScripts: 'outside-only', pretendToBeVisual: true });
    const w = dom.window;
    const saved = [], calls = [];
    const store = JSON.parse(JSON.stringify(cfg));
    w.Dashboard = { showLoadingMsg() {}, hideLoadingMsg() {}, alert(m) { throw new Error(m); }, processPluginConfigurationUpdateResult() {} };
    w.ApiClient = {
        getUrl: (p) => '/' + p,
        ajax: (o) => {
            const u = o.url.split('?')[0];
            calls.push(o.url);
            return Promise.resolve(extra && extra[u] !== undefined ? (typeof extra[u] === 'function' ? extra[u](o) : extra[u]) : u === '/RecoPlus/Status' ? status : u === '/RecoPlus/Genres' ? ['Animation', 'Documentaire', 'Science-Fiction'] : {});
        },
        getPluginConfiguration: () => Promise.resolve(JSON.parse(JSON.stringify(store))),
        updatePluginConfiguration: (id, c) => { saved.push(JSON.parse(JSON.stringify(c))); return Promise.resolve({}); },
    };
    w.confirm = () => true;
    const script = PAGE_SCRIPT;
    w.eval(script);
    const page = w.document.querySelector('#RecoPlusConfigPage');
    page.dispatchEvent(new w.Event('pageshow'));
    await page.__rpReady;           // langue chargée, page construite
    return { w, d: w.document, saved, calls };
}

function fieldsOf(html) {
    const src = html.match(/var F = \[([\s\S]*?)\n\s*\];/)[1];
    return [...src.matchAll(/^\s*\['(\w+)',\s*'((?:[^'\\]|\\.)*)',\s*'([^']+)',\s*'((?:[^'\\]|\\.)*)',\s*[\d.]+,\s*[\d.]+,\s*[\d.]+,\s*'(\w+)',\s*'([cel])'/gm)]
        .map((m) => ({ key: m[1], label: m[2], type: m[3], tip: m[4], group: m[5], target: m[6] }));
}

const cfg = {
    Enabled: true, SeerrEnabled: true, ExtendedEnabled: true, SourcePourToi: 'Mix', SimilarPersonalization: 0.25, ExcludedUsers: ['bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb'],
    Engine: { HalfLifeDays: 90, Mmr: 0.3, Saga: true, Decay: 'Exponential' },
    Lists: { Window: 20, RandomPercent: 0, MinMovies: 0, MinSeries: 0, ExcludedGenres: ['documentaire', 'Western'], MinCommunityRating: 0, MinYear: 0 },
};

await test('chaque réglage de la page existe côté serveur (aucune faute de nom)', async () => {
    const f = fieldsOf(HTML);
    assert.ok(f.length > 60, 'champs lus : ' + f.length);
    const missing = f.filter((x) => !['note', 'sep', 'blank'].includes(x.type) && !PROPS[x.target].has(x.key)).map((x) => x.target + ':' + x.key);
    assert.deepEqual(missing, []);
    const dup = f.map((x) => x.target + x.key).filter((k, i, a) => a.indexOf(k) !== i);
    assert.deepEqual(dup, []);
});

await test('chaque réglage a une aide au survol', async () => {
    const { d } = await open(cfg);
    await wait(50);
    const f = fieldsOf(HTML).filter((x) => !['users', 'genres', 'sep', 'blank'].includes(x.type));
    const noTip = f.filter((x) => !x.tip).map((x) => x.key);
    assert.deepEqual(noTip, []);
    for (const x of f) {
        const field = d.getElementById(`rp_${x.target}_${x.key}`).closest('.rp-field');
        const t = field.querySelector('.rp-tip');
        assert.ok(t, 'pas de bulle : ' + x.key);
        assert.equal(t.getAttribute('tabindex'), '0', 'bulle inaccessible au clavier/toucher : ' + x.key);
        assert.ok(t.querySelector('.rp-bubble').textContent.length > 10);
    }
});

await test('chaque groupe de champs a sa place dans la page, et les onglets réglables affichent Enregistrer', async () => {
    const { d, w } = await open(cfg);
    const groups = new Set(fieldsOf(HTML).map((x) => x.group));
    for (const g of groups) { assert.ok(d.querySelector(`[data-fields="${g}"]`), 'groupe sans place : ' + g); }
    const bar = d.getElementById('rpSaveBar');
    d.querySelector('[data-tab="listes"]').click();
    assert.equal(bar.style.display, '');
    d.querySelector('[data-tab="apercu"]').click();
    assert.equal(bar.style.display, 'none');
    assert.ok(d.querySelector('[data-pane="listes"]').classList.contains('on') === false);
    void w;
});

// niveau d'affichage d'un réglage : le plus haut des data-level qui l'entourent (1 = essentiel)
const levelOf = (e) => { let l = 1; for (let x = e; x; x = x.parentElement) { l = Math.max(l, +(x.getAttribute && x.getAttribute('data-level') || 1)); } return l; };

await test('niveaux : rien de replié (le sélecteur de niveau suffit), chaque réglage fin à son niveau, à côté de ce qu\'il règle', async () => {
    const { d } = await open(cfg);
    assert.equal(d.querySelectorAll('details').length, 0, 'plus de menus dépliants : ils doublaient le sélecteur de niveau');
    assert.equal(levelOf(d.getElementById('rp_l_RandomPercent')), 2);
    assert.equal(levelOf(d.getElementById('rp_e_Bm25K1')), 3);
    assert.equal(levelOf(d.getElementById('rp_e_GateTop')), 3);
    // réglage fin dans la boîte de ce qu'il règle
    const box = (id) => d.getElementById(id).closest('.rp-box');
    assert.equal(box('rp_l_Window'), box('rp_l_RandomPercent'), 'taille du haut de liste avec sa composition');
    assert.equal(box('rp_e_SagaMax'), box('rp_e_Saga'), 'regroupement thématique avec la règle de saga');
    assert.equal(levelOf(d.getElementById('rp_l_Window')), 3);
    assert.equal(d.getElementById('rp_c_ExtendedGemMinVotes').closest('.rp-src'), d.getElementById('rp_c_ExtendedGems').closest('.rp-src'), 'pépites : réglages sous leur source');
    assert.equal(levelOf(d.getElementById('rp_c_ExtendedGemMinVotes')), 3);
    assert.equal(box('rp_c_TrendingMinVotes'), box('rp_c_TrendingCount'), 'filtres d\'une liste du moment sous elle');
    // chaque boîte a un titre
    for (const b of d.querySelectorAll('#rpForm .rp-box')) { assert.ok(b.querySelector('h3'), 'boîte sans titre : ' + b.innerHTML.slice(0, 80)); }
});

await test('aller-retour : comptes ignorés, genres exclus, nouveaux réglages de liste', async () => {
    const { d, w, saved } = await open(cfg);
    await wait(50);
    const userBoxes = [...d.querySelectorAll('#rp_c_ExcludedUsers input')];
    assert.deepEqual(userBoxes.map((c) => [c.value, c.checked]), [[users[0].id, false], [users[1].id, true]]);
    const genreBoxes = [...d.querySelectorAll('#rp_l_ExcludedGenres input')];
    // « Western » n'est plus dans la bibliothèque mais reste exclu, et reste décochable
    assert.deepEqual(genreBoxes.map((c) => [c.value, c.checked]), [['Animation', false], ['Documentaire', true], ['Science-Fiction', false], ['Western', true]]);

    userBoxes[0].checked = true;
    genreBoxes[3].checked = false;
    // curseur déplacé comme par l'utilisateur (un curseur émet toujours « input »)
    const rnd = d.getElementById('rp_l_RandomPercent'); rnd.value = '10'; rnd.dispatchEvent(new w.Event('input', { bubbles: true }));
    d.getElementById('rp_l_MinSeries').value = '4';
    d.getElementById('rp_l_MinCommunityRating').value = '6.5';
    d.getElementById('rp_e_HalfLifeDays').value = '';
    d.getElementById('rpForm').dispatchEvent(new d.defaultView.Event('submit', { cancelable: true }));
    await wait(50);
    assert.equal(saved.length, 1);
    const s = saved[0];
    assert.deepEqual(s.ExcludedUsers, [users[0].id, users[1].id]);
    assert.deepEqual(s.Lists.ExcludedGenres, ['Documentaire']);
    assert.equal(s.Lists.RandomPercent, 10);
    assert.equal(s.Lists.MinSeries, 4);
    assert.equal(s.Lists.MinCommunityRating, 6.5);
    assert.equal(s.Engine.HalfLifeDays, 0, 'champ vidé → 0 (le serveur borne), jamais NaN');
    assert.equal(s.Engine.Mmr, 0.3, 'facteur inchangé');
});

await test('facteurs : interrupteur + force, enregistrés comme poids (coupé = 0)', async () => {
    const c = JSON.parse(JSON.stringify(cfg));
    Object.assign(c.Engine, { WMaxSim: 2, WCollab: 0, RequestWeight: 1.2, WFresh: 4, FeatActor: 0.7 });
    const { d, saved } = await open(c);
    await wait(50);
    const f = (k) => ({ on: d.getElementById(`rp_e_${k}_on`), r: d.getElementById(`rp_e_${k}`), m: d.getElementById(`rp_e_${k}`).closest('.rp-factor').querySelector('.rp-mult') });
    assert.equal(f('WMaxSim').on.checked, true);
    assert.equal(f('WMaxSim').r.value, '1');
    assert.match(f('WMaxSim').m.textContent, /×1,00 · normal/);
    assert.equal(f('WCollab').on.checked, false);
    assert.equal(f('WCollab').r.disabled, true);
    assert.equal(f('WCollab').m.textContent, 'coupé');
    assert.equal(f('RequestWeight').r.value, '2', '1,2 = ×2 de 0,6');
    assert.match(f('RequestWeight').m.textContent, /renforcé/);
    assert.equal(f('WFresh').r.max, '2', 'nouveauté plafonnée à ×2 (4)');

    f('WMaxSim').on.checked = false; f('WMaxSim').on.dispatchEvent(new d.defaultView.Event('change'));
    f('WCollab').on.checked = true; f('WCollab').on.dispatchEvent(new d.defaultView.Event('change'));
    f('WCollab').r.value = '1.5'; f('WCollab').r.dispatchEvent(new d.defaultView.Event('input'));
    assert.match(f('WCollab').m.textContent, /×1,50 · renforcé/);
    d.getElementById('rpForm').dispatchEvent(new d.defaultView.Event('submit', { cancelable: true }));
    await wait(50);
    const e = saved[0].Engine;
    assert.equal(e.WMaxSim, 0);
    assert.equal(e.WCollab, 0.45);
    assert.equal(e.RequestWeight, 1.2);
    assert.equal(e.WFresh, 4);
    assert.equal(e.FeatActor, 0.7);
});

await test('le nom de la rangée suit le titre saisi, partout', async () => {
    const c = JSON.parse(JSON.stringify(cfg));
    c.HssSectionTitle = 'Contenu que vous devriez aimer';
    const { d } = await open(c);
    await wait(50);
    assert.match(d.querySelector('[data-pane="listes"] .rp-sub').textContent, /« Contenu que vous devriez aimer »/);
    const input = d.getElementById('rp_c_HssSectionTitle');
    input.value = 'Pour vous';
    input.dispatchEvent(new d.defaultView.Event('input'));
    assert.match(d.querySelector('[data-pane="listes"] .rp-sub').textContent, /« Pour vous »/);
    const k = d.getElementById('rp_c_KindPourToi'); k.value = 'Split'; k.dispatchEvent(new d.defaultView.Event('change', { bubbles: true }));
    assert.equal(d.getElementById('rp_c_TitlePourToiFilms').placeholder, 'Pour vous : films', 'filigrane = titre par défaut de la moitié');
    assert.equal(d.getElementById('rp_c_TitlePourToiSeries').placeholder, 'Pour vous : séries');
    const ui = d.querySelector('.content-primary');
    assert.ok(!ui.textContent.includes('{ROW}'), 'modèle non remplacé');
    assert.ok(!ui.textContent.includes('« Pour toi »'), 'nom codé en dur');
    assert.ok([...ui.querySelectorAll('.rp-tip')].every((t) => !t.getAttribute('aria-label').includes('{ROW}')));
});

await test('valeur hors curseur (calibrage) : affichée en entier et jamais modifiée sans action', async () => {
    const c = JSON.parse(JSON.stringify(cfg));
    Object.assign(c.Engine, { WCollab: 1.0, WRelease: 0, FeatLanguage: 0.75, FavEpisodeShare: 0.3 });
    const { d, saved } = await open(c);
    await wait(50);
    const r = d.getElementById('rp_e_WCollab');
    assert.ok(Number(r.max) >= 3.33, 'curseur élargi : ' + r.max);
    assert.equal(d.getElementById('rp_e_WRelease_on').checked, false, 'sortie récente coupée par défaut');
    assert.match(d.getElementById('rp_e_FeatLanguage').closest('.rp-factor').querySelector('.rp-mult').textContent, /×1,50/);
    d.getElementById('rpForm').dispatchEvent(new d.defaultView.Event('submit', { cancelable: true }));
    await wait(50);
    assert.equal(saved[0].Engine.WCollab, 1.0, 'pas de troncature à ×3 ni d\'arrondi au pas du curseur');
    assert.equal(saved[0].Engine.FeatLanguage, 0.75);
    assert.equal(saved[0].Engine.WRelease, 0);
    // activée par l'utilisateur : valeur de référence × force
    const on = d.getElementById('rp_e_WRelease_on');
    on.checked = true; on.dispatchEvent(new d.defaultView.Event('change'));
    d.getElementById('rpForm').dispatchEvent(new d.defaultView.Event('submit', { cancelable: true }));
    await wait(50);
    assert.equal(saved[1].Engine.WRelease, 1);
});

await test('1.0.5 : rangées, diversité, affichages — aller-retour', async () => {
    const c = JSON.parse(JSON.stringify(cfg));
    Object.assign(c, { RowSize: 20, RowBecauseTitle: 'Parce que tu as aimé {titre}', TrackImpressions: true });
    Object.assign(c.Engine, { Diversity: 'Personalized', WImpression: 0.4, WShortTerm: 0, CalibrationStrength: 0.5 });
    const { d, saved } = await open(c);
    await wait(50);
    assert.equal(d.getElementById('rp_e_Diversity').value, 'Personalized');
    assert.equal(d.getElementById('rp_e_WShortTerm_on').checked, false, 'goût du moment coupé par défaut');
    assert.equal(levelOf(d.getElementById('rp_c_RowSize')), 2, 'taille des rangées : réglage avancé');
    assert.equal(levelOf(d.getElementById('rp_c_RowBecauseTitle')), 1, 'titres : réglage de base');
    d.getElementById('rp_e_Diversity').value = 'Calibrated';
    d.getElementById('rp_c_RowSeriesTitle').value = 'Séries à voir';
    d.getElementById('rpForm').dispatchEvent(new d.defaultView.Event('submit', { cancelable: true }));
    await wait(50);
    const s = saved[0];
    assert.equal(s.Engine.Diversity, 'Calibrated');
    assert.equal(s.RowSeriesTitle, 'Séries à voir');
    assert.ok(!('RowSeries' in s) && !('RowBecause' in s) && !('HssSection' in s), 'plus d\'interrupteurs de rangées : c\'est le rôle de HSS');
    assert.equal(s.Engine.WImpression, 0.4);
    assert.equal(s.Engine.WShortTerm, 0);
    assert.equal(s.TrackImpressions, true);
});

await test('chaque onglet de réglages a des réglages fins, cachés au niveau essentiel', async () => {
    const { d } = await open(cfg);
    await wait(50);
    const panes = [...d.querySelectorAll('#rpForm .rp-pane')];
    const withFine = panes.filter((p) => p.querySelector('[data-level="3"] .rp-field, .rp-field[data-level="3"]'));
    assert.ok(withFine.length >= 5, 'onglets avec réglages experts : ' + withFine.length);
});

await test('calibrage : méthode enregistrée au changement, avertissement si l\'historique ne suffit pas', async () => {
    const { w, d, saved } = await open({ ...cfg, CalibrationMethod: 'Auto' });
    const data = { cases: 70, methods: { Auto: { level: 'limite', message: '70 cas…' }, ChoiceModel: { level: 'limite', message: '70 cas pour 10 réglages' }, Coordinate: { level: 'insuffisant', message: '70 cas pour 36 réglages : pas assez' } } };
    const ajax = w.ApiClient.ajax;
    w.ApiClient.ajax = (o) => (o.url.split('?')[0] === '/RecoPlus/Calibration/Data' ? Promise.resolve(data) : ajax(o));
    await wait(50);
    assert.equal(d.getElementById('rpCalMethod').value, 'Auto');
    d.querySelector('.rp-tab[data-tab="calibrage"]').click();
    await wait(50);
    const sel = d.getElementById('rpCalMethod');
    sel.value = 'Coordinate';
    sel.dispatchEvent(new w.Event('change'));
    await wait(50);
    assert.equal(saved.at(-1).CalibrationMethod, 'Coordinate');
    assert.match(d.getElementById('rpCalData').textContent, /^⚠ Historique actuel : 70 cas pour 36 réglages/);
    assert.match(d.getElementById('rpCalData').className, /ko/);
    assert.match([...sel.options].find((o) => o.value === 'ChoiceModel').textContent, /historique limite$/);
    assert.ok([...sel.options].some((o) => o.value === 'Neural'), 'réseau de neurones proposé');
});

await test('onglet Accueil : une rangée coupée garde ses réglages, grisés avec la raison (filtres de sa liste compris), et l\'interrupteur est enregistré', async () => {
    const { w, d, saved } = await open({ ...cfg, SeerrEnabled: true, ExtendedEnabled: true });
    await wait(50);
    const on = d.getElementById('rp_c_ShowTendances');
    assert.equal(on.checked, true, 'absente de la configuration reçue : active (son défaut)');
    assert.equal(d.getElementById('rp_c_ShowPourToi').checked, true, '« Pour toi » : son interrupteur aussi');
    on.checked = false; on.dispatchEvent(new w.Event('change', { bubbles: true }));
    const why = (id) => d.getElementById(id).closest('.rp-field').getAttribute('data-why');
    for (const id of ['rp_c_RowTrendingTitle', 'rp_c_KindTendances', 'rp_c_SourceTendances', 'rp_c_TrendingWindow', 'rp_c_TrendingMinVotes']) {
        assert.equal(d.getElementById(id).disabled, true, id);
        assert.equal(why(id), 'rangée coupée (onglet Accueil)', id);
    }
    assert.equal(d.getElementById('rp_c_KindPopulaires').disabled, false, 'les autres rangées restent');
    assert.equal(on.disabled, false, 'l\'interrupteur reste utilisable');
    const sn = d.getElementById('rp_c_ShowNouveautes'); sn.checked = false; sn.dispatchEvent(new w.Event('change', { bubbles: true }));
    assert.equal(why('rp_c_RowNewDays'), 'rangée coupée (onglet Accueil)', 'réglages de la rangée ailleurs sur la page');
    d.getElementById('rpForm').requestSubmit();
    await wait(50);
    assert.equal(saved.at(-1).ShowTendances, false);
    assert.equal(saved.at(-1).ShowNouveautes, false);
    assert.equal(saved.at(-1).ShowSuite, true);
});

await test('usages : suggestions et recommandations de films choisissent leur section ou Jellyfin ; défauts = comportement d\'avant', async () => {
    const { w, d, saved } = await open({ ...cfg });
    await wait(50);
    const sugg = d.getElementById('rp_c_SuggestionsSection'), recs = d.getElementById('rp_c_MovieRecsSection');
    assert.equal(sugg.closest('.rp-pane').getAttribute('data-pane'), 'general');
    assert.equal(sugg.value, 'PourToi', 'absente de la configuration reçue : « Pour toi », comme avant');
    assert.equal(recs.value, 'ParceQue', 'absente : les catégories « Parce que », comme avant');
    const values = (e) => [...e.options].map((o) => o.value);
    for (const e of [sugg, recs]) {
        assert.deepEqual(values(e).slice().sort(), ['AVenir', 'Jellyfin', 'Nouveautes', 'ParceQue', 'Populaires', 'PourToi', 'Sorties', 'Suite', 'Tendances']);
    }
    assert.ok(!d.getElementById('rp_c_OverrideSuggestions') && !d.getElementById('rp_c_OverrideMovieRecommendations'), 'anciens interrupteurs retirés');
    sugg.value = 'Populaires'; sugg.dispatchEvent(new w.Event('change', { bubbles: true }));
    recs.value = 'Jellyfin'; recs.dispatchEvent(new w.Event('change', { bubbles: true }));
    d.getElementById('rpForm').requestSubmit();
    await wait(50);
    assert.equal(saved.at(-1).SuggestionsSection, 'Populaires');
    assert.equal(saved.at(-1).MovieRecsSection, 'Jellyfin');
    // valeur enregistrée relue telle quelle
    const again = await open({ ...cfg, SuggestionsSection: 'Suite', MovieRecsSection: 'Jellyfin' });
    await wait(50);
    assert.equal(again.d.getElementById('rp_c_SuggestionsSection').value, 'Suite');
    assert.equal(again.d.getElementById('rp_c_MovieRecsSection').value, 'Jellyfin');
});

const FACETS = { '/RecoPlus/Facets': { libraries: [{ id: 'lib1', name: 'Films' }, { id: 'lib2', name: 'Anime' }], genres: ['Animation', 'Drame'], countries: ['Japan', 'France'], languages: ['ja', 'fr'], studios: ['Studio Ghibli'], tags: ['witch'] } };

await test('sections personnalisées : ajouter, régler, filtrer, enregistrer ; ordre de priorité ; usages', async () => {
    const { w, d, saved } = await open({ ...cfg, SeerrEnabled: true, ExtendedEnabled: true }, FACETS);
    await wait(50);
    assert.equal(d.getElementById('rpCustomBox').closest('.rp-pane').getAttribute('data-pane'), 'accueil');
    assert.match(d.getElementById('rpCustoms').textContent, /Aucune section personnalisée/);
    // l'ordre par défaut : celui d'avant, « Pour toi » en tête, la suite à la fin
    const order = () => [...d.querySelectorAll('#rpOrder li')].map((li) => li.getAttribute('data-id'));
    assert.deepEqual(order(), ['PourToi', 'Tendances', 'Populaires', 'Sorties', 'AVenir', 'Nouveautes', 'ParceQue', 'Suite']);
    d.getElementById('rpCustomFrom').value = 'New';
    d.getElementById('rpCustomAdd').click();
    const card = d.querySelector('.rp-custom[data-id="Perso1"]');
    assert.ok(card, 'nouvelle carte');
    assert.equal(d.activeElement.id, 'rp_cs_Perso1_Title', 'titre prêt à être saisi');
    assert.deepEqual(order().slice(-2), ['Perso1', 'Suite'], 'avant la suite du classement');
    assert.equal(d.getElementById('rp_cs_Perso1_Source').value, 'New');
    assert.ok(d.getElementById('rp_cs_Perso1_NewDays'), 'nouveautés : leur nombre de jours');
    const title = d.getElementById('rp_cs_Perso1_Title'); title.value = 'Anime récents'; title.dispatchEvent(new w.Event('input', { bubbles: true }));
    assert.equal(d.querySelector('#rpOrder li[data-id="Perso1"] span').textContent, 'Anime récents', 'l\'ordre suit le titre saisi');
    // filtres : genres et bibliothèques de la bibliothèque, listes saisies
    const anim = [...d.querySelectorAll('#rp_cs_Perso1_Genres input')].find((x) => x.value === 'Animation'); anim.checked = true; anim.dispatchEvent(new w.Event('change', { bubbles: true }));
    const lib2 = [...d.querySelectorAll('#rp_cs_Perso1_Libraries input')].find((x) => x.value === 'lib2'); lib2.checked = true; lib2.dispatchEvent(new w.Event('change', { bubbles: true }));
    const countries = d.getElementById('rp_cs_Perso1_Countries'); countries.value = 'Japan ; France,'; countries.dispatchEvent(new w.Event('input', { bubbles: true }));
    assert.ok(d.querySelector('#rp_cs_Perso1_Countries_dl option[value="Japan"]'), 'pays proposés depuis la bibliothèque');
    const kind = d.getElementById('rp_cs_Perso1_Kind'); kind.value = 'Split'; kind.dispatchEvent(new w.Event('change', { bubbles: true }));
    assert.ok(d.getElementById('rp_cs_Perso1_TitleMovies'), 'séparée : titres des deux rangées');
    // la section est proposée aux usages
    const sugg = d.getElementById('rp_c_SuggestionsSection');
    assert.ok([...sugg.options].some((o) => o.value === 'Perso1' && o.textContent === 'Anime récents'));
    sugg.value = 'Perso1'; sugg.dispatchEvent(new w.Event('change', { bubbles: true }));
    // priorité : monter la section en tête
    for (let i = 0; i < 8; i++) { const up = d.querySelector('#rpOrder li[data-id="Perso1"] button'); if (!up.disabled) { up.click(); } }
    assert.equal(order()[0], 'Perso1');
    d.getElementById('rpForm').requestSubmit();
    await wait(50);
    const c = saved.at(-1);
    assert.equal(c.NextCustomId, 2);
    assert.deepEqual(c.SectionOrder.slice(0, 2), ['Perso1', 'PourToi']);
    const cs = c.CustomSections[0];
    assert.deepEqual([cs.Id, cs.Title, cs.Source, cs.Kind, cs.NewDays], ['Perso1', 'Anime récents', 'New', 'Split', 30]);
    assert.deepEqual([cs.Genres, cs.Libraries, cs.Countries], [['Animation'], ['lib2'], ['Japan', 'France']]);
    assert.equal(c.SuggestionsSection, 'Perso1');
});

await test('sections personnalisées : relues telles quelles (valeurs d\'une version plus récente gardées), dupliquer, supprimer, raisons', async () => {
    const stored = { ...cfg, SeerrEnabled: false, NextCustomId: 5, SectionOrder: ['Perso4', 'PourToi', 'Inconnue'], MovieRecsSection: 'Perso4',
        CustomSections: [{ Id: 'Perso4', Title: 'Tendances anime', Source: 2, List: 'Tendances', Kind: 0, Content: 2, OrderBy: 4, Genres: ['Animation'], Futur: 42 }] };
    const { d, saved } = await open(stored, FACETS);
    await wait(50);
    assert.equal(d.getElementById('rp_cs_Perso4_Source').value, 'List', 'énumération enregistrée en nombre');
    assert.equal(d.getElementById('rp_cs_Perso4_OrderBy').value, 'Random');
    assert.equal(d.getElementById('rp_c_MovieRecsSection').value, 'Perso4', 'usage sur une section personnalisée');
    assert.deepEqual([...d.querySelectorAll('#rpOrder li')].map((li) => li.getAttribute('data-id')).slice(0, 2), ['Perso4', 'PourToi'], 'ordre enregistré, réparé');
    // sans Seerr : la liste du moment n'existe pas, le contenu reste à la bibliothèque — dit sur la carte
    const why = d.querySelector('.rp-custom[data-id="Perso4"] .rp-cs-why').textContent;
    assert.match(why, /Seerr non utilisé/);
    assert.equal(d.getElementById('rp_cs_Perso4_Content').disabled, true);
    // dupliquer : nouveau numéro, juste après
    d.querySelector('.rp-custom[data-id="Perso4"] .rp-custom-head button').click();
    assert.ok(d.querySelector('.rp-custom[data-id="Perso5"]'));
    assert.equal(d.getElementById('rp_cs_Perso5_Title').value, 'Tendances anime (copie)');
    // supprimer l'original : il sort de l'ordre et de l'usage qui le lisait
    const del = [...d.querySelectorAll('.rp-custom[data-id="Perso4"] .rp-custom-head button')][1];
    del.click();
    assert.ok(!d.querySelector('.rp-custom[data-id="Perso4"]'));
    assert.equal(d.getElementById('rp_c_MovieRecsSection').value, 'ParceQue', 'usage revenu à son défaut');
    d.getElementById('rpForm').requestSubmit();
    await wait(50);
    const c = saved.at(-1);
    assert.deepEqual(c.CustomSections.map((x) => x.Id), ['Perso5']);
    assert.equal(c.CustomSections[0].Futur, 42, 'valeur inconnue de la page gardée');
    assert.equal(c.NextCustomId, 6, 'jamais réutilisé');
    assert.ok(!c.SectionOrder.includes('Perso4') && !c.SectionOrder.includes('Inconnue'));
    assert.equal(c.MovieRecsSection, 'ParceQue');
});

await test('enregistrer sans rien toucher : l\'ordre de priorité par défaut reste vide (il suit les sections ajoutées plus tard)', async () => {
    const { d, saved } = await open({ ...cfg, SectionOrder: [], CustomSections: [{ Id: 'Perso1', Title: 'Anime', Source: 'Ranking', Kind: 'Both', Content: 'Local', OrderBy: 'Taste' }], NextCustomId: 2 }, FACETS);
    await wait(50);
    d.getElementById('rpForm').requestSubmit();
    await wait(50);
    assert.deepEqual(saved.at(-1).SectionOrder, []);
    // déplacée puis remise à sa place : de nouveau l'ordre par défaut, donc vide
    const li = () => [...d.querySelectorAll('#rpOrder li')].map((x) => x.getAttribute('data-id'));
    const at = li().indexOf('Perso1');
    d.querySelector('#rpOrder li[data-id="Perso1"] button').click();
    assert.equal(li().indexOf('Perso1'), at - 1);
    d.getElementById('rpForm').requestSubmit();
    await wait(50);
    assert.equal(saved.at(-1).SectionOrder.indexOf('Perso1'), at - 1, 'un ordre changé est enregistré');
    [...d.querySelectorAll('#rpOrder li[data-id="Perso1"] button')][1].click();
    d.getElementById('rpForm').requestSubmit();
    await wait(50);
    assert.deepEqual(saved.at(-1).SectionOrder, []);
});

await test('enregistrer sans rien toucher : un ordre de priorité partiel reste tel qu\'il était enregistré', async () => {
    const { d, saved } = await open({ ...cfg, SectionOrder: ['Perso1'], CustomSections: [{ Id: 'Perso1', Title: 'Anime', Source: 'Ranking', Kind: 'Both', Content: 'Local', OrderBy: 'Taste' }], NextCustomId: 2 }, FACETS);
    await wait(50);
    // réparé pour l'affichage (rangées préréglées remises à leur place), enregistré tel quel
    assert.ok([...d.querySelectorAll('#rpOrder li')].some((li) => li.getAttribute('data-id') === 'Perso1'));
    d.getElementById('rpForm').requestSubmit();
    await wait(50);
    assert.deepEqual(saved.at(-1).SectionOrder, ['Perso1']);
});

await test('sections personnalisées : une frappe caractère par caractère garde espaces, virgules et décimales ; titre par défaut non figé', async () => {
    const { w, d, saved } = await open({ ...cfg, CustomSections: [], NextCustomId: 1 }, FACETS);
    await wait(50);
    d.getElementById('rpCustomAdd').click();
    const title = d.getElementById('rp_cs_Perso1_Title');
    assert.equal(title.value, '', 'titre vide : le titre par défaut suit la langue de chaque lecteur');
    assert.equal(title.placeholder, 'Ma sélection');
    // comme au clavier : une touche, un événement input, le champ relu entre deux touches
    const type = (id, text) => { const el = d.getElementById(id); el.focus(); el.value = ''; for (const ch of text) { d.getElementById(id).value += ch; d.getElementById(id).dispatchEvent(new w.Event('input', { bubbles: true })); } };
    type('rp_cs_Perso1_People', 'Tom Hanks, Meg Ryan');
    assert.equal(d.getElementById('rp_cs_Perso1_People').value, 'Tom Hanks, Meg Ryan');
    // champ numérique : jsdom vide la valeur intermédiaire « 7. » (un navigateur la garde à l'écran) ; ce qui compte, c'est
    // que le champ ne soit jamais reconstruit pendant la frappe, et la valeur finale
    const rating = d.getElementById('rp_cs_Perso1_MinRating');
    for (const v of ['7', '7.', '7.5']) { rating.value = v; rating.dispatchEvent(new w.Event('input', { bubbles: true })); }
    assert.equal(d.getElementById('rp_cs_Perso1_MinRating'), rating, 'champ jamais reconstruit pendant la frappe');
    assert.equal(rating.value, '7.5');
    d.getElementById('rpForm').requestSubmit();
    await wait(50);
    const c = saved.at(-1).CustomSections[0];
    assert.deepEqual(c.People, ['Tom Hanks', 'Meg Ryan']);
    assert.equal(c.MinRating, 7.5);
    assert.equal(c.Title, '');
});

await test('sections personnalisées en anglais', async () => {
    const en = JSON.parse(readFileSync(join(root, 'src/RecoPlus.Engine/english.json'), 'utf8'));
    const { d } = await open({ ...cfg, Language: 'English', CustomSections: [{ Id: 'Perso1', Title: '', Source: 'Ranking', Kind: 'Both', Content: 'Local', OrderBy: 'Taste' }] }, { ...FACETS, '/RecoPlus/I18n': { lang: 'en', dict: en } });
    await wait(50);
    assert.equal(d.querySelector('label[for="rp_cs_Perso1_Source"]').textContent, 'Where its titles come from');
    assert.equal(d.querySelector('#rpCustomAdd span').textContent, 'Add a section');
    assert.equal(d.querySelector('#rpOrder li[data-id="Perso1"] span').textContent, 'My selection', 'sans titre : le titre par défaut, traduit');
});

await test('onglet Accueil : la note « deux rangées » ne paraît que tant que le changement n\'est pas enregistré', async () => {
    const { w, d } = await open({ ...cfg, KindTendances: 'Split', SeerrEnabled: true });
    await wait(50);
    const note = d.getElementById('rp_c_KindTendances_split'), kind = d.getElementById('rp_c_KindTendances');
    assert.ok(note.classList.contains('rp-hidden'), 'déjà séparée : rien à annoncer');
    kind.value = 'Both'; kind.dispatchEvent(new w.Event('change', { bubbles: true }));
    assert.ok(!note.classList.contains('rp-hidden'));
    assert.match(note.textContent, /une seule rangée dans Home Screen Sections à la place des deux/);
    kind.value = 'Split'; kind.dispatchEvent(new w.Event('change', { bubbles: true }));
    assert.ok(note.classList.contains('rp-hidden'), 'revenu à l\'état enregistré');
});

await test('onglet Accueil : une ligne par rangée (titre, films ou séries, contenu), dans l\'ordre où elles se servent', async () => {
    const { d } = await open({ ...cfg, RowNewTitle: 'Nouveautés pour vous', ExtendedTitle: 'À découvrir' });
    await wait(50);
    const rows = d.querySelector('[data-fields="rows"]');
    assert.equal(rows.closest('.rp-pane').getAttribute('data-pane'), 'accueil');
    const ids = [...rows.querySelectorAll('input, select')].map((e) => e.id.replace('rp_c_', ''));
    // chaque rangée commence par son interrupteur
    const line = (k, title, src) => ['Show' + k, title, 'Kind' + k, src, 'Title' + k + 'Films', 'Title' + k + 'Series'];
    assert.deepEqual(ids, [...line('PourToi', 'HssSectionTitle', 'SourcePourToi'), ...line('Tendances', 'RowTrendingTitle', 'SourceTendances'),
        ...line('Populaires', 'RowPopularTitle', 'SourcePopulaires'), ...line('Sorties', 'RowReleasesTitle', 'SourceSorties'),
        ...line('AVenir', 'RowUpcomingTitle', 'SourceAVenir'),
        ...line('Nouveautes', 'RowNewTitle', 'SourceNouveautes'), ...line('ParceQue', 'RowBecauseTitle', 'SourceParceQue'),
        'ShowSuite', 'RowSuiteTitle', 'KindSuite', 'SourceFilms', 'RowMoviesTitle', 'RowSeriesTitle']);
    // charte : chaque case garde son libellé visible (la flèche des listes de Jellyfin se place sous lui) ; plus d'en-têtes de colonnes
    assert.equal(rows.querySelectorAll('.rp-rowhead').length, 0);
    assert.ok(!d.querySelector('label[for="rp_c_KindTendances"]').classList.contains('rp-vh'), 'libellé visible');
    // titres des moitiés : visibles seulement quand la rangée est séparée ; la suite du classement l'est par défaut
    const shown = (id) => !d.getElementById(id).closest('.rp-field').classList.contains('rp-hidden');
    assert.ok(!shown('rp_c_TitleTendancesFilms') && !shown('rp_c__SubTendancesFilms'));
    assert.ok(shown('rp_c_RowMoviesTitle') && shown('rp_c_RowSeriesTitle'), 'suite séparée par défaut : films et séries');
    const ks = d.getElementById('rp_c_KindSuite'); ks.value = 'Movies'; ks.dispatchEvent(new d.defaultView.Event('change', { bubbles: true }));
    assert.ok(shown('rp_c_RowMoviesTitle') && !shown('rp_c_RowSeriesTitle'), 'films seulement : la rangée films');
    assert.ok(d.getElementById('rp_c_RowSuiteTitle').closest('.rp-field').classList.contains('rp-off'), 'titre réuni sans effet');
    ks.value = 'Both'; ks.dispatchEvent(new d.defaultView.Event('change', { bubbles: true }));
    assert.ok(!shown('rp_c_RowMoviesTitle') && !shown('rp_c_RowSeriesTitle') && !d.getElementById('rp_c_RowSuiteTitle').closest('.rp-field').classList.contains('rp-off'));
    // chaque ligne occupe exactement 4 cases de la grille (rangée, titre, sortes, contenu)
    const cells = [...rows.children].filter((e) => !e.classList.contains('rp-rowsep') && !e.classList.contains('rp-splitnote') && !e.classList.contains('rp-rowline'));
    assert.equal(cells.length % 4, 0);
    assert.deepEqual([...d.getElementById('rp_c_KindParceQue').options].map((o) => o.value), ['Both', 'Movies', 'Series', 'Split']);
    assert.deepEqual([...d.getElementById('rp_c_SourceAVenir').options].map((o) => o.value), ['Local', 'Mix', 'Seerr']);
    assert.equal(levelOf(rows), 1, 'de base');
    assert.equal(d.getElementById('rp_c_RowNewTitle').value, 'Nouveautés pour vous');
    assert.equal(d.querySelectorAll('[id$="Title"]:not([data-fields="rows"] *):not(#rp_c_ExtendedTitle)').length, 0, 'aucun autre titre de rangée ailleurs');
    assert.equal(levelOf(d.getElementById('rp_c_ExtendedTitle')), 3, 'rangée à part (sans HSS) : réglage expert du mode étendu');
    assert.ok(!d.querySelector('.content-primary').textContent.includes('prochain démarrage'), 'plus de redémarrage à annoncer');
});

await test('réglages sans objet masqués selon le mode, valeurs gardées', async () => {
    const c = JSON.parse(JSON.stringify(cfg));
    Object.assign(c, { ExtendedHomeRow: true, ExtendedMixMode: 'Score', ExtendedMixEvery: 4 });
    Object.assign(c.Engine, { Diversity: 'Personalized', CalibrationStrength: 0.5, Weighting: 'TfIdf', WShortTerm: 0, SeriesByTime: true });
    const { d, saved } = await open(c);
    await wait(50);
    const hidden = (id) => d.getElementById(id).closest('.rp-field').classList.contains('rp-off');
    assert.ok(hidden('rp_c_ExtendedMixEvery'), 'mélange libre : pas d\'intervalle');
    assert.ok(!hidden('rp_c_ExtendedMinFree'), 'mélange libre : minimum visible');
    assert.ok(hidden('rp_e_CalibrationStrength') && !hidden('rp_e_Mmr'));
    assert.ok(hidden('rp_e_Bm25K1') && hidden('rp_e_ShortTermTitles') && hidden('rp_e_SeriesFullEpisodes') && !hidden('rp_e_SeriesFullHours'));
    const sel = d.getElementById('rp_c_ExtendedMixMode'); sel.value = 'Interleave'; sel.dispatchEvent(new d.defaultView.Event('change', { bubbles: true }));
    assert.ok(!hidden('rp_c_ExtendedMixEvery') && hidden('rp_c_ExtendedMinFree'));
    const div = d.getElementById('rp_e_Diversity'); div.value = 'Calibrated'; div.dispatchEvent(new d.defaultView.Event('change', { bubbles: true }));
    assert.ok(!hidden('rp_e_CalibrationStrength') && hidden('rp_e_Mmr'));
    d.getElementById('rpForm').dispatchEvent(new d.defaultView.Event('submit', { cancelable: true }));
    await wait(50);
    assert.equal(saved[0].ExtendedMixEvery, 4, 'valeur masquée gardée');
    assert.equal(saved[0].Engine.Mmr, 0.3);
});

await test('contenu de chaque rangée, rangées séparées, réglages du mélange seulement s\'il sert', async () => {
    const c = JSON.parse(JSON.stringify(cfg));
    Object.assign(c, { SourcePourToi: 'Mix', SourceNouveautes: 'Local', SourceParceQue: 'Local', SourceFilms: 'Seerr', SourceSeries: 'Local', RowMoviesTitle: 'Mes films', RowNewReleasedDays: 200, ExtendedMixMode: 'Score' });
    const { d, saved } = await open(c);
    await wait(50);
    assert.equal(d.getElementById('rpMixBox').closest('.rp-pane').getAttribute('data-pane'), 'accueil', 'mélange à côté des rangées');
    assert.ok(!d.getElementById('rp_c_ExtendedHomeRow'), 'ancien interrupteur retiré');
    // rangée séparée : ce que HSS montrera, sous sa ligne ; le titre suit la saisie
    const kind = d.getElementById('rp_c_KindParceQue'), note = d.getElementById('rp_c_KindParceQue_split');
    assert.ok(note.classList.contains('rp-hidden'));
    kind.value = 'Split'; kind.dispatchEvent(new d.defaultView.Event('change', { bubbles: true }));
    assert.ok(!note.classList.contains('rp-hidden'));
    assert.match(note.textContent, /À l'enregistrement : deux rangées dans Home Screen Sections/);
    assert.equal(d.getElementById('rp_c_TitleParceQueFilms').placeholder, 'Parce que tu as aimé {titre} : films');
    assert.ok(!d.getElementById('rp_c_TitleParceQueSeries').closest('.rp-field').classList.contains('rp-hidden'));
    const nt = d.getElementById('rp_c_RowBecauseTitle'); nt.value = 'Comme {titre}'; nt.dispatchEvent(new d.defaultView.Event('input', { bubbles: true }));
    assert.equal(d.getElementById('rp_c_TitleParceQueFilms').placeholder, 'Comme {titre} : films');
    assert.equal(note.previousElementSibling, d.getElementById('rp_c_SourceParceQue').closest('.rp-field'), 'sous la ligne de la rangée');
    assert.equal(note.nextElementSibling, d.getElementById('rp_c__SubParceQueFilms'), 'puis les titres des deux moitiés');
    // titre de la ligne : « Titre de base » une fois séparée, sans effet quand les deux moitiés ont leur titre
    const lab = () => d.querySelector('label[for="rp_c_RowBecauseTitle"]').textContent;
    assert.equal(lab(), 'Titre de base');
    const tf = d.getElementById('rp_c_TitleParceQueFilms'), ts = d.getElementById('rp_c_TitleParceQueSeries');
    tf.value = 'Films comme {titre}'; tf.dispatchEvent(new d.defaultView.Event('input', { bubbles: true }));
    assert.ok(!d.getElementById('rp_c_RowBecauseTitle').closest('.rp-field').classList.contains('rp-off'), 'une moitié sans titre : la base sert encore');
    ts.value = 'Séries comme {titre}'; ts.dispatchEvent(new d.defaultView.Event('input', { bubbles: true }));
    assert.equal(d.getElementById('rp_c_RowBecauseTitle').closest('.rp-field').getAttribute('data-why'), 'les deux rangées ont leur propre titre');
    const hidden = (id) => d.getElementById(id).closest('.rp-field').classList.contains('rp-off');
    const mixBox = () => d.getElementById('rpMixBox').classList.contains('rp-box-off');
    assert.ok(!mixBox(), 'une rangée mélangée : réglages du mélange visibles');
    assert.ok(hidden('rp_c_RowNewReleasedDays'), 'nouveautés en bibliothèque seule');
    assert.ok(!hidden('rp_c_ExtendedTitle'), 'rangée à part possible');
    const change = (id, v) => { const e = d.getElementById(id); e.value = v; e.dispatchEvent(new d.defaultView.Event('change', { bubbles: true })); };
    change('rp_c_SourcePourToi', 'Local');
    assert.ok(mixBox(), 'plus aucune rangée mélangée');
    assert.ok(hidden('rp_c_ExtendedTitle'), 'pas de rangée à part');
    change('rp_c_SourceNouveautes', 'Mix');
    assert.ok(!mixBox() && !hidden('rp_c_RowNewReleasedDays'));
    d.getElementById('rpForm').dispatchEvent(new d.defaultView.Event('submit', { cancelable: true }));
    await wait(50);
    assert.equal(saved[0].SourcePourToi, 'Local');
    assert.equal(saved[0].SourceNouveautes, 'Mix');
    assert.equal(saved[0].SourceFilms, 'Seerr');
    assert.equal(saved[0].RowNewReleasedDays, 200);
    assert.equal(saved[0].KindParceQue, 'Split');
    assert.equal(saved[0].KindPourToi, 'Both', 'non touché : films et séries');
});

await test('réglages sans effet : grisés, désactivés, avec la raison (une fois par boîte si elle est commune)', async () => {
    const c = JSON.parse(JSON.stringify(cfg));
    Object.assign(c, { SeerrEnabled: false, SourcePourToi: 'Mix', TrackImpressions: true });
    Object.assign(c.Engine, { WImpression: 0.5, WShortTerm: 0, ShortTermTitles: 5 });
    const { d, saved } = await open(c);
    await wait(50);
    const off = (id) => d.getElementById(id).closest('.rp-field').classList.contains('rp-off');
    const why = (id) => d.getElementById(id).closest('.rp-field').getAttribute('data-why');
    assert.ok(off('rp_c_ExtendedEnabled') && d.getElementById('rp_c_ExtendedEnabled').disabled);
    assert.equal(why('rp_c_SourceFilms'), 'Seerr non utilisé (onglet Seerr) : bibliothèque seule');
    assert.ok(!off('rp_c_RowMoviesTitle') && !off('rp_c_KindPourToi'), 'sans Seerr, les rangées de la bibliothèque restent réglables');
    // listes du moment : sans Seerr, ces rangées n'existent pas
    for (const id of ['rp_c_ShowTendances', 'rp_c_RowTrendingTitle', 'rp_c_KindTendances', 'rp_c_SourceAVenir', 'rp_c_TrendingWindow', 'rp_c_UpcomingTaste']) {
        assert.equal(why(id), 'Seerr non utilisé (onglet Seerr) : rangée absente de l\'accueil', id);
    }
    const lbox = d.querySelector('[data-fields="ltr"]').closest('.rp-box');
    assert.equal(lbox.querySelector('.rp-boxwhy').textContent, 'Sans effet : Seerr non utilisé (onglet Seerr) : rangée absente de l\'accueil.');
    assert.ok(off('rp_e_TrendingShare'), 'tendance dans la popularité : Seerr');
    const box = d.getElementById('rpMixBox');
    assert.ok(box.classList.contains('rp-box-off'));
    assert.equal(box.querySelector('.rp-boxwhy').textContent, 'Sans effet : Seerr non utilisé (onglet Seerr).');
    assert.ok(off('rp_e_RequestWeight'), 'demandes Seerr sans Seerr');
    assert.ok(!off('rp_c_SeerrUrl'), 'la connexion reste réglable');
    // facteur coupé : son réglage fin est grisé, avec le nom du facteur
    assert.match(why('rp_e_ShortTermTitles'), /« Goût du moment » coupé/);
    const fo = d.getElementById('rp_e_WShortTerm_on'); fo.checked = true; fo.dispatchEvent(new d.defaultView.Event('change', { bubbles: true }));
    assert.ok(!off('rp_e_ShortTermTitles') && !d.getElementById('rp_e_ShortTermTitles').disabled);
    // Seerr activé : tout se rallume
    const se = d.getElementById('rp_c_SeerrEnabled'); se.checked = true; se.dispatchEvent(new d.defaultView.Event('change', { bubbles: true }));
    assert.ok(!off('rp_c_SourceFilms') && !box.classList.contains('rp-box-off') && !off('rp_c_KindTendances'));
    // mode étendu coupé : contenu = bibliothèque seule, mais les rangées de listes restent (titres de la bibliothèque)
    const ee = d.getElementById('rp_c_ExtendedEnabled'); ee.checked = false; ee.dispatchEvent(new d.defaultView.Event('change', { bubbles: true }));
    assert.equal(why('rp_c_SourceTendances'), 'mode étendu coupé (onglet Mode étendu) : bibliothèque seule');
    assert.ok(!off('rp_c_KindTendances') && !off('rp_c_TrendingCount'));
    ee.checked = true; ee.dispatchEvent(new d.defaultView.Event('change', { bubbles: true }));
    // plugin coupé : tout est grisé sauf l'interrupteur
    const en = d.getElementById('rp_c_Enabled'); en.checked = false; en.dispatchEvent(new d.defaultView.Event('change', { bubbles: true }));
    assert.ok(!off('rp_c_Enabled') && off('rp_c_ListSize') && off('rp_e_HalfLifeDays'));
    en.checked = true; en.dispatchEvent(new d.defaultView.Event('change', { bubbles: true }));
    d.getElementById('rpForm').dispatchEvent(new d.defaultView.Event('submit', { cancelable: true }));
    await wait(50);
    assert.equal(saved[0].Engine.ShortTermTitles, 5, 'valeur grisée puis rallumée gardée');
    assert.equal(saved[0].SourcePourToi, 'Mix');
});

await test('export du jeu de calibrage : téléchargé avec la session, en JSON', async () => {
    const calls = [];
    const { w, d } = await open(cfg, { '/RecoPlus/Calibration/Export': (o) => { calls.push(o); return '{"format":"reco-plus-calibration-1"}'; } });
    const made = [];
    w.URL.createObjectURL = (b) => { made.push(b); return 'blob:x'; };
    w.URL.revokeObjectURL = () => {};
    let clicked = null;
    w.HTMLAnchorElement.prototype.click = function () { clicked = this.getAttribute('download'); };
    await wait(50);
    d.getElementById('rpCalExport').click();
    await wait(50);
    assert.equal(calls.length, 1);
    assert.equal(calls[0].type, 'GET');
    assert.equal(calls[0].dataType, 'text');
    assert.equal(made.length, 1);
    assert.equal(made[0].type, 'application/json');
    assert.match(clicked, /^reco-calibration-\d{4}-\d{2}-\d{2}\.json$/);
    assert.match(d.getElementById('rpCalExportState').textContent, /téléchargé/);
});

await test('réglages du calibrage : 0 = automatique, enregistrés aussitôt (eux seuls), grisés selon la méthode', async () => {
    const c = JSON.parse(JSON.stringify(cfg));
    Object.assign(c, { CalibrationMethod: 'ChoiceModel', CalibrationFolds: 0, CalibrationPrudence: 'Auto', ListSize: 200 });
    const { d, saved } = await open(c);
    await wait(50);
    const box = d.querySelector('[data-fields="calib"]');
    assert.ok(box.closest('[data-pane="calibrage"]'));
    const ids = [...box.querySelectorAll('input, select')].map((e) => e.id);
    assert.deepEqual(ids, ['rp_c_CalibrationFolds', 'rp_c_CalibrationSlowFolds', 'rp_c_CalibrationInnerFolds', 'rp_c_CalibrationPrudence', 'rp_c_CalibrationPasses', 'rp_c_CalibrationRefine', 'rp_c_CalibrationMinGain']);
    const off = (id) => d.getElementById(id).closest('.rp-field').classList.contains('rp-off');
    assert.ok(off('rp_c_CalibrationPasses') && off('rp_c_CalibrationSlowFolds') && !off('rp_c_CalibrationInnerFolds'), 'modèle de choix : pas de curseurs');
    const m = d.getElementById('rpCalMethod'); m.value = 'Coordinate'; m.dispatchEvent(new d.defaultView.Event('change', { bubbles: true }));
    await wait(30);
    assert.ok(!off('rp_c_CalibrationPasses') && off('rp_c_CalibrationInnerFolds'));
    d.getElementById('rp_c_ListSize').value = '999';                // modifié sans enregistrer : ne doit pas partir
    const f = d.getElementById('rp_c_CalibrationFolds'); f.value = '4'; f.dispatchEvent(new d.defaultView.Event('change', { bubbles: true }));
    await wait(50);
    const last = saved.at(-1);
    assert.equal(last.CalibrationFolds, 4);
    assert.equal(last.ListSize, 200, 'le reste du formulaire n\'est pas enregistré');
    assert.equal(d.getElementById('rpCalOptState').textContent, 'enregistré');
});

await test('fils d\'exécution réglables (0 = automatique)', async () => {
    const { d, saved } = await open({ ...cfg, Threads: 6 });
    await wait(50);
    const i = d.getElementById('rp_c_Threads');
    assert.ok(i.closest('[data-fields="genadv"]'));
    assert.equal(i.value, '6');
    i.value = '0';
    d.getElementById('rpForm').dispatchEvent(new d.defaultView.Event('submit', { cancelable: true }));
    await wait(50);
    assert.equal(saved[0].Threads, 0);
});

await test('mode étendu : sources dans « Où chercher », réglages d\'une source masqués quand elle est coupée', async () => {
    const c = JSON.parse(JSON.stringify(cfg));
    Object.assign(c, { ExtendedByGenre: false, ExtendedByPeople: true, ExtendedGenres: 7, ExtendedNoise: 0.3 });
    const { d, saved } = await open(c);
    await wait(50);
    const box = d.querySelector('[data-fields="extsrc"]').closest('.rp-box');
    for (const k of ['ExtendedTopRated', 'ExtendedByGenre', 'ExtendedByKeyword', 'ExtendedSagas', 'ExtendedByPeople', 'ExtendedByStudio', 'ExtendedCrossings', 'ExtendedGems', 'ExtendedByLanguage', 'ExtendedNoise']) {
        assert.ok(box.querySelector('#rp_c_' + k), k + ' dans « Où chercher »');
    }
    const hidden = (id) => d.getElementById(id).closest('.rp-field').classList.contains('rp-off');
    assert.ok(hidden('rp_c_ExtendedGenres') && !hidden('rp_c_ExtendedPeople'));
    const g = d.getElementById('rp_c_ExtendedByGenre'); g.checked = true; g.dispatchEvent(new d.defaultView.Event('change', { bubbles: true }));
    assert.ok(!hidden('rp_c_ExtendedGenres'));
    d.getElementById('rpForm').dispatchEvent(new d.defaultView.Event('submit', { cancelable: true }));
    await wait(50);
    assert.equal(saved[0].ExtendedGenres, 7);
    assert.equal(saved[0].ExtendedNoise, 0.3);
    assert.equal(saved[0].ExtendedByGenre, true);
});

await test('mode étendu : réglages des pépites et croisements masqués quand la source est coupée', async () => {
    const c = JSON.parse(JSON.stringify(cfg));
    Object.assign(c, { ExtendedGems: false, ExtendedCrossings: true, ExtendedByLanguage: false, ExtendedGemMaxVotes: 300 });
    const { d, saved } = await open(c);
    await wait(50);
    const hidden = (id) => d.getElementById(id).closest('.rp-field').classList.contains('rp-off');
    for (const k of ['ExtendedGemMinRating', 'ExtendedGemMaxVotes', 'ExtendedGemGenres']) { assert.ok(hidden('rp_c_' + k), k); }
    assert.ok(!hidden('rp_c_ExtendedGemMinVotes'), 'sert aussi aux places découverte');
    assert.ok(!hidden('rp_c_ExtendedCrossingsMax'));
    assert.ok(!hidden('rp_c_ExtendedLanguageMinShare'), 'part des langues : sert aussi aux croisements');
    const g = d.getElementById('rp_c_ExtendedGems'); g.checked = true; g.dispatchEvent(new d.defaultView.Event('change', { bubbles: true }));
    assert.ok(!hidden('rp_c_ExtendedGemMaxVotes'));
    d.getElementById('rpForm').dispatchEvent(new d.defaultView.Event('submit', { cancelable: true }));
    await wait(50);
    assert.equal(saved[0].ExtendedGemMaxVotes, 300);
    assert.equal(saved[0].ExtendedGems, true);
});

await test('aperçu : tableau des sources, dans l\'ordre, « — » sans mélange libre, masqué sans exploration', async () => {
    const preview = { items: ['A'], extended: ['X (2001) — Pépite peu connue'], rows: {}, sources: {
        top: { Found: 40, Detailed: 10, Proposed: 1, Placed: null },
        related: { Found: 300, Detailed: 60, Proposed: 9, Placed: null },
        gems: { Found: 25, Detailed: 12, Proposed: 3, Placed: null },
    } };
    const { d } = await open(cfg, { '/RecoPlus/Preview': preview });
    await wait(50);
    assert.ok(d.getElementById('rpPreviewSourcesBox').classList.contains('rp-hidden'));
    d.getElementById('rpPreviewBtn').click();
    await wait(50);
    const rows = [...d.querySelectorAll('#rpPreviewSources tr')].map((tr) => [...tr.children].map((c) => c.textContent));
    assert.deepEqual(rows, [
        ['Source', 'Trouvés', 'Détaillés', 'Proposés', 'Sur l\'accueil'],
        ['Proches des titres aimés', '300', '60', '9', '—'],
        ['Pépites', '25', '12', '3', '—'],
        ['Les mieux notés', '40', '10', '1', '—'],
    ]);
    assert.ok(!d.getElementById('rpPreviewSourcesBox').classList.contains('rp-hidden'));
});

await test('aperçu visuel : rangées dans l\'ordre, affiches, hors bibliothèque et tête marqués, raisons, rien d\'injecté', async () => {
    const cards = [
        { Id: 'PourToi', Title: 'Pour toi', Cards: [
            { ItemId: 'aaa', Name: 'Spirited Away', Year: 2001, Series: false, External: false, Poster: null, Reason: 'Parce que tu as aimé Ponyo', Pinned: true },
            { ItemId: null, Name: 'Porco Rosso', Year: 1992, Series: false, External: true, Poster: '/abc123.jpg', Reason: 'De Hayao Miyazaki', Pinned: false },
            { ItemId: null, Name: '<img src=x onerror=alert(1)>', Year: null, Series: false, External: true, Poster: 'javascript:alert(1)', Reason: '', Pinned: false },
        ] },
        { Id: 'ParceQue1', Title: 'Parce que tu as aimé Akira', Cards: [] },
    ];
    const { d } = await open(cfg, { '/RecoPlus/Preview': { items: [], rows: {}, extended: [], cards, hiddenRows: ['Tendances', 'Populaires'] } });
    await wait(50);
    assert.equal(d.getElementById('rpPreviewHidden').hidden, true);
    d.getElementById('rpPreviewBtn').click();
    await wait(50);
    // rangées que HSS ne montre pas à ce compte : dites, avec où les cocher (ticket #80)
    const hid = d.getElementById('rpPreviewHidden');
    assert.equal(hid.hidden, false);
    assert.match(hid.textContent, /Tendances, Populaires.*Modular Home/);
    const host = d.getElementById('rpPreviewCards');
    assert.deepEqual([...host.querySelectorAll('h4')].map((h) => h.textContent), ['Pour toi', 'Parce que tu as aimé Akira']);
    const c = [...host.querySelectorAll('.rp-pv-card')];
    assert.equal(c.length, 3);
    assert.equal(c[0].querySelector('img').getAttribute('src'), '/Items/aaa/Images/Primary');
    assert.equal(c[0].querySelector('.rp-pv-tag').textContent, 'en tête');
    assert.equal(c[0].querySelector('.rp-pv-why').textContent, 'Parce que tu as aimé Ponyo');
    assert.equal(c[1].querySelector('img').getAttribute('src'), 'https://image.tmdb.org/t/p/w185/abc123.jpg');
    assert.equal(c[1].querySelector('.rp-pv-tag').textContent, 'hors bibliothèque');
    assert.equal(c[2].querySelector('img'), null, 'chemin d\'affiche invalide : pas d\'image');
    assert.equal(c[2].querySelector('.rp-pv-name').textContent, '<img src=x onerror=alert(1)>', 'texte brut');
    assert.equal(host.querySelectorAll('.rp-pv-card img[onerror]').length, 0);
    assert.ok(host.textContent.includes('vide (pas assez de titres)'), 'rangée vide annoncée');
});

await test('mode développeur : Journal et détail par source cachés par défaut ; Moteur et Calibrage au niveau avancé', async () => {
    const { d, w } = await open(cfg);
    await wait(50);
    const page = d.getElementById('RecoPlusConfigPage');
    const shown = (sel) => w.getComputedStyle(d.querySelector(sel)).display !== 'none';
    assert.ok(!page.classList.contains('rp-devmode'));
    assert.ok(d.querySelector('.rp-tab[data-tab="journal"]').classList.contains('rp-dev'));
    // outils de développement : export et réglages statistiques du calibrage ; la langue est un réglage de base
    assert.ok(d.getElementById('rpCalExport').closest('.rp-dev'), 'export du jeu de calibrage : développeur');
    assert.equal(d.querySelector('[data-fields="calib"]').closest('[data-level]').getAttribute('data-level'), '3', 'réglages statistiques du calibrage : expert (des réglages, pas un outil)');
    assert.ok(!d.getElementById('rpCalStart').closest('.rp-dev') && !d.getElementById('rpCalMethod').closest('.rp-dev'), 'lancer et choisir la méthode : avancé');
    assert.ok(!d.getElementById('rp_c_Language').closest('details') && !d.getElementById('rp_c_Language').closest('.rp-dev'), 'langue : de base');
    for (const t of ['moteur', 'calibrage']) {
        const tab = d.querySelector('.rp-tab[data-tab="' + t + '"]');
        assert.ok(!tab.classList.contains('rp-dev'), t + ' : pas un outil de développement');
        assert.equal(tab.getAttribute('data-level'), '2', t + ' : niveau avancé');
    }
    assert.ok(!d.querySelector('.rp-tab[data-tab="general"]').classList.contains('rp-dev'));
    assert.ok(d.getElementById('rpPreviewSourcesBox').classList.contains('rp-dev'));
    const dev = d.getElementById('rpDev');
    dev.checked = true; dev.dispatchEvent(new w.Event('change', { bubbles: true }));
    assert.ok(page.classList.contains('rp-devmode'));
    d.querySelector('.rp-tab[data-tab="journal"]').click();
    assert.ok(d.querySelector('.rp-pane[data-pane="journal"]').classList.contains('on'));
    dev.checked = false; dev.dispatchEvent(new w.Event('change', { bubbles: true }));
    assert.ok(d.querySelector('.rp-pane[data-pane="etat"]').classList.contains('on'), 'onglet caché quitté');
    assert.ok(shown('.rp-tab[data-tab="general"]'));
});

await test('journal : entrées ajoutées en texte brut, curseur suivi, filtre de niveau', async () => {
    const calls = [];
    const chunks = [
        { cursor: 'log_1.log|10', file: 'log_1.log', entries: [
            { t: '18:00:00', l: 'INF', c: 'Jellyfin.Plugin.RecoPlus.Service.RecoWorker', m: 'Reco+ : recalcul <img src=x onerror=alert(1)>' },
            { t: '18:00:01', l: 'ERR', c: 'Jellyfin.Plugin.RecoPlus.Service.RecoService', m: 'échec' } ] },
        { cursor: 'log_1.log|20', file: 'log_1.log', entries: [{ t: '18:00:02', l: 'WRN', c: 'X.Y', m: 'attention' }] },
    ];
    const { d, w } = await open(cfg, { '/RecoPlus/Logs': (o) => { calls.push(o.url); return o.url.includes('cursor=') ? chunks[1] : chunks[0]; } });
    await wait(50);
    // ici, ce sont les clics qui interrogent le journal : la minuterie de la page (toutes les 2 s) tomberait entre deux
    // clics si la machine est lente et ajouterait un morceau de journal (test instable)
    for (let i = 1; i < 1000; i++) { w.clearInterval(i); }
    const dev = d.getElementById('rpDev'); dev.checked = true; dev.dispatchEvent(new w.Event('change', { bubbles: true }));
    d.querySelector('.rp-tab[data-tab="journal"]').click();
    await wait(50);
    const box = d.getElementById('rpLog');
    assert.equal(box.querySelectorAll('img').length, 0, 'aucun HTML interprété');
    assert.equal(box.children.length, 2);
    assert.match(box.children[0].textContent, /RecoWorker Reco\+ : recalcul <img/);
    d.querySelector('.rp-tab[data-tab="journal"]').click();
    await wait(50);
    assert.equal(box.children.length, 3);
    const lvl = d.getElementById('rpLogLevel'); lvl.value = 'WRN'; lvl.dispatchEvent(new w.Event('change', { bubbles: true }));
    const visible = [...box.children].filter((x) => !x.classList.contains('rp-hidden')).map((x) => x.querySelector('b').textContent.trim());
    assert.deepEqual(visible, ['ERR', 'WRN']);
    assert.match(d.getElementById('rpLogState').textContent, /log_1\.log — 3 entrées/);
    assert.ok(calls[1].includes('cursor=log_1.log%7C10'), 'curseur renvoyé');
});

await test('calibrage : chemin de chaque méthode (historique / validation croisée), étape retenue marquée', async () => {
    const st = JSON.parse(JSON.stringify(status));
    st.calibration = { running: false, progress: 100, at: '2026-10-21T12:00:00Z', report: {
        current: { gain: 0.25, hit10: 0.2, hit20: 0.3, events: 144, accounts: 15 }, proposed: { gain: 0.25, hit10: 0.2, hit20: 0.3 },
        cvDelta: 0, ciLow: 0, ciHigh: 0, recommended: false, verdict: 'on garde l\'actuel', method: 'Coordinate', steps: [],
        methods: [{ method: 'Coordinate', name: 'Recherche par curseurs', gain: 0.25, cvDelta: 0, ciLow: 0, ciHigh: 0, sufficiency: 'insuffisant', recommended: false, noChange: true,
                    fitPath: [0, 0.01, 0.03], cvPath: [0, -0.002, -0.008], picked: 0 }] } };
    const { w, d } = await open(cfg);
    const ajax = w.ApiClient.ajax;
    w.ApiClient.ajax = (o) => (o.url.split('?')[0] === '/RecoPlus/Status' ? Promise.resolve(st) : ajax(o));
    w.document.querySelector('#RecoPlusConfigPage').dispatchEvent(new w.Event('pageshow'));
    await wait(80);
    const rep = d.getElementById('rpCalReport');
    assert.match(rep.textContent, /aucune étape ne tient en validation croisée/);
    const det = rep.querySelector('details');
    assert.match(det.querySelector('summary').textContent, /2 étapes, retenue : aucune/);
    const rows = [...det.querySelectorAll('tr')].map((tr) => [...tr.children].map((c) => c.textContent));
    assert.deepEqual(rows, [['Étape', 'Sur l\'historique', 'Validation croisée'], ['actuel ◀', '+0,0 %', '+0,0 %'], ['1', '+4,0 %', '-0,8 %'], ['2', '+12,0 %', '-3,2 %']]);
});

await test('calibrage : écarts en %, méthode sans changement signalée, application non recommandée confirmée à part', async () => {
    const st = JSON.parse(JSON.stringify(status));
    st.calibration = { running: true, progress: 21.6, at: '2026-10-20T12:00:00Z', report: {
        current: { gain: 0.25, hit10: 0.2, hit20: 0.3, events: 155, accounts: 13 }, proposed: { gain: 0.251, hit10: 0.2, hit20: 0.3 },
        cvDelta: 0.00075, ciLow: 0.0000, ciHigh: 0.002, recommended: false, verdict: 'négligeable', method: 'ChoiceModel', steps: [],
        methods: [{ method: 'ChoiceModel', name: 'Modèle de choix appris', gain: 0.251, cvDelta: 0.00075, ciLow: 0, ciHigh: 0.002, sufficiency: 'suffisant', recommended: false, noChange: false },
                  { method: 'Neural', name: 'Réseau de neurones (expérimental)', gain: 0.25, cvDelta: 0, ciLow: 0, ciHigh: 0, sufficiency: 'insuffisant', recommended: false, noChange: true }] } };
    const { w, d } = await open(cfg);
    const ajax = w.ApiClient.ajax;
    w.ApiClient.ajax = (o) => (o.url.split('?')[0] === '/RecoPlus/Status' ? Promise.resolve(st) : ajax(o));
    w.document.querySelector('#RecoPlusConfigPage').dispatchEvent(new w.Event('pageshow'));
    await wait(80);
    const t = d.getElementById('rpCalReport').textContent;
    assert.match(t, /calcul précédent/);
    assert.match(t, /\+0,3 %/);
    assert.match(t, /aucun changement appris/);
    assert.ok(!/\+0\.0008/.test(t), 'pas de valeur brute');
});

await test('le choix de niveau est un menu de Jellyfin comme les autres (couleurs du thème, liste ouverte comprise)', async () => {
    // menu nu : options blanc sur blanc (1.1.1), puis couleurs du système qui détonnaient dans le thème sombre (1.1.2)
    const { d } = await open(cfg);
    const sel = d.getElementById('rpLevel');
    assert.equal(sel.getAttribute('is'), 'emby-select');
    assert.ok(sel.closest('.selectContainer'));
    assert.doesNotMatch(HTML, /CanvasText/);
});

await test('pays des comptes : code inconnu signalé sans griser le champ ; sans Seerr ni origine des titres, réglages de pays grisés avec la raison', async () => {
    const { d } = await open({ ...cfg, Engine: { ...cfg.Engine, WOrigin: 0.1, OriginPrior: 2 } }, { '/RecoPlus/Status': { ...status, countries: ['BE', 'FR', 'GB'] } });
    await wait(50);
    const region = d.getElementById('rp_c_Region');
    const note = () => region.closest('.rp-field').querySelector('.rp-badcode');
    region.value = 'UK'; region.dispatchEvent(new d.defaultView.Event('input', { bubbles: true }));
    assert.match(note().textContent, /UK/);
    assert.equal(region.disabled, false, 'à corriger : pas grisé');
    region.value = 'gb'; region.dispatchEvent(new d.defaultView.Event('input', { bubbles: true }));
    assert.ok(note().classList.contains('rp-hidden'));
    // pays fixé pour tous : le pays de repli ne sert plus
    assert.ok(d.getElementById('rp_c_RegionFallback').closest('.rp-field').classList.contains('rp-off'));
    const seerr = d.getElementById('rp_c_SeerrEnabled'); seerr.checked = false; seerr.dispatchEvent(new d.defaultView.Event('change', { bubbles: true }));
    // sans Seerr, le pays sert encore à l'origine des titres (facteur actif) : réglable ; facteur coupé aussi : grisé
    assert.equal(region.disabled, false, 'origine des titres : le pays sert encore');
    const origin = d.getElementById('rp_e_WOrigin_on'); origin.checked = false; origin.dispatchEvent(new d.defaultView.Event('change', { bubbles: true }));
    assert.match(region.closest('.rp-field').querySelector('.rp-why').textContent, /Origine du titre/);
});

await test('état : la tuile des rangées d\'accueil dit leur nombre, la liste entière au survol', async () => {
    const hss = '12 rangées déclarées (Pour toi · Tendances · Populaires) — à choisir et ordonner dans la configuration de Home Screen Sections';
    const { d } = await open(cfg, { '/RecoPlus/Status': { ...status, hss } });
    await wait(50);
    const tile = [...d.querySelectorAll('.rp-kpi')].find((x) => x.querySelector('span').textContent === 'Rangées d\'accueil');
    assert.equal(tile.querySelector('b').textContent, '12 rangées déclarées');
    assert.equal(tile.querySelector('b').getAttribute('title'), hss);
});

const EN = JSON.parse(readFileSync(join(root, 'src/RecoPlus.Engine/english.json'), 'utf8'));

// textes français de la page : nœuds texte et attributs du HTML, champs F, littéraux t('…') / tf('…'), tables de libellés
function pageTexts() {
    const keys = new Set();
    const add = (x, raw) => { x = raw ? String(x) : String(x).trim(); if (x && /[A-Za-zÀ-ÿ]/.test(x)) keys.add(x); };
    const dom = pageWithoutCode();
    const doc = dom.window.document;
    const walker = doc.createTreeWalker(doc.body, dom.window.NodeFilter.SHOW_TEXT);
    let n; while ((n = walker.nextNode())) add(n.nodeValue);
    doc.querySelectorAll('[title],[placeholder],[aria-label],[data-tpl]').forEach((e) => ['title', 'placeholder', 'aria-label', 'data-tpl'].forEach((a) => e.getAttribute(a) && add(e.getAttribute(a))));
    const js = PAGE_SCRIPT;
    const unq = (x) => x.replace(/\\'/g, "'");
    for (const f of fieldsOf(HTML)) { add(unq(f.label)); add(unq(f.tip)); if (f.type.startsWith('enum:')) unq(f.type).slice(5).split(',').forEach((o) => add(o.split('=')[1])); }
    for (const m of js.matchAll(/^\s*\['\w+',[^\n]*'[cel]',\s*'((?:[^'\\]|\\.)*)'/gm)) add(unq(m[1]));
    for (const m of js.matchAll(/\bt[f]?\(\s*'((?:[^'\\]|\\.)*)'/g)) add(unq(m[1]), true);
    for (const m of js.matchAll(/\bt[f]?\(\s*[^()']*\?\s*'((?:[^'\\]|\\.)*)'\s*:\s*'((?:[^'\\]|\\.)*)'/g)) { add(unq(m[1]), true); add(unq(m[2]), true); }
    for (const m of js.matchAll(/\[[\d.]+, '((?:[^'\\]|\\.)*)'\]/g)) add(unq(m[1]));
    for (const m of js.match(/var SOURCE_NAMES = \{([^}]*)\}/)[1].matchAll(/'((?:[^'\\]|\\.)*)'/g)) add(unq(m[1]));
    return keys;
}

await test('par défaut, chaque rangée mélange bibliothèque et Seerr (serveur et page d\'accord)', async () => {
    const cs = readFileSync(join(root, 'src/Jellyfin.Plugin.RecoPlus/Configuration/PluginConfiguration.cs'), 'utf8');
    const rows = ['SourcePourToi', 'SourceNouveautes', 'SourceParceQue', 'SourceFilms', 'SourceTendances', 'SourcePopulaires'];
    for (const k of rows) {
        assert.match(cs, new RegExp('RowSource ' + k + ' \\{ get; set; \\} = RowSource\\.Mix;'), k + ' côté serveur');
        assert.match(HTML, new RegExp("\\['" + k + "',[^\\n]*'c', 'mélange'\\]"), k + ' : défaut affiché');
    }
});

await test('calibrage : méthode par défaut = modèle de choix appris (rapide), pas automatique', async () => {
    const cs = readFileSync(join(root, 'src/Jellyfin.Plugin.RecoPlus/Configuration/PluginConfiguration.cs'), 'utf8');
    assert.match(cs, /CalibrationMethod CalibrationMethod \{ get; set; \} = CalibrationMethod\.ChoiceModel;/);
    const c = JSON.parse(JSON.stringify(cfg)); delete c.CalibrationMethod;
    const { d } = await open(c);
    await wait(30);
    assert.equal(d.getElementById('rpCalMethod').value, 'ChoiceModel');
    assert.equal(d.getElementById('rpCalMethod').options[0].value, 'ChoiceModel');
});

await test('langue : chaque texte de la page a sa traduction anglaise (mêmes paramètres)', async () => {
    const keys = pageTexts();
    assert.ok(keys.size > 400, 'textes trouvés : ' + keys.size);
    const missing = [...keys].filter((k) => !EN[k]);
    assert.deepEqual(missing, []);
    for (const k of keys) {
        const ph = (x) => [...new Set((x.match(/\{[\w:]+\}/g) || []).map((p) => (p === '{title}' ? '{titre}' : p)))].sort().join();
        assert.equal(ph(EN[k]), ph(k), 'paramètres : ' + k);
    }
    // tout littéral français du script (hors commentaires, champs F et classes CSS) passe par le dictionnaire
    const js = PAGE_SCRIPT.replace(/^\s*\/\/.*$/gm, '').replace(/\s\/\/ [^'\n]*$/gm, '');
    const body = js.replace(/var F = \[[\s\S]*?\n\s*\];/, '');
    const stray = [...body.matchAll(/'((?:[^'\\\n]|\\.)*)'/g)].map((m) => m[1].replace(/\\'/g, "'"))
        .filter((x) => /[a-zà-ÿ]{2,}[ '’][a-zà-ÿ«»]|[à-ÿ]/i.test(x) && !EN[x] && !/^(rp-|use strict|Playback Reporting)/.test(x));
    assert.deepEqual(stray, [], 'textes du script hors dictionnaire');
    // une option de liste sans libellé (virgule dans un libellé) donnerait « undefined »
    for (const f of fieldsOf(HTML).filter((x) => x.type.startsWith('enum:'))) {
        for (const o of f.type.slice(5).split(',')) { assert.equal(o.split('=').length, 2, f.key + ' : option mal formée « ' + o + ' »'); }
    }
});

await test('liens du projet en tête de page : documentation dans la langue de la page, nouvel onglet', async () => {
    const R = 'https://github.com/crocodile13/jellyfin-plugin-recoplus';
    const fr = await open(cfg);
    await wait(50);
    const links = [...fr.d.querySelectorAll('.rp-links a')];
    assert.deepEqual(links.map((a) => a.textContent), ['Documentation', 'Signaler un problème', 'GitHub']);
    assert.deepEqual(links.map((a) => a.getAttribute('href')), [R + '/wiki/Accueil-fr', R + '/issues/new?template=bug_report.yml', R]);
    assert.ok(links.every((a) => a.target === '_blank' && /noopener/.test(a.rel)));
    const en = await open({ ...cfg, Language: 'English' }, { '/RecoPlus/I18n': { lang: 'en', dict: EN } });
    await wait(50);
    assert.deepEqual([...en.d.querySelectorAll('.rp-links a')].map((a) => [a.textContent, a.getAttribute('href')]),
        [['Documentation', R + '/wiki'], ['Report a problem', R + '/issues/new?template=bug_report.yml'], ['GitHub', R]]);
});

await test('langue : page en anglais (réglage ou langue de Jellyfin), textes du serveur demandés en anglais', async () => {
    // textes d'état : rendus par le serveur dans la langue demandée
    const st = { ...status, secrets: { seerrApiKey: 'not set', webhookUrl: 'not set', webhookToken: 'not set' } };
    const { d, calls } = await open({ ...cfg, Language: 'English' }, { '/RecoPlus/I18n': { lang: 'en', dict: EN }, '/RecoPlus/Status': st });
    await wait(50);
    const ui = d.querySelector('.content-primary');
    assert.equal(d.querySelector('.rp-tab[data-tab="general"]').textContent, 'General');
    assert.equal(d.querySelector('#rpRecompute span').textContent, 'Recompute now');
    assert.match(d.getElementById('rp_c_Enabled').closest('label').textContent, /Plugin enabled/);
    assert.equal(d.getElementById('rp_c_HssSectionTitle').getAttribute('placeholder'), 'For you');
    assert.equal(d.getElementById('rp_c_SourceFilms').closest('.rp-field').querySelector('label').textContent, 'Content');
    assert.deepEqual([...d.getElementById('rp_c_KindTendances').options].map((o) => o.textContent), ['movies and series', 'movies only', 'series only', 'as 2 rows']);
    const k = d.getElementById('rp_c_KindParceQue'); k.value = 'Split'; k.dispatchEvent(new d.defaultView.Event('change', { bubbles: true }));
    assert.equal(d.getElementById('rp_c_TitleParceQueFilms').placeholder, 'Because you liked {title}: movies');
    assert.equal(d.getElementById('rp_e_Mmr').closest('.rp-factor').querySelector('.rp-mult').textContent, '×1.00 · normal');
    assert.deepEqual([...d.getElementById('rp_c_Language').options].map((o) => o.textContent), ["Jellyfin's", 'French', 'English', 'Deutsch', 'Español']);
    // plus aucun texte de la page resté en français
    const fr = [];
    const walker = d.createTreeWalker(ui, d.defaultView.NodeFilter.SHOW_TEXT, { acceptNode: (x) => (x.parentNode.nodeName === 'SCRIPT' || x.parentNode.nodeName === 'STYLE' ? 2 : 1) });
    let n; while ((n = walker.nextNode())) { const k = n.nodeValue.trim(); if (k && EN[k] && EN[k] !== k) fr.push(k); }
    ui.querySelectorAll('[title],[placeholder],[aria-label]').forEach((e) => ['title', 'placeholder', 'aria-label'].forEach((a) => { const v = e.getAttribute(a); if (v && EN[v] && EN[v] !== v) fr.push(v); }));
    assert.deepEqual(fr, []);
    const left = (ui.textContent.match(/.{0,60}(Sans effet|Par défaut :|Valeur évaluée).{0,60}/g) || []);
    assert.deepEqual(left, [], 'texte composé resté en français');
    // chaque appel à l'API porte la langue de la page
    assert.ok(calls.filter((u) => !u.startsWith('/RecoPlus/I18n')).every((u) => /[?&]lang=en(&|$)/.test(u)), calls.join(' '));
});

await test('langue : page en allemand (dictionnaire complété par l\'anglais côté serveur), virgule décimale, rien en français', async () => {
    const DE = JSON.parse(readFileSync(join(root, 'src/RecoPlus.Engine/german.json'), 'utf8'));
    const dict = { ...EN, ...DE };
    const st = { ...status, secrets: { seerrApiKey: 'nicht gesetzt', webhookUrl: 'nicht gesetzt', webhookToken: 'nicht gesetzt' } };
    const { d, calls } = await open({ ...cfg, Language: 'German' }, { '/RecoPlus/I18n': { lang: 'de', dict }, '/RecoPlus/Status': st });
    await wait(50);
    const ui = d.querySelector('.content-primary');
    assert.equal(d.querySelector('.rp-tab[data-tab="general"]').textContent, 'Allgemein');
    assert.equal(d.querySelector('#rpRecompute span').textContent, 'Jetzt neu berechnen');
    assert.match(d.getElementById('rp_c_Enabled').closest('label').textContent, /Plugin aktiv/);
    assert.equal(d.getElementById('rp_c_HssSectionTitle').getAttribute('placeholder'), 'Für dich');
    assert.equal(d.getElementById('rp_e_Mmr').closest('.rp-factor').querySelector('.rp-mult').textContent, '×1,00 · normal', 'virgule décimale');
    const k = d.getElementById('rp_c_KindParceQue'); k.value = 'Split'; k.dispatchEvent(new d.defaultView.Event('change', { bubbles: true }));
    assert.equal(d.getElementById('rp_c_TitleParceQueFilms').placeholder, 'Weil du {title} mochtest: Filme');
    assert.equal(d.getElementById('rp_c_ExtendedBoldness_lbl').textContent.length > 0, true);
    const fr = [];
    const walker = d.createTreeWalker(ui, d.defaultView.NodeFilter.SHOW_TEXT, { acceptNode: (x) => (x.parentNode.nodeName === 'SCRIPT' || x.parentNode.nodeName === 'STYLE' ? 2 : 1) });
    let n; while ((n = walker.nextNode())) { const t = n.nodeValue.trim(); if (t && DE[t] && DE[t] !== t) fr.push(t); }
    ui.querySelectorAll('[title],[placeholder],[aria-label]').forEach((e) => ['title', 'placeholder', 'aria-label'].forEach((a) => { const v = e.getAttribute(a); if (v && DE[v] && DE[v] !== v) fr.push(v); }));
    assert.deepEqual(fr, []);
    assert.ok(calls.filter((u) => !u.startsWith('/RecoPlus/I18n')).every((u) => /[?&]lang=de(&|$)/.test(u)), calls.join(' '));
});

await test('état : effet des recommandations (taux par rangée et par place, part des lectures, sans recul)', async () => {
    const c = (p7, s7, p30, f30) => ({ Proposed7: p7, Started7: s7, Proposed30: p30, Finished30: f30, StartRate: p7 ? s7 / p7 : null, FinishRate: p30 ? f30 / p30 : null });
    const Measure = { All: c(40, 6, 10, 2), ByRow: { PourToi: c(30, 5, 10, 2), ParceQue: c(10, 1, 0, 0) }, ByPosition: { '1-5': c(20, 4, 5, 1), '21+': c(20, 2, 5, 1) }, RecentStarts: 8, RecentFromReco: 3, RecentShare: 0.375, Days: 35.5 };
    const st = { ...status, engine: { UsersWithRecs: 1, Measure } };
    const { d } = await open(cfg, { '/RecoPlus/Status': st });
    await wait(50);
    const rows = [...d.querySelectorAll('#rpMeasure tr')].map((tr) => [...tr.children].map((x) => x.textContent));
    assert.deepEqual(rows[0], ['Groupe', 'Commencés sous 7 j', 'Finis sous 30 j']);
    assert.deepEqual(rows[1], ['Toutes rangées', '15,0 % (40)', '20,0 % (10)']);
    assert.deepEqual(rows.slice(2).map((r) => r[0]), ['Pour toi', 'Parce que tu as aimé …', 'Places 1-5', 'Places 21+']);
    assert.equal(rows[3][2], '—');                                     // pas encore de recul à 30 j
    assert.match(d.getElementById('rpMeasure').textContent, /: 8, dont 3 proposées peu avant \(37,5 %\)\. Recul : 35,5 j/);

    const en = await open({ ...cfg, Language: 'English' }, { '/RecoPlus/I18n': { lang: 'en', dict: EN }, '/RecoPlus/Status': st });
    await wait(50);
    assert.match(en.d.getElementById('rpMeasure').textContent, /All rows.*15\.0 ?% \(40\).*Because you liked …/);

    const empty = await open(cfg, { '/RecoPlus/Status': { ...status, engine: { Measure: { All: c(0, 0, 0, 0), ByRow: {}, ByPosition: {}, RecentStarts: 0, RecentFromReco: 0, RecentShare: null, Days: 2 } } } });
    await wait(50);
    assert.match(empty.d.getElementById('rpMeasure').textContent, /Pas encore assez de recul \(2 j\)/);
    const none = await open(cfg);
    await wait(50);
    assert.equal(none.d.getElementById('rpMeasure').textContent, 'Disponible après le prochain calcul.');
});

await test('langue : sans dictionnaire (serveur injoignable ou français), la page reste en français', async () => {
    const { d } = await open(cfg, { '/RecoPlus/I18n': { lang: 'fr', dict: {} } });
    assert.equal(d.querySelector('.rp-tab[data-tab="general"]').textContent, 'Général');
    assert.equal(d.getElementById('rp_c_HssSectionTitle').getAttribute('placeholder'), 'Pour toi');
});

await test('audace des découvertes : le curseur règle les filtres de l\'exploration, « réglée à la main » sinon', async () => {
    const base = { ...cfg, ExtendedBoldness: 50, ExtendedMinVotes: 500, ExtendedMinRating: 7.5, ExtendedGemGenres: 3, ExtendedNoise: 0.3 };
    const { d, saved } = await open(base);
    await wait(50);
    const lbl = () => d.getElementById('rp_c_ExtendedBoldness_lbl').textContent;
    const v = (k) => d.getElementById('rp_c_' + k).value;
    const slide = (x) => { const r = d.getElementById('rp_c_ExtendedBoldness'); r.value = String(x); r.dispatchEvent(new d.defaultView.Event('input', { bubbles: true })); };
    assert.equal(lbl(), 'équilibrée', 'milieu = valeurs par défaut');
    slide(0);
    assert.deepEqual([v('ExtendedMinVotes'), v('ExtendedMinRating'), v('ExtendedGemGenres'), v('ExtendedNoise')], ['2000', '7.8', '1', '0.1']);
    assert.equal(lbl(), 'prudente');
    slide(100);
    assert.deepEqual([v('ExtendedMinVotes'), v('ExtendedMinRating'), v('ExtendedGemGenres'), v('ExtendedNoise')], ['100', '7', '6', '0.6']);
    assert.equal(lbl(), 'aventureuse');
    slide(75);
    assert.equal(v('ExtendedMinVotes'), '200', 'votes : échelle logarithmique, arrondis au pas');
    const mv = d.getElementById('rp_c_ExtendedMinVotes');
    mv.value = '1000';
    mv.dispatchEvent(new d.defaultView.Event('input', { bubbles: true }));
    assert.equal(lbl(), 'réglée à la main');
    d.getElementById('rpForm').requestSubmit();
    await wait(50);
    assert.equal(saved.length, 1);
    assert.equal(saved[0].ExtendedBoldness, 75);
    assert.equal(saved[0].ExtendedMinVotes, 1000);
    assert.equal(saved[0].ExtendedNoise, 0.45);
});

await test('enregistrer : un champ réactivé ou écrit par le calibrage ne bloque jamais (ticket #44)', async () => {
    // configuration telle que le serveur l'envoie : nouveautés hors bibliothèque à 365 j, mode étendu coupé ; puis des
    // valeurs du moteur écrites par la recherche par curseurs (hors du pas des champs)
    const base = { ...cfg, ExtendedEnabled: false, SourceNouveautes: 'Mix', RowNewReleasedDays: 365, Engine: { ...cfg.Engine, HalfLifeDays: 54.04, GateTop: 32, RecencyFloor: 0.137 } };
    const { d, saved } = await open(base);
    await wait(50);
    const box = d.getElementById('rp_c_ExtendedEnabled');
    box.checked = true;
    box.dispatchEvent(new d.defaultView.Event('change', { bubbles: true }));
    assert.equal(d.getElementById('rp_c_RowNewReleasedDays').disabled, false);
    d.getElementById('rpForm').requestSubmit();                       // vraie soumission : validation du navigateur comprise
    await wait(50);
    assert.equal(saved.length, 1, 'la configuration doit être enregistrée');
    assert.equal(saved[0].ExtendedEnabled, true);
    assert.equal(saved[0].RowNewReleasedDays, 365);
    assert.equal(saved[0].Engine.HalfLifeDays, 54.04);
    assert.equal(saved[0].Engine.GateTop, 32);
});

await test('chaque valeur par défaut d\'un champ numérique respecte ses bornes et son pas', async () => {
    const F = (0, eval)(HTML.match(/var F = (\[[\s\S]*?\n\s*\]);/)[1]);
    const defaults = {};
    for (const file of ['src/Jellyfin.Plugin.RecoPlus/Configuration/PluginConfiguration.cs', 'src/RecoPlus.Engine/Settings.cs', 'src/RecoPlus.Engine/ListPolicy.cs']) {
        for (const m of readFileSync(join(root, file), 'utf8').matchAll(/public\s+(?:int|double)\??\s+(\w+)\s*\{\s*get;\s*set;\s*\}(?:\s*=\s*([^;]+);)?/g)) {
            defaults[m[1]] = m[2] === undefined ? 0 : Number(m[2].replace(/_/g, ''));
        }
    }
    const bad = [];
    for (const [key, , type, , step, min, max] of F) {
        if (type !== 'int' && type !== 'num') { continue; }
        const v = defaults[key];
        if (v === undefined || Number.isNaN(v)) { continue; }
        const q = (v - min) / step;
        if (v < min || v > max || Math.abs(q - Math.round(q)) > 1e-9) { bad.push(`${key}=${v} (min ${min}, max ${max}, pas ${step})`); }
    }
    assert.deepEqual(bad, []);
});

await test('charte : une forme par sorte de réglage (part = curseur, nombre = champ), libellés visibles, listes triées', async () => {
    const users3 = [{ id: 'c'.repeat(32), name: 'Zoé', ready: true }, { id: 'a'.repeat(32), name: 'alice', ready: true }, { id: 'b'.repeat(32), name: 'Émile', ready: true }];
    const { d } = await open(cfg, { '/RecoPlus/Status': { ...status, users: users3 } });
    await wait(80);
    // une part ou un dosage borné entre 0 et 1 n'est jamais un champ numérique
    const numbers = [...d.querySelectorAll('#RecoPlusConfigPage input[type=number]')];
    const bounded = numbers.filter((i) => i.min !== '' && i.max !== '' && +i.min >= 0 && +i.max <= 1);
    assert.deepEqual(bounded.map((i) => i.id), [], 'part en champ numérique');
    // chaque curseur d'une part affiche sa valeur, en pourcentage
    const sliders = [...d.querySelectorAll('.rp-slider input[type=range]')].filter((r) => d.getElementById(r.id + '_val'));
    assert.ok(sliders.length >= 20, 'parts en curseurs : ' + sliders.length);
    sliders.forEach((r) => assert.match(d.getElementById(r.id + '_val').textContent, /^\d+ %$/, r.id));
    // chaque liste déroulante a un libellé visible (la flèche de Jellyfin se place sous lui), jamais un libellé caché
    [...d.querySelectorAll('#RecoPlusConfigPage select')].forEach((sel) => {
        const lab = d.querySelector('label[for="' + sel.id + '"]') || sel.closest('label');
        assert.ok(lab && !lab.closest('.rp-vh') && !lab.classList.contains('rp-vh') && lab.textContent.trim(), 'libellé visible : ' + sel.id);
    });
    assert.equal(d.querySelectorAll('.rp-vh').length, 0, 'aucun libellé caché');
    // comptes : ordre alphabétique (sans tenir compte de la casse ni des accents), nom complet au survol
    const names = [...d.querySelectorAll('#rp_c_ExcludedUsers label')].map((l) => l.title);
    assert.deepEqual(names, ['alice', 'Émile', 'Zoé']);
    assert.deepEqual([...d.querySelectorAll('#rpPreviewUser option')].map((o) => o.textContent), ['alice', 'Émile', 'Zoé']);
    // mode développeur : une case de la boîte Diagnostic, en bas de l'onglet État, pas dans la barre des onglets
    assert.ok(d.getElementById('rpDev').closest('.rp-pane[data-pane="etat"] .rp-diag'));
    assert.ok(!d.getElementById('rpDev').closest('.rp-tabs'));
});

await test('charte : les réglages fins d\'un facteur sont sous lui et se grisent avec lui ; un curseur garde sa valeur tant qu\'on n\'y touche pas', async () => {
    const { d, w, saved } = await open({ ...cfg, Engine: { ...cfg.Engine, WCollab: 0.5, Shrink: 20, MinCommon: 2, RecencyFloor: 0.137 } });
    await wait(80);
    const cell = d.getElementById('rp_e_WCollab').closest('.rp-factorcell');
    assert.ok(cell.contains(d.getElementById('rp_e_Shrink')) && cell.contains(d.getElementById('rp_e_MinCommon')), '« vus ensemble » : ses réglages sous lui');
    assert.equal(d.getElementById('rp_e_Shrink').disabled, false);
    const on = d.getElementById('rp_e_WCollab_on'); on.checked = false; on.dispatchEvent(new w.Event('change', { bubbles: true }));
    assert.equal(d.getElementById('rp_e_Shrink').disabled, true, 'facteur coupé : ses réglages grisés');
    assert.match(d.getElementById('rp_e_Shrink').closest('.rp-field').textContent, /Vus ensemble/);
    on.checked = true; on.dispatchEvent(new w.Event('change', { bubbles: true }));
    // 0,137 n'est pas sur le pas du curseur (0,05) : affichée arrondie, enregistrée telle quelle
    assert.equal(d.getElementById('rp_e_RecencyFloor_val').textContent, '14 %');
    d.getElementById('rpForm').requestSubmit();
    await wait(50);
    assert.equal(saved.at(-1).Engine.RecencyFloor, 0.137, 'valeur gardée sans action de l\'utilisateur');
    assert.equal(saved.at(-1).Engine.Shrink, 20);
});

await test('niveaux : essentiel par défaut, avancé et expert dévoilent leurs réglages, valeurs cachées gardées à l\'enregistrement', async () => {
    const { d, w, saved } = await open({ ...cfg, Engine: { ...cfg.Engine, GateTop: 77 } });
    await wait(50);
    const page = d.getElementById('RecoPlusConfigPage');
    // visible au niveau courant : aucun ancêtre d'un niveau supérieur
    const shown = (e) => {
        const cur = +(['1', '2', '3'].find((n) => page.classList.contains('rp-lvl-' + n)) || 1);
        for (let n = e; n && n !== page; n = n.parentElement) { if (+(n.getAttribute('data-level') || 0) > cur) { return false; } }
        return true;
    };
    const level = (v) => { const sel = d.getElementById('rpLevel'); sel.value = v; sel.dispatchEvent(new w.Event('change', { bubbles: true })); };
    assert.ok(page.classList.contains('rp-lvl-1'), 'essentiel par défaut');
    assert.ok(shown(d.getElementById('rp_c_HssSectionTitle')) && shown(d.getElementById('rp_c_SeerrUrl')), 'titres des rangées, Seerr : essentiels');
    assert.ok(!shown(d.querySelector('.rp-tab[data-tab="moteur"]')) && !shown(d.getElementById('rp_l_RandomPercent')), 'moteur, hasard : cachés');
    level('2');
    assert.ok(shown(d.querySelector('.rp-tab[data-tab="moteur"]')) && shown(d.getElementById('rp_l_RandomPercent')), 'avancé : moteur et composition');
    assert.ok(!shown(d.getElementById('rp_e_Bm25K1')), 'BM25 : expert');
    level('3');
    assert.ok(shown(d.getElementById('rp_e_Bm25K1')) && shown(d.getElementById('rp_e_GateTop')));
    d.querySelector('.rp-tab[data-tab="moteur"]').click();
    level('1');
    assert.ok(d.querySelector('.rp-pane[data-pane="etat"]').classList.contains('on'), 'onglet devenu caché : retour à État');
    d.getElementById('rpForm').requestSubmit();
    await wait(50);
    assert.equal(saved[0].Engine.GateTop, 77, 'un réglage caché garde sa valeur');
});

await test('mise en route : ce qui manque est dit et se fait d\'un clic (rangées HSS, premier calcul, Seerr)', async () => {
    const posted = [];
    const st = { ...status, engine: { UsersWithRecs: 0 }, hssSetup: { Present: true, Enabled: false, InTable: 0, Declared: 7 }, seerrEnabled: false, seerrOk: false, checks: [] };
    const { d } = await open(cfg, { '/RecoPlus/Status': st, '/RecoPlus/HomeSections/Setup': (o) => { posted.push(o.url); return { added: 7, message: '7 rangées Reco+ ajoutées à Home Screen Sections' }; },
        '/RecoPlus/Recompute': (o) => { posted.push(o.url); return {}; } });
    await wait(80);
    assert.match(d.getElementById('rpHealthHead').textContent, /2 point\(s\) à regarder/);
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

await test('après Enregistrer : recalculer et voir l\'aperçu, qui s\'affiche à la fin du calcul', async () => {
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
    assert.ok(!d.getElementById('rpPreviewWait').classList.contains('rp-hidden'), 'calcul en cours annoncé');
    assert.equal(previews.length, 0);
    running = false; last = '2026-01-02T00:00:00Z';
    await wait(5600);   // le prochain état (toutes les 5 s) voit la fin du calcul
    assert.ok(d.getElementById('rpPreviewWait').classList.contains('rp-hidden'));
    assert.equal(previews.length, 1, 'aperçu affiché une fois le calcul fini');
});

console.log(failures ? `\n${failures} test(s) en échec` : '\ntous les tests passent');
process.exit(failures ? 1 : 0);
