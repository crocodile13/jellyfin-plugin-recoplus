# Reco+ — development notes (detail)

The detail of the code, the settings and the neighbouring plugins, read before touching what it describes. The rules
that hold everywhere are in `CLAUDE.md`; the history of the versions in `CHANGELOG.md`; what an administrator needs to
know, in the wiki. These notes describe the state of the code: a note that no longer matches the code is fixed or
removed in the same commit as the change.

## Organization

- `src/RecoPlus.Engine/`: pure engine, without a Jellyfin dependency, testable alone.
  - `Model.cs`: `Title`, `Interaction` (what an account did with a title, with its dates), `Dataset`, `Exposure`.
  - `Core.cs`: signal of an interaction (`Signal`: watched, abandon, favorite, rewatched, rating, hidden, request),
    content vectors (TF-IDF / BM25, `SparseVector`), « watched together » (`ItemCooc`).
  - `Context.cs`: signals of every account at an instant, shared read-only by the threads.
  - `GenreAgreement.cs`: shared genres of two titles, weighed by rarity. Used wherever a title is said to be like another
    (« Because you liked », Jellyfin's categories, « More like this », reasons): no genre in common, no likeness shown.
    Never in the score of an account: no gain measured there.
  - `Recommender.cs`: `Compute` (its content terms read from the account's
    `TasteProfile`, `Recommender.TasteProfile.cs`; ingredients: overall taste, closest
    liked title, watched together, gap to abandons, current taste, time of day, novelty, popularity, rating, release,
    household reviews), `Score` (taste + bonuses reserved to the first N by taste: the safeguard), `ScoreAll` (titles
    requested or on the watchlist scored without their own signal then set aside by `IntentFactor`), `Rank` (MMR /
    personalized / calibrated diversity, saga rule).
  - `Pins.cs`: titles in front (what is new in what the account follows: new episodes of a series whose last season it
    watched, next part of a saga; never a requested title; list filters applied).
  - `Sections.cs`: home sections (`HomeSection`: every row, preset or added, has the same possible settings — source
    ranking / new titles / list of the moment and its own settings (pins, list, period, titles read, released since,
    arrived since, top of the ranking, composition of the top of the list `Top*` of a ranking section…), kinds, content
    filters (each list filter — genres, tags and keywords, people, studios, countries, languages, libraries — has
    « include (at least one) » and « exclude », `Exclude…`), TMDb thresholds of titles outside the library (film and
    series votes visible, reliable rating, popularity, minimum taste), order (taste share, renewal), anchoring on a liked
    title (likeness share), content and mix, title, size, minimum, repeats; `Sanitized`, `Accepts`, `PassesTmdb`,
    `ComposesTop` / `Top(rowSize)` / `SameTop`, `Preset` / `Presets` = the default sections, historical identifiers),
    `SectionSpec` (ready for the allocation), `SectionOrder.Effective` (priority order from before 1.5.0, read once for
    the migration).
  - `HomeRows.cs` and `HomeRows.Allocation.cs`: allocation without duplicates (`Allocate`, run by the `Allocation` class whose
    state is the titles taken, the rows, the repeats and the anchors: the sections in priority order, a single mechanism:
    `DoPins` (ranking with pins: the presented list as is), `DoPlain` (source, filters, order, saga rule; a ranking
    section without a filter continues the ones with pins without taking their titles again), `DoAnchored` (liked
    titles taken in priority order, shared cursor, one saga at most); minimum titles, repeats per section; `fit`
    callback; diversity in each section, `RowOptions.Diversify`: common setting `EngineSettings.SectionDiversity`,
    strength `HomeSection.DiversityPercent`, on the free titles of a section ordered by taste, neither anchored nor a list
    of the moment nor with its own composition; off by default: bench of 6 December 2026, small gaps both ways,
    `SIM_SECTION_DIVERSITY` on a `sim-*` branch), placement of titles outside the library (`PlaceRow`, `FitRow`,
    `FreePlaces`, `CapPlaces`, `ForcePlaces`), `RowSource`, `MixOptions.Of`. `PresetIds`: default sections;
    `SectionOf`: a row's section (« ParceQue2Films » → « ParceQue2 », « Films » → « Suite »).
  - Saga rule per section (1.8.0, `HomeSection.Saga`, migrated from `Engine.Saga` by `MigrateSectionRules` on a real
    1.7.1 XML): the allocation applies the section's rule in its row (`Sagaed`) and in its diversity (`Diversify(…,
    saga)`); a section that follows the ranking (`FollowsRanking`: ranking or new arrivals, by taste, not anchored) with
    another rule than the section composing the presented list gets its own order (`SlotRanking.OwnTop`, keyed by
    composition and rule; the ranking with the other rule computed once per account and slot, only when asked). The
    rest that has a single ranking (presented list, followed new items, titles outside the library, calibration) takes
    the rule of the section composing the presented list: `PluginConfiguration.ComputationEngine`, the only source of
    the engine's settings for a computation; `Engine.Saga` stored is no longer read.
  - Marked titles per section (1.8.0, `HomeSection.ProposeMarked`, migrated from the common `ProposeMarked`): they are
    candidates only when an active section offers them (`Run.MarkedOffered`; otherwise exactly as before), the account's
    `Marked` set; a section that does not offer them excludes them (`SectionSpec.Excluded`, in `Accepted`: also never a
    saga substitute); the presented list ranks without them unless the section composing it offers them
    (`Run.MarkedPresented`), and `SlotRanking.OwnTop` gives a following section with the other choice its own order
    (key: composition, saga rule, marked). Titles outside the library follow `PresentedOffersMarked`, except a list
    section's own (its choice).
  - Another version of a watched title (1.8.0, experimental, L10): `OtherVersions.Of` (engine, same in
    `prototype/versions.py`, parity through `golden.json` « other_versions »): same normalized title, another year, not
    the same collection, and a writer or creator in common or the TMDb keyword remake/reboot (which also accepts a title
    prefix of two words or more and another original language). Looked for per account only when an active section
    has `OtherVersionPercent` > 0 (`Run.OtherVersionsAsked`); the allocation (`Versioned`, after the section's order and
    diversity, before the saga rule) pushes it back by that share of the row's size, sets it aside at 100 %, unless
    better rated or more voted than the version watched (`OtherVersionUnlessBetter`). Measured on chosen real cases
    (5 found, 0 of the traps: a shared name, a sequel of the same saga, a one-word remake); the integration library has
    no remake.
  - `Regions.cs`: an account's country (dates of new releases, starting preference of the titles' origin): notation
    « » automatic, « * » international, « FR » or « FR,BE,CH » list (`ParseSpec`, `NormalizeSpec`, at most 12 known
    countries); `RegionGuess` (`Spec`, `Country`). Weighted clues: browser time zone 3, browser language with a region 2
    (alone 1), Jellyfin interface language 2 / 1, subtitles 1, audio 0.5 (people watch in the original version), server
    language 0.5; the language clues of a country capped together at 2.5 (`RegionWeights`, adjustable at expert level:
    box « Detection of the accounts' country » of the General tab, « factor » controls; 0 = clue ignored). The account's
    or the administrator's choice first; fallback: `RegionFallback`, otherwise the country of the server's metadata,
    otherwise US. `zones.txt` (IANA time zones → country, drawn from tzdata, aliases included). No IP address (an outside
    service or a database to maintain, wrong behind a VPN). `HomeOrigins`: languages (.NET cultures) and names of the
    country (including TMDb's, `TmdbNames`). `Releases.cs`: released recently in a country (TMDb types 2, 3, 4, 6;
    without a local date, the main date; international: main date; list: the earliest of the countries), `EnoughVotes`
    (vote threshold rising over 30 days: TMDb survey, a film less than a month old has 9 votes as a median; a series asks
    only a quarter: `SeriesVoteShare` 0.25, TMDb counts about four times fewer votes for series), `ConfidentRating`
    (Bayesian rating, 10 votes at 6.8). Minimum votes are no longer sent to TMDb: filtered after reading. Default
    thresholds drawn from the surveys (1.2.1, then December 2026 for 1.5.1): trending popularity 25 and rating 6 without
    a minimum of votes (votes dropped releases from 1 to 3 months old and let those from the day before through: 6
    box-office titles out of 11 against 9, and noise), most popular of all time 1,000 and 6.5, new releases 100 and 6.5
    (and popularity 10); upcoming: neither votes nor rating, popularity 5. A title not released yet enters only an
    « Upcoming » section (`PassesTmdb`). Old defaults migrated (`ListThresholdsVersion`, `MigrateListThresholds`). 1.7.0,
    from the lists of 6 December 2026 compared with real charts (box office, platform top 10s, IMDb): minimum rating
    lowered by at most 0.5 for a title less than 30 days old (`MinRatingFor`, `RatingGrace`, like `EnoughVotes`);
    Trending: a series whose current season started more than 60 days ago moves back, place counted double, without
    being removed (`SeriesSeasonDays`, `SeasonFresh`, `Demote`; Seerr detail page format 4: `SeasonStart`); Popular: 80
    titles per kind and an « animation and family » read; New releases: a read in the language of the accounts'
    countries (`LocalLanguages`, `original` of `SeerrClient.ListAsync`); extra reads merged by `Exploration.Merge` (one
    title of each for two of the general list). Seerr takes no country for discovery (`region` = setting of the Seerr
    account or the server). Era correction (`Eras.cs`, `EraCorrection` setting of the « all-time » lists, 50 % for
    Popular and Best rated): TMDb votes come mostly from after 2008; reference of each date range (median of the votes
    of its 20 most voted, one discovery page per range, cached), interpolated in logarithm by year; votes divided by
    (reference / highest) ^ strength. Popular: general list plus 40 per range, by corrected votes; Best rated: one read
    per range, minimum votes lowered by the factor, then by rating. Not to be confused with the decade in the tastes
    (`FeatDecade`, likeness between titles).
  - `Origin.cs`: the title's origin (« l:fr » original language, « c:france » production country); the account's
    familiarity = its liked titles of that origin + `OriginPrior` virtual titles for each origin of its country
    (`Dataset.HomeOrigins`, none in international mode), over the total with `Unknown` virtual titles of no origin (1.9.0:
    without them, the country was the whole familiarity of an account without history); taste ingredient `WOrigin` = gap to the candidates' mean.
    **The maintainer's choice: on by default with a cautious weight**, an exception to the rule « without a proven gain,
    off ». Offline bench (`offline.run(w=…, home=…)`, accounts all French): 0.3 with 5 virtual titles lowers the share of
    tastes (0.63 → 0.58) and hit@10; hence 0.1 and 2 (`OriginPrior`): share of tastes unchanged, francophile account much
    better served. To review on real histories.
  - `ListRank.cs`: list rank (`ListRanking.Blend`, setting of each list section; default `Tmdb`, TMDb's order filtered by
    the thresholds, until measured on a second survey): percentile ranks of the audience (popularity) and the quality
    (reliable rating) in the list read, blended by `QualityShare`, the best share kept (`KeepShare`); upcoming: always the
    popularity. The maintainer's idea (« the x best blended with the x most watched rather than thresholds »).
  - `Trending.cs`: TMDb lists of the moment (intensity 1/√(1 + place), order trend × taste), `KindFilter` (films, series,
    both, split), `SplitLayout` (an account's HSS home when a row is split or joined).
  - `ListPolicy.cs` (`ListOptions`: filters common to everything — genres and tags excluded everywhere, minimum rating and
    year, also read by « More like this » and the pins — and `Shape`, composition of the top of the list received from a
    section; the composition from before 1.5.0 is no longer written there), `Exploration.cs` (extended mode: sources,
    noise of the day, reliable rating; `Top` counts the leads per work, a saga = one work; `SharesGenre` filters the
    filmographies; `IsThemeKeyword` sets aside the keywords about how a title was made, `IsReEdit` the re-edits),
    `SimilarityIndex.cs` (precomputed dot products), `Cpu.cs` (threads).
  - `HomeActivity.cs`: measure of home activity (off by default): events (seen, opened, requested; row, place,
    fingerprint of the section's settings), `Summarize` (by section, range of places and set of settings; matched plays:
    opened then started or finished within N days, a title credited once).
  - `Calibrator.cs` / `ChoiceModel.cs` / `NeuralNet.cs`: calibration (see below). `Settings.cs`: `EngineSettings`
    (+ `Sanitized()`, bounds of each setting).
  - `Texts.cs` + `french.json`, `german.json`, `spanish.json`: interface texts (see Conventions).
- `src/Jellyfin.Plugin.RecoPlus/`: integration.
  - `Service/RecoService*.cs`: one partial class, one file per domain — `RecoService.cs` (state, cache, starting a
    computation), `.Compute` (`ComputeCore`, full or one-account computation, its phases), `.Account` (one account's
    computation), `.Library` (`Assemble`, calibration dataset, Playback Reporting, sagas), `.Lists` (TMDb lists),
    `.Extended` (outside the library), `.Exploration` (Seerr exploration and its leads), `.Placement` (place of the titles
    outside the library in the rows), `.Rows` (sections, row options), `.Region` (country, time zone); what an account's history rules out: `HistoryRules` (engine); what the users page offers: `Integration/UserPagePolicy`, `.Preview` (the
    page's previews); `EngineStatus.cs` (engine status). `RecoWorker.cs`: when to compute again (account activity
    grouped, minimum gap, at startup).
    `CalibrationService.cs`: calibration task. `RecoModels.cs`: `UserRecs` (lists, rows, compositions).
    `RecoService.RegionOf` (an account's country) and `ExtendedFor` (extended mode turned off by the account): to use
    everywhere instead of `cfg.ExtendedEnabled` for what holds for one account.
  - `Integration/`: HSS by reflection (no compile dependency), script injection into `index.html`, « More like this »
    decorator (next part: `Sagas.Next` on the last computation's sagas, `RecoService.SagaCollections`), suggestions
    filter, compatibility guard (turns off a part that no longer fits Jellyfin and warns), notifications (webhook).
  - `Seerr/`: client and service (requests and watchlists read, TMDb detail pages and lists cached, bounded pace,
    circuit breaker after repeated failures).
  - `Data/`: reading the history (Jellyfin, Playback Reporting, Jellyfin Enhanced), first starts, titles shown, secrets,
    log (`LogTail`), export of the calibration dataset (`CalibrationExport`).
  - `Api/RecoController.cs`: `RecoPlus/…`, administration (the accounts' own routes in `RecoController.Account.cs`, the calibration routes in `CalibrationController.cs`, the shared answer language
    and calling account in `RecoControllerBase.cs`); everything touching the configuration requires administrator rights. On the
    user side (session only, identity from the token): `Extended` (including `activity`: kinds recorded for this account),
    `Impressions` (titles shown and, if the measure is on, the activity `Events`, dated by the server), `Request`,
    `Client` (browser time zone and languages), `Me` (read / write their settings, only those the administrator opens;
    refusal to be measured), `UserPage`. Administration: `Activity/Export` (pseudonymized, settings by fingerprint),
    `Activity/Erase` (chosen accounts or all; activity, titles shown, ledger of offers; right away).
  - Activity measure (`Data/ActivityStore.cs`, `activite.json`, base `PerUserFile`): off by default, advised against on a
    small household; kinds recorded, detail per account or totals only (`*`), bounded age and number, accounts and
    sections followed, refusal by the user (`UserCanSetActivity`); each section's settings kept once per fingerprint
    (reserved key `~settings`, never forgotten by `Retain`). Summary at the full computation (`EngineStatus.Activity`),
    table in the Status tab.
  - Experiments on a section setting (experiment mode, off; `Experiments*.cs`, `ExperimentConfig`): each account's
    variant drawn from a hash (`Assign`, per account or per period), applied to a copy of its sections
    (`RecoService.SectionsOf`). Results at the full computation (`EngineStatus.Experiment`, `Experiments.Analyse`): the
    activity of its sections between `Since` and `Until`, credited to the variant its lists on screen were
    computed with (`Event.Made`, the account's `ComputedAt`: an account computed late still sees the previous value),
    every account computed again when the period changes (`RecoWorker.TurnExperiment`), gain per unit of attention, probability of being the best, weeks left; read by
    `GET RecoPlus/Experiment/Results` (with the weeks a new test would take at the pace of the sections chosen,
    `Experiments.Pace`; the spread of the gains as observed, `Experiments.Variance`). A setting is refused in a section where
    it changes nothing (`Experiments.Matters`, the conditions of the card's greying, `sfWhy`).
    Accounts in « totals only » mode cannot be credited to a variant. Actions (`ExperimentController`, configuration
    methods `StartExperiment` / `StopExperiment` / `Adopt` / `UndoAdoption`, each followed by a full computation):
    start refused with its reason (activity not measured per account in its sections, nothing to compare, one running),
    keep a value (written within the section's bounds, previous values in `Before`), undo. Page: « Settings test » box
    of the Status tab (`configPage/experiment.js`, experimental mode only; plan agreed by the maintainer 2026-12-20): the
    form is built once, the results read again only after a new full computation; the list of settings is the server's
    enum (web.test.mjs). Activity older than `ActivityDays` is forgotten, so a test longer than that loses its start.
  - Missing plugins (`Integration/Dependencies.cs`): Home Screen Sections missing, File Transformation missing while HSS
    or Plugin Pages needs it, Plugin Pages missing while the users page is on; said in large at the top of the
    configuration page, on every tab (`dependencies` of `RecoPlus/Status`, the maintainer's request), with the repository
    where to find the plugin; HSS's names the separate row, less complete.
  - Each user's page: `Integration/PluginPagesIntegration.cs` (declared to Plugin Pages by reflection,
    `PluginInterface.RegisterPage(JObject)`, `IsEnabled(string)` called at each menu), `Web/userPage.html` (HTML fragment
    Plugin Pages loads with the session and inserts: scripts run, nothing inserted as HTML), `Data/UserPrefsStore.cs`
    (`preferences.json`: chosen country, extended mode off, reported time zone and languages; values checked again when
    read). A setting opened to users = a `UserCanSet…` switch on the administrator's side, off = the server decides.
  - `I18n.cs`: language setting (`UiLanguage`: Jellyfin's, or a fixed language), language and country of the server's
    metadata (default values of the TMDb language and of the ratings country).
  - « Reco+ » entry of the dashboard menu (`EnableInMainMenu`): Jellyfin's Material « style » icon, as is, as in the
    users' menu (the maintainer's choice: neither the colour logo, which clashed, nor a monochrome logo drawn from the
    original, which is not made for it).
  - `Web/ui.js` (served by `RecoPlus/ui.js`, without authentication like `client.js`: code without data): what the
    configuration page and the users page share — the `--rp-*` palette and the token field with its style sheet; each
    page loads it before building itself (the jsdom tests evaluate it first). It carries a stamp, the hash of its text,
    that `tools/web.py build` repeats in each page that loads it: a page asks for `ui.js?v=<stamp>`, replaces an older
    copy already in the browser, and refuses another version with a message (1.8.0 met the ui.js of 1.7.1 left in a
    browser or a cache after the update: no setting built).
  - `Web/configPage/` (configuration page, generated into `Web/configPage.html`) and `Web/client/` (home script, generated
    into `Web/client.js` in ES5, the syntax of the oldest TV browsers: titles of the « Because … » rows, titles
    shown, titles outside the library; on the page of a title opened from a Reco+ row, the reason for the offer,
    `Reasons.For` on the engine side). The maintainer's choice: the reason is discreet, on the title's page only, never
    on the home cards; no reason rather than a vague or wrong one.
    Outside the library (`Exploration.LikedTitleToName`): a title found by a broad search (theme, genre, studio, language,
    top rated) names the liked title that TMDb also recommends it for, when both are in the same vein; an author or studio
    whose name TMDb gives in another script is replaced by the liked title that led there (`FromName`).
- Files in the plugin's data folder: `recommandations.json`, `premiers-lancements.json`, `secrets.json` (mode 600),
  titles shown, home activity (`activite.json`, only if measured); Seerr cache: `fiches.json`, `listes.json`. All written
  through a temporary file + rename (`JsonFile.Write`, except `secrets.json` created in 600) and read back bounded in
  size (`JsonFile.Read`).
- `assets/`: `logo.svg` (at the top of the READMEs) and `logo.png` (the same logo in 512 × 512, for the sites that refuse
  SVG: forums, plugin lists); `thumb.svg` is the source of `thumb.png` (the plugin's image in the catalogue and the list
  of installed plugins); `social.svg` is the source of `social.png` (the repository's social preview, 1280 × 640:
  `thumb.svg` centered on a wider background, rendered with the Inter font; uploaded by hand in Settings → Social
  preview, GitHub has no API); `screenshots/` is redone by the bot (see Delivery).
- `tests/integration/offline.py`: offline bench (reference engine on the bench's frozen library and its accounts), to run
  by hand to measure an idea quickly; `run(extra=…)` adds content features.
- `README.md` / `README.fr.md`: classic README (presentation, installation, getting started); the detail (engine,
  measures, settings, calibration) is in the GitHub **wiki** (repository `jellyfin-plugin-recoplus.wiki.git`, English
  pages and « …-fr » pages); `docs/how-it-works*.md` only point to it. A change of behavior, default value or setting
  updates the wiki pages concerned (both languages) in the same session.
- `tests/RecoPlus.Tests/` (xUnit), `tests/client/*.test.mjs` (jsdom), `prototype/` (Python reference engine, `golden.py`
  regenerates the synthetic set of `golden.json`), `tools/reco-export/` (read-only, pseudonymized export).
- `tests/integration/` + `integration.yml`: real Jellyfin (Docker, 12.2 and 12.4); matrix computed by the `gate` job from
  `compat.json` (no version written in the workflow): each variant on the oldest and the most recent version, the middle
  version in `full`. Variants: `reco` (alone), `hss` (+ File Transformation, Plugin Pages), `full` (+ Jellyfin Enhanced,
  Playback Reporting, IAmParadox27's bar for issue #50), `eco` (Jellyfin Enhanced, Playback Reporting, CodeDevMLH's real
  Media Bar Enhanced with its personal recommendations, real Seerr), `seerr` (Seerr without HSS: Reco+ cards on the
  Jellyfin home), `je` (Jellyfin Enhanced without HSS), `bench` (realistic bench, not on PRs). A library of real titles
  (dummy files, frozen metadata `nfo/`), simulated accounts (`catalog.py`), every hook point checked, a relevance report
  per account (job summary, artifact) to read in full at each run. `sim.py` also checks: each form of custom section, the
  priority order, the uses, a Jellyfin restart, « For you » off, a row split then joined, absurd values, the
  configuration page in Chromium (tabs without errors, saving without touching anything changes nothing, section created
  / duplicated / deleted, German and Spanish), the rights (administration routes, without a session, Seerr key nowhere in
  plain text), webhooks and alerts (receiver `hook.py`, redirect never followed, a computation made to fail), computing
  again on activity, « More like this », Playback Reporting, plugin off / account ignored / account deleted, Seerr stopped
  then restarted, calibration and reco-export (recent `full` and bench), titles shown and the « Request » button in the
  browser, a user's journey on the home screen (each Reco+ row to its end and at its size, keyboard, clicks, home left
  then found again, phone), missing-plugin warnings, separate row without HSS off by default, duration and memory of the
  computation (cap on the bench). `upgrade` job (`upgrade.py`): the last published version of each 1.x series set up and
  used, replaced by this one (settings, HSS table and own choice kept, the old cache served; home identical from the
  version published just before), then back to the old one. `catalog` job (`store.py`, after each publication, on
  Mondays, by hand): installation from `manifest.json` then update by the « Update Plugins » task. On the PRs that touch
  `src/`, every Monday, by hand; no secret (random passwords, tokens and keys masked).
- CI (`.github/workflows/ci.yml`): version consistency, `golden.py`, `build.sh`, build against the latest Jellyfin 12
  packages, repeated code (jscpd), jsdom tests (Node 24), reco-export tests (a `ResourceWarning` is an error).
  Publication (`release.yml`): only after a successful CI on a push to `main` (`workflow_run`, or by hand if CI succeeded), for
  `main` as CI saw it (the bot's own commits, catalogue and screenshots, start no CI and do not count), if the version of
  `meta.json` has no release yet; the tag is put on the commit built, then a bot commit adds the entry to `manifest.json`
  from the zip published (again if `main` moved; a run that finds the release but no entry ever listed adds it, a
  withdrawn version is not put back). A commit without a new version publishes nothing. CI refuses any other change of
  the catalogue (`tools/catalogue.py check`: address of its own release, entries unchanged or withdrawn).

## Computation

- `ComputeCore`: library, histories (every account not ignored), Seerr read, `Assemble` (titles, TMDb votes from the
  cache, requests and watchlists, Jellyfin Enhanced reviews and hidden items), Seerr exploration (active accounts;
  budget of 8 min per full computation, `ExplorationBudget`: beyond, the remaining accounts keep their titles outside the
  library and stay due — settings pushed to their maximums: 33 min measured on the bench), vectors, then each account
  in parallel: candidates (neither watched nor already known), time slots if the time of day is on, rows, titles
  outside the library and composition of the rows.
- Home sections (1.5.0, the maintainer's request: the preset rows are ordinary sections): `PluginConfiguration.HomeSections`,
  in priority order (= order of the cards; the first takes its titles first). The default sections
  (`HomeSection.Presets`) keep the identifiers from before (`PourToi`, `Tendances`, `Populaires`, `Sorties`, `AVenir`,
  `Nouveautes`, `ParceQue1`-`3`, `Suite` whose halves stay `Films` and `Series`): the HSS table and each account's
  choice do not move. New default section (1.7.0: `Meilleurs`, « Best rated of all time », discovery sorted by rating
  with the section's minimum votes sent to TMDb): `AddNewPresets` (`PresetsVersion`) adds it once, on for a new
  installation (no stored configuration: `Plugin.Migrate` looks at it before reading it), off otherwise (the home does
  not change) and removed from `SectionsOffered` (turned on, it enters HSS as a new section); deleted, it does not come
  back. The sections converted from before 1.5.0 never have any (`MigrateSections` knows only `LegacyRows`). 1.8.0: an
  anchored section gives `AnchorRows` rows (1 to 5): `HomeSection.Expanded` adds a copy per extra row right after it
  (identifier `ParceQue1_2`…, `HomeSection.CopyId`), each taking the next liked title like separate anchored sections;
  copies are never stored, `PluginConfiguration.Sections()` expands them, so HSS, the computation and the titles see
  rows like the others. A row's identifier has one definition, `HomeRows.IsRowId` (`ROW` in client.js), and its settings
  and measure are its stored section's (`HomeRows.StoredSectionOf`): up to 1.8.1 the copies were computed, then refused. A new installation folds `ParceQue1`-`3` into `ParceQue1` with three rows (`FoldBecause`, fresh
  only, `PresetsVersion` 2; the copies take the two others' place in `SectionsOffered`); an update keeps its three
  sections. The home sections of the configuration live in `PluginConfiguration.Sections.cs`. An added section:
  « Perso<n> », `NextCustomId` never reused. « Because you liked … » is not a source: it is the anchoring
  (`Anchored`), possible for any source (simple rule for a source other than the ranking: its pool filtered by likeness,
  order likeness × share + taste × rest; **to measure in phase 3**). A card setting specific to films or series
  (`…Movies`, `…Series`) is greyed in a section of a single kind (`kindOff`). Old settings (rows, `CustomSections`,
  `SectionOrder`, lists, mix, repeats, `RequestArrivedWhere`): `PluginConfiguration.Legacy.cs`, nullable, read once by
  `MigrateSections` (`SectionsVersion` 0 → 1; a new installation goes the same way), never written again. Test: a real
  1.4.0 XML (`config-1.4.0.xml`, « upgrade » integration test) and the 1.4.0 allocation kept as a reference
  (`Legacy140.cs`): same rows on 300 random homes. The only wanted difference: a « Because » row hidden by HSS above a
  shown one no longer takes a liked title.
- Computing a section: `RowOptionsOf` (active sections → `SpecOf`), then per account `Complete` (list of the moment
  read for this section, filters, seed of the day); a list section exists only if its list was read (Seerr).
- Composition of the top of the list (chance of the day, minimum films and series, top of the list; Lists tab and
  common before 1.5.0): setting of the « account's ranking » source of each section (`TopWindow`, `TopRandomPercent`,
  `TopMinMovies`, `TopMinSeries`; no effect for an anchored section or one sorted otherwise, `ComposesTop`). The
  account's presented list (`UserRecs.Ranked`, read as is by « For you » and the suggestions) has that of the first
  active section it concerns (`PluginConfiguration.MainTop`); it also orders the new titles. A ranking section of
  another composition has its own presented list (`SectionSpec.Presented` / `Ordered`, one per composition); a use that
  reads such a section computes it alone (`ReadsRankedList` false). Migration: the values from before in each ranking
  section (automatic top of the list = the section's size), test on the real 1.4.0 XML. Lists tab dissolved (the
  maintainer's request: no home settings scattered around): filters, excluded everywhere, diversity and sagas in
  « Settings common to every section ».
  `TmdbListsAsync` reads one list per active section or per section read by a use (identical read settings: one read);
  the popularity trend (`Dataset.Trending`) is that of the first trending section, otherwise the week at default
  settings. `ListPools`: one pool outside the library per section; `PlaceExternals`: everything comes from the section
  (filters, TMDb thresholds, mix, size, anchoring). Without a section with pins shown, the pins go in front of the
  others. A title's reason (`Reasons.For`): by the source of its section, or its liked title.
- A section turned off (`Enabled`) is not declared to HSS (`Sections`), its method returns empty, it is neither computed
  nor read on TMDb (except for a use or popularity). HSS has no removal: declared, it stays until restart (empty, hence
  hidden). `SyncSectionRows`: a new section (added, duplicated, recreated) is added to the HSS table once
  (`SectionsOffered`; the sections from before 1.5.0 count as offered); deleted, it leaves the table, the accounts'
  choice and the offered sections (recreated, it is new); `OfferedRows.Apply(…, alive)` likewise for each account.
  `ReconcileSplits`: every section.
- Uses (Home tab, « What Reco+ fills », one card each with its settings): `SuggestionsSection` (a section, or « ParceQue »
  = the anchored sections in turn), `MovieRecsSection` (« ParceQue » = the `MovieCategories` from before, « Ancrees » = one
  category per anchored section, `UserRecs.AnchoredCategories`, or a section = one category), « More like this »
  (`OverrideSimilar`, `SimilarPersonalization`). A use keeps the filters and order of its section; section deleted:
  Jellyfin answers (`FeedOf`, `FeedMissing`, said on the card). The presented list (`Ranked`) only for a ranking section
  with pins and no filter or other order (`ReadsRankedList`); otherwise a separate computation (`FeedSections`,
  `FeedOptions`: only its sections, 60 titles, no repeat). In front (`PinsFor`): every pin with a section with pins or
  the liked titles, otherwise the arrived requests; each use chooses to put arrived requests there
  (`SuggestionsArrivedFirst`, `MovieRecsArrivedFirst`), the home too (`HomeArrivedFirst`); `UserRecs.Pinned` = every pin.
- Lists of the moment: « Most popular of all time » (`Populaires`) = Seerr discovery sorted by `vote_count.desc` (the
  popularity of the moment duplicated Trending). Daily renewal per list (`…Rotation`, `Trending.Daily`: key in logarithm
  + Gumbel(account, day, row, title) × renewal, same seed in `Trending.Order` and `PlaceExternals`); wider pool read
  (× (1 + 2 r)). `HomeSection.LongAgoWatched` / `LongAgoYears` (per section since 1.8.0, `SectionSpec.Revivable`
  built from its own list): a title watched very long ago may come back in that section's list (off by default). **Seerr trap**: on `/discover/movies` and `/discover/tv`, the `language` parameter is the ORIGINAL
  language filter (the display language is the Seerr account's): always `language=all` (`SeerrClient.ListAsync`,
  exploration); with the server's language, a French server had only French series.
- Title without a translation: TMDb gives the original one in its own script. As soon as one of its letters is not Latin and the asked
  language is neither English nor the title's own, `SeerrClient.DetailsAsync` reads the page once more in English and
  keeps only that name (`originalTitle` / `originalName`, `originalLanguage`: checked in Seerr 3.5.2). Pages in cache
  before 1.9.3 with an unreadable name are read again once (`SeerrDetails.Format` 5). Jellyfin Enhanced (12.20.0) asks Seerr without a language and
  shows the original title: `enhanced.js` puts the server's name on its card (`named`).
- Arrived request (`Pins.Arrived`, `RequestArrivedDays` 3; home and each use: their own checkbox): in front for a few
  days then ranked like the others (`IntentFactor` = 1 once arrived; the maintainer's choice). Before arriving, a request
  stays a taste signal (0.6, half-life 21 d, cut at 90 d) and is offered nowhere for a half-life.
- Repeats between rows (per section: `RepeatPercent`, 0 = never, default; common: `RowRepeatMax` 3): each row source
  keeps all its titles in its own order (do not filter `used` beforehand); `Take` takes a title already shown only among
  the first of the row, never from the row right above (`above`), never from `forbid` (the rest does not repeat « For
  you », whose continuation it is), within the limit of rows per title; `Interleave` keeps them away from the first card
  and apart. Off by default: on the bench, 25 % changes almost nothing (home 33 % → 35 % in the tastes). Trap: a first
  measure at 37 % → 50 % came from the rest repeating « For you »; read the lists again, not only the numbers.

## Calibration

- Data: exactly the computation's (`BuildCalibrationDatasetAsync`, Seerr from the cache only, ignored accounts
  excluded). `Calibrator.Snapshot` lets nothing through from the future (title in progress at the case's date, request
  only after its date). A title wanted before being watched (requested, on the watchlist) is not a case.
- Measure: rank gain 1/log2(1 + rank) over all candidates, weighted cases (history already known, balanced accounts).
- Methods: slider search (grid + golden section, two halves of accounts as safeguard), choice model (conditional logit
  regularized toward the current setting), network (non-linear correction, experimental); automatic = all.
- Cross-validation over accounts with k groups (`FoldCount`: √accounts; long methods `SlowFoldCount`: √(2k)); each
  method gives a path, the step kept follows the 1-SE rule (adjustable: `CalibrationOptions`); recommended only if the
  bootstrap CI95 by account is above zero and the gain above the minimum. Gain announced and recommendation:
  `HonestSelection` (choice of step and method redone without each group, judged on it, from the out-of-sample measures
  `MethodResult.Oof`, without learning again): otherwise « winner's curse ».
- Memory and duration: `SimCache` (index per set of vectors, bounded), `ContextCache` (one version, budget in entries:
  `Budget`, 6 million; beyond, computed again instead of kept), `ChoiceModel.FeatureCache` (starting setting only,
  budget of 32 million values), progress weighted by the measured cost of each step. A case's `Context` keeps only what
  its account's ranking reads (`Context(…, onlyFor)`: « watched together » rows of its liked titles toward what it has
  not watched): 4.3 GB → 1.2 GB on a MovieLens server, same results (tests `CalibrationTests`).
- The « Export the calibration dataset » button produces the format read by `ParityTests.LoadDataset` (accounts u01, u02…).

## Configuration page (`configPage.html`)

- Generated (`tools/web.py build`, checked in CI) from `Web/configPage/`: `page.html` (markup and layout, a
  `/* SCRIPT */` marker, the plugin's version) and ES modules bundled by esbuild: `i18n` (language), `util` (elements, calls, browser
  storage), `settings` (`F` definitions), `fields` (rendering, reading and writing of the settings, signals of the
  fields), `greying` (reasons and greying by signals), `countries`, `boldness`, `tokens`, `sections` (model),
  `section-cards`, `section-bulk`, `form` (loading and saving, unsaved edits announced), `status`, `modes` (levels,
  developer, experimental), `log`, `preview`, `main` (wiring and start). A shared variable is reassigned only by its module (an import cannot be reassigned); a statement run at
  load time reads only modules evaluated before it. The sources are edited, never the generated page (the hook refuses
  it); the tests run the generated page and read the sources for the structure.
- Each setting: a row of the `F` table (key, label, type, help, step, min, max, group, target, default shown). The
  `configpage.test.mjs` test checks that each key exists on the server side.
- Hover help for each setting, default value given; « 0 = automatic » when there is an automatic mode.
- A setting without effect in the current configuration: choose what speaks best for the situation, the value always
  kept and saved.
  - **Greyed and disabled, with the reason** (`WHY` / `reason`) when it depends on another setting that can be changed
    (Seerr off, extended mode off, factor off, row in library only…): the user must see that it exists and what turns
    it back on. A reason common to a whole box is said once at its top.
  - **Hidden** only when it has no meaning in the chosen form and reappears next to the choice that makes it exist
    (sub-rows of the halves of a split row): never anywhere else than right under that choice.
- Before adding a setting, read **the whole** page again (every tab):
  - no duplicate nor overlap with an existing setting (same effect, or one cancelling the other): extend the existing
    one, or derive the value automatically (« 0 = like … »);
  - same vocabulary, same unit, same reading direction as the neighbouring settings and those of the other tabs
    (« minimum taste », « taste share », « minimum TMDb votes » mean the same thing everywhere);
  - at its logical place: with what it sets (the feature's tab, the row's box), the common visible, the fine at expert
    level in the box of what it sets (an exploration source: its settings right under its switch, `.rp-src-adv`; a list
    of the moment: its filters under it), the diagnosis in developer mode. No « Advanced settings » expander: it
    duplicated the level selector; each box has a title;
  - hover help that says the concrete effect, the bounds, the default value, and what makes it without effect;
  - understandable without reading the code: if the explanation takes more than two sentences, rework the setting.
- No obsolete setting: a removed setting is migrated (`Plugin.Migrate`) then deleted from the page. **An update never
  loses a setting**: the old property becomes `bool?` / nullable (read from the stored XML, missing from a new
  installation), its value goes to the new setting, then it is set to null and no longer written (`ShouldSerialize…`);
  a test reads back a real XML of the old version (`SectionFeedTests`). A new setting defaults to the behavior from before.
- Home tab: « What Reco+ fills » (a small card per use, its settings under it), « Settings common to every section »
  (filters and excluded everywhere, basic; diversity, size, most rows per title, pins, advanced; the saga rule and
  « watched long ago » are each section's, box « Already seen and sagas »), then one card per section (`#rpSections`, `renderSections`) in priority order, **folded by default**: header
  on one line (↑↓, switch and title, summary `secChips`: source · kinds · content · anchored, Duplicate, Delete, unfold
  button `aria-expanded`); unfolding remembered per browser (`recoplus.sections.open`, never in the configuration; a card
  added or duplicated opens unfolded); saving reads the `SECS` model, not the DOM: a folded card keeps everything. Body:
  groups Source (its own settings only when they exist, `SF[10]`: taste share and renewal under a list of the moment,
  composition of the top of the list under the ranking), Films or series, Display, Order, Filters, Titles outside the
  library, each in a titled frame (`fieldset.rp-sgroup`); their subsets in a lighter frame under their settings (`SEC_SUB`:
  top of the list, anchoring, years and rating, TMDb thresholds; a filter = its box, include and exclude side by side);
  each setting has its level (`SF[8]`) and its reason if without effect (`sfWhy`); at the bottom of an unfolded card,
  « More settings at advanced (n) or expert (m) level » and a link to show them (`levelHints`). « Edit several sections »
  (`BULK`, `section-bulk.js`): a choice checkbox per card and one « Select all » checkbox (checked, mixed, empty); the
  editor (`#rpBulkHost`, outside `#rpSections`) builds its body with the same function as the cards (`secBody`) on a
  virtual section (`bulkModel`: common value, otherwise « different values »); each setting says « unchanged » or
  « changed » (compared with the values shown first), « Apply » stays disabled until a change and applies only what
  changed (`bulkApply`, a pure function of the model: tokens added and removed, never replaced; dotted: present in
  some); the editor follows the model's changes (`secChanged` calls `__changed`: a token removed by a click fires no
  DOM event); leaving the mode with changes not applied asks first; titles never edited together (`BULK_SKIP`); tests
  in `configpage-bulk.test.mjs`. In choice mode, a card is only a
  checkbox named by its title, with its summary (`headChips`: « off » in place of the switch), without its tools (order,
  duplicate, delete, unfold), which come back at the end of the mode (the maintainer's request: « Choose » on each card
  overlapped the header). Settings of a section: table `SF` (same shape as `F`, level in place of the target). « Add a
  section » from a template and « Reset the sections to default »: `RecoPlus/Sections/Presets` (a single source of
  truth, `HomeSection.Presets`); blank template first: `RecoPlus/Sections/Blank` (`HomeSection.Blank`). The uses' drop-down
  lists offer the sections by their title.
