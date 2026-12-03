// Composants communs à la page de configuration et à la page de chaque utilisateur (servi par RecoPlus/ui.js, chargé une
// fois par page) : la palette --rp-* (couleurs du thème de Jellyfin, avec un repli) et le champ à jetons avec sa feuille de
// style. Une seule source : ni la page de configuration ni celle des utilisateurs n'en ont de copie.
(function () {
    'use strict';
    if (window.RecoPlusUi) { return; }

    // CSS plat (jsdom ne lit pas l'imbrication), préfixé par la page ; aucune couleur en dur hors des variables --rp-*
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
        '#RecoPlusConfigPage .rp-chips, #RecoPlusUserPage .rp-chips { display: flex; flex-wrap: wrap; gap: .3em; list-style: none; margin: 0; padding: 0; }',
        '#RecoPlusConfigPage .rp-chip, #RecoPlusUserPage .rp-chip { display: inline-flex; align-items: center; gap: .1em; max-width: 100%; padding: .1em .1em .1em .7em; border-radius: var(--rp-r); background: color-mix(in srgb, var(--rp-accent) 22%, transparent); border: var(--rp-rule); color: var(--rp-paper-text); }',
        '#RecoPlusConfigPage .rp-chip > span, #RecoPlusUserPage .rp-chip > span { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }',
        '#RecoPlusConfigPage .rp-chip-x, #RecoPlusUserPage .rp-chip-x { background: none; border: 0; color: inherit; font: inherit; cursor: pointer; padding: 0 .45em; border-radius: var(--rp-r-s); line-height: 1.4; }',
        '#RecoPlusConfigPage .rp-chip-x:hover, #RecoPlusUserPage .rp-chip-x:hover, #RecoPlusConfigPage .rp-chip-x:focus-visible, #RecoPlusUserPage .rp-chip-x:focus-visible { background: var(--rp-line); outline: 2px solid var(--rp-accent); }',
        '#RecoPlusConfigPage .rp-chip-partial, #RecoPlusUserPage .rp-chip-partial { border-style: dashed; background: transparent; }'
    ].join('\n');
    function style() {
        if (document.getElementById('recoplus-ui-style')) { return; }
        var st = document.createElement('style');
        st.id = 'recoplus-ui-style';
        st.textContent = CSS;
        (document.head || document.documentElement).appendChild(st);
    }
    function el(tag, attrs, text) {
        var e = document.createElement(tag);
        Object.keys(attrs || {}).forEach(function (k) { e.setAttribute(k, attrs[k]); });
        if (text !== undefined && text !== null) { e.textContent = text; }
        return e;
    }
    // propositions par ordre alphabétique dans la langue de la page (sans tenir compte de la casse ni des accents)
    function sortByLabel(items, locale) { return items.slice().sort(function (a, b) { return String(a.label).localeCompare(String(b.label), locale, { sensitivity: 'base' }); }); }

    // champ à jetons (plusieurs valeurs libres ou proposées) : une seule saisie qui cherche et ajoute. Les propositions
    // viennent de la bibliothèque (liste native du navigateur) ; Entrée, ou un clic sur une proposition, ajoute la valeur ;
    // × sur un jeton le retire, Retour arrière dans le champ vide retire le dernier. Une valeur inconnue est gardée telle
    // quelle, un doublon (sans tenir compte de la casse) ignoré, l'ordre de saisie gardé. Le même composant sert à chaque
    // filtre de liste des sections, aux exclus partout, aux comptes ignorés et aux pays, dans les deux pages.
    // o : { id, label, values, options() → [{ value, label }], onChange(valeurs), empty : ce que veut dire le champ vide,
    //       partial : { counts, total } (éditeur de plusieurs sections : chez combien de sections est chaque jeton) }
    // env : { t(texte), tf(modèle, …), locale } : les textes et la langue de la page qui l'utilise
    function tokenField(o, env) {
        var values = (o.values || []).slice();
        var box = el('div', { 'class': 'rp-tokens inputContainer' });
        box.appendChild(el('label', { 'class': 'inputLabel', 'for': o.id, id: o.id + '_lbl' }, o.label));
        var chips = el('ul', { 'class': 'rp-chips', id: o.id + '_chips', 'aria-label': env.tf('{0} : valeurs choisies', o.label) });
        var inp = el('input', { type: 'text', 'class': 'rp-token-input emby-input', id: o.id, autocomplete: 'off', list: o.id + '_dl', 'aria-describedby': o.id + '_chips',
            placeholder: env.t('Rechercher ou saisir…'), title: env.t('Rechercher ou saisir, Entrée pour ajouter') });
        if (o.labelledBy) { inp.setAttribute('aria-labelledby', o.labelledBy + ' ' + o.id + '_lbl'); }
        if (o.group) { chips.setAttribute('aria-label', env.tf('{0} : valeurs choisies', o.group + ' — ' + o.label)); }
        var dl = el('datalist', { id: o.id + '_dl' });
        function opts() { var x = o.options ? o.options() : []; return Array.isArray(x) ? x : []; }
        function same(a, b) { return String(a).toLowerCase() === String(b).toLowerCase(); }
        function has(v) { return values.some(function (x) { return same(x, v); }); }
        function labelOf(v) { var m = opts().filter(function (x) { return same(x.value, v); })[0]; return m ? String(m.label) : String(v); }
        function renderOptions() {
            dl.innerHTML = '';
            sortByLabel(opts(), env.locale).forEach(function (x) { if (!has(x.value)) { dl.appendChild(el('option', { value: String(x.label) })); } });
        }
        function render() {
            chips.innerHTML = '';
            values.forEach(function (v, i) {
                var li = el('li', { 'class': 'rp-chip' });
                // éditeur de plusieurs sections : un jeton que seules certaines ont, en pointillé, et combien au survol
                var part = o.partial && o.partial.counts[String(v).toLowerCase()];
                var some = part && part < o.partial.total;
                if (some) { li.classList.add('rp-chip-partial'); }
                li.appendChild(el('span', { title: some ? env.tf('{0} : {1} sections sur {2}', labelOf(v), part, o.partial.total) : labelOf(v) }, labelOf(v)));
                var x = el('button', { type: 'button', 'class': 'rp-chip-x', 'aria-label': env.tf('Retirer {0}', labelOf(v)) }, '×');
                x.addEventListener('click', function () { remove(i); inp.focus(); });
                li.appendChild(x);
                chips.appendChild(li);
            });
            chips.classList.toggle('rp-hidden', !values.length);
            // vide : ce que cela veut dire (charte : la valeur par défaut en filigrane), sinon de quoi en ajouter
            inp.placeholder = !values.length && o.empty ? o.empty : env.t('Rechercher ou saisir…');
            renderOptions();
        }
        function changed() { render(); if (o.onChange) { o.onChange(values.slice()); } }
        function add(text) {
            var s = String(text || '').trim();
            inp.value = '';
            if (!s) { return; }
            var m = opts().filter(function (x) { return same(x.label, s) || same(x.value, s); })[0];
            var v = m ? m.value : s;
            if (!has(v)) { values.push(v); changed(); }
        }
        function remove(i) { values.splice(i, 1); changed(); }
        inp.addEventListener('keydown', function (e) {
            if (e.key === 'Enter') { e.preventDefault(); add(inp.value); }   // jamais l'envoi du formulaire
            else if (e.key === 'Backspace' && !inp.value && values.length) { e.preventDefault(); remove(values.length - 1); }
        });
        // proposition choisie dans la liste du navigateur : ajoutée tout de suite ; texte laissé en quittant le champ : ajouté
        inp.addEventListener('input', function (e) { if (e.inputType === 'insertReplacementText') { add(inp.value); } });
        inp.addEventListener('change', function () { if (inp.value.trim()) { add(inp.value); } });
        // jetons et saisie dans une même zone : un champ vide se lit déjà comme un champ à plusieurs valeurs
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
    window.RecoPlusUi = { tokenField: tokenField, css: CSS };
})();
