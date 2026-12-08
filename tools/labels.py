"""Repository labels, one source of truth: .github/labels.json (name, colour, description, and for the labels the PR
workflow sets, the title type that sets them).

- `for-type TYPE`: the label for a PR title type (`fix` → `bug`), empty when none; read by .github/workflows/pr.yml.
- `check`: every title type of tools/pr_check.py has exactly one label; names unique; colours are 6 hex digits. Run in CI.
- `sync`: create or update the repository's labels to match the file (needs `gh` logged in; never deletes a label).
"""
from __future__ import annotations

import json
import re
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT / "tools"))
import pr_check  # noqa: E402  (the list of title types)

FILE = ROOT / ".github" / "labels.json"
REPO = "crocodile13/jellyfin-plugin-recoplus"


def load() -> list[dict]:
    return json.loads(FILE.read_text(encoding="utf-8"))


def for_type(kind: str, labels: list[dict] | None = None) -> str:
    return next((x["name"] for x in labels or load() if x.get("type") == kind), "")


def problems(labels: list[dict]) -> list[str]:
    bad = []
    names = [x.get("name", "") for x in labels]
    bad += [f"label listed twice: {n}" for n in sorted({n for n in names if names.count(n) > 1})]
    for x in labels:
        if not re.fullmatch(r"[0-9a-f]{6}", x.get("color", "")):
            bad.append(f"{x.get('name')}: colour must be 6 lowercase hex digits")
        if not x.get("description"):
            bad.append(f"{x.get('name')}: description missing")
    for kind in pr_check.TYPES:
        n = sum(1 for x in labels if x.get("type") == kind)
        if n != 1:
            bad.append(f"title type {kind}: {n} labels (exactly one expected)")
    bad += [f"{x['name']}: type {x['type']} is not a title type of tools/pr_check.py"
            for x in labels if x.get("type") and x["type"] not in pr_check.TYPES]
    return bad


def sync() -> int:
    current = {x["name"]: x for x in json.loads(subprocess.run(
        ["gh", "label", "list", "-R", REPO, "--limit", "200", "--json", "name,color,description"],
        capture_output=True, text=True, check=True).stdout)}
    for x in load():
        cur = current.get(x["name"])
        if cur and cur.get("color", "").lower() == x["color"] and cur.get("description") == x["description"]:
            continue
        verb = "edit" if cur else "create"
        subprocess.run(["gh", "label", verb, x["name"], "-R", REPO, "--color", x["color"], "--description", x["description"]], check=True)
        print(f"{verb}: {x['name']}")
    return 0


def main(argv: list[str]) -> int:
    if len(argv) == 3 and argv[1] == "for-type":
        print(for_type(argv[2]))
        return 0
    if len(argv) == 2 and argv[1] == "check":
        bad = problems(load())
        for b in bad:
            print(f"::error file=.github/labels.json::{b}")
        print("labels consistent" if not bad else f"{len(bad)} problem(s)")
        return 1 if bad else 0
    if len(argv) == 2 and argv[1] == "sync":
        return sync()
    print(__doc__)
    return 2


if __name__ == "__main__":
    sys.exit(main(sys.argv))
