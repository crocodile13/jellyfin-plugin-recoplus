"""Rien de personnel ni de privé dans ce qui devient public (le dépôt est public).

- Mots privés (nom réel, adresse…) : lus dans le secret `PRIVACY_WORDS` du dépôt (séparés par des virgules ou des retours à
  la ligne), jamais écrits ici ni affichés : un mot trouvé est désigné par son numéro, avec les fichiers ou les commits en
  cause. Sans le secret (PR venue d'un fork, essai local) : cette partie est sautée, et le journal le dit.
- Adresses des commits de la plage donnée (`base..tête`) : auteur et committer en adresse masquée (`…@users.noreply.github.com`,
  robots de GitHub). Une adresse personnelle publiée dans l'historique ne s'efface qu'en le réécrivant.

Usage : python3 tools/privacy.py [plage]   (plage vide : seulement les fichiers ; EXTERNAL=1 : PR d'un contributeur
extérieur, ses adresses sont signalées sans faire échouer).
"""
from __future__ import annotations

import os
import subprocess
import sys

MASKED = ("@users.noreply.github.com", "noreply@github.com")


def git(*args: str) -> str:
    return subprocess.run(["git", *args], capture_output=True, text=True, check=True).stdout


def words() -> list[str]:
    raw = os.environ.get("PRIVACY_WORDS", "")
    return [w.strip() for w in raw.replace("\n", ",").split(",") if w.strip()]


def check(rng: str) -> list[str]:
    bad: list[str] = []
    ws = words()
    if not ws:
        print("::notice::secret PRIVACY_WORDS absent : mots privés non vérifiés (seulement les adresses des commits)")
    for i, w in enumerate(ws, 1):
        found = subprocess.run(["git", "grep", "-l", "-I", "-i", "-F", "-e", w], capture_output=True, text=True).stdout.split()
        if found:
            bad.append(f"mot privé n°{i} dans : {', '.join(found)}")
    if not rng:
        return bad
    external = os.environ.get("EXTERNAL") == "1"
    for line in git("log", "--format=%h%x09%ae%x09%ce%x09%B%x1e", rng).split("\x1e"):
        if not line.strip():
            continue
        sha, author, committer, message = (line.strip("\n").split("\t", 3) + ["", "", ""])[:4]
        for who, mail in (("auteur", author), ("committer", committer)):
            if not mail.endswith(MASKED):
                text = f"commit {sha} : adresse de l'{who} non masquée (réglage GitHub « Keep my email addresses private »)"
                if external:
                    print(f"::warning::{text}")
                else:
                    bad.append(text)
        for i, w in enumerate(ws, 1):
            if w.lower() in message.lower():
                bad.append(f"commit {sha} : mot privé n°{i} dans le message")
    return bad


def main() -> int:
    bad = check(sys.argv[1] if len(sys.argv) > 1 else "")
    for b in bad:
        print(f"::error::{b}")
    print("rien de personnel ni de privé" if not bad else f"{len(bad)} problème(s) de confidentialité")
    return 1 if bad else 0


if __name__ == "__main__":
    sys.exit(main())
