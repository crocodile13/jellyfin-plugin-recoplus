# Reco+ — working rules

Jellyfin plugin 12.2 to 12.4 (.NET 10; built against 12.2, CI also builds against the latest 12.x packages):
precomputed personal recommendations that replace Jellyfin's, home rows of Home Screen Sections (HSS), titles outside
the library through Seerr (extended mode), calibration on the history. Maintainer: crocodile13.

**Public repository**: everything that goes out is public (files, commits and their addresses, PRs, wiki, releases,
artifacts, CI logs): no personal or private information (real name, e-mail, address, machine name, personal path), no
real viewing data, no secret; the maintainer is named crocodile13 or « the maintainer » there. Checked by CI
(`tools/privacy.py`, tested by `tools/test_privacy.py`): private words of the `PRIVACY_WORDS` secret, key patterns,
tokens, e-mail addresses and personal paths, masked addresses of the commits.

## What goes where

This file keeps only what holds for the whole project and whose omission would cause a mistake. Before adding a line:
« is it true everywhere, and would forgetting it make me wrong? » Otherwise it goes elsewhere:

| What | Where |
|---|---|
| What can be checked automatically | a test, a lint, CI (here at most one line naming it) |
| The rules of the code and what checks each | `docs/code-charter.md` (a rule without a check is marked « not yet » there) |
| What must hold at the time of acting (command, change of a file) | a Claude Code hook: `tools/hooks.py` (`.claude/settings.json`), a block or the domain's reminder |
| The why of a piece of code, a local trap | a comment right next to the code |
| Detail of the engine, the sections, the page, the neighbouring plugins, reference measures | `docs/notes-dev.md`, read before touching them |
| What an administrator or a user must know | the wiki (fr and en, in the first person) |
| History: versions, issues, what changed when | `CHANGELOG.md` and git |
| The maintainer's preferences and decisions, what is left to do | the assistant's memories and its task tree |

A trap met becomes a check first, otherwise a comment near the code; it comes here only if it touches the way of
working everywhere. The periodic audit (memories, this file, the notes) removes what a check now covers and what no
longer matches the code.

## Code map

- `src/RecoPlus.Engine/`: pure engine, without a Jellyfin dependency, testable alone (signals, score, ranking, sections,
  allocation of the rows, lists of the moment, exploration, calibration, history rules, settings, texts and
  translations).
- `src/Jellyfin.Plugin.RecoPlus/`: integration — `Service/` (computation, data), `Integration/` (HSS and other plugins by
  reflection, home script, compatibility guard, missing plugins, users page policy), `Seerr/`, `Data/` (the plugin's
  files), `Api/` (routes), `Configuration/` (settings, migrations), `Web/` (settings page and home script
  generated from their modules, users page).
- `tests/RecoPlus.Tests/` (xUnit), `tests/client/` (jsdom), `tests/integration/` (real Jellyfin in Docker, `sim.py`,
  browser), `prototype/` (reference Python engine, 1e-9 parity through `golden.json`), `tools/` (compatibility,
  privacy, release notes, PR check, export, size budgets, page build), `assets/`, `docs/notes-dev.md`.
- The detail of each file, of the computation, the calibration, the page and the facts checked in the other plugins:
  `docs/notes-dev.md`.

## Commands

