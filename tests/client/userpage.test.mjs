// Tests of each user's Reco+ page (Plugin Pages) in a simulated DOM: node tests/client/userpage.test.mjs.
import assert from 'node:assert/strict';
import { JSDOM } from 'jsdom';
import { test, wait, finish, repoText, track } from './harness.mjs';

const HTML = repoText('src/Jellyfin.Plugin.RecoPlus/Web/userPage.html');

const ME = {
    open: true,
    region: { canSet: true, chosen: null, current: 'BE', auto: 'BE', detected: true, server: null, clues: [{ source: 'timezone', country: 'BE' }, { source: 'browser', country: 'FR' }] },
    extended: { canSet: true, server: true, mine: null },
    countries: ['BE', 'CA', 'FR'],
};

// the page arrives as Plugin Pages inserts it: a fragment in Jellyfin's page, its scripts run
async function open(me, opts) {
    const dom = new JSDOM('<!doctype html><html lang="' + ((opts && opts.lang) || 'fr') + '"><body><div class="c"></div></body></html>', { runScripts: 'dangerously', pretendToBeVisual: true });
    const w = track(dom.window);
    const posts = [];
    w.ApiClient = {
        getUrl: (p, q) => '/' + p + (q ? '?' + new URLSearchParams(q) : ''),
        ajax: (o) => {
            const u = o.url.split('?')[0];
            if (o.type === 'POST') { posts.push({ url: u, body: JSON.parse(o.data) }); return Promise.resolve({ message: 'ok' }); }
            // as a French server answers by default (the English text is the key, french.json its translation)
            if (u === '/RecoPlus/I18n') { return Promise.resolve((opts && opts.i18n) || { lang: 'fr', dict: JSON.parse(repoText('src/RecoPlus.Engine/french.json')) }); }
            if (u === '/RecoPlus/Me' && opts && opts.down) { return Promise.reject({ status: 500 }); }
            if (u === '/RecoPlus/Me') { return Promise.resolve(JSON.parse(JSON.stringify(me))); }
            return Promise.reject(new Error('inattendu : ' + u));
        },
    };
    if (!(opts && opts.noUi)) { w.eval(repoText('src/Jellyfin.Plugin.RecoPlus/Web/ui.js')); }   // ui.js, which the page loads (token field)
    const frag = w.document.createRange().createContextualFragment(HTML);
    w.document.querySelector('.c').append(frag);
    // a browser runs the scripts of a fragment from createContextualFragment when inserted; jsdom does not: they are reinserted
    for (const old of [...w.document.querySelectorAll('.c script')]) {
        const s = w.document.createElement('script');
        s.textContent = old.textContent;
        old.replaceWith(s);
    }
    if (opts && opts.noUi) { w.document.querySelectorAll('script[src*="ui.js"]').forEach((x) => x.dispatchEvent(new w.Event('error'))); }
    await wait(30);
    return { w, d: w.document, posts };
}

