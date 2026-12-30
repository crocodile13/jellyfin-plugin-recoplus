import { specOk } from './countries.js';
import { fOf, num, secsRead, secsTouch, sharedSignals, sig, sw, touch, touchAll, v, val } from './fields.js';
import { t, tf } from './i18n.js';
import { sectionsWhen } from './section-cards.js';
import { mainSection } from './sections.js';
import { F, fid } from './settings.js';
import { $, el, page } from './util.js';

function factorOff(name) { return sw(name) ? '' : tf('“{0}” factor off (Engine tab)', t(fOf(name)[1])); }
function srcOff(name) { return sw(name) ? '' : tf('“{0}” source off', t(fOf(name)[1])); }
var EXT_GROUPS = ['ext', 'extmix', 'extsrc', 'xstart', 'xfilt', 'xalone'].concat(F.map(function (f) { return f[7]; }).filter(function (g) { return /^xs_/.test(g); }));
var NEEDS_SEERR = ['TrendingShare', 'UseSeerrVotes', 'UseSeerrWatchlist', 'UseTmdbLibrarySignal', 'TmdbLibraryAnchors', 'RequestWeight', 'WatchlistWeight', 'RequestHalfLifeDays', 'RequestMaxDays', 'WTmdbAgreement', 'RequestArrivedDays', 'HomeArrivedFirst', 'SuggestionsArrivedFirst', 'MovieRecsArrivedFirst'];
// an account's country only serves the dates of new releases, a TMDb list (Seerr)
// the country serves new releases (Seerr) and the origin of titles (engine factor, even without Seerr)
var NO_RELEASES = function () { return G.seerr || (sw('WOrigin') && num('OriginPrior') > 0) ? '' : t('neither Seerr (new releases) nor the “Title origin” factor: the country is not used'); };
var WHY = {
    StandaloneRow: function () { var m = mainSection(); return !m || m.Content === 'Local' ? t('no titles outside the library in the main section (Home tab)') : ''; },
    ExtendedTitle: function () { return WHY.StandaloneRow() || (sw('StandaloneRow') ? '' : t('standalone row off')); },
    HomeArrivedFirst: function () { return num('RequestArrivedDays') > 0 ? '' : t('no arrived request placed on top'); },
    SuggestionsArrivedFirst: function () { return val('SuggestionsSection') === 'Jellyfin' ? t('Jellyfin answers') : num('RequestArrivedDays') > 0 ? '' : t('no arrived request placed on top'); },
    MovieRecsArrivedFirst: function () { return val('MovieRecsSection') === 'Jellyfin' ? t('Jellyfin answers') : num('RequestArrivedDays') > 0 ? '' : t('no arrived request placed on top'); },
    TmdbLibraryAnchors: function () { return srcOff('UseTmdbLibrarySignal') || factorOff('WTmdbAgreement'); },
    TrendingShare: function () { return factorOff('WPopularity'); },
    ExtendedTopRatedMinVotes: function () { return srcOff('ExtendedTopRated'); },
    ExtendedTopRatedPages: function () { return srcOff('ExtendedTopRated'); },
    ExtendedGenres: function () { return srcOff('ExtendedByGenre'); },
    ExtendedKeywords: function () { return srcOff('ExtendedByKeyword'); },
    ExtendedPeopleMinTitles: function () { return srcOff('ExtendedByPeople'); },
    ExtendedPeople: function () { return srcOff('ExtendedByPeople'); },
    ExtendedStudioMinTitles: function () { return srcOff('ExtendedByStudio'); },
    ExtendedStudios: function () { return srcOff('ExtendedByStudio'); },
    ExtendedLanguageMinShare: function () { return sw('ExtendedByLanguage') || sw('ExtendedCrossings') ? '' : t('“languages” and “crossings” sources off'); },
    ExtendedCrossingsMax: function () { return srcOff('ExtendedCrossings'); },
    ExtendedGemMinRating: function () { return srcOff('ExtendedGems'); },
    ExtendedGemMaxVotes: function () { return srcOff('ExtendedGems'); },
    ExtendedGemGenres: function () { return srcOff('ExtendedGems'); },
    TimeZone: function () { return factorOff('WTimeOfDay'); },
    Mmr: function () { return val('Diversity') === 'Calibrated' ? t('calibrated diversity chosen') : ''; },
    CalibrationStrength: function () { return val('Diversity') !== 'Calibrated' ? t('calibrated diversity not chosen (shared settings)') : ''; },
    SeriesFullHours: function () { return sw('SeriesByTime') ? '' : t('weight counted in episodes'); },
    SeriesFullEpisodes: function () { return sw('SeriesByTime') ? t('weight counted in time watched') : ''; },
    Bm25K1: function () { return val('Weighting') !== 'Bm25' ? t('TF-IDF weighting chosen') : ''; },
    Bm25B: function () { return val('Weighting') !== 'Bm25' ? t('TF-IDF weighting chosen') : ''; },
    ShortTermTitles: function () { return factorOff('WShortTerm'); },
    WImpression: function () { return sw('TrackImpressions') ? '' : t('titles shown not counted (General tab)'); },
    ImpressionDays: function () { return sw('TrackImpressions') ? factorOff('WImpression') : t('titles shown not counted (General tab)'); },
    ImpressionRecoveryDays: function () { return sw('TrackImpressions') ? factorOff('WImpression') : t('titles shown not counted (General tab)'); },
    ReleaseDays: function () { return factorOff('WRelease'); },
    FreshDays: function () { return factorOff('WFresh'); },
    HouseholdPrior: function () { return factorOff('WHousehold'); },
    OriginPrior: function () { return factorOff('WOrigin'); },
    SimilarPersonalization: function () { return sw('OverrideSimilar') ? '' : t('“More like this” left to Jellyfin'); },
    WatchlistWeight: function () { return sw('UseSeerrWatchlist') ? '' : t('Seerr watchlists not read (General tab)'); },
    HiddenWeight: function () { return sw('UseJellyfinEnhanced') ? '' : t('Jellyfin Enhanced not read (General tab)'); },
    RatingPriorVotes: function () { return sw('SeerrEnabled') && sw('UseSeerrVotes') ? '' : t('number of TMDb votes not read (Seerr)'); },
    // the half-life also brings a requested title back little by little (Recommender.IntentFactor), whatever its weight in the tastes
    RequestMaxDays: function () { return sw('WatchlistWeight') && sw('UseSeerrWatchlist') ? '' : factorOff('RequestWeight'); },
    RowRepeatMax: function () { return secsRead().some(function (c) { return c.Enabled !== false && c.RepeatPercent > 0; }) ? '' : t('no section repeats titles already shown'); },
    NewEpisodesMaxDays: function () { return num('NewEpisodesPinned') > 0 ? '' : t('nothing placed first'); },
    CalibrationPasses: function () { return /^(ChoiceModel|Neural)$/.test(v('rpCalMethod') || '') ? t('no slider search with the chosen method') : ''; },
    CalibrationRefine: function () { return /^(ChoiceModel|Neural)$/.test(v('rpCalMethod') || '') ? t('no slider search with the chosen method') : ''; },
    CalibrationSlowFolds: function () { return v('rpCalMethod') === 'ChoiceModel' ? t('neither slider search nor network with the chosen method') : ''; },
    UserCanSetRegion: function () { return !sw('UserPageEnabled') ? t('user page off') : NO_RELEASES(); },
    Region: function () { return NO_RELEASES(); },
    RegionFallback: function () { return NO_RELEASES() || (specOk(val('Region')) ? t('country set for all accounts') : ''); },
    ActivityStartDays: function () { return sw('ActivityPerAccount') ? '' : t('totals only: no plays matched'); },
    ActivityFinishDays: function () { return sw('ActivityPerAccount') ? '' : t('totals only: no plays matched'); },
    UserCanSetActivity: function () { return !sw('UserPageEnabled') ? t('user page off') : sw('TrackActivity') ? '' : t('home activity measurement off'); },
    UserCanSetExtended: function () { return !sw('UserPageEnabled') ? t('user page off') : !G.seerr || !G.ext ? t('no titles outside the library (Seerr and extended mode)') : ''; },
    CalibrationInnerFolds: function () { return v('rpCalMethod') === 'Coordinate' ? t('no regularization to choose with slider search') : ''; }
};
// weights of the country detection: without effect if the country serves nothing or is fixed for everyone
['RegionTimeZoneWeight', 'RegionBrowserWeight', 'RegionInterfaceWeight', 'RegionSubtitlesWeight', 'RegionAudioWeight', 'RegionServerWeight', 'RegionLanguageCap'].forEach(function (k) {
    WHY[k] = function () { return NO_RELEASES() || (specOk(val('Region')) ? t('country set for all accounts') : ''); };
});
// the three switches most rules depend on, read live (and so recorded as dependencies)
var G = {
    get enabled() { return sw('Enabled'); },
    get seerr() { return sw('SeerrEnabled'); },
    get ext() { return sw('ExtendedEnabled'); },
};
function reason(f) {
    var name = f[0];
    if (name === 'Enabled') { return ''; }
    if (name === 'Language') { return ''; }   // the pages and the messages keep it
    if (!G.enabled) { return t('plugin off (General tab)'); }
    var ext = EXT_GROUPS.indexOf(f[7]) >= 0;
    if ((ext || NEEDS_SEERR.indexOf(name) >= 0) && !G.seerr) { return t('Seerr not used (Seerr tab)'); }
    if (ext && name !== 'ExtendedEnabled' && !G.ext && !(name === 'ExtendedPages' && !WHY.TmdbLibraryAnchors())) { return t('extended mode off (Extended mode tab)'); }   // its pages also rank the library
    if (f[7] === 'activity' && name !== 'TrackActivity' && !sw('TrackActivity')) { return t('home activity measurement off'); }
    var fx = name !== 'RequestHalfLifeDays' && name !== 'RequestMaxDays' && /^fx_(.+)$/.exec(f[7]);   // these two: also the watchlists
    if (fx && factorOff(fx[1])) { return factorOff(fx[1]); }
    return WHY[name] ? WHY[name]() : '';
}
// container of each setting and settings of each box: looked up once (the page no longer changes after build)
var HOLD = null, BOXES = null;
function holders() {
    if (HOLD) { return; }
    HOLD = F.map(function (f) {
        if (f[2] === 'blank') { return null; }
        var e = $('#' + fid(f));
        return e ? (e.closest('.rp-factor') || e.closest('.rp-field')) : null;
    });
    BOXES = Array.prototype.map.call(page.querySelectorAll('.rp-box'), function (b) { return { b: b, hs: b.querySelectorAll('.rp-field, .rp-factor') }; })
        .filter(function (x) { return x.hs.length > 0; });
}

