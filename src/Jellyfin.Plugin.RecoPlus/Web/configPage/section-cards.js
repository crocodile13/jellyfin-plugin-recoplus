import { EXPERIMENTAL, control, idOf, secsTouch, sliderText, tagExp, tip, touch } from './fields.js';
import { G } from './greying.js';
import { LANG, t, tf } from './i18n.js';
import { levelHints } from './modes.js';
import { BULK, bulkPick, renderBulk } from './section-bulk.js';
import { PRESETS, SAVED_KIND, SECS, SEC_GROUPS, SEC_SUB, SEC_SUB_NAMES, SF, TEMPLATES, TITLES, facets, mainTop, newSectionId, preset, secChips, secDefaultTitle, secIsOpen, secNormalize, secSetOpen, secTitle, setSecs, sfShows, sfWhy } from './sections.js';
import { genres, tokenField } from './tokens.js';
import { $, copy, el, numberOf, page } from './util.js';

var REVEAL = null;
function secReveal(id) { secSetOpen(id, true); REVEAL = id; }
function secOptions(f) {
    var k = f[0].replace(/^Exclude/, '');
    if (k === 'Genres') { return (facets && facets.genres || genres).map(function (x) { return { value: x, label: x }; }); }
    if (k === 'Libraries') { return (facets && facets.libraries || []).map(function (l) { return { value: l.id, label: l.name }; }); }
    var key = { Countries: 'countries', Languages: 'languages', Studios: 'studios', Tags: 'tags', People: 'people' }[k];
    return (key && facets ? facets[key] || [] : []).map(function (x) { return { value: x, label: k === 'Languages' ? langName(x) + ' (' + x + ')' : x }; });
}
function secField(c, f, pairLabel) {
    var key = f[0], type = f[2], id = 'rp_s_' + c.Id + '_' + key;
    var attrs = { 'class': 'rp-field', 'data-key': key }, inner;
    if (f[8] !== '1') { attrs['data-level'] = f[8]; }   // display level of the setting in the card
    var wrap = el('div', attrs);
    var changed = function () { secChanged(c); };
    var ctl = type === 'tokens' ? null : control(f, id);
    if (type === 'bool') {
        inner = ctl.box;
        var cb = ctl.input;
        cb.checked = !!c[key];
        cb.addEventListener('change', function () { c[key] = cb.checked; changed(); });
    } else if (type.indexOf('enum:') === 0) {
        inner = ctl.box;
        var sel = ctl.input;
        sel.value = String(c[key]);
        sel.addEventListener('change', function () { c[key] = sel.value; changed(); });
    } else if (type === 'share' || type === 'pct') {
        inner = ctl.box;
        var out = ctl.out, range = ctl.input;
        out.textContent = sliderText(f, c[key]);
        range.value = String(c[key]);
        // only a user action changes the saved value (the slider rounds to its step)
        range.addEventListener('input', function () { c[key] = type === 'pct' ? Math.round(parseFloat(range.value)) : parseFloat(range.value); out.textContent = sliderText(f, range.value); changed(); });
    } else if (type === 'tokens') {
        inner = tokenField({ id: id, label: t(f[1]), labelledBy: pairLabel, group: f[11] ? t(f[11]) : '', values: c[key] || [], partial: c.__partial && c.__partial[key], options: function () { return secOptions(f); },
            onChange: function (vs) { c[key] = vs; changed(); } });
    } else {
        inner = ctl.box;
        var inp = ctl.input, ph = '';
        if (TITLE_KEYS.indexOf(key) >= 0) { ph = titlePlaceholder(c, key); }
        var noneIfZero = key === 'YearMin' || key === 'YearMax' || key === 'MinRating' || key === 'Size';   // 0 = none / the shared size: empty field, said as a placeholder
        if (noneIfZero) { ph = key === 'Size' ? t('shared size') : t('none|feminine'); }
        if (ph) { inp.placeholder = ph; }
        inp.value = c[key] === undefined || c[key] === null || (noneIfZero && !c[key]) ? '' : String(c[key]);
        inp.addEventListener('input', function () {
            c[key] = type === 'int' || type === 'num' ? numberOf(inp.value, type) : inp.value;
            // value kept without rebuilding the card: the field keeps what is being typed
            changed();
        });
    }
    wrap.appendChild(inner);
    if (f[3]) { wrap.appendChild(tip(f)); }
    return wrap;
}
// the placeholder of a title field: the default title, which follows the section's other settings (anchoring, list,
// typed title for the halves): refreshed in place with the card's header
var TITLE_KEYS = ['Title', 'TitleMovies', 'TitleSeries'];
function titlePlaceholder(c, key) {
    if (key === 'Title') { return secDefaultTitle(c); }
    return c.Id === 'Suite' ? t(key === 'TitleMovies' ? TITLES.Movies : TITLES.Series) : tf(key === 'TitleMovies' ? '{0}: movies' : '{0}: series', (c.Title || '').trim() || secDefaultTitle(c));
}
function langName(code) { try { return new Intl.DisplayNames([LANG], { type: 'language' }).of(code) || code; } catch (e) { return code; } }

