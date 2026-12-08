import { fOf, num, sliderText, touch, v } from './fields.js';
import { t } from './i18n.js';
import { fid } from './settings.js';
import { $ } from './util.js';

// Discovery boldness: 0 cautious, 50 balanced (default values), 100 adventurous. Each setting follows
// a curve in two halves (votes: logarithmic scale), rounded to its step.
var BOLD = [
    ['ExtendedMinVotes', 2000, 500, 100, 50, true],
    ['ExtendedMinRating', 7.8, 7.5, 7.0, 0.1, false],
    ['ExtendedGemGenres', 1, 3, 6, 1, false],
    ['ExtendedNoise', 0.1, 0.3, 0.6, 0.05, false]
];
function boldValue(b, a) {
    var lo = a <= 50 ? b[1] : b[2], hi = a <= 50 ? b[2] : b[3], x = a <= 50 ? a / 50 : (a - 50) / 50;
    var v = b[5] ? Math.exp(Math.log(lo) + (Math.log(hi) - Math.log(lo)) * x) : lo + (hi - lo) * x;
    return Math.round(Math.round(v / b[4]) * b[4] * 1000) / 1000;
}
function boldApply() {
    var a = num('ExtendedBoldness');
    BOLD.forEach(function (b) { setValue(b[0], boldValue(b, a)); });
}
// value written by the page itself (preset): as if the user had chosen it (slider: value shown)
function setValue(name, x) {
    var f = fOf(name), e = $('#' + fid(f));
    e.value = String(x);
    touch(fid(f));
    if (f[2] === 'share' || f[2] === 'pct') { e.closest('.rp-field').__touched = true; $('#' + fid(f) + '_val').textContent = sliderText(f, e.value); }
}
function boldLabel() {
    var a = num('ExtendedBoldness');
    var custom = BOLD.some(function (b) { return Math.abs(num(b[0]) - boldValue(b, a)) > 1e-9; });
    $('#rp_c_ExtendedBoldness_lbl').textContent = custom ? t('set by hand') : a < 35 ? t('cautious') : a > 65 ? t('bold') : t('balanced');
}

export { BOLD, boldApply, boldLabel };
