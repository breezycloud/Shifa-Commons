#!/usr/bin/env python3
"""Serves a Flutter web build with single-page fallback: spa_server.py <dir> <port>"""
import http.server, os, sys

root, port = os.path.abspath(sys.argv[1]), int(sys.argv[2])


class H(http.server.SimpleHTTPRequestHandler):
    def __init__(self, *a, **k):
        super().__init__(*a, directory=root, **k)

    def send_head(self):
        path = self.translate_path(self.path.split("?")[0])
        if not os.path.exists(path) and "." not in os.path.basename(path):
            self.path = "/index.html"
        return super().send_head()

    def log_message(self, *a):
        pass


http.server.ThreadingHTTPServer(("localhost", port), H).serve_forever()
