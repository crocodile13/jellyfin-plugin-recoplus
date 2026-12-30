// What depends on what in the settings page, read from the page's own signals: node tests/client/page-dependencies.check.mjs
// (jsdom required; RP_DEPS_WRITE=1 rewrites docs/page-dependencies.md from the page). Two pages opened per setting read by a
// greying rule: too long for the jsdom loop (*.test.mjs), run by its own CI job, beside the others.
import assert from 'node:assert/strict';
import { readFileSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { test, wait, finish, ROOT } from './harness.mjs';
import { open, cfg, submit } from './configpage.harness.mjs';

const EN = { '/RecoPlus/I18n': { lang: 'en', dict: {} } };
const base = { ...cfg, Language: 'English', SeerrEnabled: true, ExtendedEnabled: true };
// the greying of the whole page: each setting (common and in the cards), greyed or not, and why
function greying(d) {
    return Object.fromEntries([...d.querySelectorAll('.rp-field, .rp-factor')].map((f) => {
        const input = f.querySelector('input, select, textarea');
        const why = f.querySelector('.rp-why');
        return [input && input.id, f.classList.contains('rp-off') + ' ' + (why ? why.textContent : '')];
    }).filter(([id]) => id));
}
// a value a user could pick instead of the current one
function flip(d, e) {
    const w = d.defaultView;
    if (e.type === 'checkbox') { e.checked = !e.checked; } else if (e.tagName === 'SELECT') {
        const o = [...e.options].find((x) => x.value !== e.value && !x.disabled);
        if (!o) { return false; }
        e.value = o.value;
    } else if (e.type === 'range' || e.type === 'number') {
        const min = parseFloat(e.min || '0'), max = parseFloat(e.max || '100'), v = parseFloat(e.value || '0');
        e.value = String(v > min ? min : max);
    } else { return false; }
    e.dispatchEvent(new w.Event(e.type === 'range' || e.type === 'number' ? 'input' : 'change', { bubbles: true }));
    return true;
}
const reads = new Map();   // greying rule → what it read, over every state the test went through
function record(w) {
    for (const n of w.RecoPlusUi.signals.graph()) {
        if (n.kind !== 'computed' || !n.name.startsWith('why:')) { continue; }
        const set = reads.get(n.name) || new Set();
        n.reads.forEach((r) => set.add(r));
        reads.set(n.name, set);
    }
}

// the causes: every setting a greying rule reads, in the default settings
const first = await open(base, EN);
await wait(50);
record(first.w);
const causes = [...new Set(first.w.RecoPlusUi.signals.graph().filter((n) => n.kind === 'signal' && n.name.startsWith('field:')).map((n) => n.name.slice(6)))].sort();
first.w.close();

await test('the greying rules read the settings that make them (at least 40 of them)', () => {
    assert.ok(causes.length >= 40, causes.length + ' settings read by a greying rule');
});

// each cause changed as a user would, in its own test (its pages released at its end: a hundred jsdom windows kept to
// the end of one test exhaust Node's memory): the page greys exactly as a page loaded with the same settings
const skipped = [];
for (const id of causes) {
    await test('after changing ' + id.replace(/^rp_c_/, '') + ', the page greys as a page loaded with the same settings', async () => {
        const { w, d, saved } = await open(base, EN);
        await wait(30);
        const e = d.getElementById(id);
        if (!e || e.disabled || !flip(d, e)) { skipped.push(id.replace(/^rp_[ce]_/, '')); return; }   // not a value a user can change here
        await wait(10);
        record(w);
        const live = greying(d);
        await submit(d);
        const again = await open(saved.at(-1), EN);
        await wait(30);
        assert.deepEqual(live, greying(again.d), 'a greying stayed stale: a dependency is missing');
    });
}

await test('the causes left out above are known, each with its reason', () => {
    // countries typed as free text, or greyed in the settings the test starts from
    assert.deepEqual(skipped.sort(), ['RatingCountry', 'Region', 'RegionFallback', 'RowRepeatMax']);
});

await test('the map of the dependencies (docs/page-dependencies.md) is the one the page has', () => {
    // readable names: a setting by its key, an engine factor's switch « (on) », the shared states by what they are
    const STATES = { sections: 'the sections', countries: 'known countries', 'field:rpCalMethod': 'calibration method' };
    const name = (x) => STATES[x] || x.replace(/^why:/, '').replace(/^field:rp_[ce]_/, '').replace(/_on$/, ' (on)');
    const rows = [...reads].filter(([, r]) => r.size > 0).sort(([a], [b]) => a.localeCompare(b))
        .map(([k, r]) => `| ${name(k)} | ${[...r].map(name).sort().join(', ')} |`);
    const md = ['# What greys each setting of the settings page', '',
        'Generated from the page\'s own signals by `tests/client/page-dependencies.check.mjs` (`RP_DEPS_WRITE=1` rewrites it); CI',
        'fails when it no longer matches the page. Each setting is greyed (without effect, with its reason) from the settings',
        'and states it reads: a change of one of them refreshes it, and nothing else. Read over the default settings and over',
        'each one changed in turn.', '',
        '| Setting | Greyed from |', '|---|---|', ...rows, ''].join('\n');
    const file = join(ROOT, 'docs/page-dependencies.md');
    if (process.env.RP_DEPS_WRITE) { writeFileSync(file, md); }
    assert.equal(readFileSync(file, 'utf8'), md, 'docs/page-dependencies.md is stale: RP_DEPS_WRITE=1 node page-dependencies.check.mjs');
});

finish();
