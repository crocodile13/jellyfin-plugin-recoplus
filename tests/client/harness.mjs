import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { dirname, join } from 'node:path';

// Shared tools of the jsdom tests (home script, settings page, users page): a test, a wait, the summary.
// TEST_ONLY=<regular expression> runs only the tests whose name matches (to redo one test quickly).
const only = process.env.TEST_ONLY ? new RegExp(process.env.TEST_ONLY) : null;
let failures = 0;

// a file of the repository (path from its root), read as text
export const ROOT = join(dirname(fileURLToPath(import.meta.url)), '../..');
export const repoText = (path) => readFileSync(join(ROOT, path), 'utf8');

export const wait = (ms) => new Promise((r) => setTimeout(r, ms));

// jsdom windows opened by the running test: closed at its end (their timers stop, the memory is given back; without
// that, a long series ends up exhausting Node's memory)
const opened = [];
export function track(w) { opened.push(w); return w; }

export async function test(name, fn) {
    if (only && !only.test(name)) { return; }
    try { await fn(); console.log('ok   ' + name); } catch (e) { failures++; console.log('FAIL ' + name + '\n     ' + (e.stack || e)); }
    opened.splice(0).forEach((w) => { try { w.close(); } catch { /* already closed */ } });
}

// summary and exit code: 1 as soon as a test failed
export function finish() {
    console.log(failures ? `\n${failures} test(s) failed` : '\nall tests pass');
    process.exit(failures ? 1 : 0);
}
