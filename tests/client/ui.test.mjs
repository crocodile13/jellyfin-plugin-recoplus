// Tests of ui.js, the components shared by the settings page and the users' page: here the signals (dependencies
// recorded by reading, only what depends on a change rerun, batches, branches, scopes released, the graph).
import assert from 'node:assert/strict';
import { JSDOM } from 'jsdom';
import { test, finish, repoText, track } from './harness.mjs';

const UI = repoText('src/Jellyfin.Plugin.RecoPlus/Web/ui.js');

function signals() {
    const w = track(new JSDOM('<!doctype html><html><head></head><body></body></html>', { runScripts: 'outside-only' }).window);
    w.eval(UI);
    return w.RecoPlusUi.signals;
}

await test('signals: a computed follows what it read, lazily', async () => {
    const S = signals();
    const a = S.signal('a', 1), b = S.signal('b', 2);
    let runs = 0;
    const sum = S.computed('sum', () => { runs++; return a.get() + b.get(); });
    assert.equal(runs, 0, 'nothing computed before it is read');
    assert.equal(sum.get(), 3);
    assert.equal(sum.get(), 3);
    assert.equal(runs, 1, 'read twice, computed once');
    a.set(10);
    assert.equal(sum.get(), 12);
    assert.equal(runs, 2);
    a.set(10);
    assert.equal(sum.get(), 12);
    assert.equal(runs, 2, 'same value set: nothing to redo');
});

await test('signals: an effect reruns only for what it read, once per batch', async () => {
    const S = signals();
    const on = S.signal('on', true), x = S.signal('x', 1), other = S.signal('other', 0);
    const seen = [];
    S.effect('show', () => { seen.push(on.get() ? x.get() : 'off'); });
    assert.deepEqual(seen, [1], 'runs once at once');
    other.set(5);
    assert.deepEqual(seen, [1], 'a signal it never read changes nothing');
    x.set(2);
    assert.deepEqual(seen, [1, 2]);
    S.batch(() => { x.set(3); x.set(4); on.set(true); });
    assert.deepEqual(seen, [1, 2, 4], 'several changes in a batch: one run');
});

await test('signals: dependencies follow the branch taken', async () => {
    const S = signals();
    const useB = S.signal('useB', false), a = S.signal('a', 'A'), b = S.signal('b', 'B');
    const runs = [];
    S.effect('pick', () => { runs.push(useB.get() ? b.get() : a.get()); });
    b.set('B2');
    assert.deepEqual(runs, ['A'], 'b is not read while the branch takes a');
    useB.set(true);
    a.set('A2');
    assert.deepEqual(runs, ['A', 'B2'], 'a no longer read once the branch takes b');
    b.set('B3');
    assert.deepEqual(runs, ['A', 'B2', 'B3']);
});

await test('signals: an effect reached through a computed, and stopped', async () => {
    const S = signals();
    const n = S.signal('n', 1);
    const twice = S.computed('twice', () => n.get() * 2);
    const seen = [];
    const stop = S.effect('print', () => { seen.push(twice.get()); });
    n.set(2);
    assert.deepEqual(seen, [2, 4]);
    stop();
    n.set(3);
    assert.deepEqual(seen, [2, 4], 'a stopped effect no longer runs');
});

await test('signals: a scope releases its nodes, the graph names what reads what', async () => {
    const S = signals();
    const base = S.signal('Seerr', true);
    let seen = 0;
    const release = S.scope(() => {
        const why = S.computed('card:why', () => (base.get() ? '' : 'Seerr off'));
        S.effect('card:grey', () => { why.get(); seen++; });
    });
    const g = S.graph();
    assert.deepEqual([...g.find((x) => x.name === 'card:grey').reads], ['card:why']);
    assert.deepEqual([...g.find((x) => x.name === 'card:why').reads], ['Seerr']);
    release();
    assert.equal(S.graph().some((x) => x.name.startsWith('card:')), false, 'released nodes leave the graph');
    base.set(false);
    assert.equal(seen, 1, 'released effects no longer run');
});

finish();
