import { t, tf } from './i18n.js';
import { $, el, page, store, stored } from './util.js';

// three levels: basic (visible), advanced (Engine and Calibration tabs, "advanced" boxes), expert (fine settings in their box),
// developer (log, export and statistical settings of the calibration, diagnostic details); setting of this browser
// experimental mode: setting of this browser, like the developer mode; hidden, the settings keep their value
function setExp(on) {
    store('recoplus.exp', on ? '1' : '0');
    page.classList.toggle('rp-expmode', on);
    $('#rpExp').checked = on;
    levelHints();
}
function devStored() { return stored('recoplus.dev') === '1'; }
function setDev(on) {
    store('recoplus.dev', on ? '1' : '0');
    page.classList.toggle('rp-devmode', on);
    $('#rpDev').checked = on;
    var cur = page.querySelector('.rp-tab.on');
    if (!on && cur && cur.classList.contains('rp-dev')) { page.querySelector('.rp-tab[data-tab="etat"]').click(); }
}

// display levels: basic (1), advanced (2), expert (3); a hidden setting keeps its value and stays saved
function levelStored() { var v = stored('recoplus.level'); return /^[123]$/.test(v || '') ? v : '1'; }
// "More settings at the advanced (n) or expert (m) level" at the bottom of each section card, and a way to show them
function levelHints() {
    var lvl = +($('#rpLevel') ? $('#rpLevel').value : 1) || 1;
    page.querySelectorAll('#rpSections .rp-levelhint').forEach(function (h) {
        var exp = page.classList.contains('rp-expmode'), n2 = lvl < 2 ? h.__at('2', exp) : 0, n3 = lvl < 3 ? h.__at('3', exp) : 0;
        h.textContent = '';
        h.classList.toggle('rp-hidden', !(n2 + n3));
        if (!(n2 + n3)) { return; }
        h.appendChild(document.createTextNode(n2 && n3 ? tf('More settings at the advanced ({0}) or expert ({1}) level.', n2, n3)
            : n2 ? tf('More settings at the advanced level ({0}).', n2) : tf('More settings at the expert level ({0}).', n3)));
        var go = el('button', { is: 'emby-button', type: 'button', 'class': 'button-link' }, t('Show them'));
        go.addEventListener('click', function () { setLevel(n2 ? '2' : '3'); });
        h.appendChild(document.createTextNode(' '));
        h.appendChild(go);
    });
}
function setLevel(v) {
    store('recoplus.level', v);
    ['1', '2', '3'].forEach(function (n) { page.classList.toggle('rp-lvl-' + n, n === v); });
    $('#rpLevel').value = v;
    var cur = page.querySelector('.rp-tab.on');
    if (cur && +(cur.getAttribute('data-level') || 1) > +v) { page.querySelector('.rp-tab[data-tab="etat"]').click(); }
    levelHints();
}

export { devStored, levelHints, levelStored, setDev, setExp, setLevel };
