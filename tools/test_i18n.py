"""Tests of tools/i18n.py: leftover keys (a key still written in French counts as used), dictionaries out of step,
texts still in French, the real dictionaries clean (no key that no source uses), and the lexer."""
from __future__ import annotations

import json
import os
import sys
import unittest

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import i18n  # noqa: E402
import i18n_scan  # noqa: E402

D = {
    "fr": {"off": "coupé", "off|feminine": "coupée", "For you": "Pour toi", "Experimental mode": "Mode expérimental"},
    "de": {"off": "aus", "off|feminine": "aus", "For you": "Für dich", "Experimental mode": "Experimenteller Modus"},
    "es": {"off": "desactivado", "off|feminine": "desactivada", "For you": "Para ti", "Experimental mode": "Modo experimental"},
}


class Inventory(unittest.TestCase):
    def test_leftover_keys_are_found(self):
        src = "t('For you'); t('off'); t('off|feminine'); // t('Experimental mode') in a comment is no use"
        self.assertEqual(["Experimental mode"], i18n.unused(D, i18n_scan.scan_js(src)))
        self.assertEqual([], i18n.unused(D, i18n_scan.scan_js(src + "\nt('Experimental mode');")))
        self.assertEqual([], i18n.unused({"fr": {"the user's order": "l'ordre"}}, i18n_scan.scan_js("t('the user\\'s order')")), "escaped quote")
        part = i18n_scan.scan_js("t('For you, and more')")
        self.assertIn("For you", i18n.unused(D, part), "part of a longer text is not a use")

    def test_a_key_still_written_in_french_is_used(self):
        lits = i18n_scan.scan_cs('Texts.T("Mode expérimental", lang); Texts.T("For you", lang); Texts.T("off", l); Texts.T("coupée", l);')
        self.assertEqual([], i18n.unused(D, lits))
        self.assertEqual(["Mode expérimental", "coupée"], [x.value for x in i18n.still_french(D, lits)])

    def test_enum_options_are_uses(self):
        lits = i18n_scan.scan_js("['Mode', 'For you', 'enum:On=off,Off=off|feminine']")
        self.assertEqual(["Experimental mode"], i18n.unused(D, lits))

    def test_out_of_step(self):
        broken = {lang: dict(d) for lang, d in D.items()}
        del broken["de"]["For you"]
        self.assertEqual(["de: For you"], i18n.out_of_step(broken))

    def test_french_quotation_marks_are_tied_and_visible(self):
        text = i18n.written({"b": "rangée « {0} »", "a": "x"}, True)
        self.assertEqual(json.loads(text), {"a": "x", "b": "rangée «\u00a0{0}\u00a0»"})
        self.assertIn("«\\u00a0{0}\\u00a0»", text)
        self.assertLess(text.index('"a"'), text.index('"b"'))
        self.assertNotIn("u00a0", i18n.written({"a": "« x »"}, False), "French only")

    def test_real_dictionaries_hold_no_leftover(self):
        d = i18n.load()
        texts = i18n.source_texts()
        self.assertEqual([], i18n.unused(d, texts))
        self.assertEqual([], i18n.out_of_step(d))
        stray = [x for x in i18n.still_french(d, texts) if x.path not in i18n.DATA]
        self.assertEqual([], [f"{x.path}: {x.value}" for x in stray], "the code is English: a French key only in the data files")


class Scan(unittest.TestCase):
    """The lexer finds the texts a reader sees, and nothing a comment or a regular expression holds."""

    def values(self, lits):
        return [x.value for x in lits]

    def test_cs(self):
        src = ('var a = "Pour toi"; // "commentaire"\n/* "bloc" */ char q = \'"\'; var v = @"c:\\x ""y""";\n'
               'var i = $"x{(k == "tv" ? "tv" : "movies")}y{{z}}"; var e = "a\\"b\\u00e9";')
        self.assertEqual(["Pour toi", 'c:\\x "y"', "tv", "tv", "movies", 'a"bé'], self.values(i18n_scan.scan_cs(src)))
        raw = 'var j = """\n  {"a":"b"}\n  """; var k = "après";'
        self.assertEqual(['\n  {"a":"b"}\n  ', "après"], self.values(i18n_scan.scan_cs(raw)), "raw string literal")

    def test_js(self):
        src = "var r = /['\"]+/g, d = a / b / c; t('l\\'ordre'); /* 'non' */ x = \"deux\"; // 'non'\nif (/\\(e/.test(s)) { t('oui'); }"
        self.assertEqual(["l'ordre", "deux", "oui"], self.values(i18n_scan.scan_js(src)))

    def test_js_template(self):
        tpl = i18n_scan.scan_js("var a = `x ${f('y', {z: 1})} w`; t('après');")
        self.assertEqual(["y", "x ${f('y', {z: 1})} w", "après"], self.values(tpl), "template literal with code inside")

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
