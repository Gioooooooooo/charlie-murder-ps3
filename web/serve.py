#!/usr/bin/env python3
"""Serves the web build to this machine only: serve.py BUILD GAME CONTENT [port]

  BUILD    output of web/build.py          GAME     the extracted package (the folder with map/, gfx/, *.resources)
  CONTENT  output of tools/convert_content.py, audio_banks.py and build_effects.py (the folder with fx/, gfx/, sfx/)

/play/charlie-1/ is what a website serves (web/site.py), with the same rules for its scripts. /folder/ is a player's folder:
celllink-web.json, the module and title/. That is the game's code and its files, so this listens on 127.0.0.1 and must not
be opened to others.
"""
import http.server
import json
import os
import re
import sys
import urllib.parse

HERE = os.path.dirname(os.path.abspath(__file__))
SKIP = {"content", "runtime", "avatarawards", "save", "shots"}         # the last two: a folder in which the PC build has run
SET = "charlie-1"            # what a website serves, by the list of functions between loader.js and the module (`needs` in start.js). Also in start.js, page.js, index.html, tests/test_browser.js, README.md
TYPES = {".html": "text/html; charset=utf-8", ".css": "text/css", ".js": "text/javascript", ".wasm": "application/wasm", ".json": "application/json"}
# as on the website, where 'self' is missing in connect-src: there only worker.js reaches the network, and there only the player's own copy of the game
PAGE_RULES = ("default-src 'none'; script-src 'self' 'wasm-unsafe-eval'; worker-src 'self'; style-src 'self'; img-src 'self' data: blob:; "
              "connect-src 'self'; base-uri 'none'; form-action 'none'; frame-ancestors 'self'")
SCRIPT_RULES = "default-src 'none'; script-src 'self' 'wasm-unsafe-eval'; worker-src 'self'; connect-src 'self'"


def scripts(build):
    """The set: name -> file. loader.js is made by the build, and is the same for everybody's."""
    return {n: os.path.join(os.path.join(build, "site") if n == "loader.js" else HERE, n) for n in ("start.js", "worker.js", "files.js", "worklet.js", "loader.js")}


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
    disable_nagle_algorithm = True                                # a small file's bytes go right after its headers

    def log_message(self, *a):
        pass

    def reply(self, code, body=b"", kind="application/octet-stream", rules=SCRIPT_RULES, extra=()):
        self.send_response(code)
        # shared memory needs the first two; no-store keeps the game's files out of the browser's cache folder
        for k, v in (("Cross-Origin-Opener-Policy", "same-origin"), ("Cross-Origin-Embedder-Policy", "require-corp"), ("Cache-Control", "no-store"),
                     ("Content-Security-Policy", rules), ("Content-Type", kind), ("Content-Length", str(len(body))), *extra):
            self.send_header(k, v)
        self.end_headers()
        self.wfile.write(body)

    def do_GET(self):
        if self.headers.get("Host", "").rsplit(":", 1)[0] not in ("127.0.0.1", "localhost"):
            return self.reply(403)
        path = urllib.parse.unquote(self.path.split("?")[0])
        if path == "/folder/celllink-web.json":
            return self.reply(200, self.server.manifest, TYPES[".json"])
        f = self.server.files.get(path)
        if not f or not os.path.isfile(f):
            return self.reply(404)
        size = os.path.getsize(f)
        part = re.fullmatch(r"bytes=(\d+)-(\d+)", self.headers.get("Range", ""))
        with open(f, "rb") as h:
            if not part:
                return self.reply(200, h.read(), TYPES.get(os.path.splitext(f)[1], "application/octet-stream"), PAGE_RULES if path == "/" else SCRIPT_RULES)
            a, b = int(part[1]), min(int(part[2]), size - 1)
            if a > b:
                return self.reply(416)
            h.seek(a)
            self.reply(206, h.read(b - a + 1), extra=[("Content-Range", f"bytes {a}-{b}/{size}")])


class Server(http.server.ThreadingHTTPServer):
    allow_reuse_address = os.name != "nt"                         # on Windows that would let a second server take a port in use

    def handle_error(self, request, address):
        if not isinstance(sys.exception(), ConnectionError):      # a closed page drops its connections
            super().handle_error(request, address)


def main():
    if len(sys.argv) < 4:
        sys.exit(__doc__)
    build, game, content = os.path.abspath(sys.argv[1]), sys.argv[2], sys.argv[3]
    port = int(sys.argv[4]) if len(sys.argv) > 4 else 8362
    title = title_files(game, content)
    wasm = os.path.join(build, "site", "charlie.wasm")
    s = Server(("127.0.0.1", port), Handler)
    s.files = {"/" + n: os.path.join(HERE, n or "index.html") for n in ("", "page.js", "page.css")}
    s.files.update({f"/play/{SET}/{n}": f for n, f in scripts(build).items()})
    s.files.update({"/folder/title/" + n: f for n, f in title.items()})
    s.files["/folder/charlie.wasm"] = wasm
    s.manifest = json.dumps({"kind": "celllink-web", "format": 1, "game": "cm", "abi": SET, "wasm": {"path": "charlie.wasm", "size": os.path.getsize(wasm)},
                             "root": "title", "files": [[n, os.path.getsize(f)] for n, f in sorted(title.items())]}).encode()
    print(f"http://127.0.0.1:{port}/  ({len(title)} files)", flush=True)
    s.serve_forever()


if __name__ == "__main__":
    main()
