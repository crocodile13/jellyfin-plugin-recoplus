// Languages of the settings page in a simulated DOM: every text translated, the page in each language:
// node tests/client/configpage-language.test.mjs (jsdom required).
import assert from 'node:assert/strict';
import { test, wait, finish, repoText } from './harness.mjs';
import { SRC, FR, DE, ES, EN, pageWithoutCode, status, open, fieldsOf, PRESETS, cfg, chipTexts, FACETS } from './configpage.harness.mjs';

// French texts of the page: text nodes and HTML attributes, F fields, t('…') / tf('…') literals, label tables
// settings of a section (the script's SF table): key, label, type, help, group, level, default shown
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
    // a drop-down list's options written outside the F and SF tables (the settings test's form)
    for (const m of js.matchAll(/'enum:((?:[^'\\\n]|\\.)*)'/g)) unq(m[1]).split(',').filter((o) => o.includes('=')).forEach((o) => add(o.split('=')[1]));
    for (const m of js.match(/var SOURCE_NAMES = \{([^}]*)\}/)[1].matchAll(/'((?:[^'\\]|\\.)*)'/g)) add(unq(m[1]));
    // section settings (SF table): label, help, options, default shown
    for (const f of sectionFields()) { add(unq(f.label)); add(unq(f.tip)); add(unq(f.def)); if (f.type.startsWith('enum:')) unq(f.type).slice(5).split(',').forEach((o) => add(o.split('=')[1])); }
    // shared name of the two token fields of a list filter (last column of the SF table)
    for (const m of js.match(/var SF = \[([\s\S]*?)\n\s*\];/)[1].matchAll(/'tokens',[^\n]*, '', '((?:[^'\\]|\\.)*)'\],?$/gm)) add(unq(m[1]));
    return keys;
}

await test('by default, each section mixes library and Seerr (Upcoming: outside the library), server and page agree', async () => {
    const cs = repoText('src/RecoPlus.Engine/HomeSection.Presets.cs');
    assert.match(cs, /var s = new HomeSection \{ Id = id, Content = RowSource\.Mix \};/);
    assert.match(cs, /case HomeRows\.AVenir:[\s\S]{0,120}s\.Content = RowSource\.Seerr;/);
    assert.deepEqual(PRESETS.filter((x) => x.Content !== 'Mix').map((x) => x.Id), ['AVenir']);
    assert.match(SRC, /\['Content', 'Content', [^\n]*'ext', '1', 'mix'\]/);
});

await test('calibration: default method = learned choice model (fast), not automatic', async () => {
    const cs = repoText('src/Jellyfin.Plugin.RecoPlus/Configuration/PluginConfiguration.cs');
    assert.match(cs, /CalibrationMethod CalibrationMethod \{ get; set; \} = CalibrationMethod\.ChoiceModel;/);
    const c = JSON.parse(JSON.stringify(cfg)); delete c.CalibrationMethod;
    const { d } = await open(c);
    await wait(30);
    assert.equal(d.getElementById('rpCalMethod').value, 'ChoiceModel');
    assert.equal(d.getElementById('rpCalMethod').options[0].value, 'ChoiceModel');
});

await test('language: each text of the page has its French, German and Spanish translation (same parameters)', async () => {
    const keys = pageTexts();
    assert.ok(keys.size > 400, 'textes trouvés : ' + keys.size);
    for (const [name, dict] of [['fr', FR], ['de', DE], ['es', ES]]) {
        assert.deepEqual([...keys].filter((k) => !dict[k]), [], name + ' : sans traduction');
    }
    for (const k of keys) {
        const ph = (x) => [...new Set((x.match(/\{[\w:]+\}|\{\d{1,2}(?=, plural,)/g) || []).map((p) => (p === '{titre}' ? '{title}' : p.replace(/\}?$/, '}'))))].sort().join();
        assert.equal(ph(FR[k]), ph(k), 'paramètres : ' + k);
    }
    // every French literal of the script (outside comments, F fields and CSS classes) goes through the dictionary
    const js = SRC.replace(/^\s*\/\/.*$/gm, '').replace(/\s\/\/ [^'\n]*$/gm, '');
    const body = js.replace(/var F = \[[\s\S]*?\n\s*\];/, '').replace(/var SF = \[[\s\S]*?\n\s*\];/, '')
        // class lists and selectors are recognised by their place in the code, not by a prefix
        .replace(/'class': '[^'\n]*'/g, '').replace(/(?:querySelector(?:All)?|closest|classList\.\w+)\('[^'\n]*'/g, '');
    const stray = [...body.matchAll(/'((?:[^'\\\n]|\\.)*)'/g)].map((m) => m[1].replace(/\\'/g, "'"))
        .filter((x) => /[a-zà-ÿ]{2,}[ '’][a-zà-ÿ«»]|[à-ÿ]/i.test(x) && !FR[x] && !/^(rp-|use strict|Playback Reporting|enum:)/.test(x));
    assert.deepEqual(stray, [], 'textes du script hors dictionnaire');
    // a list option without a label (a comma in a label) would give « undefined »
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

await test('language: page in English (setting or Jellyfin\'s language), server texts asked in English', async () => {
    // status texts: rendered by the server in the language asked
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
    // no text of the page left in French
    const fr = [];
    const walker = d.createTreeWalker(ui, d.defaultView.NodeFilter.SHOW_TEXT, { acceptNode: (x) => (x.parentNode.nodeName === 'SCRIPT' || x.parentNode.nodeName === 'STYLE' ? 2 : 1) });
    let n; while ((n = walker.nextNode())) { const k = n.nodeValue.trim(); if (k && EN[k] && EN[k] !== k) fr.push(k); }
    ui.querySelectorAll('[title],[placeholder],[aria-label]').forEach((e) => ['title', 'placeholder', 'aria-label'].forEach((a) => { const v = e.getAttribute(a); if (v && EN[v] && EN[v] !== v) fr.push(v); }));
    assert.deepEqual(fr, []);
    const left = (ui.textContent.match(/.{0,60}(Sans effet|Par défaut :|Valeur évaluée).{0,60}/g) || []);
    assert.deepEqual(left, [], 'texte composé resté en français');
    // every API call carries the page's language
    assert.ok(calls.filter((u) => !u.startsWith('/RecoPlus/I18n')).every((u) => /[?&]lang=en(&|$)/.test(u)), calls.join(' '));
});

await test('language: page in German (dictionary completed with English by the server), decimal comma, nothing English nor French', async () => {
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

await test('language: without a dictionary (server unreachable or French), the page stays in French', async () => {
    const { d } = await open(cfg, { '/RecoPlus/I18n': { lang: 'fr', dict: FR } });
    assert.equal(d.querySelector('.rp-tab[data-tab="general"]').textContent, 'Général');
    assert.equal(d.getElementById('rp_s_PourToi_Title').getAttribute('placeholder'), 'Pour toi');
});

finish();
