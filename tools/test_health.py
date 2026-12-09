"""Tests of tools/health.py: sizes measured right (braces in texts ignored), the ratchet, and the real code within it."""
from __future__ import annotations

import os
import sys
import unittest

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import health  # noqa: E402


class Measure(unittest.TestCase):
    def test_braces_in_texts_and_comments_are_not_blocks(self):
        cs = 'class A\n{\n    public int F()\n    {\n        var s = "}}}";   // }\n        return 1;\n    }\n\n    public int G() => 2;\n}\n'
        self.assertEqual([("F", 5)], health.functions_cs(cs), "expression-bodied G has no block")
        # a class with a primary constructor is a type, not a function; its methods are measured
        typed = 'class A\n{\n    private sealed class B(int x)\n    {\n        public int M()\n        {\n            return x;\n        }\n    }\n}\n'
        self.assertEqual([("M", 4)], health.functions_cs(typed))
        js = "function a() {\n  var r = /[}]/g; // }\n  return '}';\n}\nfunction b() { return `${1}`; }\n"
        self.assertEqual([("a", 4), ("b", 1)], health.functions_js(js))

    def test_scripts_of_a_page_any_case_any_attributes(self):
        page = '<div>\n<SCRIPT type="text/javascript">\nfunction a() {\n}\n</script >\n</div>'
        (span,) = health.scripts(page)
        self.assertEqual("\nfunction a() {\n}\n", page[span[0]:span[1]])

    def test_python_functions_and_methods(self):
        py = "def f():\n    return 1\n\nclass C:\n    def m(self):\n        x = 1\n        return x\n"
        self.assertEqual([("f", 2), ("C.m", 3)], health.functions_py(py))


class Ratchet(unittest.TestCase):
    def test_new_or_growing_offender_fails_shrinking_passes(self):
        base = {"files": {"a.cs": 900}, "functions": {"a.cs::F": 120}}
        self.assertEqual([], health.problems({"files": {"a.cs": 850}, "functions": {"a.cs::F": 120}}, base))
        grown = health.problems({"files": {"a.cs": 901}, "functions": {}}, base)
        self.assertTrue(grown and "may only shrink" in grown[0])
        new = health.problems({"files": {}, "functions": {"b.js::g": 81}}, base)
        self.assertTrue(new and "never listed" in new[0])

    def test_baseline_never_raises_and_drops_what_is_back_within_budget(self):
        base = {"files": {"a.cs": 900, "b.cs": 700}, "functions": {}}
        now = {"files": {"a.cs": 950, "c.cs": 650}, "functions": {}}
        out = health.baseline(now, base)
        self.assertEqual({"a.cs": 900, "c.cs": 650}, out["files"], "a.cs not raised; b.cs gone back within budget")

    def test_real_code_within_the_ratchet(self):
        self.assertEqual([], health.problems(health.current(), health.load()))


if __name__ == "__main__":
    unittest.main()
