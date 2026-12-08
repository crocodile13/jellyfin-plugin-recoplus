import { t } from './i18n.js';
import { src } from './settings.js';
import { $, el } from './util.js';

// Visual preview: a row = a heading and a strip of posters; text inserted as textContent, TMDb poster
// only from a valid image path, library poster served by Jellyfin
function renderCards(rows) {
    var host = $('#rpPreviewCards');
    host.innerHTML = '';
    host.classList.add('rp-pv');
    if (!rows.length) { host.appendChild(el('p', { 'class': 'mute' }, t('no list (ignored account or not computed yet)'))); return; }
    rows.forEach(function (row) {
        host.appendChild(el('h4', {}, row.Title));
        var strip = el('div', { 'class': 'rp-pv-strip' });
        row.Cards.forEach(function (c) {
            var card = el('div', { 'class': 'rp-pv-card' }), box = el('div', { 'class': 'rp-pv-img' });
            var src = c.ItemId ? ApiClient.getUrl('Items/' + encodeURIComponent(c.ItemId) + '/Images/Primary', { maxHeight: 240, quality: 80 })
                : (c.Poster && /^\/[A-Za-z0-9_-]+\.(jpg|jpeg|png|webp)$/.test(c.Poster) ? 'https://image.tmdb.org/t/p/w185' + c.Poster : '');
            if (src) {
                var img = el('img', { src: src, alt: '', loading: 'lazy' });
                img.addEventListener('error', function () { img.remove(); });
                box.appendChild(img);
            }
            if (c.External || c.Pinned) { box.appendChild(el('span', { 'class': 'rp-pv-tag' }, c.External ? t('outside the library') : t('pinned'))); }
            card.appendChild(box);
            card.appendChild(el('div', { 'class': 'rp-pv-name' }, c.Name + (c.Year ? ' (' + c.Year + ')' : '')));
            if (c.Reason) { card.appendChild(el('div', { 'class': 'rp-pv-why' }, c.Reason)); }
            strip.appendChild(card);
        });
        if (!row.Cards.length) { strip.appendChild(el('p', { 'class': 'mute' }, t('empty (not enough titles)'))); }
        host.appendChild(strip);
    });
}

export { renderCards };
