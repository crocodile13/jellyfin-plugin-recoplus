# Contributing to Reco+

Thanks for helping! Issues and pull requests are welcome.

I make Reco+ in my spare time: an answer can take a while, depending on the time I have.

## Reporting a problem

Use the **Bug report** form: Reco+ and Jellyfin versions, other plugins installed, and — for anything on the home screen or the settings page — the red lines of the browser console (F12). Never post API keys, tokens or session cookies. Security issues: report them [privately](https://github.com/crocodile13/jellyfin-plugin-recoplus/security/advisories/new).

## Before writing code

Read the [wiki](https://github.com/crocodile13/jellyfin-plugin-recoplus/wiki): it describes the engine exactly.

## Building and testing

```bash
./build.sh                                   # engine tests, build, package (.NET 10 SDK)
npm ci --ignore-scripts                      # test tools (Node 24), locked by package-lock.json
cd tests/client && for f in *.test.mjs; do node "$f" || break; done
cd prototype && python golden.py ../tests/RecoPlus.Tests/golden.json   # after an engine change
```

Every pull request runs CI and the integration test (a real Jellyfin in Docker, with and without the other plugins, and a real Seerr).

## Conventions

- Everything is written in English: code, comments, tests, commits, pull requests and changelogs.
- Every text shown to users is written in English (the source) and translated in `french.json`, `german.json` and `spanish.json` (`src/RecoPlus.Engine/`); the tests check it.
- No secret, real data or personal information anywhere in the repository.
- Pull request and commit titles follow [Conventional Commits](https://www.conventionalcommits.org/):
  `type(scope): summary`, lower case after the colon, 72 characters at most. Types: `feat`, `fix`, `perf`,
  `security`, `refactor`, `test`, `ci`, `docs`, `build`, `chore`; scopes: `engine`, `home`, `config-page`,
  `user-page`, `seerr`, `hss`, `lists`, `calibration`, `i18n`, `integration`, `ci`, `release`, `docs`, `deps`, `repo`.
- The pull request description ends with a `Changelog:` line: one sentence for administrators, or `none` when nothing
  visible changes (required when `src/` changes). It is gathered into the "Unreleased" section of `CHANGELOG.md`
  ([Keep a Changelog](https://keepachangelog.com/en/1.1.0/) format).
- A check runs on every pull request; for outside contributors it only warns, and I can adjust the title myself.

I review and merge pull requests; versions are grouped (1.minor.patch) and published automatically.