// What a card shows, derived from its settings (nothing listed by hand): the settings that exist in it and the note of
// a changed shape. Its greying, header and summary are updated in place; only a change of this rebuilds the card.
function cardShape(c) { return SF.filter(function (f) { return sfShows(c, f); }).map(function (f) { return f[0]; }).join() + '|' + splitNote(c); }
// a change: the menus of the uses and the reasons follow; the card is rebuilt only when what it shows changed (never while
// typing: a text or number changes no setting shown); rebuild 'all' when the cards changed (added, removed, duplicated)
function secChanged(c, rebuild) {
    if (c && c.__bulk) { c.__changed(); return; }   // editor of several sections: nothing changes before "Apply", it only says what will
    usageOptions();
    var card = c && $('#rpSections .rp-section[data-id="' + c.Id + '"]');
    if (rebuild === 'all') { renderSections(); } else if (card && card.__shape !== cardShape(c)) { renderSection(c); } else { refreshHeads(c, card && card.__anchored); sectionsWhen(c); }
    if (card) { card.__anchored = c && c.Anchored; }
    topChanged();
    secsTouch();
}
// the one reason of a card that depends on another section: the top of the list the account's follows
var shownTop = '';
function topChanged() {
    if (shownTop !== mainTop()) { shownTop = mainTop(); sectionsWhen(); }
}
function secMove(i, d) {
    var j = i + d, x = SECS[i];
    SECS[i] = SECS[j]; SECS[j] = x;
    // the card moves past its neighbor (nothing rebuilt); anchored ranks, names and possible moves follow
    var card = $('#rpSections .rp-section[data-id="' + x.Id + '"]'), other = $('#rpSections .rp-section[data-id="' + SECS[i].Id + '"]');
    if (card && other) { card.parentNode.insertBefore(card, d < 0 ? other : other.nextSibling); refreshHeads(); } else { renderSections(); }
    usageOptions();
    topChanged();
    secsTouch();   // the main section may change (StandaloneRow)
    // the focus follows the moved card (same arrow if still possible, otherwise the other one)
    var again = card && (card.querySelector('button[data-move="' + d + '"]:not(:disabled)') || card.querySelector('button[data-move]:not(:disabled)'));
    if (again) { again.focus({ preventScroll: true }); }
}
// body of a section card (and of the editor of several sections): a frame per group, a frame per subset
// and per filter, the note of the settings hidden by the level; shows(f): the setting exists in this card
function secBody(c, body, shows) {
    SEC_GROUPS.forEach(function (g) {
        var fs = SF.filter(function (f) { return f[7] === g[0] && shows(f); });
        if (!fs.length) { return; }
        var lvlOf = function (list) { return list.reduce(function (m, f) { return Math.min(m, +f[8]); }, 3); };
        // a group = a titled frame (fieldset); its subsets (top of the list, anchoring, years, TMDb thresholds) have
        // theirs, under the group's settings: one sees at a glance which field relates to what
        var set = el('fieldset', { 'class': 'rp-sgroup' });
        set.appendChild(el('legend', { 'class': 'rp-h5' }, t(g[1])));
        var grid = el('div', { 'class': g[0] === 'filter' ? 'rp-grid rp-cs-filters' : 'rp-grid' });
        if (lvlOf(fs) > 1) { set.setAttribute('data-level', String(lvlOf(fs))); }
        set.appendChild(grid);
        var pairs = {}, subs = {};
        fs.forEach(function (f) {
            var sk = SEC_SUB[f[0]];
            if (sk) {
                var sub = subs[sk];
                if (!sub) {
                    var subFields = fs.filter(function (x) { return SEC_SUB[x[0]] === sk; });
                    sub = subs[sk] = el('div', { 'class': 'rp-subgroup', role: 'group', 'aria-labelledby': 'rp_s_' + c.Id + '_' + sk + '_name' });
                    if (lvlOf(subFields) > 1) { sub.setAttribute('data-level', String(lvlOf(subFields))); }
                    sub.appendChild(el('div', { 'class': 'rp-subname', id: 'rp_s_' + c.Id + '_' + sk + '_name' }, t(SEC_SUB_NAMES[sk])));
                    sub.__grid = el('div', { 'class': 'rp-grid' });
                    sub.appendChild(sub.__grid);
                    set.appendChild(sub);
                }
                sub.__grid.appendChild(secField(c, f));
                return;
            }
            if (!f[11]) { grid.appendChild(secField(c, f)); return; }
            var pair = pairs[f[11]];
            if (!pair) {
                pair = pairs[f[11]] = el('div', { 'class': 'rp-filterpair', role: 'group', 'aria-labelledby': 'rp_s_' + c.Id + '_' + f[0] + '_name' });
                if (f[8] !== '1') { pair.setAttribute('data-level', f[8]); }
                pair.appendChild(el('div', { 'class': 'rp-pairname', id: 'rp_s_' + c.Id + '_' + f[0] + '_name' }, t(f[11])));
                pair.__name = 'rp_s_' + c.Id + '_' + f[0] + '_name';
                grid.appendChild(pair);
            }
            pair.appendChild(secField(c, f, pair.__name));
        });
        if (!grid.children.length) { grid.remove(); }
        body.appendChild(set);
        if (g[0] === 'kind' && splitNote(c)) {
            // shape changed: what saving will change in Home Screen Sections
            body.appendChild(el('p', { 'class': 'rp-splitnote' }, c.Kind === 'Split'
                ? '⇉ ' + t('On save: two rows in Home Screen Sections (“…: movies” and “…: series”) in place of this one, for the accounts that showed it.')
                : '⇇ ' + t('On save: a single row in Home Screen Sections in place of the two, for the accounts that showed them.')));
        }
    });
    // settings of this section the display level hides: said discreetly, at the bottom of the unfolded card
    var shownHere = SF.filter(shows);
    var hint = el('p', { 'class': 'rp-levelhint' });
    // the experimental ones only count when they can be shown (experimental mode)
    hint.__at = function (level, exp) { return shownHere.filter(function (f) { return f[8] === level && (exp || !EXPERIMENTAL[f[0]]); }).length; };
    body.appendChild(hint);
    tagExp(body);
}
// the shape was changed since the last save (split ↔ single row): saving will change Home Screen Sections, said in the card
function splitNote(c) { var was = SAVED_KIND[c.Id]; return !!was && (was === 'Split') !== (c.Kind === 'Split'); }
// summary of a card's header; in choice mode, without its switch, a section turned off says so
function headChips(c) { return secChips(c).concat(BULK && c.Enabled === false ? [t('off|feminine')] : []); }
// Every card rebuilt: only when the structure changes (a card added, removed or duplicated, grouped editing switched,
// defaults restored). A change within one card rebuilds that card alone (renderSection), the others are updated in
// place (refreshHeads): rebuilding them all lagged and shifted the page while Jellyfin upgraded their components.
function renderSections() {
    var host = $('#rpSections');
    if (!host) { return; }
    var focus = document.activeElement && document.activeElement.id;
    host.innerHTML = '';
    if (!SECS.length) { host.appendChild(el('p', { 'class': 'mute' }, t('No section: the home screen has no Reco+ row. Add one, or restore the default sections.'))); }
    SECS.forEach(function (c) { host.appendChild(buildCard(c)); });
    refreshHeads();
    renderBulk();
    levelHints();
    if (focus && $('#' + focus)) { $('#' + focus).focus({ preventScroll: true }); }
    // card added or duplicated: unfolded, and brought on screen
    var shown = REVEAL && $('#rpSections .rp-section[data-id="' + REVEAL + '"]');
    REVEAL = null;
    if (shown && typeof shown.scrollIntoView === 'function') { shown.scrollIntoView({ block: 'nearest' }); }
    sectionsWhen();
    renderAddOptions();
}
// One card rebuilt in its place (its settings shown depend on the change), the others untouched
function renderSection(c) {
    var old = $('#rpSections .rp-section[data-id="' + c.Id + '"]');
    if (BULK || !old) { renderSections(); return; }
    var focus = document.activeElement && old.contains(document.activeElement) && document.activeElement.id;
    old.parentNode.replaceChild(buildCard(c), old);
    refreshHeads();
    levelHints();
    if (focus && $('#' + focus)) { $('#' + focus).focus({ preventScroll: true }); }
    sectionsWhen(c);
}
// What a card shows from the others, updated in place: its name and summary (the rank of an anchored section counts
// the active anchored ones before it), the labels naming it, and which moves are possible
// only: the card that changed; one that is or was anchored also renumbers the liked titles of the anchored cards after it
function refreshHeads(only, wasAnchored) {
    page.querySelectorAll(only && !only.Anchored && !wasAnchored ? '#rpSections .rp-section[data-id="' + only.Id + '"]' : '#rpSections .rp-section').forEach(function (card) {
        var c = SECS.filter(function (x) { return x.Id === card.getAttribute('data-id'); })[0];
        if (!c) { return; }
        var i = SECS.indexOf(c), name = secTitle(c);
        card.classList.toggle('rp-cs-off', c.Enabled === false);
        TITLE_KEYS.forEach(function (k) { var inp = $('#rp_s_' + c.Id + '_' + k); if (inp) { inp.placeholder = titlePlaceholder(c, k); } });
        var chips = card.querySelector('.rp-section-chips');
        if (chips) {
            var want = headChips(c), have = Array.prototype.map.call(chips.children, function (x) { return x.textContent; });
            if (want.join('\u0000') !== have.join('\u0000')) {
                chips.innerHTML = '';
                want.forEach(function (x) { chips.appendChild(el('span', { 'class': 'rp-badge' }, x)); });
            }
        }
        card.querySelectorAll('.rp-section-name').forEach(function (x) { if (x.textContent !== name) { x.textContent = name; } });
        card.querySelectorAll('button[data-move]').forEach(function (b) {
            var d = +b.getAttribute('data-move');
            b.disabled = i + d < 0 || i + d >= SECS.length;
            b.setAttribute('aria-label', tf('{0}: {1}', t(d < 0 ? 'Move up' : 'Move down'), name));
        });
        var on = card.querySelector('input[id$="_Enabled"]');
        if (on) { on.setAttribute('aria-label', tf('Enabled: {0}', name)); }
        var tog = card.querySelector('.rp-toggle');
        if (tog) { tog.setAttribute('aria-label', tf('Section settings: {0}', name)); }
    });
}
// the keyboard goes on from the card made, or from the one that takes the place of a deleted one
function focusCard(id) {
    var tog = (id && $('#rpSections .rp-section[data-id="' + id + '"] .rp-toggle')) || $('#rpSectionAdd');
    tog.focus({ preventScroll: true });
}
function buildCard(c) {
        var card = el('div', { 'class': 'rp-section' + (c.Enabled !== false ? '' : ' rp-cs-off'), 'data-id': c.Id });
        var head = el('div', { 'class': 'rp-section-head' });
        var open = secIsOpen(c.Id);
        var chips = el('span', { 'class': 'rp-section-chips' });
        headChips(c).forEach(function (x) { chips.appendChild(el('span', { 'class': 'rp-badge' }, x)); });
        // grouped editing: each card is only a line to tick (its title and its summary), without the
        // card's tools (order, switch, duplicate, delete, unfold), which come back at the end of the mode
        if (BULK) {
            var pick = el('label', { 'class': 'checkboxContainer' });
            var pcb = el('input', { type: 'checkbox', is: 'emby-checkbox', id: 'rp_s_' + c.Id + '_pick' });
            pcb.checked = BULK.ids.indexOf(c.Id) >= 0;
            pcb.addEventListener('change', function () { bulkPick([c.Id], pcb.checked); });
            pick.appendChild(pcb);
            pick.appendChild(el('span', { 'class': 'rp-section-name' }, secTitle(c)));
            var pt = el('div', { 'class': 'rp-section-title' });
            pt.appendChild(pick);
            pt.appendChild(chips);
            head.appendChild(pt);
            card.classList.toggle('rp-picked', pcb.checked);
            card.appendChild(head);
            return card;
        }
        [[-1, '↑', 'Move up'], [1, '↓', 'Move down']].forEach(function (m) {
            var b = el('button', { type: 'button', 'class': 'rp-move', 'data-move': String(m[0]), 'aria-label': tf('{0}: {1}', t(m[2]), secTitle(c)) }, m[1]);
            b.addEventListener('click', function () { secMove(SECS.indexOf(c), m[0]); });
            head.appendChild(b);
        });
        var on = el('label', { 'class': 'checkboxContainer' });
        var cb = el('input', { type: 'checkbox', is: 'emby-checkbox', id: 'rp_s_' + c.Id + '_Enabled', 'aria-label': tf('Enabled: {0}', secTitle(c)) });
        cb.checked = c.Enabled !== false;
        cb.addEventListener('change', function () { c.Enabled = cb.checked; secChanged(c); });
        on.appendChild(cb);
        on.appendChild(el('span', { 'class': 'rp-section-name' }, secTitle(c)));
        // title then summary below, in one block that takes the free room of the header
        var title = el('div', { 'class': 'rp-section-title' });
        title.appendChild(on);
        title.appendChild(chips);
        head.appendChild(title);
        var dup = el('button', { is: 'emby-button', type: 'button', 'class': 'raised' }); dup.appendChild(el('span', {}, t('Duplicate')));
        dup.addEventListener('click', function () {
            var cp = copy(c);
            cp.Id = newSectionId();
            cp.Title = tf('{0} (copy)', (c.Title || '').trim() || secDefaultTitle(c));
            SECS.splice(SECS.indexOf(c) + 1, 0, cp);
            secReveal(cp.Id);
            secChanged(cp, 'all');
            focusCard(cp.Id);
        });
        var del = el('button', { is: 'emby-button', type: 'button', 'class': 'raised' }); del.appendChild(el('span', {}, t('Delete')));
        del.addEventListener('click', function () {
            if (!window.confirm(tf('Delete the section “{0}”? It also leaves Home Screen Sections.', secTitle(c)))) { return; }
            var at = SECS.indexOf(c);
            setSecs(SECS.filter(function (x) { return x.Id !== c.Id; }));
            secChanged(c, 'all');
            focusCard((SECS[at] || SECS[at - 1] || {}).Id);
        });
        head.appendChild(dup);
        head.appendChild(del);
        // unfold / collapse: a button (keyboard included), state remembered by this browser, never in the configuration
        var body = el('div', { 'class': 'rp-section-body', id: 'rp_s_' + c.Id + '_body' });
        var tog = el('button', { type: 'button', 'class': 'rp-toggle', 'aria-expanded': open ? 'true' : 'false', 'aria-controls': body.id,
            'aria-label': tf('Section settings: {0}', secTitle(c)) });
        tog.addEventListener('click', function () {
            var now = tog.getAttribute('aria-expanded') !== 'true';
            secSetOpen(c.Id, now);
            tog.setAttribute('aria-expanded', now ? 'true' : 'false');
            body.hidden = !now;
        });
        head.appendChild(tog);
        body.hidden = !open;
        card.appendChild(head);
        card.appendChild(el('p', { 'class': 'rp-why rp-section-why' }));
        card.appendChild(body);
        secBody(c, body, function (f) { return sfShows(c, f); });
        card.__shape = cardShape(c);
        card.__anchored = c.Anchored;
        return card;
}

