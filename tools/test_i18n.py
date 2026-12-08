"""Tests of tools/i18n.py: collisions between French keys, leftover keys, dictionaries out of step, and the real
dictionaries clean (no key that no source uses)."""
from __future__ import annotations

import os
import sys
import unittest

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import i18n  # noqa: E402

D = {
    "en": {"coupé": "off", "coupée": "off", "Pour toi": "For you", "Mode expérimental": "Experimental mode"},
    "de": {"coupé": "aus", "coupée": "aus", "Pour toi": "Für dich", "Mode expérimental": "Experimenteller Modus"},
    "es": {"coupé": "desactivado", "coupée": "desactivada", "Pour toi": "Para ti", "Mode expérimental": "Modo experimental"},
}


class Inventory(unittest.TestCase):
    def test_collision_needs_a_context_when_a_language_differs(self):
        (c,) = i18n.collisions(D)
        self.assertEqual("off", c["en"])
        self.assertFalse(c["lossless"], "Spanish agrees in gender: two keys are needed")
        same = {lang: {k: v for k, v in d.items()} for lang, d in D.items()}
        same["es"]["coupée"] = "desactivado"
        self.assertTrue(i18n.collisions(same)[0]["lossless"])

    def test_leftover_keys_are_found(self):
        src = "t('Pour toi'); t('coupé'); Texts.T(\"coupée\", lang);"
        self.assertEqual(["Mode expérimental"], i18n.unused(D, src))
        self.assertEqual([], i18n.unused(D, src + " t('Mode expérimental')"))
        self.assertEqual([], i18n.unused({"en": {"l'ordre": "the order"}}, "t('l\\'ordre')"), "escaped quote in a JS string")

    def test_out_of_step(self):
        broken = {lang: dict(d) for lang, d in D.items()}
        del broken["de"]["Pour toi"]
        self.assertEqual(["de: Pour toi"], i18n.out_of_step(broken))

    def test_real_dictionaries_hold_no_leftover(self):
        d = i18n.load()
        self.assertEqual([], i18n.unused(d, i18n.source_text()))
        self.assertEqual([], i18n.out_of_step(d))


if __name__ == "__main__":
    unittest.main()
