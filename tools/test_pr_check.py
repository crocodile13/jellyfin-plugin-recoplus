"""Tests de tools/pr_check.py : format du titre, ligne Changelog, robots et contributeurs extérieurs."""
from __future__ import annotations

import os
import sys
import unittest

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import pr_check  # noqa: E402


class PrCheck(unittest.TestCase):
    def test_good_titles(self):
        for t in ("fix(home): pointer only on what a Reco+ card opens",
                  "feat(lists)!: drop the legacy popular list",
                  "docs(readme): companion plugins linked to their repositories".replace("readme", "docs"),
                  "chore(deps): bump Microsoft.Data.Sqlite.Core",
                  "refactor(i18n): translation inventory"):   # a listed scope with digits
            with self.subTest(t):
                self.assertEqual([], pr_check.title_problems(t))

    def test_bad_titles(self):
        self.assertTrue(pr_check.title_problems("Home screen: something"))                 # pas de type
        self.assertTrue(pr_check.title_problems("feature(home): x"))                       # type inconnu
        self.assertIn("inconnu", pr_check.title_problems("fix(homepage): x")[0])           # domaine inconnu
        self.assertTrue(pr_check.title_problems("fix(home): " + "x" * 80))                # trop long
        self.assertIn("minuscule", pr_check.title_problems("fix(home): Pointer only")[0])   # majuscule
        self.assertEqual([], pr_check.title_problems("fix(seerr): TMDb ids read in one place"))   # sigle permis

    def test_changelog_line(self):
        self.assertEqual([], pr_check.changelog_problems("Summary\n\nChangelog: none\n", True))
        self.assertEqual([], pr_check.changelog_problems("Changelog: The poster opens the title.", True))
        self.assertTrue(pr_check.changelog_problems("Summary only", True))
        self.assertEqual([], pr_check.changelog_problems("Summary only", False))    # src/ inchangé

    def run_main(self, **env):
        import contextlib
        import io
        old = dict(os.environ)
        os.environ.update(env)
        try:
            # sortie avalée : ses « ::error:: » d'exemple deviendraient des annotations de la PR
            with contextlib.redirect_stdout(io.StringIO()):
                return pr_check.main(["pr_check.py"])
        finally:
            os.environ.clear()
            os.environ.update(old)

    def test_bots_and_external_contributors(self):
        self.assertEqual(0, self.run_main(PR_AUTHOR="dependabot[bot]", PR_TITLE="Bump x from 1 to 2"))
        self.assertEqual(0, self.run_main(PR_AUTHOR="someone", EXTERNAL="1", PR_TITLE="Fix stuff"))
        self.assertEqual(1, self.run_main(PR_AUTHOR="crocodile13", EXTERNAL="", PR_TITLE="Fix stuff"))


if __name__ == "__main__":
    unittest.main()
