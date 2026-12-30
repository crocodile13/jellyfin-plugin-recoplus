import { idOf, num, secsRead, sw, val } from './fields.js';
import { G } from './greying.js';
import { t, tf } from './i18n.js';
import { renderSections, usageOptions } from './section-cards.js';
import { refreshTokens } from './tokens.js';
import { $, api, copy, el, page, storedIds } from './util.js';

// ---- home sections ----
// State of the page (saved with the rest): the sections in priority order (HomeSections), the next number
// (NextCustomId, never reused). Every section has the same possible settings; the unknown values of a
// section are kept as they are. Templates and default sections: sent by the server (RecoPlus/Sections/Presets).
var SECS = [], SAVED_KIND = {}, NEXT = 1, facets = null, PRESETS = [], BLANK = null;
// the sections are replaced as a whole only here; a new section's id is never reused (NextCustomId)
function setSecs(list) { SECS = list; }
function newSectionId() { return 'Perso' + NEXT++; }
// data read once from the server: the library's facets, the default sections, the blank template
function loadFacets() { return api('GET', 'Facets').then(function (f) { facets = f && typeof f === 'object' ? f : null; renderSections(); refreshTokens(); }, function () { facets = null; }); }
function loadPresets() { return api('GET', 'Sections/Presets').then(function (l) { PRESETS = Array.isArray(l) ? l : []; }, function () { PRESETS = []; }); }
function loadBlank() { return api('GET', 'Sections/Blank').then(function (b) { BLANK = b && typeof b === 'object' ? b : null; }, function () { BLANK = null; }); }
var SEC_ENUMS = { Source: ['Ranking', 'New', 'List'], Kind: ['Both', 'Movies', 'Series', 'Split'], Content: ['Local', 'Seerr', 'Mix'],
    OrderBy: ['Taste', 'Added', 'Released', 'Rating', 'Random'], Window: ['Week', 'Day'], MixMode: ['Interleave', 'Score'], Ranking: ['Tmdb', 'Blend'] };
var SEC_LISTS = ['Genres', 'ExcludeGenres', 'People', 'ExcludePeople', 'Studios', 'ExcludeStudios', 'Tags', 'ExcludeTags', 'Countries', 'ExcludeCountries', 'Languages', 'ExcludeLanguages', 'Libraries', 'ExcludeLibraries'];
// the server's default titles (HomeScreenSectionsIntegration.Default*, the same English keys; compared by web.test.mjs)
var TITLES = { PourToi: 'For you', Suite: 'More for you', Because: 'Because you liked {title}', New: 'Recently added for you', Custom: 'My selection',
    Movies: 'Movies for you', Series: 'Series for you' };
