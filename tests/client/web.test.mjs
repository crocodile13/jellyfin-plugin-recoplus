// Checks over every page and script of Web/ read as text (no DOM): node tests/client/web.test.mjs
import assert from 'node:assert/strict';
import { readdirSync } from 'node:fs';
import { join } from 'node:path';
import { test, finish, repoText, ROOT } from './harness.mjs';

await test('no HTML is ever inserted from a string in any page or script (only emptied)', () => {
    // text from outside (titles, logs, server messages) goes in through textContent: a string parsed as HTML would run
    // what it carries; emptying an element (innerHTML = '') parses nothing
    const web = 'src/Jellyfin.Plugin.RecoPlus/Web';
    const files = readdirSync(join(ROOT, web), { recursive: true }).filter((f) => /\.(js|html)$/.test(f));
    assert.ok(files.length >= 4);
    for (const f of files) {
        const src = repoText(web + '/' + f);
        assert.doesNotMatch(src, /insertAdjacentHTML|outerHTML\s*=|document\.write|createContextualFragment|DOMParser/, f);
        for (const m of src.matchAll(/\.innerHTML\s*(\+?=)\s*([^;\n]*)/g)) {
            // the empty string in any quotes (the bundled page writes "")
            assert.ok(m[1] === '=' && /^(''|""|``)$/.test(m[2].trim()), `${f}: innerHTML ${m[1]} ${m[2].trim()}`);
        }
    }
});

await test('the settings page offers to erase exactly the kinds of data the server erases (AccountData.Kinds)', () => {
    const server = [...repoText('src/Jellyfin.Plugin.RecoPlus/Data/AccountData.cs').match(/Kinds = \{([^}]*)\}/)[1].matchAll(/"(\w+)"/g)].map((m) => m[1]);
    const page = [...repoText('src/Jellyfin.Plugin.RecoPlus/Web/configPage/main.js').match(/var kinds = \[(.*?)\]\s*\n/s)[1].matchAll(/'rpErase\w+', '(\w+)'/g)].map((m) => m[1]);
    assert.ok(server.length >= 4);
    assert.deepEqual(page, server);
});

await test('the settings page names the sections with the server\'s default titles (HomeScreenSectionsIntegration.Default*)', () => {
    const cs = repoText('src/Jellyfin.Plugin.RecoPlus/Integration/HomeScreenSectionsIntegration.cs');
    const server = Object.fromEntries([...cs.matchAll(/Default(\w+) = "([^"]+)"/g)].map((m) => [m[1], m[2]]));
    const js = repoText('src/Jellyfin.Plugin.RecoPlus/Web/configPage/sections.js');
    const table = (name) => new Function('return ' + js.match(new RegExp('var ' + name + ' = (\\{[\\s\\S]*?\\});'))[1])();
    const titles = table('TITLES'), lists = table('LIST_NAMES');
    // the page's fixed titles: the server's of the same name (PourToi, Suite, New, Movies, Series), Because and Custom too
    const names = { PourToi: 'PourToi', Suite: 'Suite', Because: 'Because', New: 'New', Custom: 'Custom', Movies: 'Movies', Series: 'Series' };
    assert.deepEqual(Object.keys(titles).sort(), Object.keys(names).sort());
    for (const [k, v] of Object.entries(names)) { assert.equal(titles[k], server[v], k); }
    // each list's name: the one the server's DefaultTitle gives it (HomeRows.X => DefaultY)
    const rule = cs.slice(cs.indexOf('public static string DefaultTitle(HomeSection sec)'));
    const body = rule.slice(rule.indexOf('sec.List switch'));
    const byList = Object.fromEntries([...body.slice(0, body.indexOf('};')).matchAll(/HomeRows\.(\w+) => Default(\w+)/g)].map((m) => [m[1], server[m[2]]]));
    for (const [list, title] of Object.entries(byList)) { assert.equal(lists[list], title, list); }
    assert.equal(lists.AVenir, server.Upcoming);   // the server's fallback for any other list
});

await test('the settings test offers exactly the settings the server may vary, in its order (Experiments.Setting)', () => {
    const cs = repoText('src/RecoPlus.Engine/Experiments.Settings.cs');
    const server = [...cs.slice(cs.indexOf('public enum Setting')).match(/\{([\s\S]*?)\}/)[1].matchAll(/^\s*(\w+),\s*$/gm)].map((m) => m[1]);
    const page = [...repoText('src/Jellyfin.Plugin.RecoPlus/Web/configPage/experiment.js').match(/var EXP_KEYS = \[([^\]]*)\]/)[1].matchAll(/'(\w+)'/g)].map((m) => m[1]);
    assert.equal(server.length, 5);
    assert.deepEqual(page, server);
});

await test('the translation dictionaries are in the order of their keys (a new text takes its place, PRs do not conflict at the end)', () => {
    // by code points, as tools/i18n.py sort writes them
    const before = (a, b) => { const x = [...a], y = [...b]; for (let i = 0; i < Math.min(x.length, y.length); i++) { if (x[i] !== y[i]) { return x[i].codePointAt(0) < y[i].codePointAt(0); } } return x.length < y.length; };
    for (const name of ['french', 'german', 'spanish']) {
        const keys = Object.keys(JSON.parse(repoText('src/RecoPlus.Engine/' + name + '.json')));
        const at = keys.findIndex((k, i) => i > 0 && !before(keys[i - 1], k));
        assert.equal(at, -1, name + '.json: « ' + keys[at] + ' » out of order: python3 tools/i18n.py sort');
    }
});

await test('French quotation marks keep their word at the end of a line, for the server as for the page', () => {
    const fr = JSON.parse(repoText('src/RecoPlus.Engine/french.json'));
    const loose = Object.values(fr).filter((v) => /« | »/.test(v));
    assert.deepEqual(loose, [], 'plain space inside « »: python3 tools/i18n.py sort');
    assert.ok(Object.values(fr).some((v) => v.includes('«\u00a0')), 'the dictionary still quotes something');
});

finish();
