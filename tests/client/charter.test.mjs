// Interface charter rules checked on the pages themselves (docs/code-charter.md, « Interface »):
// node tests/client/charter.test.mjs (jsdom required).
import assert from 'node:assert/strict';
import { JSDOM } from 'jsdom';
import { test, finish, repoText } from './harness.mjs';
import { open, cfg, HTML, FR, DE, ES } from './configpage.harness.mjs';

const PAGES = { settings: HTML, users: repoText('src/Jellyfin.Plugin.RecoPlus/Web/userPage.html') };
const docOf = (html) => new JSDOM(html).window.document;
// sentences of a text: a full stop, question or exclamation mark ending a word, followed by a space or the end
// (abbreviations apart; « hover over ? » is not the end of a sentence)
const sentences = (text) => (text.replace(/\b(?:e\.g|i\.e|etc|z\.B|p\.ej)\./gi, '').match(/(?<=[\p{L}\p{N})»“”"])[.!?…](?=\s|$)/gu) || []).length;

await test('a box explains itself in two sentences at most, in every language (the paragraph under its title)', () => {
    const d = docOf(HTML), long = [];
    for (const box of d.querySelectorAll('.rp-box')) {
        const first = box.querySelector(':scope > h3 + p');
        const text = first ? first.textContent.trim().replace(/\s+/g, ' ') : '';
        if (!text) { continue; }
        for (const [lang, dict] of [['en', null], ['fr', FR], ['de', DE], ['es', ES]]) {
            const shown = dict ? dict[text] || '' : text;
            if (sentences(shown) > 2) { long.push(`${box.querySelector('h3')?.textContent.trim()} (${lang}): ${sentences(shown)}`); }
        }
    }
    assert.deepEqual(long, []);
});

await test('the accent colour is kept for the main action: one accent button per box at most', () => {
    for (const [name, html] of Object.entries(PAGES)) {
        const d = docOf(html);
        for (const box of d.querySelectorAll('.rp-box')) {
            assert.ok(box.querySelectorAll('.button-submit').length <= 1, `${name}: ${box.querySelector('h3')?.textContent.trim()}`);
        }
    }
});

await test('a disabled button looks disabled, those built by the script included', async () => {
    const { d } = await open(cfg);
    const opacity = (b) => Number(d.defaultView.getComputedStyle(b).opacity || 1);
    for (const id of ['rpExpStart', 'rpCalApply', 'rpRecompute']) {
        const b = d.getElementById(id);
        b.disabled = false;
        assert.equal(opacity(b), 1, id + ', active');
        b.disabled = true;
        assert.equal(opacity(b), 0.3, id + ', disabled');
    }
});

await test('the reason of a whole section card does not climb over its labels (a field reason does, over the empty margin of its field)', async () => {
    const { d } = await open(cfg);
    const reasons = [...d.querySelectorAll('.rp-section-why')];
    assert.ok(reasons.length > 1);
    for (const r of reasons) { assert.ok(parseFloat(d.defaultView.getComputedStyle(r).marginTop) >= 0, r.closest('.rp-section').getAttribute('data-id')); }
});

await test('our CSS takes its colours from the theme: a colour only as the fallback of a variable', () => {
    const withoutVars = (css) => {
        // drop every var(...) with its fallback (which may hold parentheses itself)
        let out = '', depth = 0;
        for (let i = 0; i < css.length; i++) {
            if (depth === 0 && css.startsWith('var(', i)) { depth = 1; i += 3; continue; }
            if (depth > 0) { if (css[i] === '(') { depth++; } else if (css[i] === ')') { depth--; } continue; }
            out += css[i];
        }
        return out;
    };
    for (const [name, html] of Object.entries(PAGES)) {
        const css = [...docOf(html).querySelectorAll('style')].map((s) => s.textContent).join('\n').replace(/\/\*[\s\S]*?\*\//g, '');
        const hard = withoutVars(css).match(/#[0-9a-f]{3,8}\b|\brgba?\([^)]*\)|\bhsla?\([^)]*\)/gi) || [];
        assert.deepEqual(hard, [], name);
    }
});

await test('a setting comes after the ones it depends on, in the same block: the main choice first, its details below', async () => {
    const { d } = await open(cfg);
    // docs/page-dependencies.md, generated from the page's signals: | Setting | Greyed from |
    const map = [...repoText('docs/page-dependencies.md').matchAll(/^\| (\w+) \| (.+) \|$/gm)].filter((m) => m[1] !== 'Setting');
    const field = (key) => d.querySelector(`#rp_c_${key}, #rp_e_${key}, #rp_l_${key}`);
    const before = [];
    let compared = 0;
    for (const [, key, from] of map) {
        const it = field(key), block = it && it.closest('[data-fields]');
        for (const dep of from.split(', ').map((x) => field(x.split(' ')[0])).filter((x) => x && block && x !== it && block.contains(x))) {
            compared++;
            if (it.compareDocumentPosition(dep) & 4) { before.push(`${key} before ${dep.id}`); }   // 4: dep follows it
        }
    }
    assert.ok(compared > 20, `pairs compared: ${compared}`);
    assert.deepEqual(before, []);
});

finish();
