"""Tests of tools/catalogue.py, and of what the workflows that publish must hold to."""
from __future__ import annotations

import copy
import datetime
import json
import os
import sys
import tempfile
import unittest
from pathlib import Path

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import catalogue  # noqa: E402


def e(version: str, **over: str) -> dict:
    return {"version": version, "changelog": "x", "targetAbi": "12.2.0.0", "sourceUrl": catalogue.url(version),
            "checksum": "0" * 32, "timestamp": "2026-12-20T01:17:47Z", **over}


class Check(unittest.TestCase):
    base = [e("1.8.1.0"), e("1.8.0.0"), e("1.7.0.0")]

    def bad(self, versions: list[dict], meta: str = "1.9.0.0") -> list[str]:
        return catalogue.check(versions, meta, self.base)

    def test_unchanged_or_withdrawn_passes(self) -> None:
        self.assertEqual([], self.bad(self.base))
        self.assertEqual([], self.bad(self.base[1:]))
        self.assertEqual([], catalogue.check(self.base, "1.8.1.0"))   # no base to compare with

    def test_another_zip_is_refused(self) -> None:
        changed = copy.deepcopy(self.base)
        changed[1].update(sourceUrl="https://example.org/RecoPlus_1.8.0.0.zip", checksum="1" * 32)
        self.assertEqual(2, len(self.bad(changed)))
        self.assertTrue(self.bad([e("1.9.0.0", sourceUrl="https://example.org/x.zip"), *self.base]))
        # the right address with another checksum, or an entry of its own: only the comparison sees it
        self.assertTrue(self.bad([self.base[0], e("1.8.0.0", checksum="1" * 32), self.base[2]]))
        self.assertTrue(self.bad([e("1.9.0.0"), *self.base]))

    def test_order_and_format(self) -> None:
        self.assertTrue(catalogue.check([e("1.8.0.0"), e("1.8.1.0")], "1.9.0.0"))
        self.assertTrue(catalogue.check([e("1.9.0.0")], "1.8.1.0"))
        self.assertTrue(catalogue.check([e("1.9.0.0", checksum="")], "1.9.0.0"))
        self.assertTrue(catalogue.check([e("1.9.0.0", timestamp="")], "1.9.0.0"))
        self.assertTrue(catalogue.check([e("1.9.0-beta")], "1.9.0.0"))


class Add(unittest.TestCase):
    def test_the_entry_of_a_published_zip(self) -> None:
        meta = {"version": "1.9.0.0", "changelog": "1.9.0: é", "targetAbi": "12.2.0.0"}
        with tempfile.TemporaryDirectory() as d:
            z = Path(d) / "RecoPlus_1.9.0.0.zip"
            z.write_bytes(b"zip")
            new = catalogue.entry(meta, z, datetime.datetime(2026, 12, 30, 1, 2, 3))
            with self.assertRaises(SystemExit):
                catalogue.entry(meta | {"version": "1.9.1.0"}, z, datetime.datetime(2026, 12, 30))
        self.assertEqual(("adcdbd79a8d84175c229b192aadc02f2", "2026-12-30T01:02:03Z"), (new["checksum"], new["timestamp"]))
        manifest = [{"name": "Reco+", "versions": [e("1.8.1.0"), e("1.8.0.0")]}]
        for _ in range(2):   # twice: replaced, not repeated
            manifest = catalogue.add(manifest, new)
            self.assertEqual(["1.9.0.0", "1.8.1.0", "1.8.0.0"], [x["version"] for x in manifest[0]["versions"]])
        self.assertEqual([], catalogue.check(manifest[0]["versions"], "1.9.0.0"))

    def test_the_file_keeps_its_form(self) -> None:
        text = catalogue.MANIFEST.read_text(encoding="utf-8")
        self.assertEqual(text, catalogue.dump(json.loads(text)))


class Workflows(unittest.TestCase):
    release = (catalogue.ROOT / ".github/workflows/release.yml").read_text(encoding="utf-8")

    def test_the_tag_is_the_commit_built(self) -> None:
        self.assertIn('--target "$SHA"', self.release)

    def test_a_published_version_missing_from_the_catalogue_is_added(self) -> None:
        step = self.release.split("- name: Add the version to the catalogue")[1]
        self.assertIn("steps.v.outputs.listed == 'false'", step)
        self.assertNotIn("exists", step.split("run:")[0])
        self.assertIn("gh release download", step)


if __name__ == "__main__":
    unittest.main()
