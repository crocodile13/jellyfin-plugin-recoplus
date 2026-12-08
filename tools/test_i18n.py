"""Tests of tools/i18n.py: collisions between French keys, leftover keys, dictionaries out of step, and the real
dictionaries clean (no key that no source uses)."""
from __future__ import annotations

import os
import sys
import unittest

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import i18n  # noqa: E402
import i18n_scan  # noqa: E402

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
        src = "t('Pour toi'); t('coupé'); t('coupée'); // t('Mode expérimental') in a comment is no use"
        self.assertEqual(["Mode expérimental"], i18n.unused(D, i18n_scan.scan_js(src)))
        self.assertEqual([], i18n.unused(D, i18n_scan.scan_js(src + "\nt('Mode expérimental');")))
        self.assertEqual([], i18n.unused({"en": {"l'ordre": "the order"}}, i18n_scan.scan_js("t('l\\'ordre')")), "escaped quote")
        part = i18n_scan.scan_js("t('Pour toi, en plus')")
        self.assertIn("Pour toi", i18n.unused(D, part), "part of a longer text is not a use")

    def test_enum_options_are_uses(self):
        lits = i18n_scan.scan_js("['Mode', 'Pour toi', 'enum:On=coupé,Off=coupée']")
        self.assertEqual(["Mode expérimental"], i18n.unused(D, lits))

    def test_out_of_step(self):
        broken = {lang: dict(d) for lang, d in D.items()}
        del broken["de"]["Pour toi"]
        self.assertEqual(["de: Pour toi"], i18n.out_of_step(broken))

    def test_real_dictionaries_hold_no_leftover(self):
        d = i18n.load()
        self.assertEqual([], i18n.unused(d, i18n.source_texts()))
        self.assertEqual([], i18n.out_of_step(d))


class Scan(unittest.TestCase):
    """The lexer finds the texts a reader sees, and nothing a comment or a regular expression holds."""

    def values(self, lits):
        return [x.value for x in lits]

    def test_cs(self):
        src = ('var a = "Pour toi"; // "commentaire"\n/* "bloc" */ char q = \'"\'; var v = @"c:\\x ""y""";\n'
               'var i = $"x{(k == "tv" ? "tv" : "movies")}y{{z}}"; var e = "a\\"b\\u00e9";')
        self.assertEqual(["Pour toi", 'c:\\x "y"', "tv", "tv", "movies", 'a"bé'], self.values(i18n_scan.scan_cs(src)))

    def test_js(self):
        src = "var r = /['\"]+/g, d = a / b / c; t('l\\'ordre'); /* 'non' */ x = \"deux\"; // 'non'\nif (/\\(e/.test(s)) { t('oui'); }"
        self.assertEqual(["l'ordre", "deux", "oui"], self.values(i18n_scan.scan_js(src)))

    def test_html(self):
        src = ('<!-- <b>non</b> --><label title="Aide &amp; plus" data-x="non">  Pour toi  </label><span data-t="Enregistrer"></span>'
               "<script>t('oui'); // 'non'\n</script><style>.a{content:'non'}</style><p>fin</p>")
        lits = i18n_scan.scan_html(src)
        self.assertEqual(["Aide & plus", "  Pour toi  ", "Enregistrer", "oui", "fin"], self.values(lits))
        self.assertEqual(["attr", "text", "attr", "js", "text"], [x.kind for x in lits])
        attr = lits[0]
        self.assertEqual('"Aide &amp; plus"', src[attr.start:attr.end], "positions point at the raw text")

    def test_malformed_tag_reads_fast(self):
        import time
        t0 = time.time()
        i18n_scan.scan_html("<A " + '"" !=' * 3000)        # CodeQL py/redos: exponential before names lost their quotes
        self.assertLess(time.time() - t0, 1.0)


if __name__ == "__main__":
    unittest.main()
