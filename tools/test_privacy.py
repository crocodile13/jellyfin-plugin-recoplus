"""Tests de tools/privacy.py : chaque motif attrape ce qu'il doit, rien de ce qui est permis.

Les exemples sont assemblés à l'exécution : ce fichier ne contient jamais un texte qui ressemble à un vrai secret (le
contrôle lui-même et le scanner de secrets de GitHub le refuseraient).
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
            "clé privée": j("-----BEGIN ", "OPENSSH PRIVATE KEY-----"),
            "clé SSH": j("ssh-", "ed25519 AAAA", "C3NzaC1lZDI1NTE5AAAAIExample0123456789"),
            "jeton GitHub": j("gh", "p_", "a" * 36),
            "clé AWS": j("AK", "IA", "ABCDEFGHIJKLMNOP"),
            "clé Google": j("AI", "za", "b" * 35),
            "jeton Slack": j("xo", "xb-", "1234567890-abc"),
            "JWT": j("ey", "J", "a" * 12, ".ey", "J", "b" * 12, ".", "c" * 12),
            "chemin personnel": j("/ho", "me/", "someone/project"),
            "adresse e-mail non masquée": j("someone", "@", "gmail.com"),
        }
        for name, text in cases.items():
            with self.subTest(name):
                self.assertIn(name, privacy.leaks(f"blah {text} blah"))

    def test_allowed(self):
        for text in (
            "Co-Authored-By: Claude <noreply@anthropic.com>",
            "crocodile13 <134718087+crocodile13@users.noreply.github.com>",
            "admin@example.invalid",
            'call("POST", "/Users/AuthenticateByName", {})',   # route de l'API de Jellyfin, pas un chemin
            "/home/{user}/.config",
            "/home/runner/work/x",   # machine de compilation de GitHub (chemin inscrit dans les DLL publiées)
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
            self.assertIn("chemin personnel", privacy.leaks(text))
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
                self.assertTrue(any("mot privé n°1 dans : ok.txt" == b for b in privacy.staged_leaks()))
            finally:
                os.environ.pop("PRIVACY_WORDS", None)
                os.chdir(here)

    def test_words_are_never_printed(self):
        os.environ["PRIVACY_WORDS"] = j("zz", "qx", "unlikelyword")
        try:
            self.assertEqual([], privacy.check(""))
        finally:
            del os.environ["PRIVACY_WORDS"]


if __name__ == "__main__":
    unittest.main()
