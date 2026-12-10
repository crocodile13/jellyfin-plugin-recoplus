#!/usr/bin/env python3
"""Webhook receiver of the integration test (« hook » container on the test's network): each request received is
written as one JSON line to /out/requests.jsonl (path, headers, body). /redirect answers with a redirect to /stolen:
a request arriving there is a webhook that followed the redirect (with its token)."""
from __future__ import annotations

import json
import os
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

OUT = os.environ.get("HOOK_OUT", "/out/requests.jsonl")


class Handler(BaseHTTPRequestHandler):
    def _record(self):
        n = int(self.headers.get("Content-Length") or 0)
        body = self.rfile.read(n).decode("utf-8", "replace") if n else ""
        with open(OUT, "a", encoding="utf-8") as f:
            f.write(json.dumps({"method": self.command, "path": self.path, "headers": dict(self.headers), "body": body}) + "\n")

    def _answer(self):
        self._record()
        if self.path.startswith("/redirect"):
            self.send_response(302)
            self.send_header("Location", "http://hook:8000/stolen")
            self.end_headers()
            return
        self.send_response(200)
        self.send_header("Content-Type", "application/json")
        self.end_headers()
        self.wfile.write(b"{}")

    do_POST = do_GET = do_PUT = _answer

    def log_message(self, *a):
        pass


if __name__ == "__main__":
    ThreadingHTTPServer(("0.0.0.0", 8000), Handler).serve_forever()
