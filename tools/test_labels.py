"""Tests of tools/labels.py: one label per title type, the real file consistent, and the PR workflow reading it."""
from __future__ import annotations

import os
import sys
import unittest

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import labels  # noqa: E402
import pr_check  # noqa: E402


class Labels(unittest.TestCase):
    def test_real_file_is_consistent(self):
        self.assertEqual([], labels.problems(labels.load()))

    def test_each_title_type_maps_to_its_label(self):
        self.assertEqual("bug", labels.for_type("fix"))
        self.assertEqual("enhancement", labels.for_type("feat"))
        self.assertEqual("", labels.for_type("unknown"))
        for kind in pr_check.TYPES:
            self.assertTrue(labels.for_type(kind), kind)

    def test_problems_are_found(self):
        bad = labels.problems([{"name": "bug", "type": "fix", "color": "D73A4A", "description": ""},
                               {"name": "bug", "type": "nope", "color": "d73a4a", "description": "x"}])
        text = " ".join(bad)
        for why in ("twice", "hex", "description missing", "title type feat: 0", "not a title type"):
            self.assertIn(why, text)

    def test_pr_workflow_reads_the_file(self):
        wf = open(os.path.join(labels.ROOT, ".github", "workflows", "pr.yml"), encoding="utf-8").read()
        self.assertIn("tools/labels.py for-type", wf)
        self.assertNotIn("L=enhancement", wf, "no second copy of the mapping in the workflow")


if __name__ == "__main__":
    unittest.main()