// what has no effect in each section: greyed with the reason; reason common to the card said at the top
// greying of the section settings (and the card's own reason), for one card or every card; a section's reasons
// depend on its own settings and on the common ones (applyWhen); one alone on another section (topChanged)
function sectionsWhen(only) {
    page.querySelectorAll(only ? '#rpSections .rp-section[data-id="' + only.Id + '"]' : '#rpSections .rp-section').forEach(function (card) {
        var c = SECS.filter(function (x) { return x.Id === card.getAttribute('data-id'); })[0];
        if (!c) { return; }
        card.querySelectorAll('.rp-field[data-key]').forEach(function (h) {
            var why = sfWhy(c, h.getAttribute('data-key'));
            h.classList.toggle('rp-off', !!why);
            if (why) { h.setAttribute('aria-disabled', 'true'); } else { h.removeAttribute('aria-disabled'); }
            var w = h.querySelector(':scope > .rp-why');
            if (why && !w) { w = el('div', { 'class': 'rp-why' }); h.appendChild(w); }
            if (w) { w.textContent = why ? tf('No effect: {0}.', why) : ''; w.classList.toggle('rp-hidden', !why); }
            h.querySelectorAll('input, select').forEach(function (x) { x.disabled = !!why; });
        });
        var msgs = [];
        if (!G.enabled) { msgs.push(t('plugin off (General tab)')); }
        if (c.Source === 'List' && !G.seerr) { msgs.push(t('Seerr not used (Seerr tab): row absent from the home screen')); }
        var n = card.querySelector('.rp-section-why');
        if (!n) { return; }
        n.textContent = msgs.length ? tf('No effect: {0}.', msgs.join(' ; ')) : '';
        n.classList.toggle('rp-hidden', !msgs.length);
    });
}
function renderAddOptions() {
    var sel = $('#rpSectionFrom');
    if (!sel || sel.options.length) { return; }
    TEMPLATES.forEach(function (x) { sel.appendChild(el('option', { value: x[0] }, t(x[1]))); });
}
function secAdd() {
    var p = preset($('#rpSectionFrom').value);
    if (!p) { return; }
    p.Id = newSectionId();
    p.Enabled = true;
    SECS.push(p);
    secReveal(p.Id);
    secChanged(p, 'all');
}
function secReset() {
    if (!PRESETS.length || !window.confirm(t('Restore the default sections? Added sections and section settings are replaced by the original ones.'))) { return; }
    setSecs(PRESETS.map(function (p) { return secNormalize(copy(p)); }));
    secChanged(null, 'all');
}

