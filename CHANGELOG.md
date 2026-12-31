# Changelog

Notable changes to Reco+, newest first, in the [Keep a Changelog](https://keepachangelog.com/en/1.1.0/) format.
Versions are numbered `1.MINOR.PATCH` (the plugin catalogue adds a fourth number, always 0): a minor version brings
features or visible changes, a patch version fixes; every update keeps your settings. Each version states the Jellyfin
versions it supports. 1.0.1 to 1.0.55 were the development phase (alpha), one build per change; grouped releases
started with 1.1.0. Jellyfin's plugin catalogue lists the grouped releases; the 1.0.x builds remain on GitHub as
pre-releases.

## [Unreleased]

## [1.9.3] - 2026-12-31

Jellyfin 12.2 to 12.4. Fixes for what follows an update: no false alarm about Seerr, English names at once.

### Fixed
- After a restart, the Status tab no longer says that Seerr is not responding before it was read; 1.9.1 only fixed it in
  part. (#364)
- Titles without a translation get their English name at the first computation after the update, instead of within 14
  days. (#364)
- The Status tab no longer fails, nor shows half of the checks, when it is opened while the compatibility checks run,
  about 20 seconds after a start. (#364)

## [1.9.2] - 2026-12-31

Jellyfin 12.2 to 12.4. Display fixes: titles without a translation, Jellyfin Enhanced's Request button, long names in
the settings page, French quotation marks.

### Fixed
- A title outside the library that has no translation is named in English instead of its original script (Japanese,
  Korean, Russian…), also on Jellyfin Enhanced's cards; titles already known change within 14 days. (#354, #360, #362)
- In Reco+'s rows, the Request button on Jellyfin Enhanced's cards no longer sticks out of the card when some seasons
  of the series are already requested. (#362)
- Settings page: a long genre, keyword or studio name no longer sticks out of its field; it is shortened, with its full
  name on hover. (#359)
- In French, quotation marks no longer end up alone at the end of a line in the Status tab, the reasons and the
  notifications. (#351)

## [1.9.1] - 2026-12-30

Jellyfin 12.2 to 12.4. Fixes for the settings page: it says when it is older than the server, and the Status tab is
right after a restart.

### Fixed
- A settings page left open during an update now says so and asks to be reloaded before saving; until now it kept
  showing the settings of the previous version. (#346)
- After a restart, the Status tab no longer says that Seerr is disabled or not responding: it says that Seerr will be
  read at the next computation. (#344)
- The Status tab no longer lists deleted sections without figures. (#346)
- Home tab: the reason why a section has no effect (Seerr not used, plugin off) is no longer written over the section's
  labels. (#347)
- "Stop" is greyed when no calibration runs, and the log filter follows the Jellyfin theme. (#344)

## [1.9.0] - 2026-12-30

Jellyfin 12.2 to 12.4. A complete review of the plugin: an account no longer sees titles of a library it cannot open,
sagas and new seasons come in the right order, settings and data are better protected, and an experimental settings test
helps choose a section's settings.

### Added
- Experimental: a « Settings test » box in the Status tab gives each account one value of a section setting and says,
  from the home activity, which value works best; the value can then be kept or undone. (#304)
- The Status tab warns when a browser gets the web client of an older Jellyfin than the server, which leaves the Home
  Screen Sections rows empty, and says what to update. (#301)

### Changed
- An account without history no longer receives almost only titles of its own country: the country is now one hint among
  others. (#312)
- « Upcoming » is no longer almost empty for an account that has watched little: the minimum taste of titles outside the
  library grows with its history. (#313)
- « Because you liked … » no longer brings in titles that only share an actor or a director with the liked title: a genre
  in common is required; in « More like this », they now come last. (#323)
- Sagas: a part waits for the earlier one still to watch (pinned, stopped halfway, on the watchlist or requested), and the
  copies of a film (HD, 4K) count as one. (#338)

### Fixed
- The new season of a series watched to the end now goes in front of « For you »; it never did, while a series dropped
  halfway came back instead. (#316)
- A series you follow that gets new episodes is no longer presented as a request that just arrived. (#310)
- The second and third « Because you liked … » rows of a new installation, computed but left empty since 1.8.0, now show on
  the home screen. (#321)
- Titles outside the library: one already requested is no longer offered again. (#338)
- Home screen: a row whose titles were all requested is no longer rebuilt continuously, a refused request says why on its
  card, and the keyboard focus is kept when a card is replaced. (#337)
- A settings file that cannot be read (for example a forbidden character pasted into a row's title) no longer silently
  resets every setting: it is repaired, or kept aside with an alert, and the home rows stay until settings are saved
  again. (#325, #341)
- An unexpected answer from Seerr no longer makes the computation fail, nor Jellyfin stop. (#328)
- An unexpected fault while Reco+ writes its files, schedules a computation or declares its page to Plugin Pages is logged
  instead of stopping Jellyfin. (#329)
- « Effect of the recommendations » no longer counts recent successes without the recent failures. (#341)
- The settings page no longer lets you save before it has loaded your settings, warns before an action that would drop
  unsaved changes, and keeps a secret when you save twice in a row. (#331)
- Settings page: messages no longer vanish at the next refresh, settings are greyed only when they really have no effect,
  a failed preview says so, and a button that cannot be used looks disabled. (#314, #336)
- Updating from 1.4.0 or before gives « Most popular » its current default length, and an impossible number in the settings
  file no longer blocks the settings page. (#334)

### Security
- « More like this » and the other lists no longer show an account the titles of libraries it cannot open; a script calling
  the suggestions with an API key and no account no longer turns them off for everyone. (#319)
- The parental control also applies when titles outside the library are shown and requested, not only when they are looked
  for; the image addresses given by Seerr are checked. (#338)
- When two people use Jellyfin one after the other in the same browser tab, the home screen no longer mixes their
  suggestions or what they saw. (#330)
- The data of an account deleted from Jellyfin is erased right away, copies of unreadable files included, and a file
  Reco+ cannot read is set aside instead of being replaced. (#324)
- The home activity measured « in totals only » no longer holds any title or account mark in its file, and data kept per
  account is erased from the disk once too old. (#333)
- Exports no longer carry the titles typed in the sections, and an account that refuses the measure is no longer counted at
  all. (#341)

### Upgrading
- Settings are kept. The home screen may change a little: titles of closed libraries leave it, new seasons come in front,
  and a saga shows the part to watch first.

## [1.8.1] - 2026-12-20

Jellyfin 12.2 to 12.4. A fix for the settings page after the update to 1.8.0. Sorry for the trouble: on some servers,
the page showed its texts without a single setting.

### Fixed
- After the update to 1.8.0, the settings page could show its texts without any setting (no box, list, slider or
  button) when the browser or a proxy in front of Jellyfin still kept a file of the previous version. The page now
  always loads the components of its own version, and says so if another version is still given to it. (#288)

### Upgrading
- If the settings page still shows no setting after this update, reload it (Ctrl+F5). If its message says the
  components are from another version, restart Jellyfin, or empty the cache of the proxy in front of it (one set to
  keep every .js file, for example).

## [1.8.0] - 2026-12-15

Jellyfin 12.2 to 12.4. What to do with titles already seen is set per section, settings not measured yet are kept for
an experimental mode, editing several sections is reworked, and the data folder is better protected.

### Added
- What to do with titles already seen is set in each section (Order and anchoring, « Already seen and sagas »): the
  saga rule (« New releases » can show a new instalment while « For you » keeps the first part not yet watched), « Also
  offer a title watched a very long time ago » and its years (in the cards of a list of the moment), and « Also suggest
  what the account has already marked ». (#261, #265, #269)
- Experimental: each section can push back or set aside another version of a title the account already watched
  (remake, reboot, new adaptation), unless it is better rated or more popular. Off by default. (#280)
- Settings page: settings whose gain is not measured yet are hidden unless « Experimental mode » is ticked (Status
  tab, Diagnostics box, a setting of the browser); hidden, they keep their value. (#152)
- An anchored section (« Because you liked … ») can give several rows, each around another liked title; a new
  installation has one such section of three rows instead of three sections. (#213)

### Changed
- Editing several sections: one « Select all » box instead of shortcut links, each setting says whether it is
  unchanged or changed, only changes are applied, and a removed genre or tag alone is now applied too. (#209)
- The default section of titles recently added to the library is now called « Recently added for you » (it was « New
  for you », easily read as new releases); a section's row size shows at the basic level. (#215)
- Counts are written with the right singular or plural (« 1 account », « 2 accounts ») instead of « account(s) », in
  every language. (#277)
- On the settings page, the arrow keys move between the tabs and Escape closes a help bubble, as in Jellyfin's
  dashboard. (#278)
- Shorter explanations at the top of five boxes of the settings page. (#214)

### Fixed
- A Reco+ data file that cannot be read is now kept aside (« .unreadable ») instead of being overwritten. (#223)
- The data folder alert now covers every file of the plugin (preferences, history, Seerr caches, secrets), not only
  the lists, and names the files that cannot be written. (#244)
- After the TMDb language is changed, titles outside the library are shown in the new language at the next
  computation, no longer up to two weeks later. (#232)
- The preview of the Status tab shows each row at its section's own size. (#225)
- In the Status tab, a deleted default section is named by its current default title. (#251)
- On the users page, country names are in the page's language (English when the browser's language is not
  translated). (#231)
- Settings page: on a phone, the Status tab's checklist keeps each icon beside its text. (#164)
- A button of the settings page no longer stays highlighted after a mouse click (keyboard focus is still shown). (#203)

### Security
- A secret whose save fails (data folder not writable) is no longer shown as set; the previous one stays in use. (#227)
- When the data folder cannot be written, erasing personal data no longer reports success; it says the erasure is not
  on disk yet. (#235)
- The first plays Reco+ records are now forgotten with a deleted account and can be erased from the Home activity box;
  ignored accounts are no longer recorded. (#221)
- An account requesting a title no longer receives Seerr's configuration details (address, paths) when Seerr fails;
  the administrator finds them in the server log. (#233)
- Old Playback Reporting entries with a malformed episode name can no longer slow down a computation. (#220)

### Upgrading
- Settings are kept. The saga rule, « Also offer a title watched a very long time ago » (with its years) and « Also
  suggest what the account has already marked », shared before, now sit in each section with the value they had: the
  home screen does not change. Another version of a watched title is off (0 %) in every section; the three-row anchored
  section is for new installations only.

## [1.7.1] - 2026-12-08

Jellyfin 12.2 to 12.4. Fixes for the home screen after an update and for the settings page.

### Fixed
- After an update or a restart, accounts that opened their home screen early no longer miss the Reco+ rows until
  Jellyfin restarts again. (#150)
- Home screen: rows made only of titles outside the library (Upcoming, often New releases) no longer disappear after
  leaving the home screen and coming back. (#151)
- Settings page: an open page no longer keeps a processor core busy; it no longer rebuilds every filter's suggestions
  every five seconds, and pauses while its browser tab is hidden. (#149)
- Settings page: readable on a phone; section card headers wrap and fields stay inside their frames. (#158)
- Settings page: on a phone, the warnings about a missing plugin no longer make the page wider than the screen. (#162)
- Settings page: a help bubble closes as soon as the mouse leaves its "?", instead of staying open after a click. (#147)

## [1.7.0] - 2026-12-07

Jellyfin 12.2 to 12.4. Home activity measurement, a "Best rated of all time" section, fairer current lists, and a
home screen that works without Home Screen Sections.

### Added
- Home activity measurement, off by default: what each section shows, what is opened and requested, by position and
  by section settings, in a table on the Status tab, with a pseudonymised export. Erase the data of chosen accounts or
  of all of them at once; each user may refuse to be measured on their Reco+ page.
- "Best rated of all time" default section: the best rated titles among those with many votes. On for a new
  installation; added switched off by an update, so the home screen does not change.
- Era correction for the all-time lists: a classic is compared with the titles of its own era rather than with recent
  ones, which have far more TMDb votes (strength 50 % for "Most popular" and "Best rated", adjustable per section).
- Current lists can rank their titles by audience and rating blended, in relative ranks (experimental; TMDb's own
  order stays the default).
- Diversity within each section: titles too close to each other move down inside a section, after its filters, at a
  strength set per section (experimental, off by default).
- The settings page warns at the top of every tab when Home Screen Sections, File Transformation (which Home Screen
  Sections and Plugin Pages need) or Plugin Pages (while the user page is on) is missing, with where to get it.

### Changed
- Trending: a series whose current season started more than 60 days ago moves down, without leaving the list.
- Most popular of all time reads 80 titles per kind and adds an animation and family read.
- New releases add a read in the languages of the accounts' countries.
- A title less than 30 days old may pass the minimum rating with up to 0.5 less, as its votes are still coming in.
- Titles outside the library show on the home screen at once, as Reco+ cards, each replaced in place by Jellyfin
  Enhanced's card as soon as its record arrives (before, the row waited for every record).
- Without Home Screen Sections, the single row of titles outside the library is a setting ("Standalone row without
  Home Screen Sections"), off on a new installation. It holds the titles found from the account's tastes at the main
  section's size, scrolls like Jellyfin's rows, and its posters open the title on Seerr, or on TMDb without a public
  Seerr address.
- Settings page: settings that depend on movies or series are greyed with the reason in a section of one kind; "Edit
  several sections" shows each section as a single checkbox; the weights of the country detection clues can be set at
  the expert level; clearer help texts.
- Settings whose gain is not measured yet carry an "experimental" badge, with the reason in their help.

### Fixed
- Without Home Screen Sections, leaving the Home tab raised an error in the browser (reported and fixed by tekac).
- The standalone row could not be scrolled with a mouse, and held every title outside the library (98 in a test)
  instead of the main section's size.
- A request cut off by a browser tab closing while it sent the titles shown was logged as a server error; it now gets
  a plain 400 answer.
- A home screen use (suggestions, movie recommendations) aimed at a deleted section shows "(section deleted)" and keeps
  its setting; saving the page no longer changes it.
- A malformed account list in the configuration (missing or invalid entry) no longer breaks the home screen.
- Settings page: slider settings no longer overlap their neighbours ("Account country detection", "Safeguard"), a
  very long title stays inside its preview card, and a deleted section is named as such in the Status tab tables.

### Upgrading
- Settings are kept. "Best rated of all time" is added switched off; the standalone row keeps its current state;
  Trending's series rule and Most popular's 80 titles apply only where those settings were still at their defaults.

## [1.6.0] - 2026-12-04

Jellyfin 12.2 to 12.4. Clearer section cards and settings, edit several sections at once, better current lists.

### Added
- "Edit several sections": tick sections and change what they share at once. Common values are shown, different ones
  are marked, only what you touch is applied, and filters add or remove values without erasing the others.
- "Add a section" can start from a blank template.
- Ignored accounts and the accounts' country are chosen by name in a type-and-Enter field, on the settings page and on
  each user's page.

### Changed
- Each section card groups its settings in titled frames (source, movies or series, display, order, filters, titles
  outside the library), with the top-of-list composition, anchoring, years and rating, TMDb thresholds and each
  filter's include and exclude fields in their own frame. An opened card says how many more settings the advanced and
  expert levels show, with a link to show them.
- Every box folds by its title; single-country settings are dropdowns; the "essential" level is now "basic"; help
  texts say the effect first.
- Trending keeps what people actually watch (TMDb popularity 25 and rating 6, no vote minimum; measured against the
  box office: 9 of 11 hits instead of 6). Upcoming shows more of the most anticipated titles.

### Fixed
- A title not released yet only appears in Upcoming (a 2027 film could lead Trending).
- Labels on two or three lines no longer overlap.

### Security
- Every data file the plugin reads is size-bounded, including Home Screen Sections' file.

### Upgrading
- Settings are kept; Trending and Upcoming thresholds still at the old defaults move to the new ones, values you
  changed stay. Going back to 1.5.0 keeps your settings.

## [1.5.0] - 2026-12-02

Jellyfin 12.2 to 12.4. Every home row is a section; clearer settings page.

### Added
- Every home row is an ordinary section, with one card per section on the Home tab, folded on one summary line; the
  order of the cards is the priority order. The rows Reco+ creates by default can be switched off, edited,
  duplicated, deleted and added back from a template.
- Every section offers the same settings: its source (the account's ranking, the library's new arrivals, a current
  TMDb list) with that source's settings; movies, series, both or two rows; filters that include or exclude genres,
  tags, people, studios, countries, languages and libraries; years and rating; separate minimum TMDb votes for movies
  and series; order, share of taste and daily renewal; library titles, titles outside the library or both, with their
  mixing; size; and whether it may repeat titles already shown higher up.
- Any section can be anchored on a liked title ("Because you liked …" is no longer a special row).
- Each use of Jellyfin that Reco+ fills (suggestions read by banners such as Media Bar Enhanced, the movies'
  Suggestions tab, "More like this") has its own card and settings at the top of the Home tab, next to a box for what
  applies to every section, including genres and tags excluded everywhere (now also in "More like this").

### Changed
- The Lists tab is gone: everything is on the Home tab.
- Settings page: shares are set with sliders showing their value, every dropdown has a visible label, account lists
  are sorted, each engine factor has its settings right under it ("seen together" can be switched off), developer
  mode moves to a Diagnostics box on the Status tab, and the page uses the Jellyfin theme's colours.
- The dashboard menu entry uses Jellyfin's own icon.
- The catalogue lists the grouped releases from 1.1.0 on; the 1.0.x development builds remain on GitHub.

### Fixed
- Deleting a section placed second could leave Home Screen Sections showing an empty home.
- The current lists status said "Seerr unavailable" when Seerr was simply turned off.

### Upgrading
- Settings are kept and the home screen is unchanged after the update. Going back to an earlier version keeps your
  settings, except the home rows, which it shows with its own defaults.

## [1.4.0] - 2026-12-01

Jellyfin 12.2 to 12.4. Custom home sections, row switches, a section for each Jellyfin usage.

### Added
- "Add a section" (Home tab) builds a row entirely to your liking: where its titles come from (the account's ranking,
  the library's new arrivals, a current TMDb list), movies, series, both or two rows, library titles, titles outside
  the library or both, filters (genres, excluded genres, libraries, years, rating, countries, original language,
  studios, people, tags), order (taste, recently added or released, best rated, daily shuffle) and size. The existing
  rows are preset sections of the same kind; a priority order decides which section gets a title that would suit
  several.
- Every row, For you included, can be switched off: it is then neither offered to Home Screen Sections nor computed.
- Suggestions (banners such as Media Bar Enhanced) and the movies' Suggestions tab each read the section you choose,
  or Jellyfin's own answers, with library titles only.

### Changed
- Hiding or switching off For you no longer makes the account's best titles vanish from the home screen; its pinned
  titles (new episodes, next part of a saga, an arrived request) move to the following rows.
- Clearer Home tab and "What Reco+ replaces in Jellyfin" box; the dashboard menu icon matches the icons around it.

### Fixed
- The option letting titles watched long ago come back in the current lists had no effect.
- Account data files could be written over each other; a deleted account is now forgotten at once.
- With exploration settings at their maximums, a full computation's Seerr exploration stops after 8 minutes and
  carries on at the next one, instead of running for half an hour.

### Security
- The Seerr key and the webhook token are tied to the address they were entered for: an address changed later never
  receives them.
- A write failure in the plugin's data folder raises an alert; oversized requests are refused; log masking is
  hardened.

### Upgrading
- Settings are kept: the former replacement switches move to the new choices, and without custom sections the home
  screen is unchanged.

## [1.3.0] - 2026-11-27

Jellyfin 12.2 to 12.4. Selective current lists, clearer settings page.

### Changed
- The current lists (Trending, Most popular of all time, New releases) are much more selective. Their minimum votes
  and ratings come from a survey of 2,800 titles of TMDb's lists: 300 votes and 6/10 for Trending, 1,000 votes and
  6.5/10 for Most popular of all time, 100 votes and 6.5/10 for New releases (20 votes let almost any title through).
  Trending and Most popular of all time get a minimum rating. A series needs a quarter of the votes, as TMDb counts
  about four times fewer for series.
- Upcoming titles, which have neither votes nor rating yet, no longer have a minimum-votes setting that could empty
  the row.
- Settings page: each current list has its own block (what is read, order, filters), the shared filter rules are
  explained once.

### Fixed
- Long ranking factor names no longer spill out of their row.

### Upgrading
- Values still at the old defaults move to the new ones; values you changed stay.

## [1.2.0] - 2026-11-27

Jellyfin 12.2 to 12.4. New releases, country of each account, title origin, user page, daily lists.

### Added
- A New releases row shows what has just come out in each account's country (theaters, digital, TV), movies and
  series.
- Each account's country is detected (browser time zone and languages, Jellyfin language, usual subtitles) or chosen:
  one country, several, or international.
- Title origin factor: gently lifts titles in a language and from a country familiar to the account.
- With the Plugin Pages plugin, every user gets a Reco+ page to set their country and titles outside the library.

### Changed
- Popular becomes Most popular of all time (TMDb's most voted titles), and every current list renews each day
  (adjustable).
- A title you requested goes on top of For you and of banners such as Media Bar Enhanced for 3 days when it arrives,
  then takes its normal place.

### Fixed
- Popular and New releases only listed titles in the server's language (Seerr filter).
- Switching extended mode back on now recomputes at once.
- The settings page uses Jellyfin's own look, the full width and no folded sections.

### Security
- Seerr and the webhook never follow redirects; Seerr answers are size-limited; the secrets file is private.

## [1.1.3] - 2026-11-26

Jellyfin 12.2 to 12.4. Fixes.

### Fixed
- An account that had saved its own Home Screen Sections choice never saw the Reco+ rows added to the Home Screen
  Sections table afterwards (Trending, Popular…): they are now ticked for it once, and stay unticked if it unticks
  them. The Preview tab says which rows Home Screen Sections does not show to an account.
- A row with no title from the library (Upcoming, or a current list whose library titles the account has already
  watched) stayed empty: its titles outside the library are now shown.

## [1.1.2] - 2026-11-26

Jellyfin 12.2 to 12.4. Fixes.

### Fixed
- Calibration no longer runs out of memory on larger servers: each case keeps only what that account's ranking reads,
  and the calibration caches have a size limit (measured on a MovieLens server: peak memory 4.3 GB to 1.2 GB, 54 to 13
  minutes, same result).
- The options of the settings level selector are readable again when the list is open.

### Security
- The Seerr API key and the Gotify token are no longer sent along when Seerr or the webhook answer with a redirect
  (the error now names the address to save instead); Seerr answers are size-limited.

## [1.1.1] - 2026-11-24

Jellyfin 12.2 to 12.4. Fix.

### Fixed
- "Recompute now" clicked while a full computation was running was silently ignored, so new settings (or a Seerr
  connection just saved) only applied at the next computation. The request now waits and runs right after the
  current computation.

## [1.1.0] - 2026-11-24

Jellyfin 12.2 to 12.4. Start of the 1.1 series.

### Changed
- A version now groups a coherent set of changes (1.minor.patch: features in a minor version, fixes in a patch)
  instead of one version per change, so updates are fewer and each says more.
- Same features as 1.0.55: German and Spanish interface, visual preview, discovery boldness slider, reasons on title
  pages, three settings levels, honest calibration gains.
- The catalogue no longer lists 1.0.36, which was never released.

## Development builds (1.0.1 to 1.0.55)

Pre-releases of the alpha phase, one build per change, kept for history.

### 1.0.43 – 1.0.55 (development phase) — Settings levels, reasons, discovery boldness, German and Spanish, visual preview

Jellyfin 12.2 and later 12.x.

- **1.0.55** (2026-11-23) — internal cleanup — TMDb identifiers are read in one place, strictly (a malformed one is now ignored instead of failing that part of the computation), the calibration's two bootstrap computations share one implementation, and duplicated settings reads are gone. Recommendations are unchanged.
- **1.0.54** (2026-11-23) — the interface is now also in German and Spanish (settings page, home rows, cards, reasons and notifications), chosen automatically from each person's Jellyfin language or set in the plugin; a text missing in either falls back to English. The settings page also drops the remaining technical terms from its essential and advanced levels.
- **1.0.53** (2026-11-23) — the Preview tab now shows what an account actually sees — its home rows in order, as posters, with titles outside the library in their place and, under each title, why it is proposed — instead of plain lists of names.
- **1.0.52** (2026-11-23) — extended mode no longer proposes re-edits of existing films (The Godfather Trilogy: 1901-1980 came out as a "hidden gem"), and TMDb keywords that describe how a title was made rather than what it is about (based on a novel, after-credits scene, sequel, remake…) no longer count as themes to explore.
- **1.0.51** (2026-11-23) — calibration is more honest about its gains — the step along each method's path and the method itself were chosen on the same cross-validation measurements that then reported the gain, which flatters the winner (the best of several noisy draws). The announced gain and the recommendation now come from the whole choice made again without each group of accounts and judged on it (no extra training).
- **1.0.50** (2026-11-23) — new "Discovery boldness" slider in the Extended mode tab, from cautious to bold: it sets in one move the minimum TMDb votes and rating of the exploration, the genres explored for hidden gems and the daily randomness (the middle keeps today's values). Measured with a real Seerr, bold divides the median votes of the proposed titles by 2 to 7 while their average rating and the fit with each account's tastes stay the same.
- **1.0.49** (2026-11-23) — in extended mode, outside-library titles on the home screen use Jellyfin Enhanced's own cards and Request button again — JE 12.17 only loads its Seerr module on its own pages, so Reco+ now asks JE's loader for it (Reco+'s cards remain the fallback without JE or without Seerr). The web page Reco+ adds its script to is now revalidated on every load, so a browser no longer keeps an old script after an update.
- **1.0.48** (2026-11-23) — discovery from authors (extended mode) is more to the point — two parts of the same saga no longer count as two reasons to like its director, studio or themes (Harry Potter 1 and 2 no longer bring Chris Columbus's whole filmography), and an author's works must share two genres with the liked titles that led to them (Andrew Stanton, found through Toy Story and Finding Nemo, leads to A Bug's Life, no longer to John Carter or Obi-Wan Kenobi).
- **1.0.47** (2026-11-23) — new setting Home › Rows › "Repeat across rows" (off by default): a title already shown in one row may come back in another when it is among that row's best titles for what the row is about, never in the row right above, never as its first card, in a limited number of rows; the rest of the ranking never repeats "For you". Measured on a realistic bench of 30 accounts, it barely changes relevance, so it stays a matter of taste. The integration test now also opens the home screen in a real browser, with and without extended mode.
- **1.0.46** (2026-11-23) — the page of a title opened from a Reco+ row now says, in a discreet grey line under its name, why it was proposed ("Because you liked X", "Sequel to X", "New episodes", "Trending this week", "Recently added") — only when the reason is clear, never on the home cards; outside-library cards keep their own reason.
- **1.0.45** (2026-11-23) — the settings page gets three levels — essential (default), advanced, expert — so it shows what matters first while keeping every fine setting; the State tab opens with a health summary and a start-up checklist with one-click actions (run the first computation, add the Reco+ rows to Home Screen Sections and enable it, connect Seerr); after Save, a banner offers to recompute and shows the Preview as soon as it is done.
- **1.0.44** (2026-11-23) — titles in a Seerr watchlist were proposed again as outside-library recommendations when their details were not cached yet (each account's requests and watchlist are now always excluded); a later part of a saga outside the library is only proposed once every earlier part, in the library or not, is seen (no more part 5 to someone at part 2); a suggestion found from a title the account only requested now says "Because you're waiting for X" instead of "Because you liked X"; accounts without any known taste no longer get random "little-known gems" from all of TMDb.
- **1.0.43** (2026-11-23) — settings could not be saved after enabling extended mode (issue #44) or after applying a coordinate-search calibration — a re-enabled field failed the browser's validation silently; the page no longer blocks and the server keeps every value in range; titles pinned at the top (new episodes, next part of a saga) now respect the list filters; a new episode triggers a recomputation like other additions; "More like this" puts the next part first from the same sagas as the rest of the plugin (TMDb collections, name rule); free mix no longer favours library titles for brand-new accounts; deleted Jellyfin accounts are forgotten; a failed computation and an unreadable watch history now raise an alert; the first-play register is bounded.

### 1.0.33 – 1.0.42 (development phase) — Sagas, TMDb agreement, automatic updates, current TMDb lists, split rows

Jellyfin 12.2 and later 12.x.

- **1.0.42** (2026-10-28) — mixed rows shorter than their size (Trending, Popular, a quiet month of new arrivals) are now completed with titles outside the library, which used to appear only when they outranked the few library titles; current lists get their titles outside the library even for accounts without a recent exploration; the preview shows how many list titles each account could get and how many were placed.
- **1.0.41** (2026-10-28) — splitting or merging a row now also updates the Home Screen Sections admin table (the new rows take the old one's place and settings), so accounts that follow the defaults keep the row; only accounts with their own saved choice are updated, the others are no longer frozen; the main title of a split row becomes its "base title" (unused once both halves have a title); shorter option labels and notes; extended-mode count help clarified.
- **1.0.40** (2026-10-28) — settings review — the top-of-list window used by randomness and minimums now follows the row size automatically (0 = automatic; a window equal to the row size is migrated), the short-film minimum also applies to titles outside the library in the current lists, and the help texts say exactly which minimums apply where.
- **1.0.39** (2026-10-28) — split rows get their own title for each half (empty = "…: movies" / "…: series"); "Movies for you" and "Series for you" become the two halves of a single "rest of the ranking" row that can also be merged ("More for you") or show one kind; titles outside the library in the Trending, Popular and Upcoming rows are filtered by minimum TMDb popularity, votes and taste (advanced settings), and Upcoming keeps the most anticipated titles; default title "Popular".
- **1.0.38** (2026-10-28) — Jellyfin 12.3 and 12.4 (bugfix releases, no plugin API change) are now tested versions: no more 'untested Jellyfin version' warning; CI also builds the plugin against the latest Jellyfin 12 packages.
- **1.0.37** (2026-10-28) — new home rows "Trending", "Popular right now" and "Upcoming" (TMDb lists through Seerr, sorted by each account's taste, library and/or titles outside the library); TMDb trends now also raise the popularity bonus in every row; every row can show movies, series, both, or be split into two rows, and accounts' Home Screen Sections layouts follow automatically; new "Home" settings tab gathering titles, kinds and content of every row, with Seerr-dependent settings greyed out when Seerr is not used.
- **1.0.35** (2026-10-27) — Reco+ now updates itself — the plugin is marked for automatic updates, so Jellyfin's "Update Plugins" scheduled task installs new versions from the repository (a restart applies them). Versions up to 1.0.34 were marked not to: update to 1.0.35 once by hand.
- **1.0.34** (2026-10-27) — TMDb agreement for library titles — for each account, the TMDb recommendations of its most liked titles (through Seerr, cached) give a bonus to the library titles TMDb links to them, weighted by taste and position, worldwide hits damped, still reserved to titles that already fit the account (on by default, General tab, Sources; status on the State tab); new "Effect of the recommendations" on the State tab: what accounts do with the library titles offered in their rows — started within 7 days, finished within 30, by row and by position — and the share of recently started titles that had been offered, measured from the watch history alone. A Like on a watchlisted title counts as a review again once the title is watched (movie seen or half watched, series half watched).
- **1.0.33** (2026-10-27) — sagas everywhere and from better clues — one volume per saga, the first one not yet seen, in every home row (not only "For you"); sagas are recognised from the movie's TMDb collection (a new part counts even before Jellyfin files it), from Jellyfin collections and from the name (a movie continuing a series comes after the series); collections that mix several TMDb collections (a director, "Marvel") are thematic groups, never a saga; a sequel whose start is missing from the library comes last; "Because you liked X" only starts from titles actually watched; a Jellyfin Like on a watchlisted title (Seerr / Jellyfin Enhanced watchlist) counts as an intent, not a review; the preview shows the real "For you" row and hides empty rows.

### 1.0.25 – 1.0.32 (development phase) — English interface, learned choice model, requests and watchlists

Jellyfin 12.2 and later 12.x.

- **1.0.32** (2026-10-21) — a full recomputation (scheduled or manual) now picks up metadata changes right away instead of within 6 hours, so cleaned-up tags take effect without restarting Jellyfin.
- **1.0.31** (2026-10-21) — new accounts with no history get what the household watches and the best-rated titles instead of an arbitrary order (a prior that fades continuously as the account's taste grows); a title present twice in the library is proposed once, and not at all if either copy was watched.
- **1.0.30** (2026-10-21) — a requested title is shown in no row (not even New or Because you liked) for one half-life after its request or arrival; a replaced file of an already watched episode no longer pins its series at the top; the New row only keeps recent arrivals in the top quarter by taste; cached movie details are re-read once to get their length, so short films are really left out.
- **1.0.29** (2026-10-21) — requests and watchlist still shape taste but never push their own title: a requested title is held back on arrival and may come back if it stays unwatched; the top of the list now holds what is new in what the account follows (new episodes of a series it watched or liked, the next part of a saga), never its own requests; a thumb or favourite on a title never played here counts half; bulk "mark as watched" no longer makes old titles look recent (real last play from Playback Reporting); fuller "Because you liked" rows; short films left out of outside-the-library suggestions; faster single-account recomputes.
- **1.0.28** (2026-10-21) — Reco+ entry in the Plugins section of the dashboard menu, with the plugin's logo as its icon.
- **1.0.27** (2026-10-21) — everything defaults to English — server logs, plugin image, catalogue text, home page fallback texts, calibration export file name (reco-calibration-…). The interface language still follows Jellyfin by default.
- **1.0.26** (2026-10-21) — calibration — default method is now the learned choice model (about a minute) instead of automatic, which also runs the coordinate search and the neural network (up to an hour of CPU); automatic is still available.
- **1.0.25** (2026-10-21) — interface en français et en anglais — page de configuration, rangées et cartes de l'accueil, notifications, tâches planifiées. Réglage « Langue de l'interface » (onglet Général) : celle de Jellyfin (par défaut : la langue de l'interface de chacun, sinon celle du serveur), français ou anglais. Titres des rangées laissés par défaut traduits pour chacun ({titre} ou {title}). Langue TMDb et pays des classifications vides par défaut = ceux des métadonnées de Jellyfin. Page réorganisée en trois niveaux : de base, avancé (onglets Moteur et Calibrage, toujours visibles) et mode développeur (journal, export et réglages statistiques du calibrage, détails de diagnostic). Par défaut, chaque rangée d'accueil mélange bibliothèque et Seerr (mode étendu activé), et 40 titres hors bibliothèque par compte. Correction : option « communauté » de la note utilisée qui s'affichait mal. README refait (présentation classique), détail dans docs/how-it-works.

### 1.0.13 – 1.0.24 (development phase) — Wider exploration, sturdier calibration

Jellyfin 12.2 and later 12.x.

- **1.0.24** (2026-10-21) — calibrage — nombres de groupes automatiques donnés par des fonctions continues plutôt que par paliers : validation croisée en √(nombre de comptes) groupes, arrondi, entre 2 et 10 (autant de groupes que de comptes par groupe : 4 comptes → 2, 9 → 3, 16 → 4, 25 → 5) ; méthodes longues (recherche par curseurs, réseau) en √(2 × groupes), arrondi (5 → 3, 10 → 4).
- **1.0.23** (2026-10-21) — calibrage plus solide — validation croisée à 5 groupes de comptes (au lieu de deux moitiés) pour juger chaque méthode et choisir la régularisation ; chaque méthode donne un chemin (chaque changement de la recherche par curseurs, ou un quart, la moitié et tout le chemin vers un modèle appris) et on garde l'étape la plus prudente qui fait presque aussi bien que la meilleure en validation croisée : la recherche par curseurs ne sur-apprend plus. L'onglet Calibrage montre ce chemin (sur l'historique et en validation croisée). Mémoire bornée (la recherche pouvait épuiser la mémoire du serveur) et contextes réutilisés entre essais ; avancement plus juste. Réglages du calibrage lui-même (onglet Calibrage, 0 = automatique) : groupes de la validation croisée, des méthodes longues et du choix imbriqué de la régularisation, prudence (1 ou 2 erreurs types, ou la meilleure étape), passes et affinages de la recherche par curseurs, gain minimal pour recommander.
- **1.0.22** (2026-10-20) — calibrage plus fidèle — il utilise les mêmes données que les recommandations (demandes et listes de suivi Seerr, votes TMDb, avis et titres masqués de Jellyfin Enhanced ; comptes ignorés exclus ; rien n'est demandé à Seerr pendant le calibrage) et ne voit plus rien de la suite : un titre commencé avant mais fini après est vu en cours, une demande compte dès sa date ; un titre demandé ou mis en liste de suivi avant d'être regardé n'est plus compté comme un cas de classement. Nouveau bouton « Exporter le jeu de calibrage » (pseudonymisé, onglet Calibrage). Une demande faite depuis une carte Reco+ retire le titre pour de bon (elle ne le retirait que de la tranche horaire servie).
- **1.0.21** (2026-10-20) — contenu de chaque rangée d'accueil au choix (onglet Mode étendu) — bibliothèque seule, Seerr seul ou mélange, pour « Pour toi », Nouveautés (titres sortis récemment), « Parce que tu as aimé … » (titres proches du titre aimé), Films et Séries ; le serveur compose chaque rangée : un titre hors bibliothèque ne va que dans une rangée, ceux de la bibliothèque qu'il remplace passent aux rangées suivantes, chaque rangée garde sa taille. L'interrupteur « Sur l'accueil » disparaît (repris automatiquement). Calcul des comptes en parallèle et nouveau réglage « Fils d'exécution » (calcul et calibrage ; 0 = la moitié des cœurs). Titres des rangées « Parce que … » et affichages aussi sans mode étendu. L'aperçu montre la rangée de chaque titre hors bibliothèque. Page de configuration : un réglage sans effet dans la configuration actuelle est grisé, avec la raison (au lieu d'être masqué).
- **1.0.20** (2026-10-20) — mélange libre — la rangée « Pour toi » garde sa taille : chaque titre hors bibliothèque montré prend la place du titre de la bibliothèque le moins bien classé (la rangée s'allongeait d'autant, jusqu'à 60 cartes) ; nouveau réglage « titres hors bibliothèque au maximum » (0 = aucune limite, par défaut).
- **1.0.19** (2026-10-20) — recommander, c'est faire découvrir — un titre noté (avis, pouce), en favori, en liste de suivi ou demandé n'est plus proposé (il restait en tête indéfiniment) ; il compte toujours pour les goûts (réglage « Proposer aussi ce que le compte a déjà marqué », coupé par défaut). Une rangée « Parce que tu as aimé X » ne contient plus X. Titres hors bibliothèque : au moins 50 votes TMDb toutes sources (réglable ; courts métrages, avant-premières et titres confidentiels écartés) et titres pas encore sortis écartés.
- **1.0.18** (2026-10-20) — places « découverte » : les titres sont départagés par une note TMDb fiable (moyenne bayésienne : un 8,8 sur 4 votes ne passe plus devant un 8,4 sur 20 000) et doivent avoir au moins autant de votes que les pépites (50 par défaut).
- **1.0.17** (2026-10-20) — revue complète. Plus rapide : classement ~10× plus rapide à listes identiques (produits scalaires sur entiers et mis en cache le temps du calcul) ; rangées d'accueil servies avec les seuls champs utiles aux cartes ; listes TMDb gardées sur disque (un redémarrage ne relance plus toute l'exploration). Seerr ménagé : 2 appels en cours au plus et 8 par seconde (réglable), pour que Jellyfin Enhanced reste servi pendant un calcul ; Seerr injoignable : lecture sautée au lieu d'attendre. Corrections : demandes Seerr relues pour un calcul d'un seul compte quand elles ont plus de 30 min (elles ne l'étaient plus qu'au calcul complet) ; titres hors bibliothèque gardés d'un calcul précédent filtrés (vus, masqués, demandés, arrivés, contrôle parental) ; titre ntfy avec accents ; adresse interne de Seerr plus envoyée aux utilisateurs. Nouveau : mode développeur (onglets Moteur, Calibrage et le nouveau Journal en temps réel, détail par source de l'aperçu) ; fin de calcul et exploration écrites dans le journal.
- **1.0.16** (2026-10-20) — mode étendu — deux nouvelles sources : croisements de ses goûts (genre × thème, genre × langue d'origine : « Bien noté en drame, thème « vengeance » », « Bien noté en animation, en japonais ») et pépites peu connues (très bien notées mais peu de votes TMDb, tous genres et genres préférés ; note et votes min./max. réglables) ; l'aperçu de la configuration montre l'apport de chaque source pour un compte (titres trouvés, détaillés, proposés, placés dans la rangée). Seerr qui ne répond plus ne bloque plus le calcul : après 3 échecs d'affilée (délai dépassé, connexion refusée, erreur 5xx), plus aucun appel pendant 5 min, les comptes gardent leurs titres hors bibliothèque précédents.
- **1.0.15** (2026-10-20) — exploration bien plus large du catalogue — en plus des recommandations des titres aimés : volets manquants des sagas, filmographies des réalisateurs, créateurs et scénaristes récurrents, et les mieux notés de TMDb tous genres, des genres, thèmes (mots-clés), studios et chaînes, langues d'origine préférés ; chaque source se coupe, se partage les fiches détaillées à parts équilibrées et affiche sa raison (« De … », « Dans la saga de … », « Bien noté en … ») ; pages tirées au hasard du jour et hasard du jour réglable sur le classement des titres hors bibliothèque ; places « découverte » en option ; note et votes minimaux réglables. Plus rapide : valeurs par défaut plus légères (30 titres de départ, 2 pages, 200 fiches) et exploration au recalcul complet seulement pour les comptes actifs depuis 30 jours. Contrôle parental aligné sur Jellyfin Enhanced (classification du pays seulement, titres non classés et étiquettes bloquées selon le compte) ; libellés de la page de réglages qui ne passent plus sous le « ? ».
- **1.0.14** (2026-10-20) — fiabilité et optimisations — un délai dépassé chez Seerr ne fait plus échouer le calcul ni ne coupe les recalculs automatiques ; « Plus comme ceci » fonctionne dès le démarrage (vecteurs construits à la demande) ; appels Seerr en parallèle (4 à la fois) au lieu d'un par un ; fiches introuvables mémorisées (404 : 7 jours, autre échec : 1 h) au lieu d'être redemandées à chaque calcul ; listes TMDb non mises en cache si Seerr ne répond pas ; caches écrits seulement s'ils ont changé (listes recalculées compte par compte : au plus toutes les 5 min et à l'arrêt) ; droits d'accès lus en identifiants seulement ; suggestions : seule la page demandée est relue ; fuseau horaire résolu une fois ; résumés des titres Seerr plus stockés ni envoyés. Sécurité : la clé Seerr et le jeton du webhook enregistrés ne sont envoyés qu'à l'URL enregistrée (boutons Tester).
- **1.0.13** (2026-10-20) — recalculs plus sobres — plus de recalcul nocturne par défaut (tâche « Recalcul des recommandations » sans déclencheur), ni au démarrage (seuls les comptes sans liste sont calculés, un par un ; tous d'un coup seulement s'il n'y a aucune liste), ni à l'enregistrement des réglages, ni à l'application d'un calibrage (bouton « Recalculer maintenant », sinon chaque compte à sa prochaine activité) ; un compte est recalculé une fois son activité calmée, chaque action repoussant le délai, et au plus une fois toutes les 15 minutes (nouveau réglage) ; les ajouts à la bibliothèque relancent un recalcul complet au plus une fois par heure.

### 1.0.1 – 1.0.12 (development phase) — First releases: home rows, extended mode

Jellyfin 12.2 and later 12.x.

- **1.0.12** (2026-10-20) — valeurs par défaut exhaustives pour les titres hors bibliothèque — 60 titres aimés de départ (jusqu'à 500), 3 pages de recommandations et de titres similaires TMDb par titre (jusqu'à 10), 400 fiches détaillées (jusqu'à 2000) ; premier calcul plus long, ensuite en cache (listes 3 jours, fiches 14 jours). Ces valeurs par défaut ne s'appliquent qu'aux réglages jamais enregistrés : à changer dans la page si besoin.
- **1.0.11** (2026-10-20) — plus de titres hors bibliothèque examinés — 30 titres aimés de départ au lieu de 15, 2 pages de recommandations et de titres similaires TMDb par titre (nouveau réglage), 150 fiches détaillées au lieu de 60, présélection par le goût pour les titres aimés qui les proposent ; le minimum de titres hors bibliothèque en mélange libre est désormais à 0 par défaut (le classement seul décide). Ces valeurs par défaut ne s'appliquent qu'aux réglages jamais enregistrés : à changer dans la page si besoin.
- **1.0.10** (2026-10-20) — mélange libre — un minimum de titres hors bibliothèque montrés dans « Pour toi » (réglable, 3 par défaut) : si le classement commun n'en place aucun, les mieux classés sont répartis dans la rangée ; un titre dont Jellyfin Enhanced refuse la fiche au compte (403, contrôle parental ou droits Seerr) n'est plus montré en carte Reco+ ; script de l'accueil chargé avec le numéro de version dans l'URL, pour qu'un cache (nginx, navigateur) ne garde pas l'ancien après une mise à jour.
- **1.0.9** (2026-10-20) — mélange libre équitable — titres de la bibliothèque et hors bibliothèque comparés seulement sur ce qu'ils ont en commun (goût, note, sortie récente, affichages), sans « vus ensemble », nouveauté, popularité, avis du foyer ni accord TMDb que seul un côté peut avoir (avant, ils étaient souvent tous classés derrière la rangée entière et n’apparaissaient pas) ; quand Jellyfin Enhanced ne peut pas lire la fiche Seerr d'un titre (403, délai), ce titre garde une carte Reco+ au lieu de disparaître.
- **1.0.8** (2026-10-20) — le choix des rangées d'accueil revient à Home Screen Sections — plus d'interrupteurs ni de nombre de rangées dans Reco+, qui ne règle que leurs titres ; Reco+ lit dans HSS les rangées affichées à chaque compte et ne remplit que celles-là (une rangée que le compte ne voit pas ne « réserve » plus de titres).
- **1.0.7** (2026-10-20) — toutes les rangées Reco+ sont déclarées à Home Screen Sections dès le démarrage et mises à jour à chaque enregistrement (titres et interrupteurs sans redémarrage ; une rangée coupée reste vide) ; titres hors bibliothèque au format de la rangée (paysage dans HSS, avec l'image de fond TMDb) ; cartes et bouton Demander de Jellyfin Enhanced dès qu'il est prêt (attendu quelques secondes, puis les cartes Reco+ de secours sont remplacées) ; page de configuration : un seul tableau « Rangées d'accueil » avec chaque interrupteur et son titre, réglages sans objet masqués selon le mode, textes corrigés ; calibrage : écarts en %, résultat précédent signalé pendant un calcul, méthode sans changement signalée, changements minimes écartés, un réglage n'est recommandé qu'avec au moins 1 % de gain sûr.
- **1.0.6** (2026-10-20) — une série pèse selon le temps réellement regardé (durée de chaque épisode), plus seulement le nombre d'épisodes ; un titre marqué « vu » sans date, ou marqué en masse, compte comme un goût ancien au lieu d'être ignoré ou pris pour un choix récent ; les lectures d'anciens fichiers remplacés par Radarr/Sonarr (Playback Reporting) sont rattachées au titre actuel par son nom, ce qui rend sa vraie date de premier lancement ; calibrage : titres commencés sans être adoptés comptés à demi-poids, marquages en masse écartés, nouvelle méthode réseau de neurones (expérimental) comparée aux autres en automatique ; heure de la journée en option (une liste par tranche horaire, servie selon l'heure) ; fuseau horaire réglable.
- **1.0.5** (2026-10-20) — plusieurs rangées d'accueil Home Screen Sections sans doublons entre elles (Nouveautés pour toi, jusqu'à trois « Parce que tu as aimé … » autour de titres aimés différents, Films pour toi, Séries pour toi) ; titres montrés sans être ouverts : comptés seulement quand la rangée est vraiment à l'écran du compte connecté, ils descendent puis reviennent avec le temps ; diversité au choix — personnalisée (par défaut, suit la variété de chaque compte), calibrée sur les genres de l'historique (Steck) ou fixe ; goût du moment (derniers titres aimés), en option ; calibrage au choix — modèle de choix appris (logit conditionnel régularisé, une minute), recherche par curseurs, ou automatique (garde la méthode qui se généralise le mieux), avec un avertissement quand l'historique ne suffit pas ; aperçu des rangées par compte ; réglages avancés repliés sur chaque onglet.
- **1.0.4** (2026-10-20) — favoris au bon niveau (série, saison, épisodes) ; avis Jellyfin Enhanced et note ou pouce Jellyfin pris en compte dans les deux sens ; titres masqués jamais reproposés ; liste de suivi Seerr ; un titre seulement voulu reste proposable ; nouvelle saison d'une série aimée en tête ; confiance dans les notes selon le nombre de votes (moyenne bayésienne) ; avis du foyer ; calibrage refait : mesure par rang, cas pondérés, recherche par grille et section dorée, validation croisée par comptes, évaluations deux fois plus rapides et en parallèle ; en option (coupés par défaut) : revisionnages, sortie récente, note des critiques, langue originale et pays ; un curseur ne tronque plus une valeur venue du calibrage.
- **1.0.3** (2026-10-19) — page de configuration repensée — l'essentiel visible, l'avancé replié, une aide au survol (?) pour chaque réglage avec sa valeur par défaut ; chaque facteur de classement (favoris, demandes, abandons, ressemblances, vus ensemble, nouveauté, popularité, note, accord TMDb, diversité, caractéristiques de contenu) s'active ou se coupe et se règle en force (×0,25 à ×3) ; nouvel onglet Listes : part de hasard du jour, minimums de films et de séries, genres exclus, note et année minimales ; comptes ignorés ; mode étendu : mélange libre selon le classement du moteur ; le nom de la rangée suit son titre.
- **1.0.2** (2026-10-19) — mode étendu mélangé dans la rangée « Pour toi » de Home Screen Sections (un titre hors bibliothèque toutes les N cartes, réglable), avec les cartes, la fiche et le bouton Demander de Jellyfin Enhanced et l'état Seerr du moment ; sans HSS, rangée à part sans barre de défilement ; l'option « Sur l'accueil » est enfin respectée.
- **1.0.1** (2026-10-19) — historique lu en une seule requête légère (corrige la saturation mémoire de Jellyfin causée par les requêtes favoris par compte) ; demandes = signal de court terme, en tête seulement après une arrivée récente ; calculs visibles dans Tâches planifiées ; tests Seerr/webhook avec les valeurs saisies ; un seul bouton Enregistrer ; page réorganisée en onglets ; Jellyseerr → Seerr.

[Unreleased]: https://github.com/crocodile13/jellyfin-plugin-recoplus/compare/v1.9.3.0...HEAD
[1.9.3]: https://github.com/crocodile13/jellyfin-plugin-recoplus/compare/v1.9.2.0...v1.9.3.0
[1.9.2]: https://github.com/crocodile13/jellyfin-plugin-recoplus/compare/v1.9.1.0...v1.9.2.0
[1.9.1]: https://github.com/crocodile13/jellyfin-plugin-recoplus/compare/v1.9.0.0...v1.9.1.0
[1.9.0]: https://github.com/crocodile13/jellyfin-plugin-recoplus/compare/v1.8.1.0...v1.9.0.0
[1.8.1]: https://github.com/crocodile13/jellyfin-plugin-recoplus/compare/v1.8.0.0...v1.8.1.0
[1.8.0]: https://github.com/crocodile13/jellyfin-plugin-recoplus/compare/v1.7.1.0...v1.8.0.0
[1.7.1]: https://github.com/crocodile13/jellyfin-plugin-recoplus/compare/v1.7.0.0...v1.7.1.0
[1.7.0]: https://github.com/crocodile13/jellyfin-plugin-recoplus/compare/v1.6.0.0...v1.7.0.0
[1.6.0]: https://github.com/crocodile13/jellyfin-plugin-recoplus/compare/v1.5.0.0...v1.6.0.0
[1.5.0]: https://github.com/crocodile13/jellyfin-plugin-recoplus/compare/v1.4.0.0...v1.5.0.0
[1.4.0]: https://github.com/crocodile13/jellyfin-plugin-recoplus/compare/v1.3.0.0...v1.4.0.0
[1.3.0]: https://github.com/crocodile13/jellyfin-plugin-recoplus/compare/v1.2.0.0...v1.3.0.0
[1.2.0]: https://github.com/crocodile13/jellyfin-plugin-recoplus/compare/v1.1.3.0...v1.2.0.0
[1.1.3]: https://github.com/crocodile13/jellyfin-plugin-recoplus/compare/v1.1.2.0...v1.1.3.0
[1.1.2]: https://github.com/crocodile13/jellyfin-plugin-recoplus/compare/v1.1.1.0...v1.1.2.0
[1.1.1]: https://github.com/crocodile13/jellyfin-plugin-recoplus/compare/v1.1.0.0...v1.1.1.0
[1.1.0]: https://github.com/crocodile13/jellyfin-plugin-recoplus/compare/v1.0.55.0...v1.1.0.0
