#!/usr/bin/env python3
"""Résumé de couverture (Cobertura, coverlet) en Markdown : total et part de lignes couvertes par assembly, puis les
fichiers les moins couverts. Usage : python tools/coverage.py coverage.cobertura.xml"""
from __future__ import annotations

import sys
import xml.etree.ElementTree as ET
from collections import defaultdict


def main(path: str) -> int:
    with open(path, encoding="utf-8") as f:
        text = f.read()
    # un rapport Cobertura ne déclare aucune entité : refusé sinon, pour qu'un XML piégé (expansion d'entités) ne passe pas
    if "<!ENTITY" in text:
        print(f"{path}: entity declaration found, refused", file=sys.stderr)
        return 1
    root = ET.fromstring(text)  # nosemgrep: use-defused-xml-parse — contrôlé juste au-dessus
    files: dict = defaultdict(lambda: [0, 0])   # fichier → [couvertes, total]
    pkgs: dict = defaultdict(lambda: [0, 0])
    for pkg in root.iter("package"):
        for cls in pkg.iter("class"):
            name = cls.get("filename", "?").replace("\\", "/").split("/src/")[-1]
            if "/obj/" in name:   # code généré à la compilation (expressions régulières)
                continue
            seen = set()
            for line in cls.iter("line"):
                n = line.get("number")
                if n in seen:
                    continue
                seen.add(n)
                hit = int(line.get("hits", "0")) > 0
                for d in (files[name], pkgs[pkg.get("name", "?")]):
                    d[0] += hit
                    d[1] += 1
    pct = lambda c: 100.0 * c[0] / c[1] if c[1] else 0.0
    total = [sum(v[0] for v in pkgs.values()), sum(v[1] for v in pkgs.values())]
    out = [f"### Couverture des tests unitaires : {pct(total):.1f} % des lignes", "", "| Assembly | Lignes | Couvertes |", "|---|---|---|"]
    out += [f"| {k} | {v[1]} | {pct(v):.1f} % |" for k, v in sorted(pkgs.items())]
    out += ["", "Fichiers les moins couverts (100 lignes et plus) :", "", "| Fichier | Lignes | Couvertes |", "|---|---|---|"]
    low = sorted(((k, v) for k, v in files.items() if v[1] >= 100), key=lambda kv: pct(kv[1]))[:15]
    out += [f"| {k} | {v[1]} | {pct(v):.1f} % |" for k, v in low]
    print("\n".join(out))
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1]))
