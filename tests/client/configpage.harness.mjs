// The settings page under test (jsdom): the page, its sources, the server's answers simulated, and helpers shared by the
// settings page suites (configpage*.test.mjs).
import assert from 'node:assert/strict';
import { JSDOM } from 'jsdom';
import { readdirSync } from 'node:fs';
import { join } from 'node:path';
import { repoText, track, ROOT, wait } from './harness.mjs';

const HTML = repoText('src/Jellyfin.Plugin.RecoPlus/Web/configPage.html');
// <script> block of the page and page without code, read by jsdom's HTML parser (which runs nothing by default), never by
// a regular expression on HTML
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
// today's settings (the old ones, read once at a migration, are in another file)
const CONFIG_CS = ['PluginConfiguration.cs', 'PluginConfiguration.Activity.cs'].map((f) => repoText('src/Jellyfin.Plugin.RecoPlus/Configuration/' + f)).join('\n');
const csProps = (text) => new Set([...text.matchAll(/public\s+[\w<>?.,\s]+?\s+(\w+)\s*\{\s*get;\s*set;/g)].map((m) => m[1]));
const PROPS = {
    c: csProps(CONFIG_CS),
    e: csProps(repoText('src/RecoPlus.Engine/Settings.cs')),
    l: csProps(repoText('src/RecoPlus.Engine/ListPolicy.cs')),
};

const users = [{ id: 'aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa', name: 'alice', ready: true }, { id: 'bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb', name: 'bob', ready: false }];
const PAGE_VERSION = /data-version="([\d.]+)"/.exec(HTML)[1];
const status = { version: PAGE_VERSION, engine: { UsersWithRecs: 1 }, alerts: [], checks: [], disabled: {}, hss: 'ok', secrets: { seerrApiKey: 'non défini', webhookUrl: 'non défini', webhookToken: 'non défini' }, calibration: {}, canRollback: false, users };

// « #id » alone, what the page asks thousands of times: jsdom's selector engine walks the whole page for it (70 % of a
// test's time), its index of identifiers answers at once. Same answer: the first in the page if it is inside, otherwise the walk
function indexIds(w) {
    const proto = w.Element.prototype, walk = proto.querySelector;
    proto.querySelector = function (sel) {
        const m = this.isConnected && /^#([\w-]+)$/.exec(sel);
        const e = m && this.ownerDocument.getElementById(m[1]);
        if (m && !e) { return null; }
        return e && e !== this && this.contains(e) ? e : walk.call(this, sel);
    };
}

async function open(cfg, extra) {
    // extra.__url: a page with an address, hence local storage (without an address jsdom gives none: the page does without)
    const dom = new JSDOM(HTML, { runScripts: 'outside-only', pretendToBeVisual: true, ...(extra && extra.__url ? { url: extra.__url } : {}) });
    const w = track(dom.window);
    indexIds(w);
    // extra.__storage: local storage already filled (a page reloaded in the same browser)
    Object.entries((extra && extra.__storage) || {}).forEach(([k, v]) => w.localStorage.setItem(k, v));
    const saved = [], calls = [];
    const store = JSON.parse(JSON.stringify(cfg));
    w.Dashboard = { showLoadingMsg() {}, hideLoadingMsg() {}, alert(m) { throw new Error(m); }, processPluginConfigurationUpdateResult() {} };
    w.ApiClient = {
        getUrl: (p, q) => '/' + p + (q ? '?' + new URLSearchParams(q) : ''),
        ajax: (o) => {
            const u = o.url.split('?')[0];
            calls.push(o.url);
            return Promise.resolve(extra && extra[u] !== undefined ? (typeof extra[u] === 'function' ? extra[u](o) : withoutNulls(extra[u])) : u === '/RecoPlus/I18n' ? { lang: 'fr', dict: FR } : u === '/RecoPlus/Status' ? status : u === '/RecoPlus/Genres' ? ['Animation', 'Documentaire', 'Science-Fiction']
                : u === '/RecoPlus/Sections/Presets' ? JSON.parse(JSON.stringify(DEFAULTS))
                : u === '/RecoPlus/Sections/Blank' ? JSON.parse(JSON.stringify(BASE)) : {});
        },
        getPluginConfiguration: () => Promise.resolve(JSON.parse(JSON.stringify(store))),
        // as Jellyfin: what is saved is what the next read gives (a setting saved on its own, then the form, keeps it)
        updatePluginConfiguration: (id, c) => {
            saved.push(JSON.parse(JSON.stringify(c)));
            Object.keys(store).forEach((k) => delete store[k]);
            Object.assign(store, JSON.parse(JSON.stringify(c)));
            return Promise.resolve({});
        },
    };
    w.confirm = () => true;
    // extra.__hook(window): changes the simulated server before the page starts (a slow or failing answer)
    if (extra && extra.__hook) { extra.__hook(w); }
    // ui.js, which the page loads first (palette, token field): already in the browser by default; extra.__uiBefore: what
    // the browser already has instead (a script text, such as the ui.js of an older Reco+), then extra.__uiServed: what
    // the server answers for the page's request, or null when it cannot be reached
    const ui = extra && '__uiServed' in extra;
    w.eval(ui ? ((extra && extra.__uiBefore) || '') : UI_SCRIPT);
    w.eval(PAGE_SCRIPT);
    const page = w.document.querySelector('#RecoPlusConfigPage');
    page.dispatchEvent(new w.Event('pageshow'));
    if (ui) {
        const tag = w.document.querySelector('script[src*="ui.js"]');
        if (extra.__uiServed === null) { tag.dispatchEvent(new w.Event('error')); } else { w.eval(extra.__uiServed); tag.dispatchEvent(new w.Event('load')); }
    }
    await page.__rpReady;           // language loaded, page built
    return { w, d: w.document, saved, calls };
}

// the page left then shown again once the server answers this status (a finished calibration, for example)
async function openWithStatus(cfg, st) {
    const page = await open(cfg), { w, d } = page, ajax = w.ApiClient.ajax;
    w.ApiClient.ajax = (o) => (o.url.split('?')[0] === '/RecoPlus/Status' ? Promise.resolve(st) : ajax(o));
    d.querySelector('#RecoPlusConfigPage').dispatchEvent(new w.Event('pageshow'));
    await wait(80);
    return page;
}

function fieldsOf(html) {
    const src = html.match(/var F = \[([\s\S]*?)\n\s*\];/)[1];
    return [...src.matchAll(/^\s*\['(\w+)',\s*'((?:[^'\\]|\\.)*)',\s*'((?:[^'\\]|\\.)+)',\s*'((?:[^'\\]|\\.)*)',\s*[\d.]+,\s*[\d.]+,\s*[\d.]+,\s*'(\w+)',\s*'([cel])'/gm)]
        .map((m) => ({ key: m[1], label: m[2], type: m[3], tip: m[4], group: m[5], target: m[6] }));
}

// default sections, as the server sends them (HomeSection.Presets, RecoPlus/Sections/Presets): a ranking section with
// its default values, then what each preset section changes
const BASE = {
    Id: '', Enabled: true, Saga: true, LongAgoWatched: false, LongAgoYears: 3, ProposeMarked: false, OtherVersionPercent: 0, OtherVersionUnlessBetter: true, Source: 'Ranking', Pins: false, List: 'Tendances', Window: 'Week', ListCount: 40, ReleasedDays: 60, LibraryThresholds: false, NewDays: 30,
    NewTopPercent: 100, DiversityPercent: 100, SeriesSeasonDays: 0, EraCorrection: 0, NewReleasedDays: 365, Ranking: 'Tmdb', QualityShare: 0.4, KeepShare: 0.7, Kind: 'Both', TitleMovies: '', TitleSeries: '', Genres: [], ExcludeGenres: [], People: [], Studios: [], Tags: [],
    Countries: [], Languages: [], Libraries: [], ExcludePeople: [], ExcludeStudios: [], ExcludeTags: [], ExcludeCountries: [], ExcludeLanguages: [],
    ExcludeLibraries: [], TopWindow: 0, TopRandomPercent: 0, TopMinMovies: 0, TopMinSeries: 0, YearMin: 0, YearMax: 0, MinRating: 0, MinPopularity: 0, MinVotesMovies: 0, MinVotesSeries: 0, MinTmdbRating: 0,
    TasteFloor: 0, OrderBy: 'Taste', TasteShare: 0.6, Rotation: 0, Anchored: false, SimilarityShare: 0.7, AnchorRows: 1, Content: 'Mix', MixMode: 'Interleave', MixEvery: 3,
    MinFree: 0, MaxFree: 0, DiscoverySlots: 0, Title: '', Size: 0, MinTitles: 0, RepeatPercent: 0,
};
const list = (id, taste, rot, pop, votes, rating, floor, more) => ({ Id: id, Source: 'List', List: id, TasteShare: taste, Rotation: rot, MinPopularity: pop, MinVotesMovies: votes,
    MinVotesSeries: Math.round(votes / 4), MinTmdbRating: rating, TasteFloor: floor, ...more });
const PRESETS = [{ Id: 'PourToi', Pins: true }, list('Tendances', 0.6, 0.3, 25, 0, 6, 0.3, { SeriesSeasonDays: 60 }), list('Populaires', 0.6, 0.6, 0, 1000, 6.5, 0.3, { ListCount: 80, EraCorrection: 0.5 }),
    list('Meilleurs', 0.4, 0.5, 0, 5000, 8, 0.2, { EraCorrection: 0.5 }),
    list('Sorties', 0.3, 0.3, 10, 100, 6.5, 0.1, { LibraryThresholds: true }), list('AVenir', 0.8, 0.3, 5, 0, 0, 0.5, { Content: 'Seerr' }),
    { Id: 'Nouveautes', Source: 'New', NewTopPercent: 25, MinTitles: 4 }, ...[1, 2, 3].map((i) => ({ Id: 'ParceQue' + i, Anchored: true, MinTitles: 6 })), { Id: 'Suite', Kind: 'Split' }]
    .map((x) => ({ ...JSON.parse(JSON.stringify(BASE)), ...x }));
// what the server sends as default sections since 1.8.0 (HomeSection.Presets): the same, with one « Because you liked … »
// section of three rows in place of three sections; PRESETS stay the sections of an installation from before
const DEFAULTS = PRESETS.filter((x) => x.Id !== 'ParceQue2' && x.Id !== 'ParceQue3').map((x) => (x.Anchored ? { ...x, AnchorRows: 3 } : x));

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
// the home tab open, every level shown, the section's card unfolded: a hidden field takes no focus
const reveal = (d, id) => {
    d.querySelector('.rp-tab[data-tab="accueil"]').click();
    setv(d, d.getElementById('rpLevel'), '3');
    toggleOf(d, id).click();
};
const setv = (d, e, v, ev = 'change') => { e.value = v; e.dispatchEvent(new d.defaultView.Event(ev, { bubbles: true })); };
// token fields: values shown, removal by ×, typing character by character then Enter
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

// submits the form for real (requestSubmit runs the browser's validation, as a click on Save does)
const submit = async (d) => { d.getElementById('rpForm').requestSubmit(); await wait(50); };

// facets of the library (libraries, genres, countries…) as the server sends them
const FACETS = { '/RecoPlus/Facets': { libraries: [{ id: 'lib1', name: 'Films' }, { id: 'lib2', name: 'Anime' }], genres: ['Animation', 'Drame'], countries: ['Japan', 'France'], languages: ['ja', 'fr'], studios: ['Studio Ghibli'], tags: ['witch'] } };

// the section cards in their order on the page
const cardIds = (d) => [...d.querySelectorAll('#rpSections .rp-section')].map((c) => c.getAttribute('data-id'));

// a server's answer as the page receives it: Jellyfin leaves the null values out
const withoutNulls = (x) => (x && typeof x === 'object' ? JSON.parse(JSON.stringify(x, (k, v) => (v === null ? undefined : v))) : x);

export { HTML, PAGE_SCRIPT, SRC_DIR, SRC, UI_SCRIPT, FR, DE, ES, EN, pageWithoutCode, csProps, CONFIG_CS, PROPS, users, status, open, openWithStatus, fieldsOf, BASE, list, PRESETS, DEFAULTS, cfg, sec, chipTexts, toggleOf, bodyOf, reveal, setv, chipsOf, removeChip, typeToken, submit, FACETS, cardIds };