```
./build.sh                                                     # tests, build, package (.NET 10 SDK)
dotnet test tests/RecoPlus.Tests -c Release
npm ci --ignore-scripts                                        # jsdom, ESLint, jscpd, esbuild (package-lock.json)
cd tests/client && for f in *.test.mjs; do node "$f" || break; done
node tests/client/page-dependencies.check.mjs                  # long: greying vs a reloaded page, map docs/page-dependencies.md
npm run -s lint                                                # unused or undefined names (ESLint)
python3 tools/web.py build                                     # settings page and home script: generated from Web/configPage/ and Web/client/ (ES modules)
TEST_ONLY='^country' node configpage.test.mjs                  # only the tests whose name matches
npm run -s duplicates                                          # repeated code (CI fails if there is any)
cd prototype && python golden.py ../tests/RecoPlus.Tests/golden.json
cd tools/reco-export && python test_reco_export.py
python3 tools/compat.py check                                  # Jellyfin window everywhere it is repeated
python3 tools/privacy.py "origin/main..HEAD"                   # nothing personal (PRIVACY_WORDS for the private words)
git config core.hooksPath .githooks                            # once per clone: commit refused if it would publish something personal or grow a listed file
git config merge.health.driver "python3 tools/health.py merge %O %A %B"   # once per clone: size budgets merged by git (.gitattributes)
python3 tools/changelog.py collect                             # « Changelog: » lines of the PRs merged since the release
python3 -W error tools/test_hooks.py                           # hooks: blocking rules and reminders per domain
python3 tools/english.py check                                 # every comment in English
python3 tools/i18n.py sort                                     # translation dictionaries in key order (tested): after adding texts
python3 tools/leftovers.py check                               # names quoted in the docs, CSS classes, doc comments left behind
python3 tools/health.py check                                  # sizes: 600 lines per file, 80 per function, a list that only shrinks
```

Without NuGet access: the engine and the tests build with a local project referencing `RecoPlus.Engine.csproj` and a
small xUnit stand-in (`[Fact]`, `Assert`); the plugin's code is checked by partial Roslyn compilation, comparing the
diagnostics before and after. The real build is CI's.

## Delivery

