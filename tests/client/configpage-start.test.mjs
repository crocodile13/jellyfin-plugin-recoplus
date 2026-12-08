// The settings page starting: node tests/client/configpage-start.test.mjs (jsdom required).
import assert from 'node:assert/strict';
import { test, finish } from './harness.mjs';
import { open, cfg, FR, pageWithoutCode } from './configpage.harness.mjs';

await test('ui.js unreadable: the page says so instead of building half a form', async () => {
    const { d } = await open(cfg, { __noUi: true });
    const said = d.querySelector('#rpForm').previousElementSibling;
    assert.ok(said && said.matches('p.rp-badcode.ko'), 'message before the form');
    assert.equal(said.textContent, FR['Page components could not be loaded: reload the page.']);
    const empty = pageWithoutCode().window.document;
    assert.equal(d.querySelectorAll('#rpForm .rp-field').length, empty.querySelectorAll('#rpForm .rp-field').length, 'no setting built');
});

finish();
