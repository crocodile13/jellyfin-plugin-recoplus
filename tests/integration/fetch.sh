#!/usr/bin/env bash
# Plugins tiers et images du test d'intégration. Sur les PR et les pushs : les versions verrouillées de versions.json (une
# nouvelle version d'un autre projet ne casse pas une PR sans rapport) ; le lundi et à la main (LATEST=1) : les dernières,
# et le résumé du run dit quels verrous sont dépassés. Chaque téléchargement réessaie, espacé (une 502 de GitHub faisait
# échouer un run entier, 2026-12-07).
# Usage : fetch.sh release <dépôt> <motif du fichier> <dossier>   (PLUGIN_DIR = dossier des plugins de Jellyfin)
#         fetch.sh image <nom>                                     (affiche nom:version, à passer à docker)
#         fetch.sh pull <image>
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

# version verrouillée (sorte : plugins ou images), vide avec LATEST=1 ; absente du verrou : erreur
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
  # shellcheck disable=SC2086 # motif voulu (nom du fichier avec sa version)
  unzip -q -o dl/$2 -d "$PLUGIN_DIR/$3"
}

image() {
  if [ "${LATEST:-}" = 1 ]; then echo "$1:latest"; else echo "$1:$(locked images "$1")"; fi
}

pull() { retry docker pull -q "$1"; }

"$@"
