"""Title and description of a PR (naming charter, CLAUDE.md, CONTRIBUTING.md).

- Title: `type(scope): summary` in English, 72 characters at most (Conventional Commits); types and scopes from a fixed
  list (TYPES, SCOPES). `!` after the scope: a breaking change.
- Description: a `Changelog: …` line (the sentence for the administrator, which goes into « Unreleased » of
  CHANGELOG.md) or `Changelog: none` when nothing is visible; required as soon as `src/` changes.
- Bots (Dependabot, GitHub Actions): not checked. Outside contributor (EXTERNAL=1): warnings only.

Inputs through the environment (never pasted into the workflow's script): PR_TITLE, PR_BODY, PR_AUTHOR, EXTERNAL; the
`base..head` range as argument for the list of changed files.
"""
from __future__ import annotations

import os
import re
import subprocess
import sys

TYPES = ("feat", "fix", "perf", "security", "refactor", "test", "ci", "docs", "build", "chore")
SCOPES = ("engine", "home", "config-page", "user-page", "seerr", "hss", "lists", "calibration", "i18n",
          "integration", "ci", "release", "docs", "deps", "repo")
TITLE = re.compile(rf"^(?P<type>{'|'.join(TYPES)})\((?P<scope>[a-z0-9-]+)\)(?P<bang>!)?: (?P<summary>\S.*)$")
CHANGELOG = re.compile(r"^Changelog:[ \t]*(?P<text>\S.*)$", re.M | re.I)
BOTS = ("dependabot[bot]", "github-actions[bot]")
MAX = 72


def title_problems(title: str) -> list[str]:
    m = TITLE.match(title.strip())
    if not m:
        return [f"titre « {title.strip()[:80]} » : attendu `type(domaine): résumé` (types : {', '.join(TYPES)})"]
    bad = []
    if m.group("scope") not in SCOPES:
        bad.append(f"domaine « {m.group('scope')} » inconnu (domaines : {', '.join(SCOPES)})")
    if len(title.strip()) > MAX:
        bad.append(f"titre de {len(title.strip())} caractères, {MAX} au plus")
    if m.group("summary")[0].isupper() and not re.match(r"[A-Z0-9]{2,}|Reco\+|Jellyfin|Seerr|TMDb|HSS", m.group("summary")):
        bad.append("résumé : commencer par une minuscule (« add … », pas « Add … »)")
    return bad


def changelog_problems(body: str, touches_src: bool) -> list[str]:
    if CHANGELOG.search(body or ""):
        return []
    return ["description : une ligne « Changelog: … » (phrase pour l'administrateur) ou « Changelog: none »"] if touches_src else []


def changed_files(rng: str) -> list[str]:
    if not rng:
        return []
    out = subprocess.run(["git", "diff", "--name-only", rng], capture_output=True, text=True)
    return out.stdout.split() if out.returncode == 0 else []


def main(argv: list[str]) -> int:
    if os.environ.get("PR_AUTHOR", "") in BOTS:
        print("robot : rien à vérifier")
        return 0
    files = changed_files(argv[1] if len(argv) > 1 else "")
    bad = title_problems(os.environ.get("PR_TITLE", "")) + changelog_problems(
        os.environ.get("PR_BODY", ""), any(f.startswith("src/") for f in files))
    level = "warning" if os.environ.get("EXTERNAL") == "1" else "error"
    for b in bad:
        print(f"::{level}::{b}")
    print("titre et description conformes" if not bad else f"{len(bad)} remarque(s) sur le titre ou la description")
    return 1 if bad and level == "error" else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
