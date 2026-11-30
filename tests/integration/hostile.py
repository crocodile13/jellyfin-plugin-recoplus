#!/usr/bin/env python3
"""Seerr malveillant du test d'intégration (conteneur « hostile » sur le réseau du test) : relaie chaque requête au vrai
Seerr (UPSTREAM), puis abîme la réponse selon le mode choisi par le test (POST /__mode?m=…) :

- html   : du HTML et des scripts dans chaque texte, des adresses javascript: et des chemins hors TMDb pour les images ;
- types  : des types faux (texte à la place d'un nombre ou d'un objet, objet à la place d'une liste), nombres absurdes ;
- big    : listes gonflées (chaque élément répété), textes immenses ;
- huge   : réponse de plus de 20 Mo ;
- broken : JSON tronqué ;
- slow   : réponse après 40 s ;
- error  : erreur 500 ;
- off    : relais fidèle.

Rien n'est écrit sur disque ; l'en-tête de la clé d'API passe tel quel au vrai Seerr (réseau du test seulement).
"""
from __future__ import annotations

import json
import os
import re
import time
import urllib.error
import urllib.request
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

UPSTREAM = os.environ.get("UPSTREAM", "http://seerr:5055").rstrip("/")
# seuls les chemins de l'API Seerr sont relayés, vers l'hôte fixe ci-dessus (jamais une adresse tirée de la requête)
API_PATH = re.compile(r"^/api/v1/[A-Za-z0-9/_.,:+%=&?-]{0,500}$")
MODE = {"m": "off"}
XSS = '<img src=x onerror="window.__rpxss=1"><script>window.__rpxss=1</script>'
TEXT_KEYS = {"title", "name", "originalTitle", "originalName", "overview", "tagline", "character", "job", "department"}
IMAGE_KEYS = {"posterPath", "backdropPath", "profilePath", "stillPath", "logoPath", "poster_path", "backdrop_path"}


def mutate(node, mode, depth=0):
    if isinstance(node, dict):
        out = {}
        for k, v in node.items():
            if mode == "html" and k in TEXT_KEYS and isinstance(v, str):
                out[k] = v + " " + XSS
            elif mode == "html" and k in IMAGE_KEYS:
                out[k] = "javascript:window.__rpxss=1//" if hash(k) % 2 else '/../../x.jpg" onerror="window.__rpxss=1'
            elif mode == "types" and isinstance(v, (int, float)) and not isinstance(v, bool):
                out[k] = ["1e308", -999999999, "NaN", None, {"x": 1}][depth % 5]
            elif mode == "types" and isinstance(v, dict) and k in ("mediaInfo", "collection", "belongsToCollection"):
                out[k] = "pas un objet"
            elif mode == "types" and isinstance(v, list) and k in ("genres", "keywords", "productionCountries", "results"):
                out[k] = {"pas": "une liste"} if depth > 0 else v
            elif mode == "big" and isinstance(v, str) and k in TEXT_KEYS:
                out[k] = v + "x" * 100_000
            else:
                out[k] = mutate(v, mode, depth + 1)
        return out
    if isinstance(node, list):
        items = [mutate(x, mode, depth + 1) for x in node]
        return items * 50 if mode == "big" and depth < 3 else items
    return node


class Handler(BaseHTTPRequestHandler):
    def log_message(self, *a):
        pass

    def _send(self, code, body: bytes, ctype="application/json"):
        self.send_response(code)
        self.send_header("Content-Type", ctype)
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def _relay(self):
        if self.path.startswith("/__mode"):
            MODE["m"] = self.path.split("m=", 1)[-1] if "m=" in self.path else "off"
            return self._send(200, json.dumps(MODE).encode())
        m = MODE["m"]
        if m == "error":
            return self._send(500, b'{"message":"boom"}')
        if m == "slow":
            time.sleep(40)
        if not API_PATH.match(self.path) or "//" in self.path or ".." in self.path:
            return self._send(404, b'{"message":"not found"}')
        n = min(int(self.headers.get("Content-Length") or 0), 1 << 20)
        data = self.rfile.read(n) if n else None
        headers = {k: v for k, v in self.headers.items() if k.lower() in ("x-api-key", "x-api-user", "content-type", "accept")}
        req = urllib.request.Request(UPSTREAM + self.path, data=data, method=self.command, headers=headers)
        try:
            with urllib.request.urlopen(req, timeout=60) as r:
                code, raw = r.status, r.read()
        except urllib.error.HTTPError as e:
            code, raw = e.code, e.read()
        if m == "huge":
            return self._send(code, b'{"pad":"' + b"x" * (21 * 1024 * 1024) + b'"}')
        if m == "broken":
            return self._send(code, raw[: max(1, len(raw) // 2)])
        if m in ("html", "types", "big"):
            try:
                raw = json.dumps(mutate(json.loads(raw), m)).encode()
            except ValueError:
                pass
        return self._send(code, raw)

    do_GET = do_POST = do_PUT = do_DELETE = _relay


if __name__ == "__main__":
    ThreadingHTTPServer(("0.0.0.0", 8000), Handler).serve_forever()
