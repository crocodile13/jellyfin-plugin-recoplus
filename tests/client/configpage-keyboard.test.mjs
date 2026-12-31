// The settings page by keyboard, as Jellyfin's dashboard (MUI) behaves: node tests/client/configpage-keyboard.test.mjs
// (jsdom required).
import assert from 'node:assert/strict';
import { test, wait, finish } from './harness.mjs';
import { open, cfg } from './configpage.harness.mjs';

const key = (d, e, k) => e.dispatchEvent(new d.defaultView.KeyboardEvent('keydown', { key: k, bubbles: true, cancelable: true }));

await test('tabs: the ARIA tabs pattern, only the open tab in the Tab order, the arrows move between the tabs shown, Enter opens', async () => {
    const { d, w } = await open(cfg);
    await wait(50);
    const list = d.querySelector('[role="tablist"]');
    assert.ok(list.getAttribute('aria-label'), 'named');
    // a tablist holds only tabs (axe: aria-required-children; the level selector beside it stays out)
    assert.ok([...list.children].every((x) => x.getAttribute('role') === 'tab'), [...list.children].map((x) => x.className).join());
    assert.ok(!list.contains(d.getElementById('rpLevel')));
    const tabs = [...d.querySelectorAll('.rp-tab')];
    assert.ok(tabs.every((b) => b.getAttribute('role') === 'tab'));
    const open1 = tabs.filter((b) => b.getAttribute('aria-selected') === 'true');
    assert.deepEqual(open1.map((b) => b.dataset.tab), ['etat']);
    assert.deepEqual(tabs.filter((b) => b.tabIndex === 0).map((b) => b.dataset.tab), ['etat'], 'one tab reached by Tab');
    // basic level: the advanced tabs are not shown, the arrows skip them (and the Log tab, developer mode off)
    const shown = tabs.filter((b) => w.getComputedStyle(b).display !== 'none').map((b) => b.dataset.tab);
    assert.ok(!shown.includes('moteur') && !shown.includes('journal'), shown.join());
    tabs[0].focus();
    key(d, tabs[0], 'ArrowRight');
    assert.equal(d.activeElement.dataset.tab, shown[1]);
    key(d, d.activeElement, 'ArrowLeft');
    key(d, d.activeElement, 'ArrowLeft');
    assert.equal(d.activeElement.dataset.tab, shown.at(-1), 'from the first, the last');
    key(d, d.activeElement, 'Home');
    assert.equal(d.activeElement.dataset.tab, 'etat');
    key(d, d.activeElement, 'End');
    assert.equal(d.activeElement.dataset.tab, shown.at(-1));
    // moving does not open; Enter (a button's click) does, and the open tab becomes the one reached by Tab
    assert.equal(d.querySelector('.rp-pane.on').dataset.pane, 'etat');
    d.activeElement.click();
    assert.equal(d.querySelector('.rp-pane.on').dataset.pane, shown.at(-1));
    assert.deepEqual(tabs.filter((b) => b.tabIndex === 0).map((b) => b.dataset.tab), [shown.at(-1)]);
    assert.equal(d.activeElement.getAttribute('aria-selected'), 'true');
});

// drawn, hence able to take the focus (a setting of another level is not)
const shown = (x) => !x || (x.ownerDocument.defaultView.getComputedStyle(x).display !== 'none' && shown(x.parentElement));

await test('help bubble: Escape closes the one shown, until the focus leaves it', async () => {
    const { d } = await open(cfg);
    await wait(50);
    d.querySelector('.rp-tab[data-tab="general"]').click();
    const tip = d.querySelector('.rp-pane.on .rp-tip');
    tip.focus();
    key(d, tip, 'Escape');
    assert.ok(tip.classList.contains('rp-tip-shut'), 'closed');
    // another bubble is not touched; leaving gives this one back
    const other = [...d.querySelectorAll('.rp-pane.on .rp-tip')].find((x) => x !== tip && shown(x));
    assert.ok(!other.classList.contains('rp-tip-shut'));
    other.focus();
    assert.ok(!tip.classList.contains('rp-tip-shut'), 'shown again at the next visit');
});

finish();