var LIST_NAMES = { Tendances: 'Trending', Populaires: 'Most popular of all time', Meilleurs: 'Best rated of all time', Sorties: 'New releases', AVenir: 'Upcoming' };
// settings of a section: [key, label, type, help, step, min, max, group, level, default shown, condition, filter]
// condition: the source ("List", "List:Tendances"…) or the shape ("Split") that makes the setting exist; elsewhere it
// has no meaning and is not shown (it reappears under the choice that makes it exist); filter: common name of the two
// token fields of a list filter (include, exclude), shown together
var SF = [
    ['Source', 'Source of titles', 'enum:Ranking=account\'s ranking,List=current list (TMDb),New=library\'s new arrivals', 'Account ranking: all its possible titles, from most to least to its taste. Current list: a TMDb list read through Seerr (cached 6 hours), ordered by its taste. New arrivals: titles recently added to the library.', 0, 0, 0, 'src', '1', 'account\'s ranking'],
    ['Pins', 'On top: arrived requests and followed news', 'bool', 'The section starts with the pinned titles (shared settings), then shows the presented list as is (with its top-of-list composition, below), like “For you”. Off: the ranking continues, without repeating the titles of the sections that carry the pinned ones.', 0, 0, 0, 'src', '2', 'off', 'Ranking'],
    ['TopRandomPercent', 'Daily randomness', 'pct', 'Share of the top of the list drawn at random from everything that can be offered to the account (allowed libraries, unwatched, filters respected), at places that are drawn too. The draw changes every day and stays the same during the day. 0 = no randomness.', 5, 0, 50, 'src', '2', '0', 'Ranking'],
    ['TopMinMovies', 'Minimum movies', 'int', 'If there are too few, the best-ranked movies move up in place of the lowest-ranked series. 0 = no minimum.', 1, 0, 100, 'src', '2', '0', 'Ranking'],
    ['TopMinSeries', 'Minimum series', 'int', 'If there are too few, the best-ranked series move up in place of the lowest-ranked movies. 0 = no minimum. If movies and series together exceed the top of the list, they are shared pro rata.', 1, 0, 100, 'src', '2', '0', 'Ranking'],
    ['TopWindow', 'Titles covered', 'int', 'Number of first titles the randomness and the minimums apply to. 0 = automatic: the size of the section, so that they apply exactly to what it shows.', 1, 0, 100, 'src', '3', '0 (automatic)', 'Ranking'],
    ['List', 'List', 'enum:Tendances=Trending,Populaires=Most popular of all time,Meilleurs=Best rated of all time,Sorties=New releases,AVenir=Upcoming', 'Trending: what people are talking about now. Most popular of all time: the most voted titles, with a share of animation and family read separately. The best rated of all time: the best rated among titles with many votes (the section\'s TMDb votes minimum). New releases: recently released in the account\'s country, with those in its country\'s language read separately. Upcoming: the next releases, to request in advance.', 0, 0, 0, 'src', '1', 'Trending', 'List'],
    ['Window', 'Period', 'enum:Week=trending this week,Day=trending today', 'Week: steadier, what lasts. Day: today\'s buzz, changes fast.', 0, 0, 0, 'src', '2', 'week', 'List:Tendances'],
    ['ReleasedDays', 'Released within (days)', 'int', 'Movies: released in the account\'s country (theaters, video on demand or TV) within this many days; without a date for that country, the TMDb release date. Series: first aired within this many days.', 1, 1, 365, 'src', '2', '60', 'List:Sorties'],
    ['SeriesSeasonDays', 'Series pushed back without a season newer than (days)', 'int', 'A series whose current season started longer ago moves down the list (its place counts double), without being removed: new series and new seasons come before old series still much viewed. 0 = no push back.', 5, 0, 365, 'src', '2', '0 (Trending: 60)', 'List'],
    ['EraCorrection', 'Era correction', 'share', 'Compares each title with the titles of its era rather than with all: TMDb mostly grew after 2008, so a classic has fewer votes than a recent film of equal renown. 0 = raw votes, 100 % = every era counts as much.', 0.05, 0, 1, 'src', '2', '0 (Most popular and Best rated: 50 %)', 'List:Populaires|Meilleurs'],
    ['TasteShare', 'Share of taste', 'share', '0 = TMDb\'s order (the same for everyone); 1 = the account\'s taste alone, among the list\'s titles.', 0.05, 0, 1, 'src', '2', '60 %', 'List'],
    ['Rotation', 'Renewal every day', 'share', 'Each day, a new draw among the titles read: the best placed come up most often, those at the bottom from time to time; the same list all day. 0 = fixed order.', 0.05, 0, 1, 'src', '2', '0 %', 'List'],
    ['Ranking', 'List ranking', 'enum:Tmdb=TMDb order filtered by the thresholds,Blend=audience and rating blended in relative ranks (experimental)', 'TMDb order: the list as TMDb gives it, minus what fails the thresholds. Audience and rating blended: each title ranked against the other titles read (popularity and reliable rating), the best share kept, with no fixed threshold. Then, in both cases, the account\'s tastes according to the share of tastes.', 0, 0, 0, 'src', '2', 'TMDb order filtered by the thresholds', 'List'],
    ['QualityShare', 'Share of the rating against the audience', 'share', 'In the “audience and rating blended” ranking: 0 = the audience only (TMDb popularity), 1 = the reliable rating only. Default: 40%.', 0.05, 0, 1, 'src', '3', '40%', 'List'],
    ['KeepShare', 'Share kept', 'share', 'In the “audience and rating blended” ranking: the share of the titles read that is kept, best ranked first. From 10% to 100%; default: 70%.', 0.05, 0.1, 1, 'src', '3', '70%', 'List'],
    ['ListCount', 'Titles read per kind', 'int', 'The first N of the TMDb list, for movies and for series (more with renewal: the daily draw is made from them).', 5, 5, 100, 'src', '2', '40', 'List'],
    ['LibraryThresholds', 'TMDb thresholds for the library too', 'bool', 'The minimum TMDb votes, rating and popularity (titles outside the library, below) also exclude library titles: the row keeps what the public really awaits (new releases by default).', 0, 0, 0, 'src', '3', 'off (new releases: on)', 'List'],
    ['NewDays', 'Arrived within (days)', 'int', 'Only titles added to the library within this number of days.', 1, 1, 3650, 'src', '1', '30', 'New'],
    ['NewTopPercent', 'Only the top of its ranking', 'pct', 'Only arrivals within this share of the top of the account\'s ranking: otherwise everything that arrives fills the row, even unrelated to its taste. 100% = all.', 5, 1, 100, 'src', '2', '100% (New arrivals: 25%)', 'New'],
    ['NewReleasedDays', 'Outside the library: released within (days)', 'int', 'Titles outside the library in this section: only those released within this number of days (in the library, the date added counts).', 1, 1, 3650, 'src', '3', '365', 'New'],
    ['Kind', 'Movies or series', 'enum:Both=movies and series,Movies=movies only,Series=series only,Split=as 2 rows', 'Movies and series together, a single kind, or two separate rows in Home Screen Sections, each with its title.', 0, 0, 0, 'kind', '1', 'movies and series'],
    ['TitleMovies', 'Title of the movies row', 'text', 'Empty = the section title followed by “: movies”.', 0, 0, 0, 'kind', '1', '', 'Split'],
    ['TitleSeries', 'Title of the series row', 'text', 'Empty = the section title followed by “: series”.', 0, 0, 0, 'kind', '1', '', 'Split'],
    ['Title', 'Title', 'text', 'Title on the home screen. Empty = the default title, in each person\'s language. Anchored section: {title} (or {titre}) is replaced by the liked title in the web interface; other clients show the title without it.', 0, 0, 0, 'show', '1', ''],
    ['Size', 'Row size (titles)', 'int', 'Number of titles in the row. 0 = the shared size (shared settings).', 1, 0, 60, 'show', '1', '0'],
    ['RepeatPercent', 'Repeats titles already shown: among its best', 'pct', 'A title already shown higher up comes back in this section if it is within this percentage of its best titles, according to what it looks for; never in the row right above, nor beyond the “rows per title at most” (shared settings). 0 = never.', 5, 0, 100, 'show', '2', '0'],
    ['MinTitles', 'Minimum titles to show the row', 'int', 'Below this, the row stays empty, so hidden, without taking anything from the next ones; anchored section: it moves on to the next liked title. 0 = no minimum.', 1, 0, 60, 'show', '3', '0 (New arrivals: 4; anchored: 6)'],
    ['OrderBy', 'Order', 'enum:Taste=by source and taste,Added=recently added,Released=recently released,Rating=best rated,Random=daily shuffle', 'By source and taste: the account\'s taste (current list: the list\'s order mixed with taste, by the share of taste). Recently added or released; best rated (audience rating); daily random (the same all day, specific to each account).', 0, 0, 0, 'order', '2', 'by source and taste'],
    ['DiversityPercent', 'Diversity strength', 'pct', 'Pushes back a title too close to those already placed above in this section, as a share of the common strength: 100 % = the same, 0 = pure taste order, 300 % at most.', 10, 0, 300, 'order', '2', '100 %'],
    ['Anchored', 'Anchored on a title the account liked', 'bool', 'The section is built around a title the account liked (“Because you liked …”): the titles of its source that most resemble it. Anchored sections take the liked titles in card order (the first the most significant, the next the following one), never the same one nor two from the same saga.', 0, 0, 0, 'order', '2', 'off'],
    ['SimilarityShare', 'Share of similarity', 'share', 'Anchored section: similarity to the liked title versus the account\'s taste. 1 = similarity alone.', 0.05, 0, 1, 'order', '2', '70%'],
    ['Saga', 'Saga rule', 'bool', 'One entry per saga in this section, and it\'s the first part not yet watched (not the 4th when you haven\'t seen the 1st). Off: every part comes as the source gives it (“New releases”: the new instalment is the subject). The first active ranking section (“For you” by default) also sets it for the followed new items, the titles outside the library and the calibration.', 0, 0, 0, 'order', '3', 'on|feminine'],
    ['ProposeMarked', 'Also suggest what the account has already marked', 'bool', 'Titles this account rated (review, thumbs) or put in its favorites, but has not played on this server, may appear in this section. Off by default: a rating or a favorite means a title already seen. These marks always count for its tastes. The first active ranking section (“For you” by default) also sets it for the titles outside the library.', 0, 0, 0, 'order', '1', 'off'],
    ['OtherVersionPercent', 'Another version of a title already watched: pushed back', 'pct', 'A remake, a reboot or a new adaptation of a title this account watched (the same title, another year, a writer or creator in common or the TMDb keyword “remake” or “reboot”) moves down this section\'s row by this share of its size; 100 % sets it aside. 0 % (default): like any title. A sequel is not another version (saga rule).', 10, 0, 100, 'order', '2', '0 %'],
    ['OtherVersionUnlessBetter', 'Unless better rated or more popular than the version watched', 'bool', 'That other version keeps its place when its rating or its number of votes is higher than the version the account watched (Hunter × Hunter of 2011 after the 1999 series). Default: on.', 0, 0, 0, 'order', '2', 'on'],
    ['LongAgoWatched', 'Also offer a title watched a very long time ago', 'bool', 'A title watched to the end a very long time ago can come back in this section\'s list (never an abandoned or hidden title; Home Screen Sections also has its own “Watch again” row).', 0, 0, 0, 'order', '2', 'off', 'List'],
    ['LongAgoYears', 'Watched at least (years) ago', 'int', 'Years since the last play before a watched title can come back in this section\'s list.', 1, 1, 50, 'order', '2', '3', 'List'],
    ['AnchorRows', 'Number of rows', 'int', 'Rows this anchored section gives on the home screen, each around the next liked title, in place of duplicating the section. Default 1, at most 5. Without effect for a section that is not anchored.', 1, 1, 5, 'order', '1', '1'],
    ['Genres', 'Include (at least one)', 'tokens', 'Only titles that have at least one of them. Empty: all. The library\'s genres are suggested as you type.', 0, 0, 0, 'filter', '2', 'all', '', 'Genres'],
    ['ExcludeGenres', 'Exclude', 'tokens', 'No title that has one of them. Empty: none. An unknown value is kept as typed.', 0, 0, 0, 'filter', '2', 'none', '', 'Genres'],
    ['Tags', 'Include (at least one)', 'tokens', 'Only titles that have at least one of them. Empty: all. Tags (Jellyfin) or keywords (TMDb), independent of genres.', 0, 0, 0, 'filter', '2', 'all', '', 'Tags and keywords'],
    ['ExcludeTags', 'Exclude', 'tokens', 'No title that has one of them. Empty: none. An unknown value is kept as typed.', 0, 0, 0, 'filter', '2', 'none', '', 'Tags and keywords'],
    ['Libraries', 'Include (at least one)', 'tokens', 'Only titles that have at least one of them. Empty: all. Jellyfin libraries; a title outside the library belongs to none (it does not pass “include”, it passes “exclude”).', 0, 0, 0, 'filter', '2', 'all', '', 'Libraries'],
    ['ExcludeLibraries', 'Exclude', 'tokens', 'No title that has one of them. Empty: none. An unknown value is kept as typed.', 0, 0, 0, 'filter', '2', 'none', '', 'Libraries'],
    ['People', 'Include (at least one)', 'tokens', 'Only titles that have at least one of them. Empty: all. Direction, cast, writing…: the name as it is in Jellyfin.', 0, 0, 0, 'filter', '3', 'all', '', 'People'],
    ['ExcludePeople', 'Exclude', 'tokens', 'No title that has one of them. Empty: none. An unknown value is kept as typed.', 0, 0, 0, 'filter', '3', 'none', '', 'People'],
    ['Studios', 'Include (at least one)', 'tokens', 'Only titles that have at least one of them. Empty: all.', 0, 0, 0, 'filter', '3', 'all', '', 'Studios or networks'],
    ['ExcludeStudios', 'Exclude', 'tokens', 'No title that has one of them. Empty: none. An unknown value is kept as typed.', 0, 0, 0, 'filter', '3', 'none', '', 'Studios or networks'],
    ['Countries', 'Include (at least one)', 'tokens', 'Only titles that have at least one of them. Empty: all.', 0, 0, 0, 'filter', '3', 'all', '', 'Production countries'],
    ['ExcludeCountries', 'Exclude', 'tokens', 'No title that has one of them. Empty: none. An unknown value is kept as typed.', 0, 0, 0, 'filter', '3', 'none', '', 'Production countries'],
    ['Languages', 'Include (at least one)', 'tokens', 'Only titles that have at least one of them. Empty: all. Language codes (fr, ja, en…); a title of unknown language does not pass “include”, it passes “exclude”.', 0, 0, 0, 'filter', '3', 'all', '', 'Original language'],
    ['ExcludeLanguages', 'Exclude', 'tokens', 'No title that has one of them. Empty: none. An unknown value is kept as typed.', 0, 0, 0, 'filter', '3', 'none', '', 'Original language'],
    ['YearMin', 'Minimum release year', 'int', 'Only titles released that year or later. 0 or empty = none.', 1, 0, 2200, 'filter', '2', '0'],
    ['YearMax', 'Maximum release year', 'int', 'Only titles released that year or earlier. 0 or empty = none.', 1, 0, 2200, 'filter', '2', '0'],
    ['MinRating', 'Minimum audience rating (out of 10)', 'num', 'Metadata rating (TMDb or IMDb). A title without a rating does not pass. 0 or empty = none.', 0.1, 0, 10, 'filter', '2', '0'],
    ['Content', 'Content', 'enum:Local=library only,Mix=mix,Seerr=outside the library', 'Outside the library: titles from extended mode (or from the current list) that pass the same filters. Web interface only: TV apps keep the library.', 0, 0, 0, 'ext', '1', 'mix'],
    ['MixMode', 'Mixing mode', 'enum:Interleave=fixed interval,Score=free (engine ranking)', 'At a fixed interval: one title outside the library every N cards. Free: library and outside titles scored together by the engine; each takes the place its score gives.', 0, 0, 0, 'ext', '2', 'fixed interval'],
    ['MixEvery', '1 title outside the library every … cards', 'int', '3 = two library titles then one to discover. 2 = one in two.', 1, 2, 20, 'ext', '2', '3'],
    ['MinFree', 'Minimum titles outside the library', 'int', 'If the ranking places fewer, the best ranked are added anyway, spread across the row. 0 = the ranking alone.', 1, 0, 20, 'ext', '3', '0'],
    ['MaxFree', 'Maximum titles outside the library', 'int', 'At most this number take a place by themselves (discovery slots aside). 0 = no limit.', 1, 0, 60, 'ext', '3', '0'],
    ['DiscoverySlots', 'Discovery slots', 'int', 'Slots given to the best-rated titles outside the library (reliable TMDb rating, at least as many votes as for hidden gems) that found no place by themselves.', 1, 0, 10, 'ext', '3', '0'],
    ['MinVotesMovies', 'Minimum TMDb votes: movies', 'int', 'A movie with fewer votes is not suggested. For a movie less than a month old, proportionally fewer (votes build up over time). 0 = no minimum.', 10, 0, 1000000, 'ext', '3', '0'],
    ['MinVotesSeries', 'Minimum TMDb votes: series', 'int', 'Same rule for a series. TMDb counts about four times fewer votes for series than for movies. 0 = no minimum.', 5, 0, 1000000, 'ext', '3', '0'],
    ['MinTmdbRating', 'Minimum TMDb rating', 'num', 'A title rated lower is not offered. Reliable rating: with few votes, it is pulled towards 6.8 (the usual rating of a recent release) rather than trusted, so a brand-new title passes a threshold of 6 and a title rated poorly by many people does not. 0 = no minimum.', 0.1, 0, 10, 'ext', '3', '0'],
    ['MinPopularity', 'Minimum TMDb popularity', 'num', 'TMDb popularity index (recent activity: page views, votes, watchlists). 0 = no minimum.', 1, 0, 100000, 'ext', '3', '0 (Trending: 25; Upcoming: 5)', 'List'],
    ['TasteFloor', 'Minimum taste', 'share', 'A title outside the library must rank, for this account, at least as well as this share of its library: 0 = no minimum, 0.5 = better than half its titles. Less is asked of an account that has watched little.', 0.05, 0, 1, 'ext', '3', '0']
];
// subsets of a group, each in its frame under the group's settings
var SEC_SUB = { ProposeMarked: 'seen', OtherVersionPercent: 'seen', OtherVersionUnlessBetter: 'seen', Saga: 'seen', LongAgoWatched: 'seen', LongAgoYears: 'seen', TopRandomPercent: 'top', TopMinMovies: 'top', TopMinSeries: 'top', TopWindow: 'top', Anchored: 'anchor', SimilarityShare: 'anchor', AnchorRows: 'anchor',
    YearMin: 'years', YearMax: 'years', MinRating: 'years', MinVotesMovies: 'tmdb', MinVotesSeries: 'tmdb', MinTmdbRating: 'tmdb', MinPopularity: 'tmdb', TasteFloor: 'tmdb' };
