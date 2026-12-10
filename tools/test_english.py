"""Tests of tools/english.py: what reads as French, where comments are found, and the real code clean outside PENDING."""
from __future__ import annotations

import os
import sys
import unittest
from pathlib import Path

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import english  # noqa: E402
import i18n_scan  # noqa: E402


class French(unittest.TestCase):
    def test_french_and_english(self):
        self.assertTrue(english.french("# le calcul reprend dans une minute"))
        self.assertTrue(english.french("// réglage absent : sa valeur par défaut"))
        self.assertFalse(english.french("// the computation resumes in a minute"))
        self.assertFalse(english.french("# Home Screen Sections: the row « Pour toi » and « Nouveautés pour toi »"), "quoted French")
        self.assertFalse(english.french('// shows "Pas de titre pour le moment" when empty'), "quoted French")
        self.assertFalse(english.french("// Pokémon titles are data"), "one accent without a French word")

    def test_short_french_comments(self):
        # missed before: no French function word, or only « et »
        self.assertTrue(english.french("/// <summary>Série.</summary>"))
        self.assertTrue(english.french("/// <summary>Nom affiché.</summary>"))
        self.assertTrue(english.french("// films et séries comptés à part"))
        self.assertFalse(english.french("// the café is open: a loanword in an English sentence"))
        self.assertFalse(english.french("/// (1 + age / half-life)^-1 (Larrain, Parra et al., RecSys 2015)"))
        self.assertFalse(english.french("// Seconds per day."))
        # missed before: one French word without accent (72 « Ancien. » were left in the code)
        self.assertTrue(english.french("/// <summary>Ancien.</summary>"))
        self.assertTrue(english.french("/// <summary>Aucun.</summary>"))
        self.assertFalse(english.french("/// <summary>Series.</summary>"))
        self.assertFalse(english.french("/// <summary>No webhook.</summary>"))

    def test_french_without_accent_from_three_words(self):
        # missed before: one French function word and no accent (43 such comments were left in the code)
        self.assertTrue(english.french("// pas encore sorti"))
        self.assertTrue(english.french("// remontage de films existants"))
        self.assertTrue(english.french("/// <summary>Nombre de cas.</summary>"))
        self.assertFalse(english.french("// not released yet"), "English")
        self.assertFalse(english.french("// de-duplicated"), "too short to judge")
        self.assertFalse(english.french("/// Shrinkage of a co-occurrence: c / (√(ni·nj) + shrink), with ni and nj the counts"), "a formula in an English sentence")

    def test_comments_are_found_where_they_are(self):
        self.assertEqual([(2, "# un commentaire")], english.hash_comments('x = "# pas un commentaire"\n# un commentaire\n', True))
        doc = english.hash_comments('def f():\n    """Rend la liste."""\n    return 1\n', True)
        self.assertEqual([(2, "Rend la liste.")], doc, "a docstring is documentation")
        yml = 'run: echo "#1 pas ici"\n  # ici\nurl: https://x/#y # et là\n'
        self.assertEqual([(2, "# ici"), (3, "# et là")], english.hash_comments(yml, False))
        found: list = []
        i18n_scan.scan_js("var u = 'https://x//y'; // vrai commentaire\n/* bloc */", comments=found)
        self.assertEqual(["// vrai commentaire", "/* bloc */"], [c.value for c in found])
        found = []
        i18n_scan.scan_cs('var s = "// pas ici"; /* là */ // ici', comments=found)
        self.assertEqual(["/* là */", "// ici"], [c.value for c in found])
        found = []
        i18n_scan.scan_html("<!-- haut --><style>/* style */</style><script>// script\n</script>", comments=found)
        self.assertEqual(["<!-- haut -->", "/* style */", "// script"], [c.value for c in found])

    def test_pending_files_are_skipped_and_others_checked(self):
        import tempfile
        with tempfile.TemporaryDirectory() as d:
            root = Path(d)
            (root / ".github" / "workflows").mkdir(parents=True)
            (root / ".github" / "workflows" / "x.yml").write_text("# vérifie que la page est servie\n", encoding="utf-8")
            # a folder still pending (the last ones to switch): skipped
            pending = root / english.PENDING[-1]
            pending.mkdir(parents=True)
            (pending / "y.py").write_text("# encore en français pour le moment\n", encoding="utf-8")
            bad = english.check(root)
            self.assertEqual(1, len(bad), bad)
            self.assertTrue(bad[0].startswith(".github/workflows/x.yml:1:"))

    def test_real_code_is_english_outside_pending(self):
        self.assertEqual([], english.check())


if __name__ == "__main__":
    unittest.main()
