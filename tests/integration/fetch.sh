#!/usr/bin/env bash
# Third-party plugins and images of the integration test. On PRs and pushes: the locked versions of versions.json (a
# new version of another project does not break an unrelated PR); on Mondays and by hand (LATEST=1): the latest ones,
# and the run's summary says which locks are outdated. Each download retries, spaced out (a 502 from GitHub failed a
# whole run, 2026-12-07).
# Usage: fetch.sh release <repository> <file pattern> <folder>   (PLUGIN_DIR = Jellyfin's plugins folder)
#        fetch.sh image <name>                                  (prints name:version, to pass to docker)
#        fetch.sh pull <image>
#        fetch.sh browser                                       (Playwright and its Chromium, for the browser checks)
set -euo pipefail
LOCK="$(dirname "$0")/versions.json"

retry() {
  local n=0
  until "$@"; do
    n=$((n + 1))
    if [ "$n" -ge 5 ]; then return 1; fi
    echo "::warning::essai $n en échec, nouvel essai dans $((5 * 2 ** n)) s : $*" >&2
    sleep $((5 * 2 ** n))
  done
}

# locked version (kind: plugins or images), empty with LATEST=1; missing from the lock: error
locked() {
  python3 -c 'import json, sys; print(json.load(open(sys.argv[1]))[sys.argv[2]][sys.argv[3]])' "$LOCK" "$1" "$2"
}

release() {
  local tag=""
  if [ "${LATEST:-}" = 1 ]; then
    local last
    last=$(retry gh release view -R "$1" --json tagName -q .tagName)
    if [ "$last" != "$(locked plugins "$1")" ]; then
      echo "- $1 : $last (verrou : $(locked plugins "$1"))" >> "${GITHUB_STEP_SUMMARY:-/dev/null}"
    fi
  else
    tag=$(locked plugins "$1")
  fi
  mkdir -p dl "$PLUGIN_DIR/$3"
  retry gh release download ${tag:+"$tag"} -R "$1" -p "$2" -D dl --clobber
  # shellcheck disable=SC2086 # pattern wanted (file name with its version)
  unzip -q -o dl/$2 -d "$PLUGIN_DIR/$3"
}

image() {
  if [ "${LATEST:-}" = 1 ]; then echo "$1:latest"; else echo "$1:$(locked images "$1")"; fi
}

pull() { retry docker pull -q "$1"; }

# system packages and Chromium downloaded, tried again like every other download. The runner's own Microsoft package
# source (packages.microsoft.com, not needed here) answered 403 for hours in December 2026 and failed every apt update
# with it: removed first
browser() {
  sudo find /etc/apt/sources.list.d -name 'microsoft*' -delete
  retry pip install -q -r "$(dirname "$0")/requirements.txt"
  retry python -m playwright install --with-deps chromium >/dev/null
}

"$@"
