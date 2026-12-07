<!-- Title: `type(scope): summary`, in English, lower case after the colon, 72 characters at most.
     Types: feat, fix, perf, security, refactor, test, ci, docs, build, chore.
     Scopes: engine, home, config-page, user-page, seerr, hss, lists, calibration, i18n, integration, ci, release, docs, deps, repo.
     Example: fix(home): pointer only on what a Reco+ card opens -->

## What and why

<!-- What this changes, and the problem it solves. Link the issue: "Fixes #123". -->

## How it was checked

<!-- Tests added or run, what you looked at on a real server, measurements for a ranking change. -->

## Checklist

- [ ] Small and focused: one change per pull request.
- [ ] `./build.sh` passes (engine tests, build, package).
- [ ] New behaviour has a test (engine: xUnit in `tests/RecoPlus.Tests`; settings page or home script: jsdom in `tests/client`).
- [ ] **Ranking change**: measured (Calibration or the integration bench) — a change that is not measured stays off by default — and done in both the C# engine and the Python prototype (`prototype/`, parity checked to 1e-9).
- [ ] **Text shown to users**: written in French (the source language) and translated in `english.json`, `german.json` and `spanish.json`.
- [ ] **Settings**: help text, default value and level (basic / advanced / expert) set; nothing duplicated from an existing setting.
- [ ] Docs updated if behaviour changes: README (English and French) and the wiki page concerned.
- [ ] No secret, real watch history, server address or personal data in code, logs, screenshots or this pull request.

## Changelog

<!-- One sentence for administrators, as it should read in CHANGELOG.md ("Unreleased"), or "none" if nothing visible changes.
     Required when src/ changes. -->
Changelog: 

<!-- CI and the integration test run on every pull request; I review and merge. Thank you! -->