// menus of the uses: the sections (by their title) before the values specific to the use; a section deleted since:
// a "(deleted section)" option keeps the value, Jellyfin answers in its place, and the use's card says so
function usageOptions() {
    [['SuggestionsSection', 'PourToi'], ['MovieRecsSection', 'ParceQue']].forEach(function (u) {
        var sel = $('#' + idOf(u[0]));
        if (!sel) { return; }
        var cur = sel.__want !== undefined && sel.__want !== null ? sel.__want : sel.value;
        Array.prototype.slice.call(sel.options).forEach(function (o) { if (o.getAttribute('data-section')) { o.remove(); } });
        var first = sel.options[0];
        SECS.forEach(function (c) { var o = el('option', { value: c.Id, 'data-section': '1' }, secTitle(c)); sel.insertBefore(o, u[0] === 'SuggestionsSection' ? first : null); });
        var jf = sel.querySelector('option[value="Jellyfin"]');
        if (jf) { sel.appendChild(jf); }
        // saved value aiming at a section already deleted: a "(deleted section)" option keeps it (saving
        // without touching anything does not change it; the server has Jellyfin answer in its place), until another choice or
        // the section is created again; a section deleted while editing brings the use back to Jellyfin
        var loading = sel.__want !== undefined && sel.__want !== null;
        var gone = sel.querySelector('option[data-missing]');
        if (gone && (gone.value !== cur || SECS.some(function (c) { return c.Id === gone.value; }))) { gone.remove(); gone = null; }
        var known = Array.prototype.some.call(sel.options, function (o) { return o.value === cur; });
        if (!known && cur && loading) { sel.appendChild(el('option', { value: cur, 'data-missing': '1' }, t('(section deleted)'))); known = true; }
        if (sel.value !== (known ? cur : 'Jellyfin')) { sel.value = known ? cur : 'Jellyfin'; touch(sel.id); }   // without an event
        known = !sel.querySelector('option[data-missing]') && known;
        var why = sel.closest('.rp-usage') && sel.closest('.rp-usage').querySelector('.rp-usage-why');
        if (why) { why.textContent = known ? '' : t('The chosen section no longer exists: Jellyfin answers instead.'); why.classList.toggle('rp-hidden', known); }
        sel.__want = null;
    });
}

export { renderSections, secAdd, secBody, secChanged, secReset, sectionsWhen, usageOptions };
