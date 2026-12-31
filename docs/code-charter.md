# Code charter

The rules the code of Reco+ follows, each with what checks it. A rule nothing checks is a wish: those are marked
**not yet**, with the item that will check them. When a rule changes, its check changes in the same pull request.

Legend: **checked** (CI, a test or a hook fails or warns by itself), **partly** (some cases checked), **not yet**.

## Structure and size

| Rule | Check |
|---|---|
| Cut by concept: each module, class and function stands for a concept of the domain and owns its data; a cut that needs many parameters or a positional unpacking is in the wrong place. The size budget below is the safety net, never the goal. | review (a refactoring is explained by its design reason, not by its numbers) |
| A code file holds at most 600 lines, a function at most 80. Today's offenders are listed and may only shrink. | **checked**: `tools/health.py check` (CI, and the git pre-commit hook refuses the commit); the hook says "split before adding" before an edit of an over-budget file |
| One domain per file; a file that mixes domains is split, not extended. | **partly**: size budget; the settings page and the home script are one ES module per domain (`Web/configPage/`, `Web/client/`), the computation one file per domain (`Service/RecoService.*.cs`) |
| No dead code, no ghost setting: what is removed leaves no caller, no translation, no test. | **partly**: unused translations fail CI (`tools/i18n.py`); a name the documentation quotes and that is gone, an unused CSS class, a doc comment without its member fail CI (`tools/leftovers.py`); unused names in the page modules and the jsdom tests fail CI (ESLint); linters for the rest: **not yet** (ESLint beyond them, ruff, .NET analyzers) |

## One source of truth

| Rule | Check |
|---|---|
| A fact is written once: the Jellyfin window (`compat.json`), the sections, the titles, a translation key. | **checked** for the window (`tools/compat.py`), translations (`tools/i18n.py`), repeated code (jscpd) |
| A setting is defined once (type, bounds, default). | **not yet**: today in C# and again in the page; one definition served to the page is planned |
| A value derived from another is computed from it, never hard-coded. | review |

## State and dependencies

| Rule | Check |
|---|---|
| Shared state has one owner; others change it only through the owner's functions. | **partly**: enforced by the language in the settings page (ES modules: an import cannot be reassigned); by convention elsewhere |
| What depends on what is derived from the code (signals), never listed by hand; a change refreshes only what depends on it, the rest is updated in place. | **checked**: greying of the common settings runs on signals, section cards are rebuilt from what they show (#258); `tests/client/page-dependencies.check.mjs` (own CI job) changes every setting a greying rule reads and compares the page with one loaded with the same settings, and keeps the map `docs/page-dependencies.md` up to date |
| A cache says what invalidates it; memory is bounded everywhere. | review |

## The outside is hostile

| Rule | Check |
|---|---|
| Seerr, TMDb, other plugins, metadata, requests and files: timeouts, size bounds before reading, types and formats checked, bounded regular expressions, no redirect followed with a secret. | **partly**: CodeQL; integration with a malicious Seerr, hostile metadata and damaged plugin files; regular expressions checked by `RegexRulesTests` (each generated at build time, bounded or with a timeout) |
| Text from outside is inserted as text (`textContent`), never as HTML. | **checked**: `tests/client/web.test.mjs` reads every page and script of `Web/` (no `innerHTML` other than emptying, no other HTML parsing); integration shows hostile titles on screen |
| Nothing at startup throws on stored data; an update never loses a setting. | **checked**: upgrade tests from every published series, migration tests on real XML of older versions |

## Correctness

| Rule | Check |
|---|---|
| The engine is deterministic (same inputs, same lists) and the Python prototype computes the same (1e-9). | **checked**: `golden.py` and the C# parity tests (CI) |
| Every behavior has a test; every defect found has a test that fails without its fix. | review (the fix is shown failing before it is committed) |
| A test acts as a user (type, scroll, leave and come back, phone); a test that cannot prove its claim says so. | **partly**: browser journeys and the gallery in integration |
| Two linked conditions: test one, say which. Errors filtered (`catch … when`), never swallowed wholesale; a boundary that contains any fault of the plugin says so (`Faults.Contained`). | errors: **checked** (`CatchRulesTests`: a catch of every exception filters or throws again); linked conditions: review |

## Performance

| Rule | Check |
|---|---|
| An optimization is kept only with a measured gain (before/after, same conditions); otherwise reverted. | review (numbers in the pull request) |
| The full computation stays within its bounds (time, memory) on the bench. | **checked**: integration bench |

## Language, naming, comments

| Rule | Check |
|---|---|
| English everywhere (code, comments, tests, docs, commits); French is a translation. | **checked**: comments (`tools/english.py`, domains still pending listed), interface texts (`tools/i18n.py`), commits and PRs (`tools/pr_check.py`) |
| A comment says why, next to the code it explains; no comment that repeats the code. | review |
| A method is not named after a type it returns; names say what, not how. | review; analyzers: **not yet** |

## Style and dependencies

| Rule | Check |
|---|---|
| Warnings are errors (C#); nullable references enabled. | **checked**: build |
| One style per language, applied by a tool. | **partly**: ESLint (pinned, `eslint.config.mjs`) checks names in the page modules and jsdom tests; **not yet**: style rules, ruff, `.editorconfig` with the .NET code style in the build |
| Every dependency pinned and watched. | **checked**: actions by SHA (zizmor); NuGet, npm (`package-lock.json`: jsdom, ESLint, jscpd, esbuild) and pip (`tests/integration/requirements.txt`: Playwright) watched by Dependabot |

## Security and privacy

| Rule | Check |
|---|---|
| Secrets in their own store, bound to the address they were typed for, never shown (last 4 characters at most). | review; CodeQL |
| What Reco+ keeps per account is forgotten with the account and erasable, on disk right away. | **checked**: `AccountData` lists every per-account store; `web.test.mjs` checks the page offers exactly its kinds |
| Nothing personal or private in anything published. | **checked**: `tools/privacy.py` (CI), git pre-commit hook |

## Interface

| Rule | Check |
|---|---|
| Jellyfin's components and theme first; our CSS is layout only. | **partly**: `tests/client/charter.test.mjs` (a colour in our CSS only as the fallback of a theme variable, both pages); the rest by review |
| Jellyfin's legacy components behave like its current dashboard (MUI): focus shown from the keyboard only. | **partly**: browser check `browser.sticky_focus` (integration) for the buttons; the other components: review planned (U3) |
| A box explains itself in two sentences at most (the paragraph under its title), in every language. | **checked**: `tests/client/charter.test.mjs` |
| The accent colour is kept for the main action: one accent button per box at most. | **checked**: `tests/client/charter.test.mjs` (both pages) |
| A setting without effect is greyed with its reason; an experimental one carries its badge. | **partly**: jsdom tests per rule; generated tests per dependency **not yet** |
| Accessible names, AA contrast, everything by keyboard. | **partly**: integration runs axe-core (WCAG 2.1 A and AA) on every tab of the settings page, serious and critical violations fail, and keyboard journeys; **not yet**: the users page, moderate violations, axe pinned locally (loaded from a CDN, a failed load is only reported) |
| No overlap, nothing wider than a phone screen. | **checked**: the gallery (sim branches) |
