"""celllink.py CELLLINK: as much of CellLink as two players in browsers need, for test_online.js. CELLLINK is the server folder of a
CellLink checkout, which is not in this repository. Its relay.py, live.py and matchmaking.py do their real work here; the calls below
stand in for its website. The first line of the output has the ports, the others tell what a player's game does now. It ends with its input."""
import json
import os
import re
import secrets
import sys
import tempfile
import threading
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from urllib.parse import parse_qs, urlsplit

DATA = tempfile.TemporaryDirectory()
os.environ["CELLLINK_DATA"] = DATA.name        # not the checkout's own data: that is a real server's
sys.path.insert(0, sys.argv[1])
import live  # noqa: E402
import matchmaking  # noqa: E402
import relay  # noqa: E402

HELD = 5        # seconds that a call for messages waits; the website holds it for 25


class Copy:
    """A game in one tab."""

    def __init__(self, uid):
        self.uid, self.handle, self.status, self.texts, self.new = uid, f"Player {uid}", None, [], threading.Condition()

    def send(self, kind, ident, text):
        with self.new:
            self.texts.append({"n": len(self.texts) + 1, "type": kind, "id": ident, "text": text.decode()})
            self.new.notify_all()

    def note(self, text):
        before, self.status = self.status, live.parse_status(text.encode())
        seen = ("state", "role", "players")
        if not before or any(getattr(before, k) != getattr(self.status, k) for k in seen):
            print(json.dumps({"who": self.uid, **{k: getattr(self.status, k) for k in seen}}), flush=True)


copies, rooms = {}, {}


def ticket(copy, host, way):
    text = live.make_ticket(host.status, None, host.handle, way, uid=host.uid)
    ident = re.search(rb"^id=(\w+)", text, re.M)[1].decode()
    copy.send("ticket", ident, text)
    return ident


def bring(copy, host):
    """Tickets into the host's game through the relay: the host needs one too, once. The id of the copy's."""
    session = host.status.session
    if session not in rooms:
        rooms[session] = admin.create()
        ticket(host, host, rooms[session]["relay"])
    return ticket(copy, host, admin.add(rooms[session]["room"])["relay"])


def search(copy, text):
    if not text:
        return                  # the game has stopped searching
    asked = matchmaking.parse_search(text.encode())
    games = [c for c in copies.values() if c is not copy and c.status and c.status.role == live.HOST and c.status.open and c.status.state == "lobby"]
    ident = bring(copy, games[0]) if games else None
    copy.send("found", asked.id, matchmaking.make_found(asked.id, asked.kind, "joining" if ident else "none", ticket=ident))


class Calls(BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"

    def answer(self, data):
        body = json.dumps(data).encode()
        self.send_response(200)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def do_GET(self):                                           # wait?copy=..&after=..
        asked = {k: v[0] for k, v in parse_qs(urlsplit(self.path).query).items()}
        copy, after = copies[asked["copy"]], int(asked["after"])
        with copy.new:
            copy.new.wait_for(lambda: len(copy.texts) > after, HELD)
            texts = copy.texts[after:]
        self.answer({"messages": texts})

    def do_POST(self):
        name, m = self.path.rpartition("/")[2], json.loads(self.rfile.read(int(self.headers["Content-Length"])))
        if name == "open":
            ident = secrets.token_hex(8)
            copy = copies[ident] = Copy(m["uid"])
            return self.answer({"copy": ident, "handle": copy.handle, "uid": copy.uid, "xuid": "0", "address": "240.0.0.1"})
        copy, answer = copies[m["copy"]], {}
        if name == "status":
            copy.note(m["text"])
        elif name == "search":
            search(copy, m["text"])
        elif name == "join":
            host = next(c for c in copies.values() if c.uid == m["account"])
            bring(copy, host)
            answer = {"message": f"You join {host.handle}."}
        elif name == "close":
            del copies[m["copy"]]
        self.answer(answer)

    def log_message(self, *_):
        pass


class Website(ThreadingHTTPServer):
    daemon_threads = True

    def handle_error(self, request, address):
        if not isinstance(sys.exception(), ConnectionError):    # a copy that ends drops the call that waits
            super().handle_error(request, address)


with DATA as folder:
    udp = relay.Server(port=0, admin_port=0, data_dir=folder).start()
    admin = relay.Admin(udp.admin_port, Path(folder) / "relay_admin.key")
    web = Website(("127.0.0.1", 0), Calls)
    threading.Thread(target=web.serve_forever, daemon=True).start()
    print(json.dumps({"http": web.server_port, "relay": udp.port}), flush=True)
    sys.stdin.read()
    udp.stop()