// greying of the whole page: the common settings, then every section card (their reasons read common settings)
function applyWhen() {
    commonWhen();
    touchAll();     // values written without an event (configuration loaded): every rule that read them reruns
    secsTouch();
    sectionsWhen();
}
// greying of the common settings; some read the sections (StandaloneRow: the main section's content; RowRepeatMax:
// whether a section repeats titles), so a section change runs it too (secChanged)
// Greying of the common settings, set up once the page is built: per setting, its reason (a computed, rerun only when
// something it read changes: other fields, the sections, the countries received) and its greying (an effect); per
// box, the reason common to all its settings, said once at the top. Nothing calls it again: the signals do.
var COMMON = null;
function commonWhen() {
    var S = sig();
    if (COMMON || !S) { return; }
    holders();
    sharedSignals(S);
    var whyOf = new Map();
    COMMON = S.scope(function () {
        F.forEach(function (f, k) {
            var h = HOLD[k];
            if (!h) { return; }
            var why = S.computed('why:' + f[0], function () { return reason(f); });
            whyOf.set(h, why);
            S.effect('grey:' + f[0], function () { greyField(h, why.get()); });
        });
        BOXES.forEach(function (x, i) {
            S.effect('box:' + (x.b.id || i), function () {
                var whys = Array.prototype.map.call(x.hs, function (h) { var w = whyOf.get(h); return w ? w.get() : ''; });
                greyBox(x.b, whys.every(function (w) { return w && w === whys[0]; }) ? whys[0] : '');
            });
        });
    });
}
function greyField(h, why) {
    if ((h.getAttribute('data-why') || '') === why && h.__whyDone) { return; }   // nothing changed
    h.__whyDone = true;
    h.classList.toggle('rp-off', !!why);
    // setting without effect: inactive for screen readers as on screen (the reason stays readable)
    if (why) { h.setAttribute('aria-disabled', 'true'); } else { h.removeAttribute('aria-disabled'); }
    h.setAttribute('data-why', why);
    var w = h.querySelector(':scope > .rp-why');
    if (why && !w) { w = el('div', { 'class': 'rp-why' }); h.appendChild(w); }
    if (w) { w.textContent = why ? tf('No effect: {0}.', why) : ''; w.classList.toggle('rp-hidden', !why); }
    h.querySelectorAll('input, select').forEach(function (i) { i.disabled = !!why; });
    if (!why && h.__sync) { h.__sync(); }   // factor: the slider follows its switch
}
// reason common to a whole box: said once at the top
function greyBox(b, why) {
    b.classList.toggle('rp-box-off', !!why);
    var n = b.querySelector(':scope > .rp-boxwhy');
    if (why && !n) { n = el('p', { 'class': 'rp-boxwhy' }); var h3 = b.querySelector(':scope > h3'); if (h3) { h3.after(n); } else { b.prepend(n); } }
    if (n) { n.textContent = why ? tf('No effect: {0}.', why) : ''; n.classList.toggle('rp-hidden', !why); }
}
// a field changed: its signal says so, and only the rules that read it rerun (a section card has its own targeted
// refresh, secChanged); a common setting also re-greys the cards, whose reasons read common settings
function fieldChanged(e) {
    if (!e || !e.target || !e.target.id) { return; }
    touch(e.target.id);
    if (!(e.target.closest && e.target.closest('#rpSections, #rpBulkHost'))) { sectionsWhen(); }
}

export { G, applyWhen, fieldChanged };
