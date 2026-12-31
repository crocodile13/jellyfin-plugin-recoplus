// Components shared by the settings page and each user's page (served by RecoPlus/ui.js, loaded once
// per page): the --rp-* palette (colors of Jellyfin's theme, with a fallback) and the token field with its style
// sheet. One source: neither the settings page nor the users' page has a copy.
(function () {
    'use strict';
    // hash of this file without this line (tools/web.py), repeated by each page that loads it: a page asks for this
    // version and refuses another one, such as the copy of an older Reco+ left in the browser or a cache after an update
    var STAMP = '480974ed99df';
    if (window.RecoPlusUi && window.RecoPlusUi.stamp === STAMP) { return; }

    // flat CSS (jsdom does not read nesting), prefixed by the page; no hard-coded color outside the --rp-* variables
    var CSS = [
        '#RecoPlusConfigPage, #RecoPlusUserPage {',
        '    /* couleurs du thème de Jellyfin, quel qu\'il soit (sombre, clair, personnalisé) : lignes, fonds discrets et texte',
        '    secondaire tirés de la couleur du texte ; accent, bulles et états pris aux variables du thème (repli entre parenthèses) */',
        '    --rp-line: color-mix(in srgb, currentColor 14%, transparent);',
        '    --rp-soft: color-mix(in srgb, currentColor 5%, transparent);',
        '    --rp-mute: color-mix(in srgb, currentColor 72%, transparent);   /* contraste WCAG AA (4,5:1) sur les thèmes sombres de Jellyfin */',
        '    --rp-accent: var(--jf-palette-primary-main, #00a4dc);',
        '    --rp-paper: var(--jf-palette-background-paper, #202124);',
        '    --rp-paper-text: var(--jf-palette-text-primary, #e8eaed);',
        '    --rp-ok: var(--jf-palette-success-main, #5cc46a);',
        '    --rp-warn: var(--jf-palette-warning-main, #e6a23c);',
        '    --rp-err: var(--jf-palette-error-main, #ec6262);',
        '    /* sur une image (affiche de l\'aperçu) et sous une bulle : indépendants du thème, l\'image ou la page peut être claire ou sombre */',
        '    --rp-onimage-bg: rgba(0,0,0,.7); --rp-onimage-text: #fff; --rp-shadow: 0 6px 18px rgba(0,0,0,.5);',
        '    /* même teinte pour du texte : mêlée à la couleur de texte principale du thème (pas à currentColor, atténué par endroits), plus claire sur un thème sombre, plus foncée sur un',
        '    clair (les couleurs d\'état de Jellyfin, faites pour des fonds, sont trop sombres pour un texte : contraste AA) */',
        '    --rp-ok-text: color-mix(in srgb, var(--rp-ok) 55%, var(--rp-paper-text));',
        '    --rp-warn-text: color-mix(in srgb, var(--rp-warn) 55%, var(--rp-paper-text));',
        '    --rp-err-text: color-mix(in srgb, var(--rp-err) 55%, var(--rp-paper-text));',
        '    --rp-rule: 1px solid var(--rp-line);',
        '    --rp-r: 8px; --rp-r-m: 6px; --rp-r-s: 4px;   /* arrondis : boîtes, cartes et bulles, petits éléments */',
        '}',
        '#RecoPlusConfigPage .rp-tokenzone, #RecoPlusUserPage .rp-tokenzone { display: flex; flex-wrap: wrap; align-items: center; gap: .3em; padding: .3em; border: 1px dashed var(--rp-line); border-radius: var(--rp-r-s); background: var(--rp-soft); }',
        '#RecoPlusConfigPage .rp-tokenzone .rp-token-input, #RecoPlusUserPage .rp-tokenzone .rp-token-input { flex: 1 1 12em; min-width: 8em; }',
        '#RecoPlusConfigPage .rp-chips, #RecoPlusUserPage .rp-chips { display: flex; flex-wrap: wrap; gap: .3em; min-width: 0; list-style: none; margin: 0; padding: 0; }',
        '#RecoPlusConfigPage .rp-chip, #RecoPlusUserPage .rp-chip { display: inline-flex; align-items: center; gap: .1em; max-width: 100%; box-sizing: border-box; padding: .1em .1em .1em .7em; border-radius: var(--rp-r); background: color-mix(in srgb, var(--rp-accent) 22%, transparent); border: var(--rp-rule); color: var(--rp-paper-text); }',
        '#RecoPlusConfigPage .rp-chip > span, #RecoPlusUserPage .rp-chip > span { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }',
        '#RecoPlusConfigPage .rp-chip-x, #RecoPlusUserPage .rp-chip-x { background: none; border: 0; color: inherit; font: inherit; cursor: pointer; padding: 0 .45em; border-radius: var(--rp-r-s); line-height: 1.4; }',
        '#RecoPlusConfigPage .rp-chip-x:hover, #RecoPlusUserPage .rp-chip-x:hover, #RecoPlusConfigPage .rp-chip-x:focus-visible, #RecoPlusUserPage .rp-chip-x:focus-visible { background: var(--rp-line); outline: 2px solid var(--rp-accent); }',
        '#RecoPlusConfigPage .rp-chip-partial, #RecoPlusUserPage .rp-chip-partial { border-style: dashed; background: transparent; }'
    ].join('\n');
    function style() {
        // the style sheet of an older copy is replaced
        var st = document.getElementById('recoplus-ui-style') || (document.head || document.documentElement).appendChild(document.createElement('style'));
        st.id = 'recoplus-ui-style';
        st.textContent = CSS;
    }
    function el(tag, attrs, text) {
        var e = document.createElement(tag);
        Object.keys(attrs || {}).forEach(function (k) { e.setAttribute(k, attrs[k]); });
        if (text !== undefined && text !== null) { e.textContent = text; }
        return e;
    }
    // suggestions in alphabetical order in the page's language (ignoring case and accents)
    function sortByLabel(items, locale) { return items.slice().sort(function (a, b) { return String(a.label).localeCompare(String(b.label), locale, { sensitivity: 'base' }); }); }

    // token field (several free or suggested values): a single input that searches and adds. The suggestions
    // come from the library (browser's native list); Enter, or a click on a suggestion, adds the value;
    // × on a token removes it, Backspace in the empty field removes the last one. An unknown value is kept as
    // it is, a duplicate (ignoring case) ignored, the input order kept. The same component serves each
    // list filter of the sections, the exclusions everywhere, the ignored accounts and the countries, in both pages.
    // o: { id, label, values, options() → [{ value, label }], onChange(values), empty: what the empty field means,
    //       partial: { counts, total } (editor of several sections: in how many sections is each token) }
    // env: { t(text), tf(template, …), locale }: the texts and the language of the page that uses it
    function tokenField(o, env) {
        var values = (o.values || []).slice();
        var box = el('div', { 'class': 'rp-tokens inputContainer' });
        box.appendChild(el('label', { 'class': 'inputLabel', 'for': o.id, id: o.id + '_lbl' }, o.label));
        var chips = el('ul', { 'class': 'rp-chips', id: o.id + '_chips', 'aria-label': env.tf('{0}: chosen values', o.label) });
        var inp = el('input', { type: 'text', 'class': 'rp-token-input emby-input', id: o.id, autocomplete: 'off', list: o.id + '_dl', 'aria-describedby': o.id + '_chips',
            placeholder: env.t('Search or type…'), title: env.t('Search or type, Enter to add') });
        if (o.labelledBy) { inp.setAttribute('aria-labelledby', o.labelledBy + ' ' + o.id + '_lbl'); }
        if (o.group) { chips.setAttribute('aria-label', env.tf('{0}: chosen values', o.group + ' — ' + o.label)); }
        var dl = el('datalist', { id: o.id + '_dl' });
        function opts() { var x = o.options ? o.options() : []; return Array.isArray(x) ? x : []; }
        function same(a, b) { return String(a).toLowerCase() === String(b).toLowerCase(); }
        function has(v) { return values.some(function (x) { return same(x, v); }); }
        function labelOf(v) { var m = opts().filter(function (x) { return same(x.value, v); })[0]; return m ? String(m.label) : String(v); }
        // editor of several sections: held by only some of them; typed, it goes to all
        function some(v) { var n = o.partial && o.partial.counts[String(v).toLowerCase()]; return n && n < o.partial.total ? n : 0; }
        function renderOptions() {
            dl.innerHTML = '';
            sortByLabel(opts(), env.locale).forEach(function (x) { if (!has(x.value) || some(x.value)) { dl.appendChild(el('option', { value: String(x.label) })); } });
        }
        function render() {
            chips.innerHTML = '';
            values.forEach(function (v, i) {
                var li = el('li', { 'class': 'rp-chip' });
                // editor of several sections: a token only some of them have, dotted, and how many on hover
                var part = some(v);
                if (part) { li.classList.add('rp-chip-partial'); }
                li.appendChild(el('span', { title: part ? env.tf('{0}: {1} sections out of {2}', labelOf(v), part, o.partial.total) : labelOf(v) }, labelOf(v)));
                var x = el('button', { type: 'button', 'class': 'rp-chip-x', 'aria-label': env.tf('Remove {0}', labelOf(v)) }, '×');
                x.addEventListener('click', function () { remove(i); inp.focus(); });
                li.appendChild(x);
                chips.appendChild(li);
            });
            chips.classList.toggle('rp-hidden', !values.length);
            // empty: what it means (charter: the default value as a placeholder), otherwise what to add
            inp.placeholder = !values.length && o.empty ? o.empty : env.t('Search or type…');
            renderOptions();
        }
        function changed() { render(); if (o.onChange) { o.onChange(values.slice()); } }
        function add(text) {
            var s = String(text || '').trim();
            inp.value = '';
            if (!s) { return; }
            var m = opts().filter(function (x) { return same(x.label, s) || same(x.value, s); })[0];
            var v = m ? m.value : s;
            var spread = some(v);
            if (spread) { o.partial.counts[String(v).toLowerCase()] = o.partial.total; }
            if (!has(v)) { values.push(v); } else if (!spread) { return; }
            changed();
        }
        function remove(i) { values.splice(i, 1); changed(); }
        inp.addEventListener('keydown', function (e) {
            if (e.key === 'Enter') { e.preventDefault(); add(inp.value); }   // never submit the form
            else if (e.key === 'Backspace' && !inp.value && values.length) { e.preventDefault(); remove(values.length - 1); }
        });
        // suggestion chosen in the browser's list: added at once; text left when leaving the field: added
        inp.addEventListener('input', function (e) { if (e.inputType === 'insertReplacementText') { add(inp.value); } });
        inp.addEventListener('change', function () { if (inp.value.trim()) { add(inp.value); } });
        // tokens and input in one area: an empty field already reads as a field of several values
        var zone = el('div', { 'class': 'rp-tokenzone' });
        zone.appendChild(chips);
        zone.appendChild(inp);
        box.appendChild(zone);
        box.appendChild(dl);
        box.__set = function (v) { values = []; (v || []).forEach(function (x) { if (String(x).trim() && !has(x)) { values.push(x); } }); render(); };
        box.__get = function () { return values.slice(); };
        box.__refresh = render;
        render();
        return box;
    }

    style();
    // ---- signals: fine-grained reactivity (the SolidJS / Vue 3 / Preact Signals model, small enough to live here)
    // signal(name, value): a value; reading it inside a computed or an effect records it as a dependency.
    // computed(name, fn): a value derived from others, recomputed only when read after one of them changed; its
    //   dependencies are recorded again at each computation (a branch no longer taken stops being one).
    // effect(name, fn): an action on the page, rerun once per change of what it read (once for several changes made
    //   in a batch); returns a function that stops it.
    // scope(fn): every node created while fn runs, released together by the function it returns (a card rebuilt drops
    //   the nodes of the old one: memory stays bounded).
    // graph(): every named node and what it reads, for the map of the dependencies of the pages and its tests.
    // What to update after a change is thus derived from the code itself, never listed by hand.
    var current = null, depth = 0, queue = [], nodes = [], owner = null;
    function node(kind, name, fn) {
        var n = { kind: kind, name: name, fn: fn, deps: [], subs: [], dirty: true, value: undefined, live: true };
        nodes.push(n);
        if (owner) { owner.push(n); }
        return n;
    }
    function dispose(n) {
        n.live = false;
        untrack(n);
        n.subs.forEach(function (x) { var i = x.deps.indexOf(n); if (i >= 0) { x.deps.splice(i, 1); } });
        n.subs = [];
        var i = nodes.indexOf(n);
        if (i >= 0) { nodes.splice(i, 1); }
    }
    function track(n) {
        if (current && current !== n && current.deps.indexOf(n) < 0) { current.deps.push(n); n.subs.push(current); }
    }
    function untrack(n) {
        n.deps.forEach(function (d) { var i = d.subs.indexOf(n); if (i >= 0) { d.subs.splice(i, 1); } });
        n.deps = [];
    }
    function evaluate(n) {
        untrack(n);
        var prev = current;
        current = n;
        try { return n.fn(); } finally { current = prev; }
    }
    function invalidate(n) {
        n.subs.slice().forEach(function (x) {
            if (x.kind === 'computed') { if (!x.dirty) { x.dirty = true; invalidate(x); } } else if (x.live && queue.indexOf(x) < 0) { queue.push(x); }
        });
    }
    function flush() {
        if (depth) { return; }
        while (queue.length) { var e = queue.shift(); if (e.live) { evaluate(e); } }
    }
    function signal(name, value) {
        var n = node('signal', name, null);
        n.value = value;
        return {
            name: name,
            get: function () { track(n); return n.value; },
            peek: function () { return n.value; },
            set: function (v) { if (v === n.value || (v !== v && n.value !== n.value)) { return; } n.value = v; invalidate(n); flush(); },
            node: n,
        };
    }
    function computed(name, fn) {
        var n = node('computed', name, fn);
        return {
            name: name,
            get: function () { track(n); if (n.dirty) { n.value = evaluate(n); n.dirty = false; } return n.value; },
            node: n,
        };
    }
    function effect(name, fn) {
        var n = node('effect', name, fn);
        evaluate(n);
        return function stop() { dispose(n); };
    }
    function scope(fn) {
        var mine = [], prev = owner;
        owner = mine;
        try { fn(); } finally { owner = prev; }
        return function release() { mine.forEach(dispose); };
    }
    function batch(fn) {
        depth++;
        try { return fn(); } finally { depth--; flush(); }
    }
    function graph() {
        return nodes.filter(function (n) { return n.live && n.name; }).map(function (n) {
            return { kind: n.kind, name: n.name, reads: n.deps.map(function (d) { return d.name; }).filter(Boolean) };
        });
    }

    window.RecoPlusUi = { stamp: STAMP, el: el, tokenField: tokenField, css: CSS, signals: { signal: signal, computed: computed, effect: effect, batch: batch, scope: scope, graph: graph } };
})();