await test('country: automatic with the reason, then the list of countries; the choice and the box are saved', async () => {
    const { d, posts } = await open(ME);
    assert.equal(d.getElementById('rpuRegionBox').hidden, false);
    assert.equal(d.getElementById('rpuClosed').hidden, true);
    const opts = [...d.getElementById('rpuRegion').options];
    assert.equal(opts[0].value, '');
    assert.match(opts[0].textContent, /^Automatique \(/);
    assert.deepEqual(opts.slice(1, 3).map((o) => o.value), ['*', 'custom']);
    assert.deepEqual(opts.slice(3).map((o) => o.value).sort(), ['BE', 'CA', 'FR']);
    // the reason cites only the clues of the country kept
    const why = d.getElementById('rpuRegionWhy').textContent;
    assert.match(why, /fuseau horaire du navigateur/);
    assert.doesNotMatch(why, /langue du navigateur/);
    assert.equal(d.getElementById('rpuExtended').checked, true);
    d.getElementById('rpuRegion').value = 'CA';
    d.getElementById('rpuExtended').checked = false;
    d.getElementById('rpuSave').click();
    await wait(20);
    assert.deepEqual(posts, [{ url: '/RecoPlus/Me', body: { Region: 'CA', Extended: false } }]);
    // automatic and box ticked: nothing set (the server decides)
    d.getElementById('rpuRegion').value = '';
    d.getElementById('rpuExtended').checked = true;
    d.getElementById('rpuSave').click();
    await wait(20);
    assert.deepEqual(posts[1].body, { Region: null, Extended: null });
});

await test('country: international and several countries (typed list, read back on load)', async () => {
    const { d, posts } = await open({ ...ME, region: { ...ME.region, chosen: 'FR,BE', current: 'FR,BE' } });
    assert.equal(d.getElementById('rpuRegion').value, 'custom');
    assert.equal(d.getElementById('rpuCustomBox').hidden, false);
    // several countries: the shared token field, each country by its name
    const chips = () => [...d.querySelectorAll('#rpuCustom_chips .rp-chip > span')].map((x) => x.textContent);
    assert.equal(chips().length, 2);
    assert.match(chips()[0], /\(FR\)$/);
    const inp = d.getElementById('rpuCustom');
    d.querySelector('#rpuCustom_chips .rp-chip:nth-child(2) .rp-chip-x').click();   // retire BE
    inp.value = 'ca';
    inp.dispatchEvent(new d.defaultView.KeyboardEvent('keydown', { key: 'Enter', bubbles: true, cancelable: true }));
    d.getElementById('rpuSave').click();
    await wait(20);
    assert.deepEqual(posts[0].body, { Region: 'FR,CA', Extended: null });
    // international: the input box disappears, « * » is sent
    const sel = d.getElementById('rpuRegion');
    sel.value = '*';
    sel.dispatchEvent(new d.defaultView.Event('change'));
    assert.equal(d.getElementById('rpuCustomBox').hidden, true);
    d.getElementById('rpuSave').click();
    await wait(20);
    assert.deepEqual(posts[1].body, { Region: '*', Extended: null });
});

await test('home activity: the box appears only if the administrator measures it and leaves the choice; unticked, the refusal is sent', async () => {
    const off = await open(ME);
    assert.equal(off.d.getElementById('rpuActBox').hidden, true, 'mesure coupée (défaut) : rien à choisir');
    const { d, posts } = await open({ ...ME, activity: { canSet: true, mine: true } });
    assert.equal(d.getElementById('rpuActBox').hidden, false);
    assert.equal(d.getElementById('rpuActivity').checked, true);
    d.getElementById('rpuActivity').checked = false;
    d.getElementById('rpuSave').click();
    await wait(20);
    assert.equal(posts[0].body.Activity, false);
});

await test('settings closed: only the message, nothing to save', async () => {
    const { d } = await open({ ...ME, open: false, region: { ...ME.region, canSet: false }, extended: { ...ME.extended, canSet: false } });
    assert.equal(d.getElementById('rpuClosed').hidden, false);
    assert.equal(d.getElementById('rpuRegionBox').hidden, true);
    assert.equal(d.getElementById('rpuExtBox').hidden, true);
    assert.equal(d.getElementById('rpuSaveBox').hidden, true);
});

await test('without Seerr or without the right: the box of titles outside the library does not appear; country set by the administrator said', async () => {
    const { d } = await open({ ...ME, region: { ...ME.region, server: 'CH', auto: 'CH', detected: false }, extended: { canSet: false, server: false, mine: null } });
    assert.equal(d.getElementById('rpuExtBox').hidden, true);
    assert.match(d.getElementById('rpuRegionWhy').textContent, /fixé par l'administrateur/);
});

await test('in English: the source texts, without a dictionary', async () => {
    const { d } = await open(ME, { lang: 'en', i18n: { lang: 'en', dict: {} } });
    assert.equal(d.querySelector('h2').textContent, 'Reco+: my settings');
    assert.match(d.getElementById('rpuRegionWhy').textContent, /^Automatic: .*browser time zone/);
});

await test('country names follow the page\'s language: a browser in a language the page lacks reads English names', async () => {
    const { d } = await open(ME, { lang: 'it', i18n: { lang: 'en', dict: {} } });
    const names = [...d.getElementById('rpuRegion').options].slice(3).map((o) => o.textContent).sort();
    assert.deepEqual(names, ['Belgium', 'Canada', 'France']);
});

await test('country: several countries already chosen are kept on save when their field could not be loaded', async () => {
    const { d, posts } = await open({ ...ME, region: { ...ME.region, chosen: 'BE,FR', current: 'BE,FR' } }, { noUi: true });
    d.getElementById('rpuExtended').checked = false;
    d.getElementById('rpuSave').click();
    await wait(30);
    assert.equal(posts.find((p) => p.url === '/RecoPlus/Me').body.Region, 'BE,FR');
});

await test('settings that cannot be read: the page says it, instead of staying empty', async () => {
    const { d } = await open(ME, { down: true });
    const msg = d.getElementById('rpuMsg');
    assert.ok(msg.textContent.length > 0);
    assert.equal(msg.closest('[hidden]'), null);
});

await test('language: each text of the page has its French, German and Spanish translation (same parameters)', async () => {
    const texts = new Set();
    for (const m of HTML.matchAll(/data-t="([^"]+)"/g)) { texts.add(m[1].replace(/&amp;/g, '&')); }
    for (const m of HTML.matchAll(/\btrf?\('((?:[^'\\]|\\.)*)'/g)) { texts.add(m[1].replace(/\\'/g, '\'')); }
    const src = HTML.match(/var SOURCES = \{([\s\S]*?)\};/)[1];
    for (const m of src.matchAll(/:\s*'((?:[^'\\]|\\.)*)'/g)) { texts.add(m[1].replace(/\\'/g, '\'')); }
    assert.ok(texts.size > 15, 'textes trouvés : ' + texts.size);
    const ph = (s) => [...s.matchAll(/\{\d+\}/g)].map((m) => m[0]).sort().join();
    for (const f of ['french', 'german', 'spanish']) {
        const dict = JSON.parse(repoText('src/RecoPlus.Engine/' + f + '.json'));
        const missing = [...texts].filter((s) => !dict[s] || ph(dict[s]) !== ph(s));
        assert.deepEqual(missing, [], f);
    }
});

await test('no text from the server is inserted as HTML', async () => {
    const { d } = await open({ ...ME, countries: ['<img src=x onerror=alert(1)>'] });
    assert.equal(d.querySelectorAll('#RecoPlusUserPage img').length, 0);
    assert.doesNotMatch(HTML, /innerHTML|insertAdjacentHTML|document\.write/);
});

finish();
