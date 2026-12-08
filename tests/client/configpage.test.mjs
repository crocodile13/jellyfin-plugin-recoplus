// Tests de la page de configuration dans un DOM simulé : node tests/client/configpage.test.mjs (jsdom requis).
import assert from 'node:assert/strict';
import { JSDOM } from 'jsdom';
import { readdirSync } from 'node:fs';
import { join } from 'node:path';
import { test, wait, finish, repoText, track, ROOT } from './harness.mjs';

const HTML = repoText('src/Jellyfin.Plugin.RecoPlus/Web/configPage.html');
// bloc <script> de la page et page sans code, lus par l'analyseur HTML de jsdom (qui n'exécute rien par défaut), jamais par
// une expression régulière sur du HTML
const PAGE_SCRIPT = new JSDOM(HTML).window.document.querySelector('script').textContent;
// the page script is generated (tools/web.py) from ES modules: what the code says (the settings definitions, a literal)
// is read from those sources; what the page does is tested by running the generated page
const SRC_DIR = 'src/Jellyfin.Plugin.RecoPlus/Web/configPage';
const SRC = readdirSync(join(ROOT, SRC_DIR)).filter((f) => f.endsWith('.js')).sort().map((f) => repoText(SRC_DIR + '/' + f)).join('\n');
const UI_SCRIPT = repoText('src/Jellyfin.Plugin.RecoPlus/Web/ui.js');
// dictionaries keyed by the English text (the source language); FR also answers the page's language request by default,
// as a French server does. EN: French text → English text shown (contexts dropped), for tests that name a French text
const FR = JSON.parse(repoText('src/RecoPlus.Engine/french.json'));
const DE = JSON.parse(repoText('src/RecoPlus.Engine/german.json'));
const ES = JSON.parse(repoText('src/RecoPlus.Engine/spanish.json'));
const EN = Object.fromEntries(Object.entries(FR).map(([en, fr]) => [fr, en.replace(/\|[a-z-]+$/, '')]));
function pageWithoutCode() {
    const d = new JSDOM(HTML);
    d.window.document.querySelectorAll('script, style').forEach((e) => e.remove());
    return d;
}
const csProps = (file) => new Set([...repoText(file).matchAll(/public\s+[\w<>?.,\s]+?\s+(\w+)\s*\{\s*get;\s*set;/g)].map((m) => m[1]));
const PROPS = {
    c: csProps('src/Jellyfin.Plugin.RecoPlus/Configuration/PluginConfiguration.cs'),
    e: csProps('src/RecoPlus.Engine/Settings.cs'),
    l: csProps('src/RecoPlus.Engine/ListPolicy.cs'),
};

const users = [{ id: 'aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa', name: 'alice', ready: true }, { id: 'bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb', name: 'bob', ready: false }];
const status = { version: '1.0.3.0', engine: { UsersWithRecs: 1 }, alerts: [], checks: [], disabled: {}, hss: 'ok', secrets: { seerrApiKey: 'non défini', webhookUrl: 'non défini', webhookToken: 'non défini' }, calibration: {}, canRollback: false, users };

async function open(cfg, extra) {
    // extra.__url : page avec une adresse, donc un stockage local (sans adresse, jsdom n'en donne pas : la page s'en passe)
    const dom = new JSDOM(HTML, { runScripts: 'outside-only', pretendToBeVisual: true, ...(extra && extra.__url ? { url: extra.__url } : {}) });
    const w = track(dom.window);
    // extra.__storage : stockage local déjà rempli (une page rechargée dans le même navigateur)
    Object.entries((extra && extra.__storage) || {}).forEach(([k, v]) => w.localStorage.setItem(k, v));
    const saved = [], calls = [];
    const store = JSON.parse(JSON.stringify(cfg));
    w.Dashboard = { showLoadingMsg() {}, hideLoadingMsg() {}, alert(m) { throw new Error(m); }, processPluginConfigurationUpdateResult() {} };
    w.ApiClient = {
        getUrl: (p) => '/' + p,
        ajax: (o) => {
            const u = o.url.split('?')[0];
            calls.push(o.url);
            return Promise.resolve(extra && extra[u] !== undefined ? (typeof extra[u] === 'function' ? extra[u](o) : extra[u]) : u === '/RecoPlus/I18n' ? { lang: 'fr', dict: FR } : u === '/RecoPlus/Status' ? status : u === '/RecoPlus/Genres' ? ['Animation', 'Documentaire', 'Science-Fiction']
                : u === '/RecoPlus/Sections/Presets' ? JSON.parse(JSON.stringify(PRESETS))
                : u === '/RecoPlus/Sections/Blank' ? JSON.parse(JSON.stringify(BASE)) : {});
        },
        getPluginConfiguration: () => Promise.resolve(JSON.parse(JSON.stringify(store))),
        updatePluginConfiguration: (id, c) => { saved.push(JSON.parse(JSON.stringify(c))); return Promise.resolve({}); },
    };
    w.confirm = () => true;
    w.eval(UI_SCRIPT);   // ui.js, que la page charge d'abord (palette, champ à jetons)
    w.eval(PAGE_SCRIPT);
    const page = w.document.querySelector('#RecoPlusConfigPage');
    page.dispatchEvent(new w.Event('pageshow'));
    await page.__rpReady;           // langue chargée, page construite
    return { w, d: w.document, saved, calls };
}

function fieldsOf(html) {
    const src = html.match(/var F = \[([\s\S]*?)\n\s*\];/)[1];
    return [...src.matchAll(/^\s*\['(\w+)',\s*'((?:[^'\\]|\\.)*)',\s*'((?:[^'\\]|\\.)+)',\s*'((?:[^'\\]|\\.)*)',\s*[\d.]+,\s*[\d.]+,\s*[\d.]+,\s*'(\w+)',\s*'([cel])'/gm)]
        .map((m) => ({ key: m[1], label: m[2], type: m[3], tip: m[4], group: m[5], target: m[6] }));
}

// sections par défaut, comme le serveur les envoie (HomeSection.Presets, RecoPlus/Sections/Presets) : une section du
// classement avec ses valeurs par défaut, puis ce que chaque section préréglée change
const BASE = {
    Id: '', Enabled: true, Source: 'Ranking', Pins: false, List: 'Tendances', Window: 'Week', ListCount: 40, ReleasedDays: 60, LibraryThresholds: false, NewDays: 30,
    NewTopPercent: 100, DiversityPercent: 100, SeriesSeasonDays: 0, EraCorrection: 0, NewReleasedDays: 365, Ranking: 'Tmdb', QualityShare: 0.4, KeepShare: 0.7, Kind: 'Both', TitleMovies: '', TitleSeries: '', Genres: [], ExcludeGenres: [], People: [], Studios: [], Tags: [],
    Countries: [], Languages: [], Libraries: [], ExcludePeople: [], ExcludeStudios: [], ExcludeTags: [], ExcludeCountries: [], ExcludeLanguages: [],
    ExcludeLibraries: [], TopWindow: 0, TopRandomPercent: 0, TopMinMovies: 0, TopMinSeries: 0, YearMin: 0, YearMax: 0, MinRating: 0, MinPopularity: 0, MinVotesMovies: 0, MinVotesSeries: 0, MinTmdbRating: 0,
    TasteFloor: 0, OrderBy: 'Taste', TasteShare: 0.6, Rotation: 0, Anchored: false, SimilarityShare: 0.7, Content: 'Mix', MixMode: 'Interleave', MixEvery: 3,
    MinFree: 0, MaxFree: 0, DiscoverySlots: 0, Title: '', Size: 0, MinTitles: 0, RepeatPercent: 0,
};
const list = (id, taste, rot, pop, votes, rating, floor, more) => ({ Id: id, Source: 'List', List: id, TasteShare: taste, Rotation: rot, MinPopularity: pop, MinVotesMovies: votes,
    MinVotesSeries: Math.round(votes / 4), MinTmdbRating: rating, TasteFloor: floor, ...more });
const PRESETS = [{ Id: 'PourToi', Pins: true }, list('Tendances', 0.6, 0.3, 25, 0, 6, 0.3, { SeriesSeasonDays: 60 }), list('Populaires', 0.6, 0.6, 0, 1000, 6.5, 0.3, { ListCount: 80, EraCorrection: 0.5 }),
    list('Meilleurs', 0.4, 0.5, 0, 5000, 8, 0.2, { EraCorrection: 0.5 }),
    list('Sorties', 0.3, 0.3, 10, 100, 6.5, 0.1, { LibraryThresholds: true }), list('AVenir', 0.8, 0.3, 5, 0, 0, 0.5, { Content: 'Seerr' }),
    { Id: 'Nouveautes', Source: 'New', NewTopPercent: 25, MinTitles: 4 }, ...[1, 2, 3].map((i) => ({ Id: 'ParceQue' + i, Anchored: true, MinTitles: 6 })), { Id: 'Suite', Kind: 'Split' }]
    .map((x) => ({ ...JSON.parse(JSON.stringify(BASE)), ...x }));

const cfg = {
    Enabled: true, SeerrEnabled: true, ExtendedEnabled: true, SimilarPersonalization: 0.25, ExcludedUsers: ['bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb'],
    HomeSections: PRESETS, SectionsVersion: 1, NextCustomId: 1, RowSize: 20, RowRepeatMax: 3, SuggestionsSection: 'PourToi', MovieRecsSection: 'ParceQue',
    Engine: { HalfLifeDays: 90, Mmr: 0.3, Saga: true, Decay: 'Exponential' },
    Lists: { Window: 0, RandomPercent: 0, MinMovies: 0, MinSeries: 0, ExcludedGenres: ['documentaire', 'Western'], ExcludedTags: [], MinCommunityRating: 0, MinYear: 0 },
};

const sec = (d, id, key) => d.getElementById('rp_s_' + id + '_' + key);
const chipTexts = (d, id) => [...d.querySelectorAll('#rpSections .rp-section[data-id="' + id + '"] .rp-section-chips .rp-badge')].map((x) => x.textContent);
const toggleOf = (d, id) => d.querySelector('#rpSections .rp-section[data-id="' + id + '"] .rp-toggle');
const bodyOf = (d, id) => d.getElementById('rp_s_' + id + '_body');
const setv = (d, e, v, ev = 'change') => { e.value = v; e.dispatchEvent(new d.defaultView.Event(ev, { bubbles: true })); };
// champs à jetons : valeurs affichées, retrait par ×, frappe caractère par caractère puis Entrée
const chipsOf = (d, id) => [...d.getElementById(id + '_chips').querySelectorAll('.rp-chip > span')].map((x) => x.textContent);
function removeChip(d, id, label) {
    const b = [...d.getElementById(id + '_chips').querySelectorAll('.rp-chip-x')].find((x) => x.closest('.rp-chip').querySelector('span').textContent === label);
    assert.ok(b, 'jeton absent : ' + label);
    b.click();
}
function typeToken(d, id, text, key = 'Enter') {
    const w = d.defaultView, inp = d.getElementById(id);
    inp.focus();
    for (const ch of text) {
        inp.dispatchEvent(new w.KeyboardEvent('keydown', { key: ch, bubbles: true }));
        inp.value += ch;
        inp.dispatchEvent(new w.InputEvent('input', { bubbles: true, inputType: 'insertText', data: ch }));
    }
    if (key) { inp.dispatchEvent(new w.KeyboardEvent('keydown', { key, bubbles: true, cancelable: true })); }
}

await test('bulle d\'aide : au survol ou au clavier seulement, jamais retenue par le focus d\'un clic de souris', async () => {
    assert.match(HTML, /\.rp-tip:hover \.rp-bubble, #RecoPlusConfigPage \.rp-tip:focus-visible \.rp-bubble \{ display: block; \}/);
    assert.doesNotMatch(HTML, /\.rp-tip:focus \.rp-bubble/, 'le focus d\'un clic gardait la bulle ouverte');
});

await test('chaque réglage de la page existe côté serveur (aucune faute de nom)', async () => {
    const f = fieldsOf(SRC);
    assert.ok(f.length > 60, 'champs lus : ' + f.length);
    const missing = f.filter((x) => !['note', 'sep', 'blank'].includes(x.type) && !PROPS[x.target].has(x.key)).map((x) => x.target + ':' + x.key);
    assert.deepEqual(missing, []);
    const dup = f.map((x) => x.target + x.key).filter((k, i, a) => a.indexOf(k) !== i);
    assert.deepEqual(dup, []);
});

await test('chaque réglage a une aide au survol', async () => {
    const { d } = await open(cfg);
    await wait(50);
    const f = fieldsOf(SRC).filter((x) => !['users', 'sep', 'blank'].includes(x.type));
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
    const groups = new Set(fieldsOf(SRC).map((x) => x.group));
    for (const g of groups) { assert.ok(d.querySelector(`[data-fields="${g}"]`), 'groupe sans place : ' + g); }
    const bar = d.getElementById('rpSaveBar');
    d.querySelector('[data-tab="accueil"]').click();
    assert.equal(bar.style.display, '');
    d.querySelector('[data-tab="apercu"]').click();
    assert.equal(bar.style.display, 'none');
    // onglet Listes dissous : ses réglages sont dans l'onglet Accueil (communs) ou dans les sections
    assert.ok(!d.querySelector('[data-tab="listes"]') && !d.querySelector('[data-pane="listes"]'), 'plus d\'onglet Listes');
    void w;
});

// niveau d'affichage d'un réglage : le plus haut des data-level qui l'entourent (1 = essentiel)
const levelOf = (e) => { let l = 1; for (let x = e; x; x = x.parentElement) { l = Math.max(l, +(x.getAttribute && x.getAttribute('data-level') || 1)); } return l; };

await test('niveaux : rien de replié (le sélecteur de niveau suffit), chaque réglage fin à son niveau, à côté de ce qu\'il règle', async () => {
    const { d } = await open(cfg);
    assert.equal(d.querySelectorAll('details').length, 0, 'plus de menus dépliants : ils doublaient le sélecteur de niveau');
    assert.equal(levelOf(sec(d, 'PourToi', 'TopRandomPercent')), 2);
    assert.equal(levelOf(d.getElementById('rp_e_Bm25K1')), 3);
    assert.equal(levelOf(d.getElementById('rp_e_GateTop')), 3);
    // réglage fin dans la boîte de ce qu'il règle
    const box = (id) => d.getElementById(id).closest('.rp-box');
    const card0 = (e) => e.closest('.rp-section');
    assert.equal(card0(sec(d, 'PourToi', 'TopWindow')), card0(sec(d, 'PourToi', 'TopRandomPercent')), 'taille du haut de liste avec sa composition');
    assert.equal(box('rp_e_SagaMax'), box('rp_e_Saga'), 'regroupement thématique avec la règle de saga');
    assert.equal(levelOf(sec(d, 'PourToi', 'TopWindow')), 3);
    // filtres communs : essentiels, en tête des réglages communs ; diversité et sagas : avancées, au même endroit
    for (const id of ['rp_l_MinCommunityRating', 'rp_l_MinYear', 'rp_c_ProposeMarked', 'rp_l_ExcludedGenres', 'rp_l_ExcludedTags']) {
        assert.ok(d.getElementById(id).closest('.rp-common'), id);
        assert.equal(levelOf(d.getElementById(id)), 1, id);
    }
    for (const id of ['rp_e_Diversity', 'rp_e_Saga']) { assert.ok(d.getElementById(id).closest('.rp-common'), id); assert.equal(levelOf(d.getElementById(id)), 2, id); }
    assert.equal(levelOf(d.getElementById('rp_e_CalibrationStrength')), 3);
    assert.equal(d.getElementById('rp_c_ExtendedGemMinVotes').closest('.rp-src'), d.getElementById('rp_c_ExtendedGems').closest('.rp-src'), 'pépites : réglages sous leur source');
    assert.equal(levelOf(d.getElementById('rp_c_ExtendedGemMinVotes')), 3);
    const card = (id) => d.getElementById(id).closest('.rp-section');
    assert.equal(card('rp_s_Tendances_MinVotesMovies'), card('rp_s_Tendances_ListCount'), 'réglages d\'une liste du moment dans la carte de sa section');
    // chaque boîte a un titre
    for (const b of d.querySelectorAll('#rpForm .rp-box')) { assert.ok(b.querySelector('h3'), 'boîte sans titre : ' + b.innerHTML.slice(0, 80)); }
});

await test('aller-retour : comptes ignorés, genres exclus, nouveaux réglages de liste', async () => {
    const { d, w, saved } = await open(cfg);
    await wait(50);
    // comptes ignorés : un champ à jetons ; le compte enregistré (identifiant avec tirets) s'affiche sous son nom
    assert.deepEqual(chipsOf(d, 'rp_c_ExcludedUsers'), ['bob']);
    // « Western » n'est plus dans la bibliothèque mais reste exclu, et se retire ; un genre connu s'affiche sous son nom
    assert.deepEqual(chipsOf(d, 'rp_l_ExcludedGenres'), ['Documentaire', 'Western']);
    typeToken(d, 'rp_c_ExcludedUsers', 'ali', null);   // en cours de frappe : rien d'ajouté
    assert.deepEqual(chipsOf(d, 'rp_c_ExcludedUsers'), ['bob']);
    typeToken(d, 'rp_c_ExcludedUsers', 'ce');           // « alice » complet + Entrée : retenu par son identifiant
    removeChip(d, 'rp_l_ExcludedGenres', 'Western');
    // curseur déplacé comme par l'utilisateur (un curseur émet toujours « input »)
    const rnd = sec(d, 'PourToi', 'TopRandomPercent'); rnd.value = '10'; rnd.dispatchEvent(new w.Event('input', { bubbles: true }));
    setv(d, sec(d, 'PourToi', 'TopMinSeries'), '4', 'input');
    d.getElementById('rp_l_MinCommunityRating').value = '6.5';
    d.getElementById('rp_e_HalfLifeDays').value = '';
    d.getElementById('rpForm').dispatchEvent(new d.defaultView.Event('submit', { cancelable: true }));
    await wait(50);
    assert.equal(saved.length, 1);
    const s = saved[0];
    assert.deepEqual(s.ExcludedUsers, [users[1].id, users[0].id], 'identifiants, dans l\'ordre de saisie');
    assert.deepEqual(s.Lists.ExcludedGenres, ['documentaire'], 'valeur gardée telle qu\'enregistrée');
    const pt = s.HomeSections.find((x) => x.Id === 'PourToi');
    assert.equal(pt.TopRandomPercent, 10);
    assert.equal(pt.TopMinSeries, 4);
    assert.equal(s.Lists.RandomPercent, 0, 'plus réglée à l\'ancienne place');
    assert.equal(s.Lists.MinCommunityRating, 6.5);
    assert.equal(s.Engine.HalfLifeDays, 0, 'champ vidé → 0 (le serveur borne), jamais NaN');
    assert.equal(s.Engine.Mmr, 0.3, 'facteur inchangé');
});

await test('facteurs : toujours dans un conteneur à leur largeur, jamais dans une grille de trois colonnes', async () => {
    // une grille de trois colonnes est plus étroite que la ligne d'un facteur (case, curseur, valeur, aide) : son « ? »
    // débordait sur la cellule voisine (galerie du 7 décembre 2026, détection du pays et garde-fou)
    const { d } = await open(cfg);
    const rows = [...d.querySelectorAll('.rp-factor')];
    assert.ok(rows.length > 30, 'facteurs construits');
    const astray = rows.filter((r) => !r.closest('.rp-factors')).map((r) => r.querySelector('input[type=range]').id);
    assert.deepEqual(astray, [], 'facteurs hors de .rp-factors');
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
    Object.assign(c, { RowSize: 20, TrackImpressions: true });
    Object.assign(c.Engine, { Diversity: 'Personalized', WImpression: 0.4, WShortTerm: 0, CalibrationStrength: 0.5 });
    const { d, saved } = await open(c);
    await wait(50);
    assert.equal(d.getElementById('rp_e_Diversity').value, 'Personalized');
    assert.equal(d.getElementById('rp_e_WShortTerm_on').checked, false, 'goût du moment coupé par défaut');
    assert.equal(levelOf(d.getElementById('rp_c_RowSize')), 2, 'taille des rangées : réglage avancé');
    assert.equal(levelOf(d.getElementById('rp_s_ParceQue1_Title')), 1, 'titres : réglage de base');
    d.getElementById('rp_e_Diversity').value = 'Calibrated';
    const st = d.getElementById('rp_s_Suite_TitleSeries'); st.value = 'Séries à voir'; st.dispatchEvent(new d.defaultView.Event('input'));
    d.getElementById('rpForm').dispatchEvent(new d.defaultView.Event('submit', { cancelable: true }));
    await wait(50);
    const s = saved[0];
    assert.equal(s.Engine.Diversity, 'Calibrated');
    assert.equal(s.HomeSections.find((x) => x.Id === 'Suite').TitleSeries, 'Séries à voir');
    assert.equal(s.Engine.WImpression, 0.4);
    assert.equal(s.Engine.WShortTerm, 0);
    assert.equal(s.TrackImpressions, true);
});

await test('chaque onglet de réglages a des réglages fins, cachés au niveau essentiel', async () => {
    const { d } = await open(cfg);
    await wait(50);
    const panes = [...d.querySelectorAll('#rpForm .rp-pane')];
    const withFine = panes.filter((p) => p.querySelector('[data-level="3"] .rp-field, .rp-field[data-level="3"]'));
    assert.ok(withFine.length >= 4, 'onglets avec réglages experts : ' + withFine.length);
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

const FACETS = { '/RecoPlus/Facets': { libraries: [{ id: 'lib1', name: 'Films' }, { id: 'lib2', name: 'Anime' }], genres: ['Animation', 'Drame'], countries: ['Japan', 'France'], languages: ['ja', 'fr'], studios: ['Studio Ghibli'], tags: ['witch'] } };


// ---- sections de l'accueil (1.5.0) : toutes les rangées sont des sections ordinaires, une carte chacune
const cardIds = (d) => [...d.querySelectorAll('#rpSections .rp-section')].map((c) => c.getAttribute('data-id'));
const submit = async (d) => { d.getElementById('rpForm').requestSubmit(); await wait(50); };

await test('sections par défaut : celles du serveur (identifiants historiques, dans l\'ordre), mêmes réglages que la page connaît', async () => {
    const homeRows = repoText('src/RecoPlus.Engine/HomeRows.cs');
    assert.match(homeRows, /PresetIds = \{ PourToi, Tendances, Populaires, Meilleurs, Sorties, AVenir, Nouveautes, ParceQue \+ 1, ParceQue \+ 2, ParceQue \+ 3, Suite \}/);
    assert.deepEqual(PRESETS.map((x) => x.Id), ['PourToi', 'Tendances', 'Populaires', 'Meilleurs', 'Sorties', 'AVenir', 'Nouveautes', 'ParceQue1', 'ParceQue2', 'ParceQue3', 'Suite']);
    const props = csProps('src/RecoPlus.Engine/Sections.cs');
    for (const p of PRESETS) { for (const k of Object.keys(p)) { assert.ok(props.has(k), 'réglage inconnu du serveur : ' + k); } }
    // chaque réglage d'une carte existe côté serveur
    const sf = [...SRC.match(/var SF = \[([\s\S]*?)\n\s*\];/)[1].matchAll(/^\s*\['(\w+)',/gm)].map((m) => m[1]);
    assert.ok(sf.length > 35);
    assert.deepEqual(sf.filter((k) => !props.has(k)), []);
});

await test('onglet Accueil : ce que Reco+ remplit, réglages communs, puis une carte par section dans l\'ordre de priorité', async () => {
    const { d } = await open(cfg);
    await wait(50);
    const pane = d.querySelector('[data-pane="accueil"]');
    const boxes = [...pane.querySelectorAll(':scope > .rp-box')].map((b) => b.querySelector('h3').textContent);
    assert.deepEqual(boxes, ['Ce que Reco+ remplit dans Jellyfin', 'Réglages communs à toutes les sections', 'Sections de l\'accueil']);
    assert.deepEqual(cardIds(d), PRESETS.map((x) => x.Id));
    // chaque usage a sa carte et ses réglages sous lui ; « Plus comme ceci » ne lit aucune section
    const usage = (id) => d.getElementById(id).closest('.rp-usage');
    assert.equal(usage('rp_c_SuggestionsArrivedFirst'), usage('rp_c_SuggestionsSection'));
    assert.equal(usage('rp_c_MovieRecsArrivedFirst'), usage('rp_c_MovieRecsSection'));
    assert.equal(usage('rp_c_SimilarPersonalization'), usage('rp_c_OverrideSimilar'));
    assert.ok(!d.querySelector('[data-pane="general"] #rp_c_SuggestionsSection'), 'plus dans l\'onglet Général');
    // plus de boîtes à part pour les listes du moment, le mélange ou l'ordre de priorité : tout est dans les cartes
    for (const gone of ['rpOrder', 'rpMixBox', 'rpCustoms', 'rp_c_TrendingCount', 'rp_c_ShowPourToi', 'rp_c_ExtendedMixMode', 'rp_c_RowRepeatPercent', 'rp_c_RequestArrivedWhere']) {
        assert.ok(!d.getElementById(gone), 'retiré : ' + gone);
    }
    assert.ok(!d.querySelector('[data-pane="listes"]'), 'épinglés, filtres, diversité : avec les réglages communs des sections');
    assert.ok(d.getElementById('rp_c_NewEpisodesPinned').closest('.rp-common'));
    // la même forme pour chaque section : les mêmes groupes, quelle que soit sa source
    for (const card of d.querySelectorAll('#rpSections .rp-section')) {
        assert.deepEqual([...card.querySelectorAll('fieldset.rp-sgroup > legend')].map((h) => h.textContent), ['Source', 'Forme', 'Affichage', 'Ordre et ancrage', 'Filtres (vides : aucun)', 'Titres hors bibliothèque'], card.getAttribute('data-id'));
    }
    assert.ok(!pane.textContent.includes('n\'apparaît jamais dans deux'), 'reprises possibles : plus de promesse fausse');
});

await test('cartes : ↑↓ changent la priorité, une section coupée est grisée et enregistrée, rien d\'autre ne change', async () => {
    const { w, d, saved } = await open(cfg);
    await wait(50);
    d.querySelector('#rpSections .rp-section[data-id="PourToi"] button[data-move="1"]').click();
    assert.deepEqual(cardIds(d).slice(0, 2), ['Tendances', 'PourToi']);
    const on = sec(d, 'Tendances', 'Enabled');
    on.checked = false; on.dispatchEvent(new w.Event('change', { bubbles: true }));
    assert.ok(d.querySelector('#rpSections .rp-section[data-id="Tendances"]').classList.contains('rp-cs-off'));
    assert.ok(!sec(d, 'Tendances', 'Enabled').disabled, 'l\'interrupteur reste utilisable');
    await submit(d);
    const s = saved.at(-1).HomeSections;
    assert.deepEqual(s.map((x) => x.Id).slice(0, 2), ['Tendances', 'PourToi']);
    assert.equal(s[0].Enabled, false);
    assert.deepEqual({ ...s[0], Enabled: true }, PRESETS[1], 'réglages gardés tels quels');
});

await test('enregistrer sans rien toucher ne change aucune section (valeurs inconnues gardées)', async () => {
    const stored = { ...cfg, HomeSections: [...PRESETS.map((x) => ({ ...x })), { Id: 'Perso4', Source: 2, List: 'Populaires', Kind: 'Split', Content: 2, OrderBy: 4, TasteShare: 0.63, Futur: 42, Genres: ['Animation'] }], NextCustomId: 5 };
    const { d, saved } = await open(stored, FACETS);
    await wait(50);
    await submit(d);
    const s = saved.at(-1);
    assert.deepEqual(s.HomeSections.slice(0, PRESETS.length), PRESETS);
    const p = s.HomeSections[PRESETS.length];
    assert.equal(p.Futur, 42, 'valeur d\'une version plus récente gardée');
    assert.equal(p.TasteShare, 0.63, 'curseur pas touché : valeur reçue, pas arrondie au pas');
    assert.equal(p.Source, 'List');
    assert.equal(s.NextCustomId, 5);
});

await test('ajouter depuis un modèle, dupliquer, supprimer, remettre par défaut ; un identifiant n\'est jamais réutilisé', async () => {
    const { w, d, saved } = await open({ ...cfg, NextCustomId: 3 }, FACETS);
    await wait(50);
    assert.ok([...d.getElementById('rpSectionFrom').options].length >= 8, 'un modèle par sorte de section par défaut');
    setv(d, d.getElementById('rpSectionFrom'), 'Sorties');
    d.getElementById('rpSectionAdd').click();
    assert.equal(cardIds(d).at(-1), 'Perso3', 'à la fin : la moins prioritaire');
    assert.equal(sec(d, 'Perso3', 'List').value, 'Sorties');
    assert.equal(sec(d, 'Perso3', 'Title').placeholder, 'Nouvelles sorties', 'titre par défaut selon la source, non figé');
    d.querySelector('#rpSections .rp-section[data-id="ParceQue1"] .rp-section-head button.raised').click();   // dupliquer
    const at = cardIds(d).indexOf('ParceQue1');
    assert.deepEqual(cardIds(d).slice(at, at + 3), ['ParceQue1', 'Perso4', 'ParceQue2'], 'la copie juste sous l\'original');
    assert.ok(sec(d, 'Perso4', 'Anchored').checked, 'la copie est ancrée elle aussi');
    [...d.querySelectorAll('#rpSections .rp-section[data-id="Perso3"] .rp-section-head button.raised')].at(-1).click();   // supprimer
    assert.ok(!cardIds(d).includes('Perso3'));
    await submit(d);
    let s = saved.at(-1);
    assert.equal(s.NextCustomId, 5);
    assert.equal(s.HomeSections.find((x) => x.Id === 'Perso4').Title, 'Parce que tu as aimé {titre} (copie)');
    // supprimer un préréglé, puis remettre les sections par défaut : les identifiants d'origine reviennent
    [...d.querySelectorAll('#rpSections .rp-section[data-id="Tendances"] .rp-section-head button.raised')].at(-1).click();
    assert.ok(!cardIds(d).includes('Tendances'));
    d.getElementById('rpSectionsReset').click();
    assert.deepEqual(cardIds(d), PRESETS.map((x) => x.Id));
    await submit(d);
    s = saved.at(-1);
    assert.deepEqual(s.HomeSections, PRESETS);
    assert.equal(s.NextCustomId, 5, 'jamais réutilisé, même après remise par défaut');
    void w;
});

await test('mêmes réglages possibles pour toute section ; ceux de la source sous elle, montrés seulement quand ils existent', async () => {
    const { d } = await open(cfg, FACETS);
    await wait(50);
    const has = (id, k) => !!sec(d, id, k);
    assert.ok(has('PourToi', 'Pins') && !has('PourToi', 'List') && !has('PourToi', 'Window'));
    assert.ok(has('Tendances', 'Window') && has('Tendances', 'ListCount') && !has('Tendances', 'ReleasedDays') && !has('Tendances', 'Pins'));
    assert.ok(has('Sorties', 'ReleasedDays') && !has('Sorties', 'Window'));
    assert.ok(has('Nouveautes', 'NewDays') && has('Nouveautes', 'NewTopPercent'));
    // une source changée : ses réglages propres apparaissent sous elle, les autres sont gardés
    setv(d, sec(d, 'Suite', 'Source'), 'List');
    assert.ok(has('Suite', 'Window') && !has('Suite', 'Pins'));
    setv(d, sec(d, 'Suite', 'List'), 'Sorties');
    assert.ok(has('Suite', 'ReleasedDays') && !has('Suite', 'Window'));
    // filtres, ordre, contenu, affichage : partout
    for (const id of PRESETS.map((x) => x.Id)) {
        for (const k of ['Genres', 'YearMin', 'OrderBy', 'Anchored', 'Content', 'MixMode', 'MinVotesMovies', 'MinVotesSeries', 'TasteFloor', 'Title', 'Size', 'RepeatPercent', 'MinTitles']) {
            assert.ok(has(id, k), id + ' : ' + k);
        }
    }
    // part des goûts et renouvellement : n'existent que pour une liste du moment, sous la source (jamais grisés ailleurs)
    assert.ok(has('Tendances', 'TasteShare') && has('Tendances', 'Rotation') && !has('PourToi', 'TasteShare') && !has('Nouveautes', 'Rotation'));
    assert.equal(sec(d, 'Tendances', 'TasteShare').closest('.rp-grid'), sec(d, 'Tendances', 'ListCount').closest('.rp-grid'), 'avec les réglages de la liste');
    // séparée : titre de chaque moitié, juste sous le choix
    assert.ok(!has('Tendances', 'TitleMovies'));
    setv(d, sec(d, 'Tendances', 'Kind'), 'Split');
    assert.equal(sec(d, 'Tendances', 'TitleMovies').placeholder, 'Tendances : films');
    assert.equal(sec(d, 'Suite', 'Kind').value, 'Split');
    assert.equal(sec(d, 'Suite', 'TitleMovies').placeholder, 'Films pour toi', 'la suite du classement garde ses titres de toujours');
    const card = d.querySelector('#rpSections .rp-section[data-id="Tendances"]');
    assert.match(card.querySelector('.rp-splitnote').textContent, /À l'enregistrement : deux rangées dans Home Screen Sections/);
});

await test('ancrage (« Parce que tu as aimé … ») : un réglage de toute section ; ressemblance et goûts font alors l\'ordre', async () => {
    const { w, d, saved } = await open(cfg);
    await wait(50);
    const off = (id, k) => sec(d, id, k).closest('.rp-field').classList.contains('rp-off');
    assert.ok(sec(d, 'ParceQue1', 'Anchored').checked && !off('ParceQue1', 'SimilarityShare') && off('ParceQue1', 'OrderBy'));
    assert.ok(off('Tendances', 'SimilarityShare') && !off('Tendances', 'TasteShare'));
    const a = sec(d, 'Tendances', 'Anchored'); a.checked = true; a.dispatchEvent(new w.Event('change', { bubbles: true }));
    assert.ok(!off('Tendances', 'SimilarityShare') && off('Tendances', 'TasteShare') && off('Tendances', 'Rotation'));
    assert.ok(chipTexts(d, 'Tendances').includes('ancrée : titre aimé n° 1'), 'première ancrée dans l\'ordre des cartes');
    assert.equal(sec(d, 'Tendances', 'Title').placeholder, 'Parce que tu as aimé {titre}');
    await submit(d);
    assert.equal(saved.at(-1).HomeSections.find((x) => x.Id === 'Tendances').Anchored, true);
});

await test('usages : une section, sinon leurs valeurs propres ou Jellyfin ; une section supprimée laisse Jellyfin répondre, et c\'est dit', async () => {
    const { w, d, saved } = await open({ ...cfg, SuggestionsSection: 'Suite' });
    await wait(50);
    const sugg = d.getElementById('rp_c_SuggestionsSection'), recs = d.getElementById('rp_c_MovieRecsSection');
    const values = (e) => [...e.options].map((o) => o.value);
    assert.deepEqual(values(sugg), [...PRESETS.map((x) => x.Id), 'ParceQue', 'Jellyfin']);
    assert.deepEqual(values(recs), ['ParceQue', 'Ancrees', ...PRESETS.map((x) => x.Id), 'Jellyfin']);
    assert.equal(sugg.value, 'Suite');
    assert.equal(recs.value, 'ParceQue', 'défaut : les catégories, comme avant');
    // les options portent le titre de la section, qui suit la saisie
    const ti = sec(d, 'Suite', 'Title'); setv(d, ti, 'La suite', 'input');
    assert.equal([...sugg.options].find((o) => o.value === 'Suite').textContent, 'La suite');
    [...d.querySelectorAll('#rpSections .rp-section[data-id="Suite"] .rp-section-head button.raised')].at(-1).click();
    assert.equal(sugg.value, 'Jellyfin');
    const why = sugg.closest('.rp-usage').querySelector('.rp-usage-why');
    assert.ok(!why.classList.contains('rp-hidden'));
    assert.match(why.textContent, /n'existe plus : Jellyfin répond/);
    await submit(d);
    assert.equal(saved.at(-1).SuggestionsSection, 'Jellyfin');
    // valeur enregistrée qui vise une section déjà supprimée : la liste le montre, la valeur est gardée (même après une
    // reconstruction des listes), Jellyfin répond, c'est dit ; enregistrer sans rien toucher ne la change pas
    const again = await open({ ...cfg, MovieRecsSection: 'Perso9' });
    await wait(50);
    const mr = again.d.getElementById('rp_c_MovieRecsSection');
    assert.equal(mr.value, 'Perso9');
    assert.equal(mr.selectedOptions[0].textContent, '(section supprimée)');
    assert.ok(!mr.closest('.rp-usage').querySelector('.rp-usage-why').classList.contains('rp-hidden'));
    setv(again.d, sec(again.d, 'Suite', 'Title'), 'Renommée', 'input');   // reconstruit les listes des usages
    assert.equal(mr.value, 'Perso9');
    await submit(again.d);
    assert.equal(again.saved.at(-1).MovieRecsSection, 'Perso9');
    // un autre choix fait disparaître l'option
    mr.value = 'ParceQue'; mr.dispatchEvent(new again.w.Event('change', { bubbles: true }));
    setv(again.d, sec(again.d, 'Suite', 'Title'), 'Renommée 2', 'input');
    assert.ok(![...mr.options].some((o) => o.value === 'Perso9'));
    void w;
});

await test('cartes : réglages sans effet grisés avec la raison (Seerr, contenu, mélange, reprises)', async () => {
    const { w, d } = await open({ ...cfg, SeerrEnabled: false, RowRepeatMax: 1 });
    await wait(50);
    const why = (id, k) => { const f = sec(d, id, k).closest('.rp-field'); return f.classList.contains('rp-off') ? f.querySelector('.rp-why').textContent : ''; };
    assert.equal(why('PourToi', 'Content'), 'Sans effet : Seerr non utilisé (onglet Seerr) : bibliothèque seule.');
    assert.match(d.querySelector('#rpSections .rp-section[data-id="Tendances"] .rp-section-why').textContent, /rangée absente de l'accueil/);
    assert.match(why('PourToi', 'RepeatPercent'), /une rangée au plus par titre/);
    assert.equal(why('PourToi', 'Title'), '', 'les titres restent réglables');
    const se = d.getElementById('rp_c_SeerrEnabled'); se.checked = true; se.dispatchEvent(new w.Event('change', { bubbles: true }));
    assert.equal(why('PourToi', 'Content'), '');
    assert.equal(why('PourToi', 'MixEvery'), '', 'mélange à intervalle fixe par défaut');
    assert.match(why('PourToi', 'MinFree'), /mélange à intervalle fixe choisi/);
    setv(d, sec(d, 'PourToi', 'MixMode'), 'Score');
    assert.match(why('PourToi', 'MixEvery'), /mélange libre choisi/);
    setv(d, sec(d, 'PourToi', 'Content'), 'Local');
    assert.match(why('PourToi', 'MixMode'), /contenu autre que « mélange »/);
    assert.match(why('PourToi', 'TasteFloor'), /bibliothèque seule/);
    // à venir : pas de votes ni de note à exiger ; nouvelles sorties : seuils aussi pour la bibliothèque
    assert.match(why('AVenir', 'MinVotesMovies'), /pas encore de votes/);
    assert.equal(why('Sorties', 'MinVotesSeries'), '');
    assert.equal(sec(d, 'Sorties', 'MinVotesSeries').value, '25', 'votes des séries visibles (le quart d\'avant)');
});

await test('cartes : charte (curseurs pour les parts, listes triées, libellés visibles) et niveaux d\'affichage', async () => {
    const { d } = await open(cfg, FACETS);
    await wait(50);
    for (const k of ['TasteShare', 'Rotation', 'SimilarityShare', 'TasteFloor', 'NewTopPercent', 'RepeatPercent']) {
        const e = sec(d, k === 'NewTopPercent' ? 'Nouveautes' : 'Tendances', k);
        assert.equal(e.type, 'range', k);
        assert.ok(e.closest('.rp-slider').querySelector('.rp-slider-value').textContent.endsWith('%'), k);
    }
    assert.equal(sec(d, 'Tendances', 'MinVotesMovies').type, 'number');
    assert.deepEqual([...d.querySelectorAll('#rp_s_PourToi_Libraries_dl option')].map((x) => x.value), ['Anime', 'Films'], 'propositions triées');
    assert.ok(!d.querySelector('#rpSections .rp-checks'), 'plus de longues listes de cases à cocher');
    for (const s of d.querySelectorAll('#rpSections select')) { assert.ok(d.querySelector('label[for="' + s.id + '"]'), 'libellé visible : ' + s.id); }
    assert.equal(levelOf(sec(d, 'PourToi', 'Title')), 1);
    assert.equal(levelOf(sec(d, 'PourToi', 'Content')), 1);
    assert.equal(levelOf(sec(d, 'PourToi', 'Genres')), 2);
    assert.equal(levelOf(sec(d, 'PourToi', 'MinTitles')), 3);
    assert.equal(levelOf(sec(d, 'Tendances', 'MinVotesMovies')), 3);
    assert.equal(levelOf(d.getElementById('rp_c_RowRepeatMax')), 2);
});

await test('le nom de la section principale ({ROW}) suit le titre saisi, partout', async () => {
    const c = JSON.parse(JSON.stringify(cfg));
    c.HomeSections[0].Title = 'Contenu que vous devriez aimer';
    const { d } = await open(c);
    await wait(50);
    setv(d, sec(d, 'PourToi', 'Title'), 'Pour vous', 'input');
    setv(d, sec(d, 'PourToi', 'Kind'), 'Split');
    assert.equal(sec(d, 'PourToi', 'TitleMovies').placeholder, 'Pour vous : films', 'filigrane = titre par défaut de la moitié');
    const ui = d.querySelector('.content-primary');
    assert.ok(!ui.textContent.includes('{ROW}'), 'modèle non remplacé');
    assert.ok([...ui.querySelectorAll('.rp-tip')].every((t) => !t.getAttribute('aria-label').includes('{ROW}')));
});

await test('réglages sans objet masqués selon le mode, valeurs gardées', async () => {
    const c = JSON.parse(JSON.stringify(cfg));
    Object.assign(c, { ExtendedHomeRow: true });
    Object.assign(c.Engine, { Diversity: 'Personalized', CalibrationStrength: 0.5, Weighting: 'TfIdf', WShortTerm: 0, SeriesByTime: true });
    const { d, saved } = await open(c);
    await wait(50);
    const hidden = (id) => d.getElementById(id).closest('.rp-field').classList.contains('rp-off');
    assert.ok(hidden('rp_e_CalibrationStrength') && !hidden('rp_e_Mmr'));
    assert.ok(hidden('rp_e_Bm25K1') && hidden('rp_e_ShortTermTitles') && hidden('rp_e_SeriesFullEpisodes') && !hidden('rp_e_SeriesFullHours'));
    const div = d.getElementById('rp_e_Diversity'); div.value = 'Calibrated'; div.dispatchEvent(new d.defaultView.Event('change', { bubbles: true }));
    assert.ok(!hidden('rp_e_CalibrationStrength') && hidden('rp_e_Mmr'));
    d.getElementById('rpForm').dispatchEvent(new d.defaultView.Event('submit', { cancelable: true }));
    await wait(50);
    assert.ok(!('ExtendedHomeRow' in saved[0]) || saved[0].ExtendedHomeRow === true, 'ancien interrupteur jamais écrit par la page');
    assert.equal(saved[0].Engine.Mmr, 0.3);
});

await test('réglages sans effet : grisés, désactivés, avec la raison (une fois par boîte si elle est commune)', async () => {
    const c = JSON.parse(JSON.stringify(cfg));
    Object.assign(c, { SeerrEnabled: false, TrackImpressions: true });
    Object.assign(c.Engine, { WImpression: 0.5, WShortTerm: 0, ShortTermTitles: 5 });
    const { d, saved } = await open(c);
    await wait(50);
    const off = (id) => d.getElementById(id).closest('.rp-field').classList.contains('rp-off');
    const why = (id) => d.getElementById(id).closest('.rp-field').getAttribute('data-why');
    assert.ok(off('rp_c_ExtendedEnabled') && d.getElementById('rp_c_ExtendedEnabled').disabled);
    assert.ok(off('rp_e_TrendingShare'), 'tendance dans la popularité : Seerr');
    assert.ok(off('rp_c_SuggestionsArrivedFirst') && off('rp_c_HomeArrivedFirst'), 'demandes arrivées : Seerr');
    assert.ok(off('rp_e_RequestWeight'), 'demandes Seerr sans Seerr');
    assert.ok(!off('rp_c_SeerrUrl'), 'la connexion reste réglable');
    // facteur coupé : son réglage fin est grisé, avec le nom du facteur
    assert.match(why('rp_e_ShortTermTitles'), /« Goût du moment » coupé/);
    const fo = d.getElementById('rp_e_WShortTerm_on'); fo.checked = true; fo.dispatchEvent(new d.defaultView.Event('change', { bubbles: true }));
    assert.ok(!off('rp_e_ShortTermTitles') && !d.getElementById('rp_e_ShortTermTitles').disabled);
    // Seerr activé : tout se rallume
    const se = d.getElementById('rp_c_SeerrEnabled'); se.checked = true; se.dispatchEvent(new d.defaultView.Event('change', { bubbles: true }));
    const cwhy = (id, k) => d.getElementById('rp_s_' + id + '_' + k).closest('.rp-field').querySelector('.rp-why')?.textContent || '';
    assert.equal(cwhy('Suite', 'Content'), '');
    // mode étendu coupé : contenu = bibliothèque seule, mais les sections de listes restent (titres de la bibliothèque)
    const ee = d.getElementById('rp_c_ExtendedEnabled'); ee.checked = false; ee.dispatchEvent(new d.defaultView.Event('change', { bubbles: true }));
    assert.equal(cwhy('Tendances', 'Content'), 'Sans effet : mode étendu coupé (onglet Mode étendu) : bibliothèque seule.');
    assert.ok(!d.getElementById('rp_s_Tendances_Kind').disabled && !d.getElementById('rp_s_Tendances_ListCount').disabled);
    ee.checked = true; ee.dispatchEvent(new d.defaultView.Event('change', { bubbles: true }));
    // plugin coupé : tout est grisé sauf l'interrupteur
    const en = d.getElementById('rp_c_Enabled'); en.checked = false; en.dispatchEvent(new d.defaultView.Event('change', { bubbles: true }));
    assert.ok(!off('rp_c_Enabled') && off('rp_c_ListSize') && off('rp_e_HalfLifeDays'));
    en.checked = true; en.dispatchEvent(new d.defaultView.Event('change', { bubbles: true }));
    d.getElementById('rpForm').dispatchEvent(new d.defaultView.Event('submit', { cancelable: true }));
    await wait(50);
    assert.equal(saved[0].Engine.ShortTermTitles, 5, 'valeur grisée puis rallumée gardée');
    assert.equal(saved[0].HomeSections[0].Content, 'Mix');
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

await test('charte CSS : aucune couleur en dur hors des variables --rp-* et des replis du thème, tout est préfixé', async () => {
    // feuille de la page et feuille commune de ui.js (palette, champ à jetons), préfixée par l'une ou l'autre page
    const css = (new JSDOM(HTML).window.document.querySelector('style').textContent + '\n' + new JSDOM('', { runScripts: 'outside-only' }).window.eval(UI_SCRIPT + ';window.RecoPlusUi.css'))
        .replace(/\/\*[\s\S]*?\*\//g, '');
    const COLOR = /#[0-9a-fA-F]{3,8}\b|rgba?\(|\b(white|black)\b/;
    const bad = [];
    for (const rule of css.matchAll(/([^{}]+)\{([^{}]*)\}/g)) {
        rule[1].split(',').map((x) => x.trim()).filter(Boolean).forEach((sel) => { if (!/^#RecoPlus(ConfigPage|UserPage)\b/.test(sel) && !sel.startsWith('@')) { bad.push('sélecteur non préfixé : ' + sel); } });
        for (const decl of rule[2].split(';')) {
            const [prop, ...rest] = decl.split(':');
            const value = rest.join(':').replace(/var\(--[\w-]+,\s*[^)]*\)/g, 'var()');   // repli d'une variable du thème : permis
            if (COLOR.test(value) && !prop.trim().startsWith('--rp-') && !/white-space/.test(prop)) { bad.push(rule[1].trim().slice(0, 60) + ' → ' + decl.trim()); }
        }
    }
    assert.deepEqual(bad, []);
    assert.equal((css.match(/@media/g) || []).length, 1, 'une seule requête @media');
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
    typeToken(d, 'rp_c_Region', 'UK');
    assert.match(note().textContent, /UK/);
    assert.equal(region.disabled, false, 'à corriger : pas grisé');
    removeChip(d, 'rp_c_Region', 'UK');
    typeToken(d, 'rp_c_Region', 'gb');   // code tapé en minuscules : le pays connu
    assert.equal(chipsOf(d, 'rp_c_Region').length, 1);
    assert.match(chipsOf(d, 'rp_c_Region')[0], /\(GB\)$/);
    assert.ok(note().classList.contains('rp-hidden'));
    // pays fixé pour tous : le pays de repli ne sert plus
    assert.ok(d.getElementById('rp_c_RegionFallback').closest('.rp-field').classList.contains('rp-off'));
    const seerr = d.getElementById('rp_c_SeerrEnabled'); seerr.checked = false; seerr.dispatchEvent(new d.defaultView.Event('change', { bubbles: true }));
    // sans Seerr, le pays sert encore à l'origine des titres (facteur actif) : réglable ; facteur coupé aussi : grisé
    assert.equal(region.disabled, false, 'origine des titres : le pays sert encore');
    const origin = d.getElementById('rp_e_WOrigin_on'); origin.checked = false; origin.dispatchEvent(new d.defaultView.Event('change', { bubbles: true }));
    assert.match(region.closest('.rp-field').querySelector('.rp-why').textContent, /Origine du titre/);
});

await test('pays : plusieurs pays en jetons, un seul pays en liste déroulante ; la notation reçue gardée tant qu\'on n\'y touche pas', async () => {
    const { d, saved } = await open({ ...cfg, Region: 'FR, be', RegionFallback: 'gb', RatingCountry: 'XX' }, { '/RecoPlus/Status': { ...status, countries: ['BE', 'FR', 'GB'] } });
    await wait(50);
    // les codes reçus deviennent des jetons nommés ; « international » est proposé
    assert.equal(chipsOf(d, 'rp_c_Region').length, 2);
    // vide, le champ dit ce que cela veut dire
    const empty = await open({ ...cfg, Region: '' }, { '/RecoPlus/Status': { ...status, countries: ['BE', 'FR', 'GB'] } });
    await wait(50);
    assert.equal(empty.d.getElementById('rp_c_Region').placeholder, 'détecté pour chaque compte');
    assert.equal(d.getElementById('rp_c_Region').placeholder, 'Rechercher ou saisir…', 'avec des pays : de quoi en ajouter');
    assert.ok([...d.querySelectorAll('#rp_c_Region_dl option')].some((o) => /^international/.test(o.value)));
    // un seul pays : liste déroulante, la valeur par défaut d'abord, puis les pays par nom ; une valeur inconnue enregistrée reste
    const fb = d.getElementById('rp_c_RegionFallback');
    assert.equal(fb.tagName, 'SELECT');
    assert.equal(fb.options[0].value, '');
    assert.equal(fb.value, 'GB');
    assert.equal(fb.options.length, 4);
    const rc = d.getElementById('rp_c_RatingCountry');
    assert.equal(rc.value, 'XX', 'valeur inconnue gardée');
    assert.match(rc.closest('.rp-field').querySelector('.rp-badcode').textContent, /XX/);
    // enregistrer sans rien toucher ne change rien
    await submit(d);
    assert.equal(saved[0].Region, 'FR, be');
    assert.equal(saved[0].RegionFallback, 'gb', 'montré « GB », enregistré tel quel');
    assert.equal(saved[0].RatingCountry, 'XX');
    // international choisi : « * »
    removeChip(d, 'rp_c_Region', chipsOf(d, 'rp_c_Region')[1]);
    removeChip(d, 'rp_c_Region', chipsOf(d, 'rp_c_Region')[0]);
    typeToken(d, 'rp_c_Region', '*');
    fb.value = 'BE';
    await submit(d);
    assert.equal(saved[1].Region, '*');
    assert.equal(saved[1].RegionFallback, 'BE');
});

await test('état : la tuile des rangées d\'accueil dit leur nombre, la liste entière au survol', async () => {
    const hss = '12 rangées déclarées (Pour toi · Tendances · Populaires) — à choisir et ordonner dans la configuration de Home Screen Sections';
    const { d } = await open(cfg, { '/RecoPlus/Status': { ...status, hss } });
    await wait(50);
    const tile = [...d.querySelectorAll('.rp-kpi')].find((x) => x.querySelector('span').textContent === 'Rangées d\'accueil');
    assert.equal(tile.querySelector('b').textContent, '12 rangées déclarées');
    assert.equal(tile.querySelector('b').getAttribute('title'), hss);
});


// textes français de la page : nœuds texte et attributs du HTML, champs F, littéraux t('…') / tf('…'), tables de libellés
// réglages d'une section (tableau SF du script) : clé, libellé, type, aide, groupe, niveau, défaut affiché
function sectionFields() {
    const src = SRC.match(/var SF = \[([\s\S]*?)\n\s*\];/)[1];
    return [...src.matchAll(/^\s*\['(\w+)',\s*'((?:[^'\\]|\\.)*)',\s*'((?:[^'\\]|\\.)+)',\s*'((?:[^'\\]|\\.)*)',\s*[\d.]+,\s*[\d.]+,\s*[\d.]+,\s*'(\w+)',\s*'(\d)',\s*'((?:[^'\\]|\\.)*)'/gm)]
        .map((m) => ({ key: m[1], label: m[2], type: m[3], tip: m[4], group: m[5], level: m[6], def: m[7] }));
}
function pageTexts() {
    const keys = new Set();
    const add = (x, raw) => { x = raw ? String(x) : String(x).trim(); if (x && /[A-Za-zÀ-ÿ]/.test(x)) keys.add(x); };
    const dom = pageWithoutCode();
    const doc = dom.window.document;
    const walker = doc.createTreeWalker(doc.body, dom.window.NodeFilter.SHOW_TEXT);
    let n; while ((n = walker.nextNode())) add(n.nodeValue);
    doc.querySelectorAll('[title],[placeholder],[aria-label],[data-tpl]').forEach((e) => ['title', 'placeholder', 'aria-label', 'data-tpl'].forEach((a) => e.getAttribute(a) && add(e.getAttribute(a))));
    const js = SRC;
    const unq = (x) => x.replace(/\\'/g, "'");
    for (const f of fieldsOf(SRC)) { add(unq(f.label)); add(unq(f.tip)); if (f.type.startsWith('enum:')) unq(f.type).slice(5).split(',').forEach((o) => add(o.split('=')[1])); }
    for (const m of js.matchAll(/^\s*\['\w+',[^\n]*'[cel]',\s*'((?:[^'\\]|\\.)*)'/gm)) add(unq(m[1]));
    for (const m of js.matchAll(/\bt[f]?\(\s*'((?:[^'\\]|\\.)*)'/g)) add(unq(m[1]), true);
    for (const m of js.matchAll(/\bt[f]?\(\s*[^()']*\?\s*'((?:[^'\\]|\\.)*)'\s*:\s*'((?:[^'\\]|\\.)*)'/g)) { add(unq(m[1]), true); add(unq(m[2]), true); }
    for (const m of js.matchAll(/\[[\d.]+, '((?:[^'\\]|\\.)*)'\]/g)) add(unq(m[1]));
    for (const m of js.match(/var SOURCE_NAMES = \{([^}]*)\}/)[1].matchAll(/'((?:[^'\\]|\\.)*)'/g)) add(unq(m[1]));
    // réglages des sections (tableau SF) : libellé, aide, options, défaut affiché
    for (const f of sectionFields()) { add(unq(f.label)); add(unq(f.tip)); add(unq(f.def)); if (f.type.startsWith('enum:')) unq(f.type).slice(5).split(',').forEach((o) => add(o.split('=')[1])); }
    // nom commun des deux champs à jetons d'un filtre de liste (dernière colonne du tableau SF)
    for (const m of js.match(/var SF = \[([\s\S]*?)\n\s*\];/)[1].matchAll(/'tokens',[^\n]*, '', '((?:[^'\\]|\\.)*)'\],?$/gm)) add(unq(m[1]));
    return keys;
}

await test('par défaut, chaque section mélange bibliothèque et Seerr (À venir : hors bibliothèque), serveur et page d\'accord', async () => {
    const cs = repoText('src/RecoPlus.Engine/Sections.cs');
    assert.match(cs, /var s = new HomeSection \{ Id = id, Content = RowSource\.Mix \};/);
    assert.match(cs, /case HomeRows\.AVenir:[\s\S]{0,120}s\.Content = RowSource\.Seerr;/);
    assert.deepEqual(PRESETS.filter((x) => x.Content !== 'Mix').map((x) => x.Id), ['AVenir']);
    assert.match(SRC, /\['Content', 'Content', [^\n]*'ext', '1', 'mix'\]/);
});

await test('calibrage : méthode par défaut = modèle de choix appris (rapide), pas automatique', async () => {
    const cs = repoText('src/Jellyfin.Plugin.RecoPlus/Configuration/PluginConfiguration.cs');
    assert.match(cs, /CalibrationMethod CalibrationMethod \{ get; set; \} = CalibrationMethod\.ChoiceModel;/);
    const c = JSON.parse(JSON.stringify(cfg)); delete c.CalibrationMethod;
    const { d } = await open(c);
    await wait(30);
    assert.equal(d.getElementById('rpCalMethod').value, 'ChoiceModel');
    assert.equal(d.getElementById('rpCalMethod').options[0].value, 'ChoiceModel');
});

await test('langue : chaque texte de la page a sa traduction française, allemande et espagnole (mêmes paramètres)', async () => {
    const keys = pageTexts();
    assert.ok(keys.size > 400, 'textes trouvés : ' + keys.size);
    for (const [name, dict] of [['fr', FR], ['de', DE], ['es', ES]]) {
        assert.deepEqual([...keys].filter((k) => !dict[k]), [], name + ' : sans traduction');
    }
    for (const k of keys) {
        const ph = (x) => [...new Set((x.match(/\{[\w:]+\}/g) || []).map((p) => (p === '{titre}' ? '{title}' : p)))].sort().join();
        assert.equal(ph(FR[k]), ph(k), 'paramètres : ' + k);
    }
    // tout littéral français du script (hors commentaires, champs F et classes CSS) passe par le dictionnaire
    const js = SRC.replace(/^\s*\/\/.*$/gm, '').replace(/\s\/\/ [^'\n]*$/gm, '');
    const body = js.replace(/var F = \[[\s\S]*?\n\s*\];/, '').replace(/var SF = \[[\s\S]*?\n\s*\];/, '');
    const stray = [...body.matchAll(/'((?:[^'\\\n]|\\.)*)'/g)].map((m) => m[1].replace(/\\'/g, "'"))
        .filter((x) => /[a-zà-ÿ]{2,}[ '’][a-zà-ÿ«»]|[à-ÿ]/i.test(x) && !FR[x] && !/^(rp-|use strict|Playback Reporting)/.test(x));
    assert.deepEqual(stray, [], 'textes du script hors dictionnaire');
    // une option de liste sans libellé (virgule dans un libellé) donnerait « undefined »
    assert.equal(sectionFields().length, SRC.match(/var SF = \[([\s\S]*?)\n\s*\];/)[1].split('\n').filter((l) => /^\s*\['/.test(l)).length, 'chaque réglage de section lu');
    for (const f of [...fieldsOf(SRC), ...sectionFields()].filter((x) => x.type.startsWith('enum:'))) {
        for (const o of f.type.slice(5).split(',')) { assert.equal(o.split('=').length, 2, f.key + ' : option mal formée « ' + o + ' »'); }
    }
});

// Snapshot of every text the page shows, in each language (RP_SNAPSHOT=file.json): the switch of the source language to
// English must leave it identical, character for character. Expert level, every card unfolded, developer and experimental
// modes on: as much text as the page can show. Not a check by itself (skipped without RP_SNAPSHOT).
if (process.env.RP_SNAPSHOT) {
    await test('snapshot: every text shown by the page, in the four languages', async () => {
        const fs = await import('node:fs');
        const dicts = { fr: FR, en: {}, de: DE, es: ES };
        const lang = { fr: 'French', en: 'English', de: 'German', es: 'Spanish' };
        const out = {};
        for (const l of ['fr', 'en', 'de', 'es']) {
            const extra = { '/RecoPlus/I18n': { lang: l, dict: dicts[l] } };
            const { d, w } = await open({ ...cfg, Language: lang[l] }, { ...FACETS, ...extra });
            await wait(80);
            const lvl = d.getElementById('rpLevel'); lvl.value = '3'; lvl.dispatchEvent(new w.Event('change', { bubbles: true }));
            for (const id of ['rpDev', 'rpExp']) { const b = d.getElementById(id); if (b && !b.checked) { b.checked = true; b.dispatchEvent(new w.Event('change', { bubbles: true })); } }
            d.querySelectorAll('#rpSections .rp-toggle[aria-expanded="false"]').forEach((b) => b.click());
            await wait(80);
            const texts = [];
            const walk = (n) => {
                if (n.nodeType === 3) { const t = n.textContent.replace(/\s+/g, ' ').trim(); if (t) { texts.push(t); } return; }
                if (n.nodeType !== 1 || n.tagName === 'SCRIPT' || n.tagName === 'STYLE') { return; }
                for (const a of ['title', 'placeholder', 'aria-label', 'data-default']) { const v = n.getAttribute(a); if (v && v.trim()) { texts.push('@' + a + ' ' + v.trim()); } }
                n.childNodes.forEach(walk);
            };
            walk(d.querySelector('.content-primary'));
            out[l] = texts;
        }
        fs.writeFileSync(process.env.RP_SNAPSHOT, JSON.stringify(out, null, 1));
        assert.ok(out.fr.length > 1000 && out.en.length === out.fr.length, 'texts: ' + out.fr.length + ' / ' + out.en.length);
    });
}

await test('liens du projet en tête de page : documentation dans la langue de la page, nouvel onglet', async () => {
    const R = 'https://github.com/crocodile13/jellyfin-plugin-recoplus';
    const fr = await open(cfg);
    await wait(50);
    const links = [...fr.d.querySelectorAll('.rp-links a')];
    assert.deepEqual(links.map((a) => a.textContent), ['Documentation', 'Signaler un problème', 'GitHub']);
    assert.deepEqual(links.map((a) => a.getAttribute('href')), [R + '/wiki/Accueil-fr', R + '/issues/new?template=bug_report.yml', R]);
    assert.ok(links.every((a) => a.target === '_blank' && /noopener/.test(a.rel)));
    const en = await open({ ...cfg, Language: 'English' }, { '/RecoPlus/I18n': { lang: 'en', dict: {} } });
    await wait(50);
    assert.deepEqual([...en.d.querySelectorAll('.rp-links a')].map((a) => [a.textContent, a.getAttribute('href')]),
        [['Documentation', R + '/wiki'], ['Report a problem', R + '/issues/new?template=bug_report.yml'], ['GitHub', R]]);
});

await test('langue : page en anglais (réglage ou langue de Jellyfin), textes du serveur demandés en anglais', async () => {
    // textes d'état : rendus par le serveur dans la langue demandée
    const st = { ...status, secrets: { seerrApiKey: 'not set', webhookUrl: 'not set', webhookToken: 'not set' } };
    const { d, calls } = await open({ ...cfg, Language: 'English' }, { '/RecoPlus/I18n': { lang: 'en', dict: {} }, '/RecoPlus/Status': st });
    await wait(50);
    const ui = d.querySelector('.content-primary');
    assert.equal(d.querySelector('.rp-tab[data-tab="general"]').textContent, 'General');
    assert.equal(d.querySelector('#rpRecompute span').textContent, 'Recompute now');
    assert.match(d.getElementById('rp_c_Enabled').closest('label').textContent, /Plugin enabled/);
    assert.equal(d.getElementById('rp_s_PourToi_Title').getAttribute('placeholder'), 'For you');
    assert.equal(d.getElementById('rp_s_Suite_Content').closest('.rp-field').querySelector('label').textContent, 'Content');
    assert.deepEqual([...d.getElementById('rp_s_Tendances_Kind').options].map((o) => o.textContent), ['movies and series', 'movies only', 'series only', 'as 2 rows']);
    const k = d.getElementById('rp_s_ParceQue1_Kind'); k.value = 'Split'; k.dispatchEvent(new d.defaultView.Event('change', { bubbles: true }));
    assert.equal(d.getElementById('rp_s_ParceQue1_TitleMovies').placeholder, 'Because you liked {title}: movies');
    assert.deepEqual(chipTexts(d, 'ParceQue1'), ['ranking', 'as 2 rows', 'mix', 'anchored: liked title #1']);
    assert.equal(d.getElementById('rp_s_PourToi_Genres').placeholder, EN['Rechercher ou saisir…']);
    assert.equal(d.getElementById('rp_s_PourToi_Genres').title, EN['Rechercher ou saisir, Entrée pour ajouter']);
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

await test('langue : page en allemand (dictionnaire complété par l\'anglais côté serveur), virgule décimale, rien d\'anglais ni de français', async () => {
    const dict = DE;
    const st = { ...status, secrets: { seerrApiKey: 'nicht gesetzt', webhookUrl: 'nicht gesetzt', webhookToken: 'nicht gesetzt' } };
    const { d, calls } = await open({ ...cfg, Language: 'German' }, { '/RecoPlus/I18n': { lang: 'de', dict }, '/RecoPlus/Status': st });
    await wait(50);
    const ui = d.querySelector('.content-primary');
    assert.equal(d.querySelector('.rp-tab[data-tab="general"]').textContent, 'Allgemein');
    assert.equal(d.querySelector('#rpRecompute span').textContent, 'Jetzt neu berechnen');
    assert.match(d.getElementById('rp_c_Enabled').closest('label').textContent, /Plugin aktiv/);
    assert.equal(d.getElementById('rp_s_PourToi_Title').getAttribute('placeholder'), 'Für dich');
    assert.equal(d.getElementById('rp_e_Mmr').closest('.rp-factor').querySelector('.rp-mult').textContent, '×1,00 · normal', 'virgule décimale');
    const k = d.getElementById('rp_s_ParceQue1_Kind'); k.value = 'Split'; k.dispatchEvent(new d.defaultView.Event('change', { bubbles: true }));
    assert.equal(d.getElementById('rp_s_ParceQue1_TitleMovies').placeholder, 'Weil du {title} mochtest: Filme');
    assert.equal(d.getElementById('rp_c_ExtendedBoldness_lbl').textContent.length > 0, true);
    // left untranslated: an English key or a French text whose German differs, unless it is itself a German text (the
    // language list shows "English" in English, as each language names itself)
    const german = new Set(Object.values(DE));
    const untranslated = (t) => t && !german.has(t) && ((DE[t] && DE[t] !== t) || (EN[t] && EN[t] !== t));
    const left = [];
    const walker = d.createTreeWalker(ui, d.defaultView.NodeFilter.SHOW_TEXT, { acceptNode: (x) => (x.parentNode.nodeName === 'SCRIPT' || x.parentNode.nodeName === 'STYLE' ? 2 : 1) });
    let n; while ((n = walker.nextNode())) { const t = n.nodeValue.trim(); if (untranslated(t)) left.push(t); }
    ui.querySelectorAll('[title],[placeholder],[aria-label]').forEach((e) => ['title', 'placeholder', 'aria-label'].forEach((a) => { const v = e.getAttribute(a); if (untranslated(v)) left.push(v); }));
    assert.deepEqual(left, []);
    assert.ok(calls.filter((u) => !u.startsWith('/RecoPlus/I18n')).every((u) => /[?&]lang=de(&|$)/.test(u)), calls.join(' '));
});

await test('état : effet des recommandations (taux par rangée et par place, part des lectures, sans recul)', async () => {
    const c = (p7, s7, p30, f30) => ({ Proposed7: p7, Started7: s7, Proposed30: p30, Finished30: f30, StartRate: p7 ? s7 / p7 : null, FinishRate: p30 ? f30 / p30 : null });
    const Measure = { All: c(40, 6, 10, 2), ByRow: { PourToi: c(30, 5, 10, 2), ParceQue: c(10, 1, 0, 0), Perso9: c(0, 0, 0, 0) }, ByPosition: { '1-5': c(20, 4, 5, 1), '21+': c(20, 2, 5, 1) }, RecentStarts: 8, RecentFromReco: 3, RecentShare: 0.375, Days: 35.5 };
    const st = { ...status, engine: { UsersWithRecs: 1, Measure } };
    const { d } = await open(cfg, { '/RecoPlus/Status': st });
    await wait(50);
    const rows = [...d.querySelectorAll('#rpMeasure tr')].map((tr) => [...tr.children].map((x) => x.textContent));
    assert.deepEqual(rows[0], ['Groupe', 'Commencés sous 7 j', 'Finis sous 30 j']);
    assert.deepEqual(rows[1], ['Toutes rangées', '15,0 % (40)', '20,0 % (10)']);
    assert.deepEqual(rows.slice(2).map((r) => r[0]), ['Pour toi', 'Parce que tu as aimé …', 'section supprimée (Perso9)', 'Places 1-5', 'Places 21+']);
    assert.equal(rows[3][2], '—');                                     // pas encore de recul à 30 j
    assert.match(d.getElementById('rpMeasure').textContent, /: 8, dont 3 proposées peu avant \(37,5 %\)\. Recul : 35,5 j/);

    const en = await open({ ...cfg, Language: 'English' }, { '/RecoPlus/I18n': { lang: 'en', dict: {} }, '/RecoPlus/Status': st });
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
    const { d } = await open(cfg, { '/RecoPlus/I18n': { lang: 'fr', dict: FR } });
    assert.equal(d.querySelector('.rp-tab[data-tab="general"]').textContent, 'Général');
    assert.equal(d.getElementById('rp_s_PourToi_Title').getAttribute('placeholder'), 'Pour toi');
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
    const base = { ...cfg, ExtendedEnabled: false, Engine: { ...cfg.Engine, HalfLifeDays: 54.04, GateTop: 32, RecencyFloor: 0.137 } };
    const { d, saved } = await open(base);
    await wait(50);
    const box = d.getElementById('rp_c_ExtendedEnabled');
    box.checked = true;
    box.dispatchEvent(new d.defaultView.Event('change', { bubbles: true }));
    assert.equal(d.getElementById('rp_s_Nouveautes_NewReleasedDays').disabled, false);
    d.getElementById('rpForm').requestSubmit();                       // vraie soumission : validation du navigateur comprise
    await wait(50);
    assert.equal(saved.length, 1, 'la configuration doit être enregistrée');
    assert.equal(saved[0].ExtendedEnabled, true);
    assert.equal(saved[0].HomeSections.find((x) => x.Id === 'Nouveautes').NewReleasedDays, 365);
    assert.equal(saved[0].Engine.HalfLifeDays, 54.04);
    assert.equal(saved[0].Engine.GateTop, 32);
});

await test('chaque valeur par défaut d\'un champ numérique respecte ses bornes et son pas', async () => {
    const F = (0, eval)(SRC.match(/var F = (\[[\s\S]*?\n\s*\]);/)[1]);
    const defaults = {};
    for (const file of ['src/Jellyfin.Plugin.RecoPlus/Configuration/PluginConfiguration.cs', 'src/RecoPlus.Engine/Settings.cs', 'src/RecoPlus.Engine/ListPolicy.cs']) {
        for (const m of repoText(file).matchAll(/public\s+(?:int|double)\??\s+(\w+)\s*\{\s*get;\s*set;\s*\}(?:\s*=\s*([^;]+);)?/g)) {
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
    const { d } = await open({ ...cfg, ExcludedUsers: [] }, { '/RecoPlus/Status': { ...status, users: users3 } });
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
    // comptes : propositions par ordre alphabétique (sans tenir compte de la casse ni des accents)
    assert.deepEqual([...d.querySelectorAll('#rp_c_ExcludedUsers_dl option')].map((o) => o.value), ['alice', 'Émile', 'Zoé']);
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
    assert.ok(shown(d.getElementById('rp_s_PourToi_Title')) && shown(d.getElementById('rp_c_SeerrUrl')), 'titres des sections, Seerr : essentiels');
    assert.ok(!shown(d.querySelector('.rp-tab[data-tab="moteur"]')) && !shown(d.getElementById('rp_s_PourToi_TopRandomPercent')), 'moteur, hasard : cachés');
    assert.ok(shown(d.getElementById('rp_l_ExcludedGenres')), 'exclus partout : essentiels');
    level('2');
    assert.ok(shown(d.querySelector('.rp-tab[data-tab="moteur"]')) && shown(d.getElementById('rp_s_PourToi_TopRandomPercent')), 'avancé : moteur et composition');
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

await test('plugins manquants : un avertissement en grand en tête de chaque onglet ; rangée à part sans HSS', async () => {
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
    // rangée à part coupée (nouvelle installation) : son titre est grisé avec la raison, et se rallume avec elle
    const title = d.getElementById('rp_c_ExtendedTitle').closest('.rp-field');
    assert.ok(title.classList.contains('rp-off'));
    assert.match(title.querySelector('.rp-why').textContent, /rangée à part coupée/);
    const sw = d.getElementById('rp_c_StandaloneRow');
    assert.equal(sw.checked, false);
    sw.checked = true;
    sw.dispatchEvent(new d.defaultView.Event('change', { bubbles: true }));
    assert.ok(!title.classList.contains('rp-off'));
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

await test('état relu toutes les 5 s : les champs à jetons ne sont pas refaits quand rien n\'a changé', async () => {
    // une page ouverte et inactive occupait un cœur entier sur une vraie bibliothèque (chaque relecture refaisait la liste de
    // propositions de chaque filtre de chaque section)
    const { d } = await open(cfg, { ...FACETS, '/RecoPlus/Status': { ...status, countries: ['BE', 'FR', 'GB'] } });
    await wait(100);
    let calls = 0;
    d.querySelectorAll('.rp-tokens').forEach((x) => { const f = x.__refresh; x.__refresh = () => { calls++; f(); }; });
    await wait(5300);
    assert.equal(calls, 0, 'aucun champ à jetons refait par la relecture de l\'état');
});

await test('phone: no grid column wider than its container, section card header wraps', async () => {
    // gallery of 2026-12-08 (390 px wide): fields overflowed their frame (columns of at least 280 px) and the summary of a
    // section card got a few pixels, one letter per line (header on one line)
    const css = HTML.slice(HTML.indexOf('<style'), HTML.indexOf('</style>'));
    const fixed = [...css.matchAll(/minmax\((\d+(?:px|em))\s*,/g)].map((m) => m[1]).filter((v) => parseFloat(v) * (v.endsWith('em') ? 16 : 1) > 200);
    assert.deepEqual(fixed, [], 'a column minimum wider than a phone column must be written min(…, 100%)');
    const phone = css.slice(css.indexOf('@media (max-width: 600px)'));
    assert.match(phone, /\.rp-section-head \{ flex-wrap: wrap; \}/);
    assert.match(phone, /\.rp-section-title \{ flex: 1 1 100%; order: -1; \}/);
});

// ---- champs à jetons (plusieurs valeurs libres ou proposées) : un seul composant pour chaque filtre de liste
await test('jetons : frappe caractère par caractère puis Entrée, propositions, retrait par clic et Retour arrière, valeur inconnue gardée', async () => {
    const { d, w, saved } = await open(cfg, FACETS);
    await wait(50);
    const id = 'rp_s_PourToi_Genres';
    const opts = () => [...d.querySelectorAll('#' + id + '_dl option')].map((x) => x.value);
    assert.deepEqual(opts(), ['Animation', 'Drame'], 'propositions : les genres de la bibliothèque');
    // rien n'est ajouté pendant la frappe, même quand le texte égale une proposition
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
    // Retour arrière dans le champ vide : le dernier jeton part
    d.getElementById(id).dispatchEvent(new w.KeyboardEvent('keydown', { key: 'Backspace', bubbles: true, cancelable: true }));
    assert.deepEqual(chipsOf(d, id), ['Drame']);
    // × : retiré, le focus revient au champ ; bouton nommé
    const x = d.querySelector('#' + id + '_chips .rp-chip-x');
    assert.equal(x.getAttribute('aria-label'), 'Retirer Drame');
    removeChip(d, id, 'Drame');
    assert.deepEqual(chipsOf(d, id), []);
    assert.equal(d.activeElement, d.getElementById(id));
    // proposition choisie dans la liste du navigateur : ajoutée tout de suite
    const inp = d.getElementById(id);
    inp.value = 'Animation';
    inp.dispatchEvent(new w.InputEvent('input', { bubbles: true, inputType: 'insertReplacementText' }));
    assert.deepEqual(chipsOf(d, id), ['Animation']);
    // texte laissé en quittant le champ : ajouté (rien de perdu à l'enregistrement)
    typeToken(d, 'rp_s_PourToi_ExcludeTags', 'witch', null);
    d.getElementById('rp_s_PourToi_ExcludeTags').dispatchEvent(new w.Event('change', { bubbles: true }));
    assert.deepEqual(chipsOf(d, 'rp_s_PourToi_ExcludeTags'), ['witch']);
    // bibliothèque : choisie par son nom, enregistrée par son identifiant
    typeToken(d, 'rp_s_PourToi_Libraries', 'anime');
    assert.deepEqual(chipsOf(d, 'rp_s_PourToi_Libraries'), ['Anime']);
    // exclus partout : genres et étiquettes, deux champs séparés
    typeToken(d, 'rp_l_ExcludedTags', 'zombie');
    assert.deepEqual(chipsOf(d, 'rp_l_ExcludedTags'), ['zombie']);
    assert.deepEqual(chipsOf(d, 'rp_l_ExcludedGenres'), ['Documentaire', 'Western']);
    assert.equal(saved.length, 0, 'Entrée n\'envoie jamais le formulaire');
    await submit(d);
    assert.equal(saved.length, 1);
    const pt = saved[0].HomeSections.find((s) => s.Id === 'PourToi');
    assert.deepEqual([pt.Genres, pt.ExcludeTags, pt.Libraries], [['Animation'], ['witch'], ['lib2']]);
    assert.deepEqual([saved[0].Lists.ExcludedGenres, saved[0].Lists.ExcludedTags], [['documentaire', 'Western'], ['zombie']]);
    // relue : les mêmes jetons
    const again = await open(saved[0], FACETS);
    await wait(50);
    assert.deepEqual(chipsOf(again.d, id), ['Animation']);
    assert.deepEqual(chipsOf(again.d, 'rp_s_PourToi_Libraries'), ['Anime']);
    assert.deepEqual(chipsOf(again.d, 'rp_l_ExcludedTags'), ['zombie']);
});

await test('jetons : chaque filtre de liste a « Inclure » et « Exclure », nommés avec leur filtre, dans chaque carte', async () => {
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
    // genres et étiquettes : deux filtres distincts, jamais un seul champ
    assert.notEqual(sec(d, 'PourToi', 'Genres').closest('.rp-filterpair'), sec(d, 'PourToi', 'Tags').closest('.rp-filterpair'));
    assert.deepEqual([...d.querySelectorAll('#rp_s_PourToi_Languages_dl option')].map((x) => x.value).length, 2, 'langues proposées');
});

await test('jetons : page anglaise (libellés, bouton de retrait)', async () => {
    const { d } = await open({ ...cfg, Language: 'English' }, { ...FACETS, '/RecoPlus/I18n': { lang: 'en', dict: {} } });
    await wait(50);
    assert.equal(d.querySelector('label[for="rp_s_PourToi_Genres"]').textContent, EN['Inclure (au moins un)']);
    assert.equal(d.querySelector('label[for="rp_s_PourToi_ExcludeGenres"]').textContent, EN['Exclure']);
    assert.equal(d.querySelector('label[for="rp_l_ExcludedTags"]').textContent, EN['Étiquettes et mots-clés exclus partout']);
    const x = d.querySelector('#rp_l_ExcludedGenres_chips .rp-chip-x');
    assert.equal(x.getAttribute('aria-label'), EN['Retirer {0}'].replace('{0}', 'Documentaire'));
});

await test('cartes : un cadre par groupe, un par sous-ensemble et par filtre ; modèle vierge ; réglages en plus selon le niveau', async () => {
    const { d, w, saved } = await open(cfg);
    await wait(50);
    // quel champ se rapporte à quoi : chaque réglage est dans le cadre de son groupe, les sous-ensembles dans le leur
    const within = (id, key) => sec(d, id, key).closest('.rp-subgroup');
    const nameOf = (x) => x && x.querySelector('.rp-subname').textContent;
    assert.equal(nameOf(within('PourToi', 'TopMinMovies')), 'Haut de liste');
    assert.equal(within('PourToi', 'TopMinMovies'), within('PourToi', 'TopWindow'), 'haut de liste : un seul cadre');
    assert.equal(nameOf(within('PourToi', 'SimilarityShare')), 'Ancrage');
    assert.equal(nameOf(within('PourToi', 'YearMin')), 'Années et note du public');
    assert.equal(nameOf(within('Tendances', 'MinVotesSeries')), 'Seuils des titres hors bibliothèque');
    assert.ok(within('PourToi', 'TopMinMovies').closest('fieldset.rp-sgroup').querySelector('legend').textContent === 'Source');
    assert.equal(within('PourToi', 'Title'), null, 'un réglage du groupe reste dans sa grille');
    // un filtre : inclure et exclure dans la même boîte, sous son nom
    const pair = sec(d, 'PourToi', 'Genres').closest('.rp-filterpair');
    assert.equal(pair, sec(d, 'PourToi', 'ExcludeGenres').closest('.rp-filterpair'));
    assert.equal(pair.querySelector('.rp-pairname').textContent, 'Genres');
    // modèle vierge, en tête des modèles : le classement sans épinglés, sans ancrage ni filtre (fourni par le serveur)
    const from = d.getElementById('rpSectionFrom');
    assert.equal(from.options[0].value, '');
    assert.match(from.options[0].textContent, /^modèle vierge/);
    from.value = ''; d.getElementById('rpSectionAdd').click();
    const id = cardIds(d).at(-1);
    assert.match(id, /^Perso\d+$/);
    // niveau basique (par défaut) : la carte dépliée dit combien de réglages en plus les autres niveaux montrent
    const hint = d.querySelector('#rpSections .rp-section[data-id="' + id + '"] .rp-levelhint');
    assert.ok(!hint.classList.contains('rp-hidden'));
    assert.match(hint.textContent, /Plus de réglages au niveau avancé \(\d+\) ou expert \(\d+\)\./);
    hint.querySelector('button').click();
    assert.equal(d.getElementById('rpLevel').value, '2', 'le lien passe au niveau avancé');
    assert.match(hint.textContent, /^Plus de réglages au niveau expert \(\d+\)\./);
    d.getElementById('rpLevel').value = '3'; d.getElementById('rpLevel').dispatchEvent(new w.Event('change', { bubbles: true }));
    assert.ok(hint.classList.contains('rp-hidden'), 'niveau expert : plus rien de caché');
    await submit(d);
    const blank = saved.at(-1).HomeSections.find((x) => x.Id === id);
    assert.equal(blank.Source, 'Ranking');
    assert.ok(!blank.Pins && !blank.Anchored && !blank.Genres.length, 'rien de particulier');
});

await test('boîtes : repliables par leur titre (un bouton), dépliées par défaut, repliage retenu par le navigateur', async () => {
    const url = 'http://localhost/web/#/configurationpage?name=RecoPlus';
    const first = await open(cfg, { __url: url });
    const d = first.d;
    const boxes = [...d.querySelectorAll('#RecoPlusConfigPage .rp-box')].filter((b) => b.querySelector(':scope > h3'));
    assert.ok(boxes.length > 10);
    boxes.forEach((b) => {
        const btn = b.querySelector(':scope > h3 > button.rp-boxtoggle');
        assert.ok(btn, 'titre sans bouton : ' + b.querySelector('h3').textContent);
        assert.equal(btn.getAttribute('aria-expanded'), 'true', 'dépliée par défaut');
    });
    const box = d.querySelector('[data-fields="fsig"]').closest('.rp-box');
    const btn = box.querySelector('.rp-boxtoggle');
    btn.click();
    assert.equal(btn.getAttribute('aria-expanded'), 'false');
    assert.ok(box.classList.contains('rp-folded'));
    // repliée : ses réglages restent dans la page et sont enregistrés tels quels
    await submit(d);
    assert.equal(first.saved[0].Engine.HalfLifeDays, 90);
    const kept = first.w.localStorage.getItem('recoplus.boxes.folded');
    assert.equal(JSON.parse(kept).length, 1);
    // rechargement : la boîte reste repliée, les autres dépliées
    const again = await open(cfg, { __url: url, __storage: { 'recoplus.boxes.folded': kept } });
    const box2 = again.d.querySelector('[data-fields="fsig"]').closest('.rp-box');
    assert.ok(box2.classList.contains('rp-folded'));
    assert.equal(again.d.querySelectorAll('.rp-box.rp-folded').length, 1);
    box2.querySelector('.rp-boxtoggle').click();
    assert.ok(!box2.classList.contains('rp-folded'));
});

await test('modifier plusieurs sections : choix, valeurs communes ou différentes, seul ce qu\'on touche est appliqué, jetons ajoutés et retirés', async () => {
    const secs = PRESETS.map((x) => (x.Id === 'Tendances' ? { ...x, ExcludeGenres: ['Horreur'] } : x));
    const { d, w, saved } = await open({ ...cfg, HomeSections: secs });
    await wait(50);
    assert.equal(d.getElementById('rp_s_PourToi_pick'), null, 'pas de case de choix hors du mode');
    d.getElementById('rpBulk').click();
    assert.equal(d.getElementById('rpBulk').getAttribute('aria-pressed'), 'true');
    assert.ok(d.getElementById('rp_s_PourToi_pick'), 'une case de choix par carte');
    // en mode de choix, une carte n'est qu'une ligne à cocher : son titre (nom de la case) et son résumé, sans ses outils
    const pickLabel = d.getElementById('rp_s_PourToi_pick').closest('label');
    assert.equal(pickLabel.querySelector('.rp-section-name').textContent, d.querySelector('#rpSections [data-id="PourToi"] .rp-section-name').textContent);
    assert.ok(d.querySelector('#rpSections [data-id="PourToi"] .rp-section-chips .rp-badge'));
    assert.equal(d.querySelectorAll('#rpSections .rp-move, #rpSections .rp-toggle, #rpSections button.raised, #rpSections [id$="_Enabled"]').length, 0);
    // une seule cochée : l'éditeur attend
    d.getElementById('rp_s_PourToi_pick').click();
    assert.match(d.getElementById('rp_bulk_title').textContent, /au moins deux/);
    // raccourci : les listes du moment
    [...d.querySelectorAll('#rpBulkPick button')].find((b) => b.textContent === 'Listes du moment').click();
    assert.match(d.getElementById('rp_bulk_title').textContent, /^Modifier 5 sections/);
    assert.equal(d.getElementById('rp_s_bulk_Title'), null, 'le titre reste propre à chaque section');
    // valeurs différentes : dites, sans en choisir une
    assert.equal(d.getElementById('rp_s_bulk_MinTmdbRating').placeholder, 'valeurs différentes');
    assert.equal(d.getElementById('rp_s_bulk_Content').value, '');
    // jeton présent chez une seule : en pointillé ; ajouter et retirer
    const chip = [...d.querySelectorAll('#rp_s_bulk_ExcludeGenres_chips .rp-chip')].find((x) => x.textContent.startsWith('Horreur'));
    assert.ok(chip.classList.contains('rp-chip-partial'));
    assert.match(chip.querySelector('span').title, /1 sections sur 5/);
    typeToken(d, 'rp_s_bulk_ExcludeGenres', 'Animation');
    removeChip(d, 'rp_s_bulk_ExcludeGenres', 'Horreur');
    setv(d, d.getElementById('rp_s_bulk_Size'), '15', 'input');
    [...d.querySelectorAll('#rpBulkHost button')].find((b) => b.textContent === 'Appliquer aux sections choisies').click();
    await submit(d);
    const got = Object.fromEntries(saved[0].HomeSections.map((x) => [x.Id, x]));
    ['Tendances', 'Populaires', 'Meilleurs', 'Sorties', 'AVenir'].forEach((id) => {
        assert.equal(got[id].Size, 15, id);
        assert.ok(got[id].ExcludeGenres.includes('Animation'), id);
        assert.ok(!got[id].ExcludeGenres.includes('Horreur'), id);
    });
    assert.deepEqual([got.Tendances.MinTmdbRating, got.Populaires.MinTmdbRating, got.AVenir.MinTmdbRating], [6, 6.5, 0], 'pas touché : chacune garde la sienne');
    assert.deepEqual([got.Tendances.Content, got.AVenir.Content], ['Mix', 'Seerr']);
    assert.equal(got.PourToi.Size, 0, 'une section non choisie ne change pas');
    // sortir du mode : plus de cases ni d'éditeur
    d.getElementById('rpBulk').click();
    assert.equal(d.getElementById('rp_s_PourToi_pick'), null);
    assert.equal(d.getElementById('rpBulkHost').children.length, 0);
    assert.ok(d.querySelector('#rpSections [data-id="PourToi"] .rp-toggle'), 'les outils de la carte reviennent');
    void w;
});

await test('activité de l\'accueil : coupée par défaut (réglages grisés), effacement de comptes choisis, tableau de l\'onglet État', async () => {
    const erased = [];
    const activity = { All: { Shown: 40, Opened: 6, Requested: 1, Started: 3, Finished: 1, OpenRate: 0.15 }, BySection: { Tendances: { Shown: 40, Opened: 6, Requested: 1, Started: 3, Finished: 1, OpenRate: 0.15 } },
        ByPosition: { '1-5': { Shown: 20, Opened: 5, Requested: 1, Started: 3, Finished: 1, OpenRate: 0.25 } }, BySettings: { 'Tendances · 1a2b3c4d': { Shown: 40, Opened: 6, Requested: 1, Started: 3, Finished: 1, OpenRate: 0.15 } }, Accounts: 2, Days: 12 };
    const { d, saved } = await open(cfg, {
        '/RecoPlus/Status': { ...status, engine: { ...status.engine, Activity: activity } },
        '/RecoPlus/Activity/Erase': (o) => { erased.push(JSON.parse(o.data)); return { erased: 1, message: 'Effacé : 1 ensemble(s) de données.' }; },
    });
    await wait(50);
    // coupée par défaut : ses réglages grisés avec la raison
    assert.equal(d.getElementById('rp_c_TrackActivity').checked, false);
    assert.ok(d.getElementById('rp_c_ActivityDays').closest('.rp-field').classList.contains('rp-off'));
    assert.match(d.getElementById('rp_c_ActivityDays').closest('.rp-field').textContent, /mesure de l'activité coupée/);
    // effacement : un compte choisi par son nom, deux sortes de données
    typeToken(d, 'rpEraseAccounts', 'alice');
    d.getElementById('rpEraseImpressions').checked = true;
    d.getElementById('rpErase').click();
    await wait(30);
    assert.deepEqual(erased, [{ All: false, Accounts: [users[0].id], Kinds: ['activity', 'impressions'] }]);
    assert.equal(d.getElementById('rpActivityState').textContent, 'Effacé : 1 ensemble(s) de données.');
    // tableau : toutes sections, la section par son titre, une tranche de places, un jeu de réglages
    const cells = [...d.querySelectorAll('#rpActivity tr')].map((r) => [...r.children].map((c) => c.textContent));
    assert.deepEqual(cells[1], ['Toutes sections', '40', '6', '15,0 %', '1', '3', '1']);
    assert.equal(cells[2][0], 'Tendances');
    assert.ok(cells.some((r) => r[0] === 'Places 1-5'));
    assert.ok(cells.some((r) => r[0] === 'Tendances, réglages 1a2b3c4d'));
    // enregistrer sans rien toucher : la mesure reste coupée
    await submit(d);
    assert.equal(saved[0].TrackActivity, false);
});

await test('diversité dans chaque section : coupée par défaut (force de chaque section grisée), rallumée par le réglage commun, sauf là où le goût ne fait pas l\'ordre', async () => {
    const { d, w, saved } = await open(cfg);
    await wait(50);
    const field = (id) => sec(d, id, 'DiversityPercent').closest('.rp-field');
    const common = d.getElementById('rp_e_SectionDiversity');
    assert.equal(common.checked, false);
    assert.ok(field('Suite').classList.contains('rp-off'));
    assert.match(field('Suite').textContent, /diversité appliquée à la liste du compte/);
    common.click();
    await wait(20);
    assert.ok(!field('Suite').classList.contains('rp-off'), 'suite du classement : sa propre diversité');
    assert.match(field('Tendances').textContent, /liste du moment/);
    assert.match(field('ParceQue1').textContent, /section ancrée/);
    assert.match(field('PourToi').textContent, /épinglés/);
    setv(d, sec(d, 'Suite', 'DiversityPercent'), '150', 'input');
    await submit(d);
    assert.equal(saved[0].Engine.SectionDiversity, true);
    assert.equal(saved[0].HomeSections.find((x) => x.Id === 'Suite').DiversityPercent, 150);
    assert.equal(saved[0].HomeSections.find((x) => x.Id === 'Tendances').DiversityPercent ?? 100, 100, 'pas touchée : 100 % (ou absente, défaut du serveur)');
    void w;
});

await test('réglages expérimentaux : une pastille à côté du libellé, la raison dans la bulle, rien d\'autre de marqué', async () => {
    const { d } = await open(cfg);
    await wait(50);
    const marked = (input) => { const f = input.closest('.rp-field'); return !!f.querySelector('.rp-exp') && /Expérimental : .+\./.test(f.querySelector('.rp-tip').getAttribute('aria-label')); };
    assert.ok(marked(d.getElementById('rp_e_SectionDiversity')));
    assert.ok(marked(d.getElementById('rp_e_WOrigin')), 'un facteur du moteur aussi');
    assert.ok(marked(sec(d, 'Suite', 'DiversityPercent')));
    assert.ok(marked(sec(d, 'Tendances', 'QualityShare')) && marked(sec(d, 'Tendances', 'KeepShare')));
    assert.match(sec(d, 'Tendances', 'Ranking').querySelector('option[value="Blend"]').textContent, /\(expérimental\)/);
    // seuls ceux de la liste : chaque pastille est celle d'un réglage marqué, une par champ
    const fields = [...d.querySelectorAll('.rp-exp')].map((x) => x.closest('.rp-field').querySelector('input, select').id.replace(/_on$/, '').replace(/^rp_(?:e|c|s_\w+?)_/, ''));
    assert.deepEqual([...new Set(fields)].sort(), ['DiversityPercent', 'KeepShare', 'QualityShare', 'SectionDiversity', 'WOrigin']);
    assert.ok(!d.getElementById('rp_e_WCollab').closest('.rp-field').querySelector('.rp-exp'));
});

await test('mode expérimental : réglages et options expérimentaux masqués par défaut, visibles avec la case de la boîte Diagnostic', async () => {
    const { d, w } = await open({ ...cfg, CalibrationMethod: 'ChoiceModel' });
    await wait(50);
    const page = d.getElementById('RecoPlusConfigPage');
    // niveau expert : seul le mode expérimental décide ici de ce qui se voit
    const lvl = d.getElementById('rpLevel');
    lvl.value = '3'; lvl.dispatchEvent(new w.Event('change', { bubbles: true }));
    const shown = (e) => w.getComputedStyle(e).display !== 'none';
    const cellOf = (e) => e.closest('.rp-factorcell') || e.closest('.rp-field');
    const exp = [d.getElementById('rp_e_SectionDiversity'), d.getElementById('rp_e_WOrigin'), sec(d, 'Suite', 'DiversityPercent'), sec(d, 'Tendances', 'QualityShare')];
    assert.ok(!page.classList.contains('rp-expmode'), 'coupé par défaut');
    for (const e of exp) { assert.ok(cellOf(e).classList.contains('rp-is-exp') && !shown(cellOf(e)), 'masqué : ' + e.id); }
    assert.ok(shown(cellOf(d.getElementById('rp_e_WCollab'))), 'un réglage ordinaire reste visible');
    // options : celles marquées « (expérimental) », jamais l'option choisie
    const neural = d.querySelector('#rpCalMethod option[value="Neural"]'), blend = sec(d, 'Tendances', 'Ranking').querySelector('option[value="Blend"]');
    assert.ok(neural.hasAttribute('data-exp') && blend.hasAttribute('data-exp'));
    assert.ok(!shown(neural) && !shown(blend), 'options expérimentales masquées');
    assert.ok(shown(d.querySelector('#rpCalMethod option[value="ChoiceModel"]')));
    const box = d.getElementById('rpExp');
    assert.ok(box.closest('.rp-diag'), 'case dans la boîte Diagnostic, à côté du mode développeur');
    box.checked = true; box.dispatchEvent(new w.Event('change', { bubbles: true }));
    assert.ok(page.classList.contains('rp-expmode'));
    for (const e of exp) { assert.ok(shown(cellOf(e)), 'visible : ' + e.id); }
    assert.ok(shown(neural) && shown(blend));
    // masqué, un réglage garde sa valeur et reste enregistré
    box.checked = false; box.dispatchEvent(new w.Event('change', { bubbles: true }));
    assert.ok(!shown(cellOf(d.getElementById('rp_e_WOrigin'))));
});

await test('correction de l\'époque : sous les listes de tous les temps seulement (plusieurs listes pour un même réglage)', async () => {
    const { d, w } = await open(cfg);
    await wait(50);
    assert.ok(sec(d, 'Populaires', 'EraCorrection') && sec(d, 'Meilleurs', 'EraCorrection'));
    assert.ok(!sec(d, 'Tendances', 'EraCorrection') && !sec(d, 'Sorties', 'EraCorrection') && !sec(d, 'PourToi', 'EraCorrection'));
    assert.equal(d.getElementById(sec(d, 'Populaires', 'EraCorrection').id + '_val').textContent, '50 %');
    void w;
});

await test('films ou séries : une section d\'une seule sorte grise les minimums et les votes de l\'autre, et les rallume', async () => {
    const { d, w } = await open(cfg);
    await wait(50);
    const off = (k) => sec(d, 'PourToi', k).closest('.rp-field').classList.contains('rp-off');
    const offT = (k) => sec(d, 'Tendances', k).closest('.rp-field').classList.contains('rp-off');
    assert.ok(!off('TopMinMovies') && !off('TopMinSeries'));
    setv(d, sec(d, 'PourToi', 'Kind'), 'Movies');
    assert.ok(off('TopMinSeries') && !off('TopMinMovies'));
    assert.match(sec(d, 'PourToi', 'TopMinSeries').closest('.rp-field').textContent, /films seulement/);
    setv(d, sec(d, 'PourToi', 'Kind'), 'Series');
    assert.ok(off('TopMinMovies') && !off('TopMinSeries'));
    setv(d, sec(d, 'PourToi', 'Kind'), 'Both');
    assert.ok(!off('TopMinMovies') && !off('TopMinSeries'));
    setv(d, sec(d, 'Tendances', 'Kind'), 'Movies');
    assert.ok(offT('MinVotesSeries') && !offT('MinVotesMovies'));
    void w;
});

await test('classement d\'une liste : ordre de TMDb par défaut (part de la note et part gardée grisées), public et note mêlés les rallume ; à venir : sans objet', async () => {
    const { d, w, saved } = await open(cfg);
    await wait(50);
    const field = (id, k) => sec(d, id, k).closest('.rp-field');
    assert.equal(sec(d, 'Tendances', 'Ranking').value, 'Tmdb');
    assert.ok(field('Tendances', 'KeepShare').classList.contains('rp-off'));
    assert.match(field('Tendances', 'KeepShare').textContent, /classement : ordre de TMDb/);
    setv(d, sec(d, 'Tendances', 'Ranking'), 'Blend');
    assert.ok(!field('Tendances', 'KeepShare').classList.contains('rp-off'));
    assert.ok(!field('Tendances', 'QualityShare').classList.contains('rp-off'));
    assert.ok(field('AVenir', 'Ranking').classList.contains('rp-off'), 'à venir : ni note ni votes');
    await submit(d);
    const got = saved[0].HomeSections.find((x) => x.Id === 'Tendances');
    assert.deepEqual([got.Ranking, got.QualityShare, got.KeepShare], ['Blend', 0.4, 0.7]);
    void w;
});

await test('cartes repliées : une ligne de résumé, dépliées par un bouton, retenues par le navigateur, jamais enregistrées', async () => {
    const { d, w, saved } = await open(cfg, { __url: 'http://localhost/web/' });
    await wait(50);
    // repliées par défaut : en-tête sur une ligne (↑ ↓, interrupteur et titre, résumé, Dupliquer, Supprimer, déplier)
    for (const id of cardIds(d)) {
        assert.ok(bodyOf(d, id).hidden, 'repliée : ' + id);
        const head = d.querySelector('#rpSections .rp-section[data-id="' + id + '"] .rp-section-head');
        assert.deepEqual([...head.children].map((x) => x.className.split(' ')[0] || x.tagName), ['rp-move', 'rp-move', 'rp-section-title', 'raised', 'raised', 'rp-toggle'], id);
        assert.equal(toggleOf(d, id).getAttribute('aria-expanded'), 'false');
        assert.equal(toggleOf(d, id).getAttribute('aria-controls'), 'rp_s_' + id + '_body');
    }
    assert.deepEqual(chipTexts(d, 'Suite'), ['classement', 'en 2 rangées', 'mélange']);
    // les trois « Parce que » repliées se distinguent : chacune dit quel titre aimé elle prend
    assert.deepEqual(['ParceQue1', 'ParceQue2', 'ParceQue3'].map((id) => chipTexts(d, id).at(-1)), ['ancrée : titre aimé n° 1', 'ancrée : titre aimé n° 2', 'ancrée : titre aimé n° 3']);
    // taille 0 = la taille commune : champ vide, dit en filigrane
    assert.equal(sec(d, 'PourToi', 'Size').value, '');
    assert.equal(sec(d, 'PourToi', 'Size').placeholder, 'taille commune');
    assert.deepEqual(chipTexts(d, 'PourToi'), ['classement · épinglés en tête', 'films et séries', 'mélange']);
    assert.match(toggleOf(d, 'Tendances').getAttribute('aria-label'), /Tendances/);
    // déplier : bouton (activé au clavier comme à la souris), état retenu par ce navigateur
    toggleOf(d, 'Tendances').click();
    assert.ok(!bodyOf(d, 'Tendances').hidden);
    assert.equal(toggleOf(d, 'Tendances').getAttribute('aria-expanded'), 'true');
    assert.deepEqual(JSON.parse(w.localStorage.getItem('recoplus.sections.open')), ['Tendances']);
    // une reconstruction (ordre changé) garde l'état ; le résumé suit les réglages
    d.querySelector('#rpSections .rp-section[data-id="PourToi"] button[data-move="1"]').click();
    assert.ok(!bodyOf(d, 'Tendances').hidden && bodyOf(d, 'PourToi').hidden);
    setv(d, sec(d, 'Tendances', 'Content'), 'Local');
    assert.deepEqual(chipTexts(d, 'Tendances'), ['liste : Tendances', 'films et séries', 'bibliothèque seule']);
    // une carte ajoutée ou dupliquée s'ouvre dépliée
    d.querySelector('#rpSections .rp-section[data-id="Nouveautes"] .rp-section-head button.raised').click();
    const dup = cardIds(d)[cardIds(d).indexOf('Nouveautes') + 1];
    assert.ok(!bodyOf(d, dup).hidden, 'copie dépliée');
    // l'état de dépliage n'est jamais dans la configuration
    toggleOf(d, 'Tendances').click();
    await submit(d);
    assert.equal(saved.length, 1);
    assert.ok(!JSON.stringify(saved[0]).includes('recoplus.sections.open') && !('Open' in saved[0].HomeSections[0]) && !('Expanded' in saved[0].HomeSections[0]));
});

await test('cartes toutes repliées : enregistrer ne change aucune valeur, ni de section ni d\'ailleurs', async () => {
    const stored = JSON.parse(JSON.stringify(cfg));
    stored.HomeSections[0].Genres = ['Animation'];
    stored.HomeSections[0].YearMin = 1990;
    stored.HomeSections[1].ExcludeTags = ['zombie'];
    stored.HomeSections[1].TasteShare = 0.63;
    const { d, saved } = await open(stored);
    await wait(50);
    assert.ok(cardIds(d).every((id) => bodyOf(d, id).hidden));
    await submit(d);
    assert.equal(saved.length, 1);
    assert.deepEqual(saved[0].HomeSections, stored.HomeSections);
});

await test('libellés des cartes clairs hors contexte : taille, minimum, 0 = aucune en filigrane', async () => {
    const c = JSON.parse(JSON.stringify(cfg));
    c.HomeSections[0].YearMax = 2010;
    const { d, saved } = await open(c);
    await wait(50);
    const label = (id, k) => d.querySelector('label[for="rp_s_' + id + '_' + k + '"]').textContent;
    assert.equal(label('PourToi', 'Size'), 'Taille de la rangée (titres)');
    assert.equal(label('PourToi', 'MinTitles'), 'Titres au minimum pour afficher la rangée');
    for (const k of ['YearMin', 'MinRating']) { assert.equal(sec(d, 'PourToi', k).value, '', k); assert.equal(sec(d, 'PourToi', k).placeholder, 'aucune', k); }
    assert.equal(sec(d, 'PourToi', 'YearMax').value, '2010');
    setv(d, sec(d, 'PourToi', 'YearMax'), '', 'input');
    await submit(d);
    const pt = saved[0].HomeSections[0];
    assert.deepEqual([pt.YearMin, pt.YearMax, pt.MinRating], [0, 0, 0], 'vide = 0 = aucune');
    // champ à jetons : filigrane et zone visible même vide
    assert.equal(sec(d, 'PourToi', 'Genres').placeholder, 'Rechercher ou saisir…');
    assert.ok(sec(d, 'PourToi', 'Genres').closest('.rp-tokenzone').querySelector('.rp-chips'));
});

// a change within one card rebuilds that card alone: rebuilding them all (1.7.1) lagged and, as Jellyfin upgraded the
// components of the cards above, scrolled the page once the lag was over ("Source of titles", 2026-12-09)
await test('cartes de section : un changement ne reconstruit que sa carte, le reste mis à jour en place', async () => {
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

// common settings greyed by what the sections hold: a change within a card re-greys them too (the targeted refresh of a
// card must not forget them)
await test('réglages communs grisés selon les sections : suivent un changement dans une carte', async () => {
    const { d } = await open({ ...cfg, ExtendedEnabled: true, SeerrEnabled: true });
    await wait(30);
    const off = (k) => d.getElementById('rp_c_' + k).closest('.rp-field').classList.contains('rp-off');
    const repeat = (id, v) => setv(d, sec(d, id, 'RepeatPercent'), String(v), 'input');
    for (const c of d.querySelectorAll('#rpSections .rp-section')) {
        const e = sec(d, c.getAttribute('data-id'), 'RepeatPercent');
        if (e) { setv(d, e, '0', 'input'); }
    }
    assert.ok(off('RowRepeatMax'), 'no section repeats titles: RowRepeatMax without effect');
    repeat('Tendances', 30);
    assert.ok(!off('RowRepeatMax'), 'a section repeats titles: RowRepeatMax counts again');
    setv(d, sec(d, 'PourToi', 'Content'), 'Local');
    assert.ok(off('StandaloneRow'), 'main section library only: the standalone row has nothing to show');
    setv(d, sec(d, 'PourToi', 'Content'), 'Mix');
    assert.ok(!off('StandaloneRow'));
});

finish();