var SEC_SUB_NAMES = { top: 'Top of the list', anchor: 'Anchoring', seen: 'Already seen and sagas', years: 'Years and audience rating', tmdb: 'Thresholds for titles outside the library' };
var SEC_GROUPS = [['src', 'Source'], ['kind', 'Shape'], ['show', 'Display'], ['order', 'Order and anchoring'], ['filter', 'Filters (empty: none)'], ['ext', 'Titles outside the library']];
function enumName(v, names) { return typeof v === 'number' ? (names[v] || names[0]) : (names.indexOf(v) >= 0 ? v : names[0]); }
function secNormalize(c) {
    Object.keys(SEC_ENUMS).forEach(function (k) { c[k] = enumName(c[k], SEC_ENUMS[k]); });
    SEC_LISTS.forEach(function (k) { c[k] = Array.isArray(c[k]) ? c[k] : []; });
    if (c.Enabled === undefined || c.Enabled === null) { c.Enabled = true; }
    if (c.Saga === undefined || c.Saga === null) { c.Saga = true; }   // the server's default (HomeSection.Saga)
    return c;
}
// default title (same rule as the server, HomeScreenSectionsIntegration.DefaultTitle)
function secDefaultTitle(c) {
    if (c.Id === 'PourToi' || c.Id === 'Suite') { return t(TITLES[c.Id]); }
    if (c.Anchored) { return t(TITLES.Because); }
    if (c.Source === 'List') { return t(LIST_NAMES[c.List] || LIST_NAMES.AVenir); }   // an unknown list: Upcoming, as the server
    return t(c.Source === 'New' ? TITLES.New : TITLES.Custom);
}
function secTitle(c) { return String((c.Title || '').trim() || secDefaultTitle(c)).replace(/\s*\{(titre|title)\}/i, '…'); }
function sfOption(key, v) {
    var f = SF.filter(function (x) { return x[0] === key; })[0];
    var o = f && f[2].substring(5).split(',').map(function (x) { return x.split('='); }).filter(function (kv) { return kv[0] === v; })[0];
    return o ? t(o[1]) : String(v);
}
function anchorRows(c) { return Math.min(5, Math.max(1, Math.round(+c.AnchorRows || 1))); }
function secChips(c) {
    var src = c.Source === 'List' ? tf('list: {0}', t(LIST_NAMES[c.List] || LIST_NAMES.AVenir)) : c.Source === 'New' ? t('new arrivals') : t('ranking');
    if (c.Pins && c.Source === 'Ranking' && !c.Anchored) { src += ' · ' + t('pinned on top'); }
    var out = [src, sfOption('Kind', c.Kind), sfOption('Content', c.Content)];
    // anchored section: which liked titles it takes (the active anchored ones take them in card order, one per row)
    if (c.Anchored) {
        var before = SECS.filter(function (x) { return x.Anchored && x.Enabled !== false; }), at = before.indexOf(c), rows = anchorRows(c);
        var first = before.slice(0, at).reduce(function (n, x) { return n + anchorRows(x); }, 1);
        out.push(at < 0 ? t('anchored') : rows > 1 ? tf('anchored: liked titles #{0} to #{1}', first, first + rows - 1) : tf('anchored: liked title #{0}', first));
    }
    return out;
}
// cards collapsed by default; unfolded: remembered by this browser (never saved in the configuration)
var OPEN = storedIds('recoplus.sections.open');
function secIsOpen(id) { return OPEN.has(id); }
function secSetOpen(id, on) { OPEN.set(id, on); }
// boxes: collapsible by their title (button in the h3, keyboard included), unfolded by default; those collapsed are
// remembered by this browser (never in the configuration). The box keeps its structure: only its content is hidden.
var FOLDED = storedIds('recoplus.boxes.folded');
function foldBoxes() {
    page.querySelectorAll('.rp-pane').forEach(function (pane) {
        pane.querySelectorAll('.rp-box').forEach(function (box, i) {
            var h3 = box.querySelector(':scope > h3');
            if (!h3 || h3.querySelector('.rp-boxtoggle')) { return; }
            var key = box.id || (pane.getAttribute('data-pane') + ':' + i);
            var btn = el('button', { type: 'button', 'class': 'rp-boxtoggle' });
            while (h3.firstChild) { btn.appendChild(h3.firstChild); }
            h3.appendChild(btn);
            var set = function (folded) {
                box.classList.toggle('rp-folded', folded);
                btn.setAttribute('aria-expanded', folded ? 'false' : 'true');
            };
            set(FOLDED.has(key));
            btn.addEventListener('click', function () {
                var folded = !box.classList.contains('rp-folded');
                set(folded);
                FOLDED.set(key, folded);
            });
        });
    });
}
// main section (the first active ranking section carrying the pinned titles, otherwise the first ranking one)
function mainSection() {
    var on = secsRead().filter(function (c) { return c.Enabled !== false && c.Source === 'Ranking' && !c.Anchored; });
    return on.filter(function (c) { return c.Pins; })[0] || on[0] || null;
}
// top of the list a section composes (Configuration: ComposesTop, Top): as text, to compare; '' when it composes none
function topOf(c) {
    if (c.Source !== 'Ranking' || c.Anchored || c.OrderBy !== 'Taste') { return ''; }
    return [c.TopWindow > 0 ? c.TopWindow : c.Size || num('RowSize'), c.TopRandomPercent || 0, c.TopMinMovies || 0, c.TopMinSeries || 0].join('|');
}
// the one the account's list follows: the first active section that composes one, otherwise the first
function mainTop() {
    var all = secsRead().filter(topOf);
    return topOf(all.filter(function (c) { return c.Enabled !== false; })[0] || all[0] || {});
}
function sfShows(c, f) {
    var cond = f[10];
    if (!cond) { return true; }
    if (cond === 'Split') { return c.Kind === 'Split'; }
    var p = cond.split(':');
    return c.Source === p[0] && (!p[1] || p[1].split('|').indexOf(c.List) >= 0);   // "List:A|B": one of these lists
}
// setting without effect in this section: greyed, with the reason (value kept and saved)
// setting specific to movies or to series in a section of a single kind
function kindOff(c, k) {
    if (/Series$/.test(k) && c.Kind === 'Movies') { return t('movies only'); }
    if (/Movies$/.test(k) && c.Kind === 'Series') { return t('series only'); }
    return '';
}
function sfWhy(c, k) {
    var ext = !G.seerr ? t('Seerr not used (Seerr tab): library only') : !G.ext ? t('extended mode off (Extended mode tab): library only') : '';
    var list = c.Source === 'List';
    switch (k) {
        case 'Pins': return c.Anchored ? t('anchored section: around a liked title') : '';
        case 'SeriesSeasonDays': return c.Kind === 'Movies' ? t('movies only') : c.List === 'AVenir' ? t('upcoming: not released yet') : '';
        case 'Ranking': return c.List === 'AVenir' ? t('upcoming: no rating nor votes, ranked by anticipation (popularity)') : '';
        case 'QualityShare': case 'KeepShare': return c.List === 'AVenir' ? t('upcoming: no rating nor votes, ranked by anticipation (popularity)') : c.Ranking !== 'Blend' ? t('ranking: TMDb order') : '';
        case 'TasteShare': case 'Rotation': return c.Anchored ? t('anchored section: share of similarity') : c.OrderBy !== 'Taste' ? t('another order chosen') : '';
        case 'OrderBy': return c.Anchored ? t('anchored section: similarity and taste make the order') : '';
        case 'TopRandomPercent': case 'TopMinMovies': case 'TopMinSeries': case 'TopWindow':
            return c.Anchored ? t('anchored section: similarity and taste make the order') : c.OrderBy !== 'Taste' ? t('another order chosen') : kindOff(c, k);
        case 'OtherVersionUnlessBetter': return c.OtherVersionPercent > 0 ? '' : t('no other version pushed back (0 %)');
        case 'LongAgoYears': return c.LongAgoWatched ? '' : t('only if a watched title can come back');
        case 'SimilarityShare':
        case 'AnchorRows': return c.Anchored ? '' : t('section not anchored');
        case 'DiversityPercent':
            return !sw('SectionDiversity') ? t('diversity applied to the account\'s list (common settings)') : !(val('Diversity') === 'Calibrated' ? num('CalibrationStrength') > 0 : sw('Mmr')) ? t('diversity off (common settings)')
                : c.Anchored ? t('anchored section: similarity and taste make the order') : list ? t('current list: trend and taste order')
                : c.Pins ? t('section with pinned titles: the account\'s list as is') : c.OrderBy !== 'Taste' ? t('another order chosen')
                    : topOf(c) && topOf(c) !== mainTop() ? t('top of the list composed otherwise than the main section\'s: kept as is') : '';
        case 'Title': return c.Kind === 'Split' && (c.TitleMovies || '').trim() && (c.TitleSeries || '').trim() ? t('both rows have their own title') : '';
        case 'RepeatPercent': return num('RowRepeatMax') <= 1 ? t('one row per title at most (shared settings)') : '';
        case 'Content': return ext;
        case 'MixMode': return ext || (c.Content !== 'Mix' ? t('content other than “mix”') : '');
        case 'MixEvery': return ext || (c.Content !== 'Mix' ? t('content other than “mix”') : c.MixMode === 'Score' ? t('free mixing chosen') : '');
        case 'MinFree': case 'MaxFree': case 'DiscoverySlots':
            return ext || (c.Content !== 'Mix' ? t('content other than “mix”') : c.MixMode !== 'Score' ? t('fixed-interval mixing chosen') : '');
        case 'MinVotesMovies': case 'MinVotesSeries': case 'MinTmdbRating': case 'MinPopularity':
            if (list && c.List === 'AVenir' && k !== 'MinPopularity') { return t('upcoming: no votes or rating yet'); }
            if (kindOff(c, k)) { return kindOff(c, k); }
            if (list && c.LibraryThresholds) { return ''; }
            return ext || (c.Content === 'Local' ? t('library only') : '');
        case 'TasteFloor': case 'NewReleasedDays': return ext || (c.Content === 'Local' ? t('library only') : '');
        case 'LibraryThresholds': return !ext && c.Content === 'Seerr' ? t('outside the library only') : '';
        default: return '';
    }
}

