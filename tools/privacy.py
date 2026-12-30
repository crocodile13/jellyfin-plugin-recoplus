"""Nothing personal or private in what becomes public (the repository is public).

- Private words (real name, address…): read from the repository's `PRIVACY_WORDS` secret (separated by commas or line
  breaks), never written here nor shown: a word found is named by its number, with the files or commits involved.
  Without the secret (PR from a fork, local run): this part is skipped, and the log says so.
- Public patterns of what must never be published, in the tracked files and the commit messages: private keys, SSH
  keys, tokens (GitHub, AWS, Google, Slack), JWT, an e-mail address that is neither masked nor fictional, a personal
  path (`/home/<name>/`, `/Users/<name>/…`, `C:\\Users\\<name>`). Named by their name, with the file and the line,
  never by the text found (it may be a secret).
- Commits of the given range (`base..head`), each one: they are all published, what one adds and the next removes too.
  Names and addresses of the author and committer (masked: `…@users.noreply.github.com`, GitHub bots), message, and every
  file as the commit leaves it. What is published in the history goes only by rewriting it.
- Text of a pull request (`--pr`: `PR_TITLE`, `PR_BODY`, `PR_BRANCH`): private words, again at each edit.

Usage: python3 tools/privacy.py [range]   |   python3 tools/privacy.py --staged (git pre-commit hook, .githooks/)   |   --pr   (empty range: files only; EXTERNAL=1: PR from an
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
    ("personal path", re.compile(r"(?:(?<![\w/#])|(?<=file://))(?:/home/(?!runner\b)[a-z][a-z0-9_-]*(?![\w{])|/Users/[A-Za-z][^/\s\"']*/(?:Desktop|Documents|Downloads|Library|dev|src|Projects)\b)|\b[A-Za-z]:\\{1,2}Users\\{1,2}[A-Za-z]")),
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


def holds(data: bytes, word: str) -> bool:
    """The word in a file's bytes, whatever the case: text in UTF-8 or UTF-16, metadata of an image. In a binary file a
    short word would be found by chance."""
    low = data.lower()
    binary = b"\0" in data[:8000]
    return (word.lower().encode("utf-8") in low and (not binary or len(word) >= 6)) or word.lower().encode("utf-16-le") in low


def file_leaks(path: str, data: bytes, ws: list[str]) -> list[str]:
    """What a file would publish, by its name and its content: patterns (text), private words (any file)."""
    bad = [f"private word #{i} in: {path if w.lower() not in path.lower() else 'the name of a file'}"
           for i, w in enumerate(ws, 1) if w.lower() in path.lower() or holds(data, w)]
    if path != "tools/privacy.py" and b"\0" not in data[:8000]:   # its own patterns
        for n, line in enumerate(data.decode("utf-8", "replace").splitlines(), 1):
            bad += [f"{what} : {path}:{n}" for what in leaks(line)]
    return bad


def tracked_leaks(ws: list[str]) -> list[str]:
    return [b for path in git("ls-files", "-z").split("\0") if path and (data := file_text(path)) is not None for b in file_leaks(path, data, ws)]


def blob(name: str) -> bytes:
    """A file as git stores it (a link's blob is its target)."""
    return subprocess.run(["git", "show", name], capture_output=True).stdout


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
    file. Runs in the repository or worktree where the commit is made."""
    ws = words()
    return [b for path in git("diff", "--cached", "--name-only", "-z", "--diff-filter=ACMRT").split("\0") if path for b in file_leaks(path, blob(f":{path}"), ws)]


def commit_leaks(sha: str, ws: list[str], external: bool) -> list[str]:
    """What one commit publishes: its names, addresses and message, and each file it adds or changes."""
    author, a_mail, committer, c_mail, message = git("show", "-s", "--format=%an%x00%ae%x00%cn%x00%ce%x00%B", sha).split("\0", 4)
    bad, short = [], sha[:7]
    for who, mail in (("author", a_mail), ("committer", c_mail)):
        if not mail.endswith(MASKED):
            text = f"commit {short}: unmasked {who} address (GitHub setting “Keep my email addresses private”)"
            if external:
                print(f"::warning::{text}")
            else:
                bad.append(text)
    for i, w in enumerate(ws, 1):
        bad += [f"commit {short}: private word #{i} in the {where}" for where, text in (("author", author), ("committer", committer), ("message", message))
                if w.lower() in text.lower()]
    bad += [f"commit {short}: {what} in the message" for what in leaks(message)]
    for path in git("diff-tree", "-r", "-m", "--root", "--no-commit-id", "--name-only", "-z", "--diff-filter=ACMRT", sha).split("\0"):
        if path:
            bad += [f"commit {short}: {b}" for b in file_leaks(path, blob(f"{sha}:{path}"), ws)]
    return bad


def check(rng: str) -> list[str]:
    ws = words()
    if not ws:
        print("::notice::secret PRIVACY_WORDS missing: private words not checked (only the patterns and the commits' addresses)")
    bad = tracked_leaks(ws)
    for sha in git("rev-list", rng).split() if rng else []:
        bad += commit_leaks(sha, ws, os.environ.get("EXTERNAL") == "1")
    return bad


def pr_leaks() -> list[str]:
    """Private words in what a pull request shows: title, description, branch."""
    return [f"private word #{i} in the {name.removeprefix('PR_').lower()} of the pull request" for i, w in enumerate(words(), 1)
            for name in ("PR_TITLE", "PR_BODY", "PR_BRANCH") if w.lower() in os.environ.get(name, "").lower()]


def main() -> int:
    if sys.argv[1:] == ["--staged"]:
        bad = staged_leaks()
        for x in bad:
            print(f"refused: {x}", file=sys.stderr)
        if bad:
            print("commit refused: something personal or private would be published (tools/privacy.py)", file=sys.stderr)
        return 1 if bad else 0
    bad = pr_leaks() if sys.argv[1:] == ["--pr"] else check(sys.argv[1] if len(sys.argv) > 1 else "")
    for b in bad:
        print(f"::error::{b}")
    print("nothing personal or private" if not bad else f"{len(bad)} privacy problem(s)")
    return 1 if bad else 0


if __name__ == "__main__":
    sys.exit(main())
