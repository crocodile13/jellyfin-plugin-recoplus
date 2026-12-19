// The settings page starting: node tests/client/configpage-start.test.mjs (jsdom required).
import assert from 'node:assert/strict';
import { test, finish } from './harness.mjs';
import { open, cfg, FR, pageWithoutCode, UI_SCRIPT } from './configpage.harness.mjs';

await test('ui.js unreadable: the page says so instead of building half a form', async () => {
    const { d } = await open(cfg, { __uiServed: null });
    const said = d.querySelector('#rpForm').previousElementSibling;
    assert.ok(said && said.matches('p.rp-badcode.ko'), 'message before the form');
    assert.equal(said.textContent, FR['Page components could not be loaded: reload the page.']);
    const empty = pageWithoutCode().window.document;
    assert.equal(d.querySelectorAll('#rpForm .rp-field').length, empty.querySelectorAll('#rpForm .rp-field').length, 'no setting built');
});

// the shared components of 1.7.1 (no el, no signals, no stamp): what a browser or a proxy kept after the update to 1.8.0
// broke the page there (« window.RecoPlusUi.el is not a function », settings missing everywhere)
const UI_171 = "window.RecoPlusUi = { tokenField: function () { return document.createElement('div'); }, css: '' };";
const fieldsBuilt = (d) => d.querySelectorAll('#rpForm [data-fields] .rp-field').length;

await test('an older ui.js already in the browser: the page loads its own version and builds every setting', async () => {
    const { w, d } = await open(cfg, { __uiBefore: UI_171, __uiServed: UI_SCRIPT });
    const tag = d.querySelector('script[src*="ui.js"]');
    assert.match(tag.getAttribute('src'), /[?&]v=[0-9a-f]{12}$/, 'the address names the version (no cache answers with another one)');
    assert.equal(w.RecoPlusUi.stamp, new URLSearchParams(tag.getAttribute('src').split('?')[1]).get('v'), 'the version asked is the one loaded');
    assert.equal(d.querySelector('.rp-badcode'), null, 'no error message');
    const normal = (await open(cfg)).d;
    assert.ok(fieldsBuilt(d) > 0, 'settings built');
    assert.equal(fieldsBuilt(d), fieldsBuilt(normal), 'the same settings as with the right ui.js already there');
});

await test('the server (or a cache in front of it) still answers an older ui.js: the page says so instead of building half a form', async () => {
    const { d } = await open(cfg, { __uiBefore: '', __uiServed: UI_171 });
    const said = d.querySelector('#rpForm').previousElementSibling;
    assert.ok(said && said.matches('p.rp-badcode.ko'), 'message before the form');
    assert.equal(said.textContent, FR['Page components are from another version of Reco+: reload the page. If this persists, restart Jellyfin, or empty the cache of the proxy in front of it.']);
    assert.equal(fieldsBuilt(d), 0, 'no setting built');
});

finish();