// templates: one per kind of default section, by the preset's identifier (object keys, like LIST_NAMES: identifiers,
// not texts); each must be one of the server's presets (tested)
var TEMPLATE_NAMES = { PourToi: 'account ranking, pinned on top (like “For you”)', Suite: 'rest of the ranking', Tendances: 'Trending',
    Populaires: 'Most popular of all time', Meilleurs: 'Best rated of all time', Sorties: 'New releases', AVenir: 'Upcoming', Nouveautes: 'library\'s new arrivals',
    ParceQue1: '“Because you liked …” (anchored on a liked title)' };
var TEMPLATES = [['', 'blank template (the account\'s ranking, nothing special)']].concat(Object.keys(TEMPLATE_NAMES).map(function (id) { return [id, TEMPLATE_NAMES[id]]; }));
function preset(id) {
    var p = id === '' ? BLANK : PRESETS.filter(function (x) { return x.Id === id; })[0];
    return p ? secNormalize(copy(p)) : null;
}

function sectionsFill(cfg) {
    setSecs((cfg.HomeSections || []).filter(function (c) { return c && typeof c.Id === 'string'; }).map(function (c) { return secNormalize(copy(c)); }));
    SAVED_KIND = {};
    SECS.forEach(function (c) { SAVED_KIND[c.Id] = c.Kind; });
    var max = SECS.reduce(function (m, c) { return /^Perso\d+$/.test(c.Id) ? Math.max(m, parseInt(c.Id.slice(5), 10) || 0) : m; }, 0);
    NEXT = Math.max(parseInt(cfg.NextCustomId, 10) || 1, max + 1);
    // the saved value of a use may be a section: kept before creating its option
    ['SuggestionsSection', 'MovieRecsSection'].forEach(function (u) { var sel = $('#' + idOf(u)); if (sel) { sel.__want = cfg[u] || (u === 'SuggestionsSection' ? 'PourToi' : 'ParceQue'); } });
    renderSections();
    usageOptions();
}
function sectionsRead(cfg) {
    cfg.HomeSections = SECS.map(copy);
    cfg.NextCustomId = NEXT;
}

export { PRESETS, SAVED_KIND, SECS, TITLES, SEC_GROUPS, SEC_SUB, SEC_SUB_NAMES, SF, TEMPLATES, facets, foldBoxes, loadBlank, loadFacets, loadPresets, mainSection, mainTop, newSectionId, preset, secChips, secDefaultTitle, secIsOpen, secNormalize, secSetOpen, secTitle, sectionsFill, sectionsRead, setSecs, sfShows, sfWhy };
