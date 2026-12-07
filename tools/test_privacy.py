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

    def test_words_are_never_printed(self):
        os.environ["PRIVACY_WORDS"] = j("zz", "qx", "unlikelyword")
        try:
            self.assertEqual([], privacy.check(""))
        finally:
            del os.environ["PRIVACY_WORDS"]


if __name__ == "__main__":
    unittest.main()