- An `enum:` missing from the configuration received takes its first option (its default value): put it first.
- The form is `novalidate`: a greyed field (disabled, hence not validated) that becomes active again, or a value written
  by calibration off the step, blocked saving without a message (issue #44). The server bounds each value;
  `configpage.test.mjs` checks that each default respects min / max / step, and submits the form for real
  (`requestSubmit`, not a `submit` event that bypasses validation).
- Three display levels (`data-level` on tabs, panels, boxes and sections; selector `#rpLevel`, remembered per browser):
  1 basic (default: what is needed for everything to work), 2 advanced (Engine, Calibration, lists of the moment, mix,
  head of the list, discovery sources), 3 expert (fine settings of the engine, of the exploration, calibration
  statistics). A hidden setting keeps its value and stays saved. Developer mode apart (tools, not settings: Log, export,
  calibration path, contribution of the sources; checkbox of the « Diagnosis » box of the Status tab). A new setting:
  choose its level by asking « must it be touched for things to work? » (1), « to adjust? » (2), otherwise 3.
- Preview: `RecoService.PreviewCards` composes each row like the home script (`Layouts`: « » = next library card), with
  each title's reason; the page shows it as posters (`renderCards`, TMDb poster only from a valid image path).
  `items` / `rows` stay in the answer: the integration test reads them.
- Status tab: health summary and setup (`renderHealth`) — each point says what is missing and offers the action (first
  computation, rows in HSS through `RecoPlus/HomeSections/Setup`, Seerr). After Save: banner « compute again and see the
  preview ».
- The calibration settings are saved as soon as they change (them only), like the method.
- Boldness of discoveries (`ExtendedBoldness`, type `slider`): a preset of the page, not a setting the computation reads.
  The slider writes `ExtendedMinVotes`, `ExtendedMinRating`, `ExtendedGemGenres`, `ExtendedNoise` (curve `BOLD`, two
  halves, 50 = their defaults); one of these fields changed by hand shows « set by hand ». Same curve in
  `tests/integration/sim.py` (`bold_values`, rounded like `Math.round`); experiment on the `sim-*` branches
  (`SIM_BOLDNESS`).
- TMDb survey: `tests/integration/tmdb_stats.py` (`sim-*` branch, `SIM_TMDB_STATS`, eco 12.4) writes the raw titles of
  each list into the artifact (`tmdb-stats.json`) to choose the thresholds; the analysis is done apart.
- Built after the language is loaded (`__rpReady`); a local variable is never named `t`.
- An `enum:` list option holds no comma in its label (separator of the options).

## Interface charter (configuration page, users page, home script)

Asked by the maintainer: an interface consistent from one tab to the next, where the form of a setting says what it is.
Checked by `configpage.test.mjs` (type of each setting from its bounds, labels, sorting, structure of the drop-down lists).

- **Jellyfin's style first.** Jellyfin's components and classes (`emby-input`, `emby-select`, `emby-checkbox`,
  `emby-button`, `selectContainer`, `inputContainer`, `checkboxContainer`, `fieldDescription`…) and its theme variables
  (`--jf-palette-*`, with a fallback value); no hard-coded colour except a fallback. Before writing a CSS rule: look in
  the jellyfin-web sources (oldest supported version) for a class that already does it. Our CSS only does the layout
  (grids, cards, help bubbles) and stays prefixed `#RecoPlusConfigPage`, in flat CSS: no native nesting (jsdom, which
  runs the page's tests, does not read it and then ignores the whole sheet); a single `@media` query per width, repeated
  values in `--rp-*` variables. Justified exception: the label of a Jellyfin checkbox has a fixed height (one line); the
  page makes it minimal for a label on several lines. Never another plugin's CSS: it changes without warning and may be
  missing (only exception: Jellyfin Enhanced's cards, reused whole when it is there; in our rows only, its Request button goes
  on two lines, 2026-12-31: with its count of seasons it was wider than the card).
- **One form per kind of setting**:
  - turn on / off: checkbox (`emby-checkbox`), positive label (« Use… », not « Do not… »);
  - choose among named options: drop-down list, first option = default;
  - **a share, a blend, a strength** (bounded, without a unit: 0 to 1, a percentage of a whole, a multiplier): native
    slider (`input type=range`, the theme's accent colour; Jellyfin's `emby-slider` is made for the player and is not
    surely loaded on the dashboard), value shown next to the label (« 60 % », « ×1.5 »); type `share` (0–1, shown in %)
    or `pct` (0–100). The saved value stays the one received as long as it is not touched (the slider would round it to
    its step); a value written by the page (preset) goes through `setValue`;
  - **a number that counts or measures** (titles, days, votes, minutes, rating out of 10, year): numeric field, unit in
    parentheses in the label (« (days) », « (out of 10) ») unless the label already names what it counts (« Titles per
    row », « Pages read per liked title »), « 0 = automatic » in the help if there is an automatic mode; the same setting
    at two levels (common and per section, or one per use) carries the same label;
  - free text (title, address): text field, default value as placeholder; secret: masked field + state « …1234 »;
  - one country among those the server knows: drop-down list (type `country`, default first, unknown value kept and
    reported);
  - **several free or offered values** (genres, tags, people, studios, countries, languages, libraries, accounts — shown
    by their name, saved by their identifier —, accounts' countries — type `countries`, notation received kept as long as
    it is not touched —): offers **sorted alphabetically** (`localeCompare` in the page's language); token field
    `tokenField` (a single component: an input that searches and adds, library offers through a sorted `<datalist>`,
    Enter or a click on an offer adds, × named « Remove … » removes, Backspace in the empty field removes the last, text
    left when leaving the field added, unknown value kept, duplicate ignored regardless of case, typing order). A list
    filter of a section = two token fields, « Include (at least one) » and « Exclude », under the filter's name (`SF[11]`,
    accessible name = filter + label); genres and tags are always two distinct filters.
- **Labels**: noun phrase, capital on the first word only, the same vocabulary everywhere (« minimum taste », « taste
  share », « minimum TMDb votes », « minimum TMDb rating », « audience rating » — never « community » —, « renewal every
  day », « titles read per kind », « strength of … »). **Section** = what is set (a card of the Home tab); **row** = what
  Home Screen Sections shows (a split section gives two): the page's help texts speak of sections, those describing the
  home as an account sees it (users page) of rows. A name that does not say the effect (« redundancy penalty ») is
  renamed. Each drop-down list has a **visible** label above it (`selectLabel`): Jellyfin's style places the arrow below a
  label (`.selectArrow { margin-top: 1.2em }`); in a toolbar, `selectContainer-inline` with its label on the left. Never a
  hidden label for a visible field.
- **Structure**: tab → box (`rp-box`: title, at most two sentences of explanation, content) → group (subheading) → grid of
  settings. Each box folds by its title (button in the `h3`, `aria-expanded`, `foldBoxes`): unfolded by default, folding
  remembered per browser (`recoplus.boxes.folded`), never in the configuration; folded, its settings stay saved. A
  section card has the same logic, folded by default (there are many). Folding is not a level: no « Advanced settings »
  expander, the level selector does that. A logical group = **a single grid** (not two grids for two display levels: the
  level goes on the setting), regular columns. A fine setting lives **under what it sets** (engine factor, exploration
  source, home section), indented, and greys with it; never in a box of its own.
- **Hover help**: the concrete effect first, in one sentence; only then the default value, the bounds, what makes it
  without effect, and one sentence per option of a list. The detail of a computation (formula, reference, measure) goes
  in the wiki, not in the bubble.
- **References**: a text that points elsewhere names the tab and the exact title (« General tab, « What is read on top of
  the history » ») or says « just below »; a setting moved or renamed: look for its old name and old place in every help
  text, the reasons (`WHY`, `sfWhy`), the boxes' texts, the users page and the wiki.
- **Section cards**: a titled frame per group (`fieldset`), a lighter frame per subset and per filter (include and
  exclude side by side); at the bottom of an unfolded card, a discreet line says how many settings the other levels add,
  with a link to show them.
- **No overlap**: a long label wraps and its row grows (never a fixed height); a fine setting under another does not
  touch the line above; checked on the screenshots, at the width of a common screen and of a phone.
- **Without effect**: greyed and disabled with the reason; hidden only when it has no meaning in the chosen form and
  reappears just under that choice (see « Configuration page »).
- **Experimental** (the maintainer's request): a setting whose gain is not proven by a measure (engine rule: without a
  proven gain, off or neutral) carries an « experimental » badge next to its label (`.rp-exp`, the theme's warning
  colour, no hard-coded colour) and its reason at the end of the help bubble (« Experimental: … »); a single list,
  `EXPERIMENTAL` (key → reason) in `configPage/fields.js`, read by `control()` and the factors. An experimental option of a
  drop-down list says so in its label (« (experimental) »). A setting measured with a gain leaves the list; without a
  gain, it stays marked or goes. Not to be confused with the display level (expert = fine setting, not necessarily
  experimental). Hidden by default (the maintainer's request, 2026-12-08): visible only with « Experimental mode »,
  checkbox of the Diagnosis box of the Status tab next to developer mode, a browser setting (`recoplus.exp`, class
  `rp-expmode`); `tagExp` marks the whole cell (`rp-is-exp`, a factor's fine settings included), a list option carries
  `data-exp` and stays visible when chosen. Hidden, a setting keeps its value and stays saved.
- **Levels**: basic, advanced, expert (selector of the tab bar). Developer mode is not a level: it is a checkbox of the
  « Diagnosis » box at the bottom of the Status tab (log, export, calibration path).
- **Numbers**: decimal comma and « 50 % » outside English; dates and times in the browser's format.
- **Accessibility**: each control has an accessible name, each text an AA contrast (axe audit of the integration test),
  everything is done by keyboard (help bubbles included).
- **Icon** of the dashboard menu: Jellyfin's Material « style » icon (fanned cards), as in the users' menu (Plugin
  Pages); the colour logo stays for the catalogue and the READMEs.
- Before an interface redesign: present the plan to the maintainer and wait for their agreement; screenshots of each tab
  opened and read before showing them.

## Useful facts (checked in the other plugins' sources)

- HSS: a plugin section has one instance (Limit 1, Min/Max ignored); sections of the same order are mixed; a section
  without items is hidden; plugin rows in landscape by default. DOM classes `RecoPlus<Row>`.
- HSS, what is shown: the sections of the administrator's table (`SectionSettings` of its configuration: order,
  `Enabled`, `AllowUserOverride`, display) crossed with the account's choice. A section declared but missing from the
  table is never shown (its page adds it only on saving). Accounts' choices:
  `plugins/configurations/Jellyfin.Plugin.HomeScreenSections/ModularHomeSettings.json`; an account without an entry
  follows the table's active sections; `AllowUserOverride` off imposes the `Enabled` state on all.
- An account that saved its own choice keeps the list from that time: a row added afterwards to the table is not
  checked there and it never sees it (issue #80). HSS remembers only the checked sections, not those offered: Reco+
  remembers the rows offered to each account (`rangees-proposees.json`, `OfferedRows`) and checks once those never
  offered (`EnableNewRows`: at startup, at each save, in the assistant); unchecked, it stays so. The preview says which
  rows HSS does not show to the account. A section without items is created hidden (`hide`): the home script fills it
  and shows it when it lives only outside the library.
- **HSS cache per account** (`UserSectionsDataCache`, 3.0.4): an account's list of sections is kept one hour after its
  last visit, extended at each visit; an account that opens the home before Reco+ declared its rows (restart, update) no
  longer sees them as long as it comes back within the hour (1.7.0, at the maintainer's). `ExpireHssCache` expires it
  after each declaration (`ExpireAll` in the versions that have it, otherwise each page marked expired); the integration
  test checks it (section deleted then restored, served again without a restart).
- **HSS 3.0 trap** (`HomeScreenSectionService.GetCachedSectionsForUser`): the places (`OrderIndex`) of the table must
  follow each other after place 0; a gap right after it and HSS serves **no** section to anyone (empty home, « There's
  nothing here »). Deleting a section removes its entry from the table: `SyncSectionRows` closes the place left empty
  (`OfferedRows.CloseGaps`); the integration test checks that HSS still serves sections after a deletion.
- **HSS 3.0.4, a row twice and another missing** (seen 2026-12-31): with its lazy loading on, `MonitorLiveUpdatedSectionsForUser`
  does not know the page's own `pageHash` and draws the sections that share a place (`OrderIndex`) again for each page.
  Fixed in its repository (commit 12e8243d), not released yet. Until then: a place of its own for each row, or lazy
  loading off. Nothing to do in Reco+.
- Row split or joined (`ReconcileSplits`): the administrator's table is updated (the new form takes over the old one's
  settings, at its place), then only the accounts that have their own choice. Saving the choice of an account that
  follows the table would freeze it.
- jellyfin-web (`homeSections.pause`, when leaving the Home tab) calls `pause()` on each `.itemsContainer` without
  checking it exists (`resume()` checks): an `itemsContainer` created by the script has an empty `pause()` (issue #123,
  tekac; jsdom contract test). Not `emby-itemscontainer` for cards outside the library (multiple selection, context menu,
  refresh assume library titles); `emby-scroller` yes (arrows, wheel, drag, TV focus), activated by jellyfin-web from the
  `is` attribute, native fallback with a visible bar if it is not.
- Without Home Screen Sections: separate row of titles outside the library (`StandaloneRow`, off on a new installation,
  kept by an update: `MigrateStandaloneRow`); only the titles found from the tastes (`ExternalRec.HomeRow`: without those
  of the lists of the moment, source `ExternalRec.ListSource`), at the main section's size. The maintainer's choice: HSS
  is the real form of the home; the page warns at the top when it is missing.
- Titles outside the library exist only in the web client (script); the TV apps see only the library.
- jellyfin-web announces itself in its session as `Jellyfin Web` (`apphost.js`, `appName`) with the version of its own
  `package.json` (`appVersion`), not the server's; an app embedding it (desktop, Android) gives its own name. A web
  client of an older Jellyfin (a `jellyfin-web` package or web folder not updated with the server) leaves the Home
  Screen Sections rows empty while the preview is full (HSS « cardBuilder is undefined », issue #292 and HSS #112):
  `CompatibilityGuard.WebClient` reads `ISessionManager.Sessions` (`Client`, `ApplicationVersion`, present in 12.2) when
  the Status tab asks, and fails its check for a minor version older than the server's.
- Media Bar Enhanced (CodeDevMLH, assembly `Jellyfin.Plugin.MediaBarEnhanced`): uses Reco+ only if its « Personalized
  Recommendations » option (`UseRecommendations`) is on (`/Movies/Recommendations`, `/Users/{id}/Suggestions`); library
  only; checked in a real browser (`eco` variant). IAmParadox27's bar (`Jellyfin.Plugin.MediaBar`) is another plugin,
  without that option nor calls to these routes. Media Bar Enhanced 3.12 inserts a title's name (without a logo) and
  genres as HTML (`innerHTML`; the overview goes through `textContent`): a script placed in the metadata runs there
  (found by the test's trapped library, 2026-11-30; report to the project: by the maintainer's hand). The test attributes
  a script run on the home by reloading without its scripts.
- Jellyfin Enhanced: cards and Seerr detail page reused if it is present and linked to Seerr; otherwise Reco+ cards.
  Since 1.7.0, the Reco+ cards show right away (the server sends everything) and each is replaced at its place as soon as
  its Jellyfin Enhanced detail arrives (`upgradeCards`, 8 at a time, details kept 10 minutes): before, the row waited for
  every detail (a few seconds). A title released meanwhile leaves its place to the next library card. Since 12.17, its
  Seerr module is loaded only on its pages: `client.js` asks for it through its public loader
  (`JE.loader.ensure(['seerr-api', 'seerr'])`, once). The integration test checks it in a real browser.

## Jellyfin versions

- At each session, before anything else: latest Jellyfin version (GitHub releases, NuGet packages, Docker images), its
  release notes, and a compatibility update if it goes beyond `TestedTo`; likewise for the plugins and services used
  (table below): release notes, and integration test (`integration.yml`) with their latest version.
- Compatibility window: the last 3 minor versions of Jellyfin, written once in `compat.json`. `python tools/compat.py
  check` (CI) checks each place that repeats it (csproj, `meta.json`, `Plugin.TestedFrom` / `TestedTo`, README fr/en, `CLAUDE.md`,
  these notes, ABI of the first entry of `manifest.json`); `set 12.3 12.5` rewrites them all; `latest` (workflow
  `jellyfin-watch.yml`, every Monday) fails when a newer minor version comes out, with the steps to follow. A new place
  that cites the window = one more rule in `RULES`. A new version comes in, the oldest goes out: `JellyfinVersion` (hence
  `targetAbi`) goes up, its fallback paths and tests go, the changelog says « requires Jellyfin ≥ … ». The old entries of
  `manifest.json` stay: an older server keeps the latest Reco+ version that suits it. A new major (plugin ABI) opens a new
  line of versions.
- Followed (last check 2026-12-31; locked versions of the tests: `tests/integration/versions.json`):

  | Project | What Reco+ uses of it | Version |
  |---|---|---|
  | Jellyfin | plugin API, database (`UserData`), controllers | 12.4 |
  | Home Screen Sections (+ File Transformation, Plugin Pages) | reflection: `RegisterSection`, `GetUserSettings`, `UpdateUserSettings`, `SectionSettings`, `ModularHomeSettings.json` | 3.0.4.0 (3.0.3.0, 3.0.3.0) |
  | Jellyfin Enhanced | `hidden-content.json`, `reviews.json`, cards and Seerr proxy on the client side | 12.20.0.0 |
  | Playback Reporting | SQLite database `PlaybackActivity` | v19 |
  | Media Bar Enhanced (CodeDevMLH; not to be confused with IAmParadox27's bar, without this option) | « Personalized Recommendations » option: `/Movies/Recommendations`, `/Users/{id}/Suggestions` | 3.15.0.0 |
  | Seerr | API v1 (requests, watchlists, discovery, detail pages) | v3.5.2 |
- Integration test: third-party plugins and Seerr at the locked versions of `tests/integration/versions.json` on PRs and
  pushes (a new version of another project does not break an unrelated PR), the latest on Mondays and by hand
  (`LATEST`), the run's summary saying which locks are outdated; everything goes through `tests/integration/fetch.sh`
  (spaced retries: a GitHub 502 made a run fail). Raising a lock = a PR, after a green Monday run.
- `Plugin.TestedFrom` / `TestedTo`: tested range (warning outside the range). `targetAbi` and the packages stay on the
  oldest (`JellyfinVersion` of the csproj); CI also builds against the latest 12.x packages.
- New Jellyfin version: read its release notes (API, database, plugin changes), CI green against its packages, hook
  points green on a real server, then widen `TestedTo` (README, badge).

## Traps specific to one component

Each is commented next to its code, and most have their test: computation request kept during a full computation
(`RecoWorker`, `_dueAll`), `index.html` rewritten without a stale cache (`ScriptInjection`), HSS accounts' choices
modified only for those who saved theirs (`EditSavedUsers`), jsdom windows closed at the end of each test (`track`,
`harness.mjs`), a fragment's scripts re-inserted in jsdom (`userpage.test.mjs`), default of a numeric field compatible
with its step (`configpage.test.mjs`). Only one has no place in the code: a jsdom test that depends on a timer (log read
again every 2 s) becomes unstable if the page slows down; keep the page's recomputations cheap (elements cached, nothing
to redo when nothing changes).

## Detail of the conventions and tooling

The rules are in `CLAUDE.md`; what follows gives their detail and the names to know.

### Translation

- Translation (`Texts`, `french.json`, `german.json`, `spanish.json` in the engine): the English text is the key (source
  language since 1.8.0), each file its translation; a text missing from a dictionary falls back to English (`Texts.T`,
  and `RecoPlus/I18n` sends the page the completed dictionary, empty in English). A new text is translated into the
  three languages (test `FrenchGermanAndSpanishCoverEveryTextWithTheSamePlaceholders`). A context after « | » for two
  texts English writes alike (`on` / `on|feminine`: activé / activée; `English|endonym`: the language's name in itself),
  removed in English by `Texts.T` and by `t()` / `tr()` on the page side. A French key from 1.7 (packed message stored by
  an old version): read back through the reverse of `french.json` (`Texts.KeyOf`). The code no longer has a French key,
  except the French words that are data (`DATA` of `tools/i18n.py`: row identifiers, 1.x titles read back by the
  migrations); the inventory fails otherwise (CI). Page: decimal comma and « 50 % » outside English (`comma()`), quotes
  specific to each language (`quote`). Tone: formal address in the page (Sie, usted), informal in the home rows (du,
  tú). `UiLanguage` languages added at the end of the enumeration (stable stored values).
  - A displayed text goes through `Texts.Pack` (message with `{0}` parameters, rendered later in the reader's language;
    `Texts.Pack("text")` without a parameter marks a plain text), `Texts.T` (rendered right away), `Texts.Translatable`
    (a parameter to translate too); never `$"…"` nor a concatenation for a displayed text.
  - A state or an error kept in memory stays packed; it is rendered at the boundary: the controllers (`RecoControllerBase`: `L`, `Msg`,
    language = the plugin's setting, otherwise `?lang=`, otherwise Accept-Language, otherwise the server's),
    notifications and activity log (the server's language), server logs (English, `Render(…, "en")`).
  - On the page side: `t('…')` / `tf('…', x)` for each text built, `translateDom` for the static HTML; each API call
    carries `lang`. On the home side: texts provided by `RecoPlus/Extended` (`texts`).
  - The tests check that each text (C# sources, page, engine labels) has its translation, with the same parameters. Data
    (title, TMDb genre) is never translated. Line to ignore: an `i18n:skip` comment.
  - No « .fr. » in a resource's name: MSBuild would make it a satellite assembly (hence `french.json`).

### Code

- `TreatWarningsAsErrors`: beware of `cref`s ambiguous between overloads. A method is not named after a type it returns
  (`BuildCalibrationOptions`, not `CalibrationOptions`). The log masks what looks like a secret.
- Parallel computation: only the time slot is specific to the thread (`ctx.Fork()`).

- TMDb key « movie:123 » (or « tmdb:movie:123 »): always `Exploration.TryTmdbKey` (invariant read, kind checked,
  malformed key ignored), never a hand-made `Split(':')`. Bootstrap by account: `BootstrapByAccount`.
- **Factor intelligently, everywhere** (C#, JavaScript, CSS, Python, tests, workflows; the maintainer's rule): the same
  idea written twice becomes a shared function, variable, class or rule; a repeated value (colour, margin, threshold,
  list) has a single name. Without falling into needless abstraction: factor what changes together, not what looks
  alike by chance. Before writing, look for what exists (`grep`); when reading a file again, remove dead code (CSS
  classes, functions, settings without a reader). **Checked by CI**: jscpd (`.jscpd.json`, the whole repository, tests
  and workflows included) fails as soon as a block is repeated; the answer is to factor, never to raise the threshold.
  Only exception: a frozen copy kept on purpose as a reference (`Legacy140.cs`, 1.4.0 allocation), ignored by name. To
  run before each delivery: `npm run -s duplicates`. What already exists and is reused: the
  plugin's JSON files `Data/JsonFile` (atomic write, bounded read), per-account ledgers written later
  `Data/PerUserFile<T>`, accounts' choices in HSS `EditSavedUsers` / `UserSettingsApi` / `SaveTable`, page controls
  `control()`, browser storage `stored` / `store` / `storedIds`, typed numbers `numberOf`, an integration run's report
  `sim.publish` / `sim.problem_lines`, jsdom tests `harness.mjs` (`test`, `wait`, `finish`, `repoText`), XML
  configuration of the tests `ConfigXml`.
- A single source of truth: sections (`PluginConfiguration.Sections()` / `Section(row)`, default sections
  `HomeSection.Presets`, lists `HomeRows.ListRows`), titles (`HomeScreenSectionsIntegration.DisplayTitle` /
  `DefaultTitle`), a row's settings = its section's (`SourceOf` / `KindOf` / `RowSizeOf` / `RowOn`); no `switch` per
  preset section identifier in the computation: a section is recognized by its settings (only the default titles and
  HSS's historical identifiers — halves `Films` and `Series` of the rest, methods — depend on them). Before writing a
  list, a `switch` per row or a small utility, look for whether it already exists (`grep`); two copies of the same
  computation = factor it.
- Jellyfin API: only calls already used in the plugin (copy the existing use) or checked in the sources of the oldest
  supported version. Partial compilation does not see a Jellyfin member that does not exist (`IUserManager.Users` does
  not exist: `GetUsers()`). Reflection on another plugin: checked in its sources, and protected (targeted
  `try`/`catch`, nothing if the shape is not the expected one).
- Checks, all of them, before delivering: engine tests (local project, `RECOPLUS_ROOT` pointing at the repository),
  jsdom tests (`client`, `configpage`), the plugin's Roslyn diagnostics compared with the base, `golden.py` regenerated
  then the parity tests, version consistency (csproj, `meta.json`, `manifest.json`), translations, fr/en docs,
  `CLAUDE.md` and these notes; integration test green on the PR, and its report read (relevance of each row, outside the
  library included).
- The test project references `Jellyfin.Controller` and `Jellyfin.Model` (the plugin compiles them without copying them)
  and sees the plugin's `internal` members (`InternalsVisibleTo`): the configuration and the computation's static
  functions are tested directly (`RowSwitchTests`).

### Delivery (tooling)

- Everything goes through `main` (no development branch): a working branch from an up-to-date `origin/main`, PR, CI and
  integration test green (loop `gh pr checks` without `watch`; failure: `gh run view --log-failed`), report read, merge
  `--rebase`. A fix after a push = one more commit on the same branch before merging.
- README and wiki screenshots (`assets/screenshots/`): redone by `integration.yml` after each publication (`gate` job:
  only if `assets/screenshots/VERSION` is not the latest release), a direct bot commit on `main`. By hand: push a `sim-*`
  branch (`SIM_SHOTS`, artifact `integration-12.4-eco`, folder `shots/`).
