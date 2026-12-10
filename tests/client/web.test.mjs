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

finish();