- Everything goes through `main`, without a development branch: a branch from an up-to-date `origin/main`, one PR per
  subject (pushed early so that the integration runs during the rest), CI and integration green, report read, the PR's
  alerts checked **in a separate step**, then merge `--rebase` (the merge hook also runs the fast checks on the PR
  rebased onto today's main). A fix after a push = one more commit on the branch.
- The repository only accepts rebase merges and force-push is refused to me: a PR branch behind `main` is never brought
  up to date by merging `main` (the merge commit prevents the rebase); rebase it locally, and if it was already pushed,
  push it under a new name, replacing the PR.
- **Version numbers** `1.MINOR.PATCH.0` (Jellyfin's catalogue expects four numbers, the last stays 0): patch = a defect
  fixed, nothing new visible; minor = a feature or a visible change, the update keeps the settings and the home screen;
  major = only a real break (new Jellyfin plugin interface, a setting dropped without carrying it over). A published
  version = a consistent whole: intermediate PRs are merged without a version, a fix that bothers users goes out right
  away. No public pre-release (trials: `sim-*` branches and PRs). A published version is never changed.
- **Bumping a version**: `Version`, `AssemblyVersion`, `FileVersion` of the csproj, then `python3 tools/web.py build`
  (the settings page carries the version); `meta.json` (version, catalogue text); in `CHANGELOG.md`, « Unreleased » renamed `## [1.x.y] - YYYY-MM-DD` (sentence « Jellyfin A to B. summary » on
  top), its comparison reference at the bottom, an empty « Unreleased » above. **`manifest.json` is never touched**
  (except to withdraw a version, below): publishing (`release.yml`, after a green CI on `main`) adds the entry once the
  zip is published. CI checks the format, the catalogue (`tools/catalogue.py`: order, address of its own release,
  no entry added or changed by hand) and the dated section (`tools/changelog.py check`). Before publishing: a full review of the plugin, not
  only of the changes.
- **Defect in a published version**: by default, a patch `1.x.(y+1)` published as soon as possible, without touching the
  catalogue. **Withdrawal** only if the version really breaks (data loss, server that no longer starts, empty home for
  everyone, security flaw) and the fix cannot go out right away: a PR `fix(release): withdraw 1.x.y from the catalogue`
  removes only its entry from `manifest.json` (servers that have it keep it, a new installation takes the previous one),
  its GitHub release stays (immutable), the fix says so in its Upgrading section. Publishing is decided by the existence
  of the release, not by the catalogue: a withdrawal republishes nothing.
- **Release notes** ([Keep a Changelog](https://keepachangelog.com/en/1.1.0/)): « Unreleased » filled from the
  `Changelog:` lines of the merged PRs (`tools/changelog.py collect`, read again), dated versions, sections Added /
  Changed / Fixed / Security / Upgrading, comparison references. The GitHub release (« Reco+ 1.x.y ») takes its version's
  section (`tools/changelog.py notes`); the catalogue text (`meta.json`, Markdown rendered by Jellyfin) is short:
  « 1.MINOR.PATCH (Jellyfin A to B): » and the summary, 3 to 6 points, « Settings are kept » and the notes' link, about
  80 words. Written for the administrator: what they see, not how it is done.
- **Tone of everything published** (notes, catalogue, README, wiki, PRs): neutral and professional, without emojis or
  effects.
- **Badges** (shields.io, full English alt text, no service that collects): a badge = a useful fact at a glance that
  nothing else at the same place says (neither the title nor a GitHub label), three at most, only at the top of the
  README and of a release's notes (Jellyfin window, a status that distinguishes a release). Colours with a fixed meaning,
  the same as the interface: Jellyfin blue `00a4dc` compatibility, blue information, green good state or step, orange
  caution (same meaning as the « experimental » badge), grey absence. The 1.0.x are pre-releases « (development
  build) », 1.1.0 carries « first grouped release ».
- **Naming of PRs and commits** ([Conventional Commits](https://www.conventionalcommits.org/)): `type(scope): summary` in
  English, lowercase after the colon, 72 characters at most; types and scopes from the list of `tools/pr_check.py`
  (CONTRIBUTING and the PR template repeat it: change them together). The description ends with `Changelog: …` (a
  sentence for the administrator) or `Changelog: none`, required when `src/` changes. Checked by
  `.github/workflows/pr.yml`, which sets the type's label (a single source: `.github/labels.json`, `tools/labels.py`
  check in CI, `sync` aligns the repository's labels); bots exempted, an outside contributor only warned. GitHub
  milestone of the version (`1.x.y`) on each PR that goes into a version.
  Author: `crocodile13 <134718087+crocodile13@users.noreply.github.com>`.
- **Others' PRs**: outside contributors checked by CI, approved and merged **by the maintainer only** (never by me,
  unless explicitly asked). Dependabot: I check (CI green, same number of tests, integration green if `src/` changes; a
  dependency provided by Jellyfin never goes beyond its version), I merge the sound ones, I close the others with the
  reason and prevent their return in `dependabot.yml`. I never comment on an issue or a discussion.
- **A reported defect is reproduced before anyone is asked anything** (local Docker or a `sim-*` branch with the
  reporter's setup): the people who report are helping; a draft reply asks them to act only on a reproduced cause, and
  says plainly when it could not be reproduced.
- **Security alerts** (CodeQL, AI analysis, Dependabot, secrets): looked at in each session and on each PR, fixed in the
  code; a real false alarm is dismissed by the maintainer (I give the command), never by me.
- README and wiki screenshots (`assets/screenshots/`): redone by the bot after each publication; opened and read before
  being cited or committed.

## Conventions

- **English by default for everything** (the maintainer's decision, 2026-12-08): code, comments and XML docs (full
  sentences), test names, documentation, files, commits, PRs, release notes, logs, catalogue. French is a translation
  (interface, README.fr, French wiki). Every comment of the code is in English (checked by
  `tools/english.py`). Interface: English, French, German, Spanish.
- **Translation**: the English text is the key of `french.json`, `german.json`, `spanish.json` (engine); a new text is
  translated into the three (test), with the same parameters. Two texts English writes alike and French does not
  (agreement): a context after « | » (`on|feminine`), removed on display in English. A French key of 1.7 still found
  (stored data) is read back through the reverse of `french.json`. A displayed text goes through `Texts.Pack` /
  `Texts.T` / `Texts.Translatable`, never `$"…"` nor a concatenation; a state kept in memory stays packed and is
  rendered at the boundary (controller, notifications, logs in English). Page: `t()` / `tf()`, `translateDom`. Data
  (title, genre) is never translated. No language code (« .fr. », « .de. ») in a resource's name (MSBuild would make it
  a satellite assembly).
- `TreatWarningsAsErrors`: a warning breaks CI. In the `Jellyfin.Plugin.RecoPlus` namespace, `using RecoPlus.Engine;`
  (otherwise CS0234). A method is not named after a type it returns.
- **Secrets**: a separate store, bound to the address they were typed for (never from a value of the request), never in
  clear in the code, the configuration, the logs or the interface (the last 4 characters at most).
- **Engine**: continuous automatic values (√n, log, interpolation) rather than steps; every novelty measured
  (calibration, cross-validation by accounts, bench) before setting its default — without a proven gain, off or
  neutral, and marked « experimental » on the page; never « more relevant » without a measure; deterministic (same
  inputs, same lists); a change of the computation is made in the prototype too (`golden.json`, 1e-9 parity).
- **Parallel computation**: one `Context` per thread (`ctx.Fork()`), nothing modifiable shared between accounts, the
  Jellyfin and HSS calls before the loop. **Memory bounded everywhere** (indexes, caches, every cache per setting).
- **The outside is hostile** (Seerr, TMDb, other plugins, metadata, requests, files): timeouts, circuit breaker, size
  bounds before reading, types and formats checked, regular expressions with bounded quantifiers and a timeout, never
  HTML inserted as is (`textContent`), no redirect followed for a request that carries a secret.
- **Workflows**: never `${{ … }}` pasted into a `run:` script (go through `env:`); a value read from a file of the
  repository is checked before use; actions pinned by SHA.

## Interface (settings page, users page, home script)

- **Jellyfin's style first**: its components, classes and theme variables; our CSS only does the layout, prefixed, in
  flat CSS; no hard-coded colour except a fallback; never another plugin's CSS. Its legacy components behave like its
  current dashboard (MUI): for example the focus shown from the keyboard only.
- **One form per kind of setting**: checkbox (positive label), drop-down list (first option = default, visible label),
  slider for a share or a strength (value shown), numeric field with a unit for a number, sorted token field for
  several values. The same vocabulary everywhere; « section » for what is set, « row » for what the home screen shows.
- **Without effect**: greyed and disabled with the reason (hidden only when it has no meaning in the chosen form, and it
  reappears right under that choice). **Experimental**: badge and reason (`EXPERIMENTAL` list), hidden outside
  « Experimental mode » (checkbox of the Diagnosis box, a browser setting). The value is always kept.
- Hover help: the concrete effect first, then default, bounds, what makes it without effect. References by tab and
  exact title; a setting renamed or moved: look for its old name everywhere (help texts, reasons, users page, wiki).
- Three levels (basic, advanced, expert); a hidden setting keeps its value. Saving without changing anything changes no
  value; a field is never rewritten while typing; a translation is never frozen in data.
- Accessibility: accessible name, AA contrast, everything by keyboard. No overlap (checked on screenshots, common screen
  and phone). Before an interface redesign: present the plan to the maintainer and wait for their agreement.
- A removed setting is migrated (`Plugin.Migrate`) then deleted; an update never loses a setting (old nullable property
  read once, a test on a real XML of the old version); a new setting defaults to the behaviour from before, unless the
  maintainer decides otherwise (then: new installation only, `fresh`).
- Detail of the page, of the charter and of the section cards: `docs/notes-dev.md`.

## Tests

- **Every new behaviour has its test** (engine: xUnit; page and script: jsdom), including without Seerr, without HSS and
  in English; each setting has a test that shows its effect, on against off. Tests without `[Theory]`.
- **A defect found has its regression test**, which fails without the fix; then look for the same pattern elsewhere.
- **A change or a removal updates, in the same commit, every test that touches it** (xUnit, jsdom, integration, tools,
  workflows: look for each identifier, class, route, text or setting); a test that became useless (behaviour gone, can
  no longer fail) is rewritten or removed.
- **A browser test does what a user does**: leave the page and come back, scroll each row to the end, reach everything
  by keyboard, promise nothing on a click without effect, the same page on a phone (`browser.journey`,
  `browser.phone`). Loading and counting is not enough.
- **Each number of the report has its bound**: out of bounds, it is a problem that fails the run. **Contract with
  jellyfin-web**: an element carrying the classes of a Jellyfin component supports what jellyfin-web calls on it.
- A test imitates real use (typing character by character, real duration of a play, real update: install, use,
  replace, restart), otherwise it misses the defect. Screenshots, tests and examples use only the fictional accounts
  of the integration test, never real data, even received from the maintainer.
- An error noticed is always judged (known errors attributed one by one, never a counter that rises in green); a test
  that cannot prove what it claims says so in the report. Check a structure, not a word in a text.
- Each integration report is read in full (relevance of each row, numbers against their bounds, screenshots).

## Clean work

- **Cut by concept**: each module, class and function stands for a concept of the domain and owns its data; a cut that
  needs many parameters or a positional unpacking is in the wrong place. **Bounded size** (`tools/health.py`, CI) is
  the safety net, never the goal: a code file at most 600 lines, a function at most 80; today's offenders are listed
  (`.github/health.json`) and may only shrink.
- **Factor** what changes together (code, CSS, Python, tests, workflows), without needless abstraction; a repeated value
  has a single name; remove dead code. Checked by jscpd (factor, never raise the threshold; the only named exception:
  `Legacy140.cs`).
- **A single source of truth** (sections, titles, a row's settings, Jellyfin window `compat.json`); no `switch` per
  preset section identifier in the computation; before writing a utility, look for whether it exists.
- **Jellyfin API**: only calls already used or checked in the sources of the oldest supported version; reflection on
  another plugin checked in its sources and protected (targeted `try`/`catch`).
- **Before delivering**: engine tests, jsdom, jscpd, `golden.py` and parity if the computation changes, version
  consistency, translations, wiki fr/en if a behaviour, a defect or a setting changes, this file and `docs/notes-dev.md`
  if they no longer match; integration green and report read. Never announce done, published or tested without having
  checked it.

## Jellyfin versions

- In each session, before the rest: latest version of Jellyfin (releases, NuGet, Docker) and of each followed project,
  their release notes; compatibility update if needed.
- Window: the last 3 minor versions, written once in `compat.json`; `tools/compat.py check` (CI) checks each place that
  repeats it, `set A B` rewrites them, `latest` (every Monday) fails when a newer minor version comes out. A minor
  version comes in, the oldest goes out (`JellyfinVersion` hence `targetAbi` goes up, its fallbacks and tests go); a
  new major opens a new line of versions. The old catalogue entries stay.
- Third-party plugins and Seerr of the integration test: locked versions (`tests/integration/versions.json`) on PRs,
  the latest on Mondays; a lock goes up through a PR after a green Monday.
- Table of the followed versions and detailed procedure: `docs/notes-dev.md`.

## General rules (mistakes already made)

- Removing a step or making it conditional: look for who consumed its outputs. Changing the source of a piece of data:
  read again what was implicitly added to it.
- A cache says exactly what invalidates it; never a cache on a modifiable object without a content key.
- Nothing at startup (constructor, migration) throws on stored data (`TryParse`, bounds consistent with the type).
- Two linked conditions: test only one and say which (testing them together hides a dead branch).
- Each file written: a lock covering preparation, writing and renaming; list every caller. Forgetting a piece of
  personal data is written right away. A write that fails warns (alert). Before asserting « protected », read again
  the exact code of each call.
- A value that repeats a source of truth is computed from it, never hard-coded.

## Traps of the way of working

- `pkill -f pattern` and `pgrep -f pattern` also see the shell whose command line contains the pattern (a wait loop
  never ends, a clean-up kills itself): target a PID.
- The permission check refuses some actions on GitHub (deleting references, secrets): do not work around it, give the
  command to the maintainer.
- Immutable releases: a published tag no longer moves, nor does the history it contains.
- A running test suite reads the files of the working copy: do not switch branches in it before it ends.
- GitHub merges without the local merge driver: two PRs that both touch `.github/health.json` conflict there; the
  second is rebased locally (where the driver merges the list) and pushed under a new name.
