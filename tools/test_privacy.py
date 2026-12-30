"""Tests of tools/privacy.py: each pattern catches what it must, nothing of what is allowed.

The examples are put together at run time: this file never holds a text that looks like a real secret (the check
itself and GitHub's secret scanner would refuse it).
"""
from __future__ import annotations

import os
import sys
import unittest

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import privacy  # noqa: E402


def j(*parts: str) -> str:
    return "".join(parts)


class Leaks(unittest.TestCase):
    def test_each_pattern(self):
        cases = {
            "private key": j("-----BEGIN ", "OPENSSH PRIVATE KEY-----"),
            "SSH key": j("ssh-", "ed25519 AAAA", "C3NzaC1lZDI1NTE5AAAAIExample0123456789"),
            "GitHub token": j("gh", "p_", "a" * 36),
            "AWS key": j("AK", "IA", "ABCDEFGHIJKLMNOP"),
            "Google key": j("AI", "za", "b" * 35),
            "Slack token": j("xo", "xb-", "1234567890-abc"),
            "JWT": j("ey", "J", "a" * 12, ".ey", "J", "b" * 12, ".", "c" * 12),
            "personal path": j("/ho", "me/", "someone/project"),
            "unmasked e-mail address": j("someone", "@", "gmail.com"),
        }
        for name, text in cases.items():
            with self.subTest(name):
                self.assertIn(name, privacy.leaks(f"blah {text} blah"))

    def test_personal_path_in_each_form(self):
        home, win = j("/ho", "me/", "someone"), j("C:", "\\", "Users", "\\", "Someone")
        for text in (home, f"cd {home}", f"file://{home}/x", f"{home}.", win, win.replace("\\", "\\\\"), j("/Us", "ers/", "someone/Documents")):
            with self.subTest(text):
                self.assertIn("personal path", privacy.leaks(text))

    def test_allowed(self):
        for text in (
            "Co-Authored-By: Claude <noreply@anthropic.com>",
            "crocodile13 <134718087+crocodile13@users.noreply.github.com>",
            "admin@example.invalid",
            "Signed-off-by: dependabot[bot] <support@github.com>",   # GitHub's own address, in each Dependabot commit
            'call("POST", "/Users/AuthenticateByName", {})',   # a Jellyfin API route, not a path
            "/home/{user}/.config",
            "https://example.com/web/#/home/tab",   # the home page's address, not a path
            "/home/runner/work/x",   # GitHub's build machine (path written in the published DLLs)
        ):
            with self.subTest(text):
                self.assertEqual([], privacy.leaks(text))

    def test_a_link_is_checked_by_its_target(self):
        # a tracked link to a personal path passed in silence (its target does not exist on CI)
        import tempfile
        with tempfile.TemporaryDirectory() as d:
            link = os.path.join(d, "node_modules")
            os.symlink(j("/ho", "me/", "someone/dev/node_modules"), link)
            text = privacy.file_text(link).decode()
            self.assertIn("personal path", privacy.leaks(text))
            plain = os.path.join(d, "f.txt")
            with open(plain, "w", encoding="utf-8") as f:
                f.write("nothing")
            self.assertEqual(b"nothing", privacy.file_text(plain))
            self.assertIsNone(privacy.file_text(os.path.join(d, "missing")))

    def test_staged_content_is_checked_where_the_commit_is_made(self):
        import subprocess
        import tempfile
        here = os.getcwd()
        with tempfile.TemporaryDirectory() as d:
            try:
                os.chdir(d)
                subprocess.run(["git", "init", "-q"], check=True)
                os.symlink(j("/ho", "me/", "someone/dev/node_modules"), "node_modules")
                with open("ok.txt", "w", encoding="utf-8") as f:
                    f.write("nothing personal")
                subprocess.run(["git", "add", "node_modules", "ok.txt"], check=True)
                bad = privacy.staged_leaks()
                self.assertTrue(any("node_modules" in b for b in bad), bad)
                self.assertFalse(any("ok.txt" in b for b in bad))
                os.environ["PRIVACY_WORDS"] = j("zz", "qx", "unlikelyword")
                with open("ok.txt", "w", encoding="utf-8") as f:
                    f.write("hello " + j("zz", "qx", "unlikelyword"))
                subprocess.run(["git", "add", "ok.txt"], check=True)
                self.assertTrue(any("private word #1 in: ok.txt" == b for b in privacy.staged_leaks()))
            finally:
                os.environ.pop("PRIVACY_WORDS", None)
                os.chdir(here)

    def test_everything_a_commit_publishes(self):
        """One defect per commit, all gone from the last tree: each is still published by the history."""
        import subprocess
        import tempfile
        word, here = j("zz", "qx", "unlikelyword"), os.getcwd()
        masked = "1+x@users.noreply.github.com"

        def commit(message="ok", author="crocodile13", committer="crocodile13", mail=masked, **files):
            for name, data in files.items():
                name = name.replace("__", ".")
                if data is None:
                    os.remove(name)
                else:
                    with open(name, "wb") as f:
                        f.write(data)
            subprocess.run(["git", "add", "-A"], check=True)
            env = {**os.environ, "GIT_AUTHOR_NAME": author, "GIT_AUTHOR_EMAIL": mail, "GIT_COMMITTER_NAME": committer, "GIT_COMMITTER_EMAIL": masked}
            subprocess.run(["git", "-c", "core.hooksPath=/dev/null", "commit", "-q", "--allow-empty", "-m", message], check=True, env=env)
            return subprocess.run(["git", "rev-parse", "HEAD"], capture_output=True, text=True, check=True).stdout.strip()

        with tempfile.TemporaryDirectory() as d:
            try:
                os.chdir(d)
                os.environ["PRIVACY_WORDS"] = word
                subprocess.run(["git", "init", "-q"], check=True)
                base = commit(a__txt=b"nothing")
                cases = {
                    "author": commit(author=f"Some {word.upper()}"),
                    "committer": commit(committer=word),
                    "message": commit(message=f"fix: for {word}"),
                    "address": commit(mail=j("someone", "@", "gmail.com")),
                    "added": commit(b__txt=f"for {word}".encode()),
                    "utf-16": commit(b__txt=None, c__txt=f"for {word}".encode("utf-16-le")),
                    "image": commit(c__txt=None, d__png=b"\x89PNG\0\0" + word.encode()),
                    "name of a file": commit(d__png=None, **{word + "__txt": b"nothing"}),
                    "path": commit(**{word + "__txt": None, "e__txt": j("/ho", "me/", "someone/x").encode()}),
                }
                last = commit(e__txt=None)
                for name, sha in cases.items():
                    with self.subTest(name):
                        self.assertTrue(privacy.commit_leaks(sha, [word], False))
                self.assertEqual([], privacy.commit_leaks(base, [word], False))
                self.assertEqual([], privacy.commit_leaks(last, [word], False))
                self.assertEqual([], privacy.check(""))
                bad = privacy.check(f"{base}..{last}")
                self.assertEqual(len(cases), len({b.split(":")[0] for b in bad}), bad)
                self.assertFalse(any(word in b.lower() for b in bad), "the word itself is printed")
                self.assertEqual([], privacy.pr_leaks())
                os.environ["PR_BRANCH"] = f"fix/{word}"
                self.assertEqual(["private word #1 in the branch of the pull request"], privacy.pr_leaks())
            finally:
                os.environ.pop("PRIVACY_WORDS", None)
                os.environ.pop("PR_BRANCH", None)
                os.chdir(here)

    def test_words_are_never_printed(self):
        os.environ["PRIVACY_WORDS"] = j("zz", "qx", "unlikelyword")
        try:
            self.assertEqual([], privacy.check(""))
        finally:
            del os.environ["PRIVACY_WORDS"]


if __name__ == "__main__":
    unittest.main()
