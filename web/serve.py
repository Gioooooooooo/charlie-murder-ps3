#!/usr/bin/env python3
"""Serves the web build to this machine only: serve.py BUILD GAME CONTENT [port]

  BUILD    output of web/build.py          GAME     the extracted package (the folder with map/, gfx/, *.resources)
  CONTENT  output of tools/convert_content.py, audio_banks.py and build_effects.py (the folder with fx/, gfx/, sfx/)

The module holds the game's code and /title its files: this listens on 127.0.0.1 and must not be opened to others.
"""
import http.server
import os
import re
import sys
import urllib.parse

HERE = os.path.dirname(os.path.abspath(__file__))
SKIP = {"content", "runtime", "avatarawards"}
TYPES = {".html": "text/html; charset=utf-8", ".js": "text/javascript", ".wasm": "application/wasm", ".txt": "text/plain; charset=utf-8"}


def title_files(game, content):
    """name in the title folder -> file: the game's own data files, and the converted content as Content/"""
    out = {}

    def add(root, prefix):
        for d, _, names in os.walk(root):
            rel = os.path.relpath(d, root).replace("\\", "/")
            for n in names:
                out[prefix + ("" if rel == "." else rel + "/") + n] = os.path.join(d, n)
    for e in os.scandir(game):
        if e.is_dir() and e.name.lower() not in SKIP:
            add(e.path, e.name + "/")
        elif e.name.endswith(".resources"):
            out[e.name] = e.path
    add(content, "Content/")
    return {k: v for k, v in out.items() if not k.endswith((".fpo", ".fcg"))}      # the PS3's shader programs


class Handler(http.server.BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"

    def log_message(self, *a):
        pass

    def reply(self, code, body=b"", kind="application/octet-stream", extra=()):
        self.send_response(code)
        # shared memory needs the first two; no-store keeps the game's files out of the browser's cache folder
        for k, v in (("Cross-Origin-Opener-Policy", "same-origin"), ("Cross-Origin-Embedder-Policy", "require-corp"), ("Cache-Control", "no-store"),
                     ("Content-Type", kind), ("Content-Length", str(len(body))), *extra):
            self.send_header(k, v)
        self.end_headers()
        self.wfile.write(body)

    def do_GET(self):
        if self.headers.get("Host", "").rsplit(":", 1)[0] not in ("127.0.0.1", "localhost"):
            return self.reply(403)
        path = urllib.parse.unquote(self.path.split("?")[0])
        if path == "/title.txt":
            return self.reply(200, self.server.manifest, TYPES[".txt"])
        if path.startswith("/title/"):
            f = self.server.title.get(path[7:])
        elif path in ("/charlie.js", "/charlie.wasm"):
            f = os.path.join(self.server.site, path[1:])
        elif path == "/" or path in ("/page.js", "/worker.js", "/files.js", "/worklet.js"):
            f = os.path.join(HERE, path[1:] or "index.html")
        else:
            f = None
        if not f or not os.path.isfile(f):
            return self.reply(404)
        size = os.path.getsize(f)
        part = re.fullmatch(r"bytes=(\d+)-(\d+)", self.headers.get("Range", ""))
        with open(f, "rb") as h:
            if not part:
                return self.reply(200, h.read(), TYPES.get(os.path.splitext(f)[1], "application/octet-stream"))
            a, b = int(part[1]), min(int(part[2]), size - 1)
            if a > b:
                return self.reply(416)
            h.seek(a)
            self.reply(206, h.read(b - a + 1), extra=[("Content-Range", f"bytes {a}-{b}/{size}")])


class Server(http.server.ThreadingHTTPServer):
    def handle_error(self, request, address):
        if not isinstance(sys.exception(), ConnectionError):      # a closed page drops its connections
            super().handle_error(request, address)


def main():
    if len(sys.argv) < 4:
        sys.exit(__doc__)
    build, game, content = sys.argv[1:4]
    port = int(sys.argv[4]) if len(sys.argv) > 4 else 8362
    s = Server(("127.0.0.1", port), Handler)
    s.site = os.path.join(os.path.abspath(build), "site")
    s.title = title_files(game, content)
    s.manifest = "".join(f"{os.path.getsize(p)} {n}\n" for n, p in sorted(s.title.items())).encode()
    print(f"http://127.0.0.1:{port}/  ({len(s.title)} files)", flush=True)
    s.serve_forever()


if __name__ == "__main__":
    main()
