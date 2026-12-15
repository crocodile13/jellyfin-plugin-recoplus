"""Nothing personal or private in what becomes public (the repository is public).

- Private words (real name, address…): read from the repository's `PRIVACY_WORDS` secret (separated by commas or line
  breaks), never written here nor shown: a word found is named by its number, with the files or commits involved.
  Without the secret (PR from a fork, local run): this part is skipped, and the log says so.
- Public patterns of what must never be published, in the tracked files and the commit messages: private keys, SSH
  keys, tokens (GitHub, AWS, Google, Slack), JWT, an e-mail address that is neither masked nor fictional, a personal
  path (`/home/<name>/`, `/Users/<name>/…`, `C:\\Users\\<name>`). Named by their name, with the file and the line,
  never by the text found (it may be a secret).
- Addresses of the commits of the given range (`base..head`): author and committer with a masked address
  (`…@users.noreply.github.com`, GitHub bots). A personal address published in the history goes only by rewriting it.

Usage: python3 tools/privacy.py [range]   |   python3 tools/privacy.py --staged (git pre-commit hook, .githooks/)   (empty range: files only; EXTERNAL=1: PR from an
outside contributor, its addresses are reported without failing).
"""
from __future__ import annotations

import os
import re
import subprocess
import sys

MASKED = ("@users.noreply.github.com", "noreply@github.com")
# addresses allowed in a text: masked, fictional (RFC 2606), the commits' co-author, and GitHub's own address with which
# Dependabot signs its commits (« Signed-off-by: dependabot[bot] <support@github.com> »)
ALLOWED_MAIL = re.compile(r"@users\.noreply\.github\.com$|^noreply@(github|anthropic)\.com$|^support@github\.com$|@example\.(com|org|net|invalid)$", re.I)
PATTERNS = [
    ("private key", re.compile(r"-----BEGIN [A-Z ]*PRIVATE KEY")),
    ("SSH key", re.compile(r"\bssh-(?:rsa|ed25519|dss|ecdsa-sha2-nistp\d+) AAAA[0-9A-Za-z+/]{20,}")),
    ("GitHub token", re.compile(r"\b(?:gh[pousr]_[A-Za-z0-9]{30,}|github_pat_[A-Za-z0-9_]{30,})")),
    ("AWS key", re.compile(r"\b(?:AKIA|ASIA)[0-9A-Z]{16}\b")),
    ("Google key", re.compile(r"\bAIza[0-9A-Za-z_-]{35}\b")),
    ("Slack token", re.compile(r"\bxox[abprs]-[0-9A-Za-z-]{10,}")),
    ("JWT", re.compile(r"\beyJ[0-9A-Za-z_-]{10,}\.eyJ[0-9A-Za-z_-]{10,}\.[0-9A-Za-z_-]{10,}")),
    ("personal path", re.compile(r"(?<![\w/])(?:/home/(?!runner/)[a-z][a-z0-9_-]*/|/Users/[A-Za-z][^/\s\"']*/(?:Desktop|Documents|Downloads|Library|dev|src|Projects)\b|[A-Za-z]:\\\\Users\\\\[A-Za-z])")),
]
MAIL = re.compile(r"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}")


def leaks(text: str) -> list[str]:
    """Names of the patterns found in a text (never the text itself)."""
    found = [name for name, rx in PATTERNS if rx.search(text)]
    if any(not ALLOWED_MAIL.search(m) for m in MAIL.findall(text)):
        found.append("unmasked e-mail address")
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
        if not path or path == "tools/privacy.py":   # its own patterns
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
                bad.append(f"private word #{i} in: {path}")
    return bad


def check(rng: str) -> list[str]:
    bad: list[str] = []
    ws = words()
    if not ws:
        print("::notice::secret PRIVACY_WORDS missing: private words not checked (only the commits' addresses)")
    bad += tracked_leaks()
    for i, w in enumerate(ws, 1):
        found = subprocess.run(["git", "grep", "-l", "-I", "-i", "-F", "-e", w], capture_output=True, text=True).stdout.split()
        if found:
            bad.append(f"private word #{i} in: {', '.join(found)}")
    if not rng:
        return bad
    external = os.environ.get("EXTERNAL") == "1"
    for line in git("log", "--format=%h%x09%ae%x09%ce%x09%B%x1e", rng).split("\x1e"):
        if not line.strip():
            continue
        sha, author, committer, message = (line.strip("\n").split("\t", 3) + ["", "", ""])[:4]
        for who, mail in (("author", author), ("committer", committer)):
            if not mail.endswith(MASKED):
                text = f"commit {sha}: unmasked {who} address (GitHub setting “Keep my email addresses private”)"
                if external:
                    print(f"::warning::{text}")
                else:
                    bad.append(text)
        for i, w in enumerate(ws, 1):
            if w.lower() in message.lower():
                bad.append(f"commit {sha}: private word #{i} in the message")
        for what in leaks(message):
            bad.append(f"commit {sha}: {what} in the message")
    return bad


def main() -> int:
    if sys.argv[1:] == ["--staged"]:
        bad = staged_leaks()
        for x in bad:
            print(f"refused: {x}", file=sys.stderr)
        if bad:
            print("commit refused: something personal or private would be published (tools/privacy.py)", file=sys.stderr)
        return 1 if bad else 0
    bad = check(sys.argv[1] if len(sys.argv) > 1 else "")
    for b in bad:
        print(f"::error::{b}")
    print("nothing personal or private" if not bad else f"{len(bad)} privacy problem(s)")
    return 1 if bad else 0


if __name__ == "__main__":
    sys.exit(main())
