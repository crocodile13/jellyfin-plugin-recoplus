"""Tests de tools/changelog.py : section d'une version, notes de sa release, vérification."""
from __future__ import annotations

import os
import sys
import unittest

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import changelog  # noqa: E402

SAMPLE = """# Changelog

## [Unreleased]

### Added
- Something new.

## [1.2.0] - 2026-11-27

Jellyfin 12.2 to 12.4. Summary.

### Fixed
- A fix.

## [1.1.0] - 2026-11-24

Jellyfin 12.2 to 12.4. Older.

## Development builds (1.0.1 to 1.0.55)

### 1.0.55 (development phase)

[Unreleased]: https://example.invalid/compare/v1.2.0.0...HEAD
[1.2.0]: https://example.invalid/compare/v1.1.0.0...v1.2.0.0
"""
COMPAT = {"from": "12.2", "to": "12.4"}


class Changelog(unittest.TestCase):
    def test_section_stops_at_the_next_one(self):
        self.assertEqual("Jellyfin 12.2 to 12.4. Summary.\n\n### Fixed\n- A fix.", changelog.section(SAMPLE, "1.2.0.0"))
        self.assertEqual("Jellyfin 12.2 to 12.4. Older.", changelog.section(SAMPLE, "1.1.0"))
        self.assertIsNone(changelog.section(SAMPLE, "1.3.0"))

    def test_notes_badge_body_and_compare_link(self):
        n = changelog.notes(SAMPLE, "1.2.0.0", COMPAT)
        self.assertTrue(n.startswith("![Jellyfin 12.2 to 12.4](https://img.shields.io/badge/Jellyfin-12.2%E2%80%9312.4-00a4dc)\n\nSummary."))
        self.assertIn("### Fixed\n- A fix.", n)
        self.assertTrue(n.rstrip().endswith("**Full changelog**: https://example.invalid/compare/v1.1.0.0...v1.2.0.0"))
        with self.assertRaises(SystemExit):
            changelog.notes(SAMPLE, "1.2.0", {"from": "12.2; rm", "to": "12.4"})

    def test_check(self):
        self.assertEqual([], changelog.check(SAMPLE, "1.2.0.0"))
        self.assertEqual(2, len(changelog.check(SAMPLE, "1.3.0")))   # ni section ni référence
        self.assertEqual(1, len(changelog.check(SAMPLE, "1.1.0")))   # pas de référence
        self.assertIn("pas de section [Unreleased]", changelog.check(SAMPLE.replace("## [Unreleased]", "## Next"), "1.2.0"))
        self.assertTrue(any("sans date" in b for b in changelog.check(SAMPLE.replace("[1.2.0] - 2026-11-27", "[1.2.0]"), "1.2.0")))

    def test_collect_ranks_lines_by_type(self):
        prs = [
            {"number": 1, "title": "feat(lists): best rated of all time", "body": "x\nChangelog: A Best rated section."},
            {"number": 2, "title": "fix(home): leaving the home tab", "body": "Changelog: No error when leaving Home."},
            {"number": 3, "title": "ci(integration): locked versions", "body": "Changelog: none"},
            {"number": 4, "title": "perf(engine): faster", "body": "Changelog: Computation is faster."},
            {"number": 5, "title": "security(seerr): keys bound", "body": "Changelog: Keys are bound to their address."},
            {"number": 6, "title": "docs(docs): wiki", "body": "no line"},
        ]
        self.assertEqual(
            "### Added\n- A Best rated section. (#1)\n\n### Changed\n- Computation is faster. (#4)\n\n"
            "### Fixed\n- No error when leaving Home. (#2)\n\n### Security\n- Keys are bound to their address. (#5)\n",
            changelog.collect(prs))
        self.assertEqual("", changelog.collect([prs[2], prs[5]]))

    def test_the_real_changelog_has_the_current_version(self):
        import json
        meta = json.loads((changelog.ROOT / "meta.json").read_text(encoding="utf-8"))["version"]
        text = (changelog.ROOT / "CHANGELOG.md").read_text(encoding="utf-8")
        self.assertEqual([], changelog.check(text, meta))


if __name__ == "__main__":
    unittest.main()
