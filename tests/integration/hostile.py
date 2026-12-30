#!/usr/bin/env python3
"""Malicious Seerr of the integration test (« hostile » container on the test's network): relays each request to the
real Seerr (UPSTREAM), then damages the answer by the mode the test chose (POST /__mode?m=…):

- html   : HTML and scripts in every text, javascript: addresses and paths outside TMDb for the images;
- types  : wrong types (text instead of a number or an object, object instead of a list), absurd numbers;
- odd    : JSON that parses but holds what no field can: infinite numbers (1e999), half a character, numbers and nulls in
           the lists of people, an unknown character set;
- big    : inflated lists (each item repeated), huge texts;
- huge   : an answer over 20 MB;
- broken : truncated JSON;
- slow   : an answer after 40 s;
- error  : error 500;
- off    : faithful relay.

Nothing is written to disk; the API key header goes as it is to the real Seerr (the test's network only).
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
# only the paths of Seerr's API are relayed, to the fixed host above (never an address taken from the request)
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
                out[k] = "javascript:window.__rpxss=1//" if k.startswith("poster") else '/../../x.jpg" onerror="window.__rpxss=1'
            elif mode == "types" and isinstance(v, (int, float)) and not isinstance(v, bool):
                out[k] = ["1e308", -999999999, "NaN", None, {"x": 1}][depth % 5]
            elif mode == "types" and isinstance(v, dict) and k in ("mediaInfo", "collection", "belongsToCollection"):
                out[k] = "pas un objet"
            elif mode == "types" and isinstance(v, list) and k in ("genres", "keywords", "productionCountries", "results"):
                out[k] = {"pas": "une liste"} if depth > 0 else v
            elif mode == "odd" and k in ("voteAverage", "popularity"):
                out[k] = float("inf")   # written « Infinity » by Python, replaced below by a number JSON accepts
            elif mode == "odd" and k == "overview":
                out[k] = "\ud83d"
            elif mode == "big" and isinstance(v, str) and k in TEXT_KEYS:
                out[k] = v + "x" * 100_000
            else:
                out[k] = mutate(v, mode, depth + 1)
        return out
    if isinstance(node, list):
        if mode == "odd" and depth > 0:
            node = [1, None, *node]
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
        if m in ("html", "types", "odd", "big"):
            try:
                raw = json.dumps(mutate(json.loads(raw), m)).replace("Infinity", "1e999").encode()
            except ValueError:
                pass
        if m == "odd":
            return self._send(code, raw, "application/json; charset=nope")
        return self._send(code, raw)

    do_GET = do_POST = do_PUT = do_DELETE = _relay


if __name__ == "__main__":
    ThreadingHTTPServer(("0.0.0.0", 8000), Handler).serve_forever()
