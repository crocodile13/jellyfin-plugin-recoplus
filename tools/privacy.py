"""Rien de personnel ni de privé dans ce qui devient public (le dépôt est public).

- Mots privés (nom réel, adresse…) : lus dans le secret `PRIVACY_WORDS` du dépôt (séparés par des virgules ou des retours à
  la ligne), jamais écrits ici ni affichés : un mot trouvé est désigné par son numéro, avec les fichiers ou les commits en
  cause. Sans le secret (PR venue d'un fork, essai local) : cette partie est sautée, et le journal le dit.
- Motifs publics de ce qui ne doit jamais être publié, dans les fichiers suivis et les messages des commits : clés
  privées, clés SSH, jetons (GitHub, AWS, Google, Slack), JWT, adresse e-mail qui n'est ni masquée ni fictive, chemin
  personnel (`/home/<nom>/`, `/Users/<nom>/…`, `C:\\Users\\<nom>`). Désignés par leur nom, avec le fichier et la ligne,
  jamais par le texte trouvé (il peut être un secret).
- Adresses des commits de la plage donnée (`base..tête`) : auteur et committer en adresse masquée (`…@users.noreply.github.com`,
  robots de GitHub). Une adresse personnelle publiée dans l'historique ne s'efface qu'en le réécrivant.

Usage : python3 tools/privacy.py [plage]   |   python3 tools/privacy.py --staged (hook git pre-commit, .githooks/)   (plage vide : seulement les fichiers ; EXTERNAL=1 : PR d'un contributeur
extérieur, ses adresses sont signalées sans faire échouer).
"""
from __future__ import annotations

import os
import re
import subprocess
import sys

MASKED = ("@users.noreply.github.com", "noreply@github.com")
# adresses permises dans un texte : masquées, fictives (RFC 2606), et le co-auteur des commits
ALLOWED_MAIL = re.compile(r"@users\.noreply\.github\.com$|^noreply@(github|anthropic)\.com$|@example\.(com|org|net|invalid)$", re.I)
PATTERNS = [
    ("clé privée", re.compile(r"-----BEGIN [A-Z ]*PRIVATE KEY")),
    ("clé SSH", re.compile(r"\bssh-(?:rsa|ed25519|dss|ecdsa-sha2-nistp\d+) AAAA[0-9A-Za-z+/]{20,}")),
    ("jeton GitHub", re.compile(r"\b(?:gh[pousr]_[A-Za-z0-9]{30,}|github_pat_[A-Za-z0-9_]{30,})")),
    ("clé AWS", re.compile(r"\b(?:AKIA|ASIA)[0-9A-Z]{16}\b")),
    ("clé Google", re.compile(r"\bAIza[0-9A-Za-z_-]{35}\b")),
    ("jeton Slack", re.compile(r"\bxox[abprs]-[0-9A-Za-z-]{10,}")),
    ("JWT", re.compile(r"\beyJ[0-9A-Za-z_-]{10,}\.eyJ[0-9A-Za-z_-]{10,}\.[0-9A-Za-z_-]{10,}")),
    ("chemin personnel", re.compile(r"(?<![\w/])(?:/home/(?!runner/)[a-z][a-z0-9_-]*/|/Users/[A-Za-z][^/\s\"']*/(?:Desktop|Documents|Downloads|Library|dev|src|Projects)\b|[A-Za-z]:\\\\Users\\\\[A-Za-z])")),
]
MAIL = re.compile(r"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}")


def leaks(text: str) -> list[str]:
    """Noms des motifs trouvés dans un texte (jamais le texte lui-même)."""
    found = [name for name, rx in PATTERNS if rx.search(text)]
    if any(not ALLOWED_MAIL.search(m) for m in MAIL.findall(text)):
        found.append("adresse e-mail non masquée")
    return found


def file_text(path: str) -> bytes | None:
    """Content to check: the target of a symbolic link (its text is what git stores and publishes; following it found
    nothing on CI, so a link to a personal path passed in silence), the bytes of a file, None when unreadable."""
    try:
        if os.path.islink(path):
            return os.readlink(path).encode("utf-8", "replace")
        with open(path, "rb") as f:
            return f.read()
    except OSError:
        return None


def tracked_leaks() -> list[str]:
    bad = []
    for path in git("ls-files", "-z").split("\0"):
        if not path or path == "tools/privacy.py":   # ses propres motifs
            continue
        data = file_text(path)
        if data is None:
            continue
        if b"\0" in data[:8000]:
            continue   # binaire
        for n, line in enumerate(data.decode("utf-8", "replace").splitlines(), 1):
            for what in leaks(line):
                bad.append(f"{what} : {path}:{n}")
    return bad


def git(*args: str) -> str:
    return subprocess.run(["git", *args], capture_output=True, text=True, check=True).stdout


def words() -> list[str]:
    """Private words: the PRIVACY_WORDS secret on CI; locally, .git/privacy-words (inside .git: never committed)."""
    raw = os.environ.get("PRIVACY_WORDS", "")
    if not raw:
        try:
            raw = subprocess.run(["git", "rev-parse", "--git-common-dir"], capture_output=True, text=True, check=True).stdout.strip()
            with open(os.path.join(raw, "privacy-words"), encoding="utf-8") as f:
                raw = f.read()
        except (OSError, subprocess.CalledProcessError):
            raw = ""
    return [w.strip() for w in raw.replace("\n", ",").split(",") if w.strip() and not w.strip().startswith("#")]


def staged_leaks() -> list[str]:
    """What the commit being made would publish (git pre-commit hook, .githooks/pre-commit): each added or changed staged
    file as git stores it (a link's blob is its target), checked against the patterns and the private words. Runs in the
    repository or worktree where the commit is made."""
    bad = []
    ws = words()
    for path in git("diff", "--cached", "--name-only", "-z", "--diff-filter=ACMRT").split("\0"):
        if not path or path == "tools/privacy.py":
            continue
        data = subprocess.run(["git", "show", f":{path}"], capture_output=True).stdout
        if b"\0" in data[:8000]:
            continue
        text = data.decode("utf-8", "replace")
        for n, line in enumerate(text.splitlines(), 1):
            for what in leaks(line):
                bad.append(f"{what} : {path}:{n}")
        for i, w in enumerate(ws, 1):
            if w.lower() in text.lower() or w.lower() in path.lower():
                bad.append(f"mot privé n°{i} dans : {path}")
    return bad


def check(rng: str) -> list[str]:
    bad: list[str] = []
    ws = words()
    if not ws:
        print("::notice::secret PRIVACY_WORDS absent : mots privés non vérifiés (seulement les adresses des commits)")
    bad += tracked_leaks()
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
        for what in leaks(message):
            bad.append(f"commit {sha} : {what} dans le message")
    return bad


def main() -> int:
    if sys.argv[1:] == ["--staged"]:
        bad = staged_leaks()
        for x in bad:
            print(f"refusé : {x}", file=sys.stderr)
        if bad:
            print("commit refusé : quelque chose de personnel ou de privé serait publié (tools/privacy.py)", file=sys.stderr)
        return 1 if bad else 0
    bad = check(sys.argv[1] if len(sys.argv) > 1 else "")
    for b in bad:
        print(f"::error::{b}")
    print("rien de personnel ni de privé" if not bad else f"{len(bad)} problème(s) de confidentialité")
    return 1 if bad else 0


if __name__ == "__main__":
    sys.exit(main())
