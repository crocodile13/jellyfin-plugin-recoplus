"""Tests of tools/leftovers.py: each kind of leftover is found, what is only written differently is not, the repository is clean."""
from __future__ import annotations

import os
import sys
import unittest

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import leftovers  # noqa: E402


class Documentation(unittest.TestCase):
    CODE = "class RecoService { void PreviewCards() }"
    FILES = ["tools/web.py", "docs/notes-dev.md"]

    def gone(self, text: str) -> list[str]:
        return leftovers.gone(leftovers.quoted(text), self.FILES, self.CODE)

    def test_a_removed_name_is_found(self):
        self.assertEqual(self.gone("`RecoService.OldName` then `tools/old.py`"), ["RecoService.OldName", "tools/old.py"])

    def test_a_name_still_there_is_not(self):
        self.assertEqual(self.gone("`PreviewCards`, `RecoService.PreviewCards`, `python3 tools/web.py`"), ["python3"])
        self.assertEqual(self.gone("a quote `RecoService\nPreviewCards` over two lines, then README fr/en, then `web.py`"), [])
        self.assertEqual(self.gone("```\nold.py\n``` and `RecoPlus_<version>` and `GetCachedSectionsForUser`"), [])


class Classes(unittest.TestCase):
    def test_a_rule_without_an_element_is_found(self):
        page = '<style>.rp-used { margin: 0 } .rp-dead, #x .rp-used:hover { margin: 0 } /* .rp-comment { */</style><p class="rp-used">'
        self.assertEqual(leftovers.unused_classes({"page.html": page}), ["rp-dead"])

    def test_a_class_built_or_styled_by_a_script(self):
        page = "<style>.rp-lvl-1 { margin: 0 }</style>"
        self.assertEqual(leftovers.unused_classes({"page.html": page, "a/main.js": "x.className = 'rp-lvl-' + n;", "b/main.js": ""}), [])
        css = "var css = '.recoplus-row { margin: 0 }';"
        self.assertEqual(leftovers.unused_classes({"main.js": css}), ["recoplus-row"])
        self.assertEqual(leftovers.unused_classes({"main.js": css + " d.className = 'recoplus-row';"}), [])


class Comments(unittest.TestCase):
    def test_a_summary_without_its_member_is_found(self):
        one, member = "/// <summary>A.</summary>", "public int A;"
        self.assertEqual(leftovers.orphan_docs("\n".join([one, one, member])), [1])
        self.assertEqual(leftovers.orphan_docs("\n".join([one, "", member])), [1])
        self.assertEqual(leftovers.orphan_docs("\n".join(["/// <summary>", "/// A.", "/// </summary>", "/// <param name=\"x\">X.</param>", "[Fact]", member])), [])


class Repository(unittest.TestCase):
    def test_clean(self):
        self.assertEqual(leftovers.check(), 0)


if __name__ == "__main__":
    unittest.main()
