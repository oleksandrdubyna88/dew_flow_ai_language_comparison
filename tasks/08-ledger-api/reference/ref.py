#!/usr/bin/python3 -I
"""Reference solution for task 08 (Ledger API), from the draft spec docs/specs-web 08-ledger-api.md. PRIVATE.
`python3 -I ref.py` is the server (PORT); `import ref` gives the pure `Ledger` the generator drives with fake, hex-rich uuids.
Money is integer hundredths throughout.
"""
import json
import os
import re
import signal
import threading
import uuid

MONEY = re.compile(r"^(0|[1-9][0-9]{0,14})\.[0-9]{2}$")
KEY = re.compile(r"^[A-Za-z0-9._~-]{1,64}$")
PATHID = re.compile(r"^[A-Za-z0-9-]{1,64}$")


def parse_money(v):
    if not isinstance(v, str) or not MONEY.fullmatch(v):
        return None
    w, f = v.split(".")
    return int(w) * 100 + int(f)


def fmt(c):
    return "%d.%02d" % (c // 100, c % 100)


def fee_of(c):
    return (c * 5 + 500) // 1000


class Ledger:
    def __init__(self, newid=lambda: str(uuid.uuid4())):
        self.newid = newid
        self.accounts = {}
        self.transfers = {}
        self.keys = {}
        self.collected = 0
        self.lock = threading.Lock()

    @staticmethod
    def err(status, code):
        return status, {"error": code}

    def handle(self, method, path, query, headers, raw):
        with self.lock:
            return self._handle(method, path, headers, raw)

    def _handle(self, method, path, headers, raw):
        seg = path.split("/")[1:]
        if method == "POST" and seg == ["accounts"]:
            return self.post_account(raw)
        if method == "POST" and seg == ["transfers"]:
            return self.post_transfer(headers, raw)
        if method == "GET" and len(seg) == 2 and seg[0] == "accounts":
            a = self.accounts.get(seg[1])
            if a is None:
                return self.err(404, "not-found")
            return 200, {"account": {"id": seg[1], "balance": fmt(a)}}
        if method == "GET" and len(seg) == 2 and seg[0] == "transfers":
            t = self.transfers.get(seg[1])
            if t is None:
                return self.err(404, "not-found")
            return 200, {"transfer": t}
        if method == "GET" and seg == ["fees"]:
            return 200, {"fees": {"collected": fmt(self.collected)}}
        return self.err(404, "not-found")

    def post_account(self, raw):
        if len(raw) > 4096:
            return self.err(413, "payload-too-large")
        body = json.loads(raw.decode("utf-8"))
        c = parse_money(body.get("openingBalance"))
        if c is None:
            return self.err(422, "invalid-amount")
        i = self.newid()
        self.accounts[i] = c
        return 201, {"account": {"id": i, "balance": fmt(c)}}

    def post_transfer(self, headers, raw):
        if len(raw) > 4096:
            return self.err(413, "payload-too-large")
        key = headers.get("idempotency-key")
        if key is None or not KEY.fullmatch(key):
            return self.err(400, "idempotency-key-missing")
        if key in self.keys:
            body0, status, obj = self.keys[key]
            if body0 == raw:
                return status, obj
            return self.err(409, "idempotency-key-mismatch")
        status, obj = self._transfer(json.loads(raw.decode("utf-8")))
        self.keys[key] = (raw, status, obj)
        return status, obj

    def _transfer(self, b):
        amount = parse_money(b.get("amount"))
        if amount is None or amount == 0:
            return self.err(422, "invalid-amount")
        frm, to = b.get("from"), b.get("to")
        if isinstance(frm, str) and isinstance(to, str) and frm == to:  # R18 (2026-11-12): equal means two equal strings
            return self.err(422, "same-account")
        if not isinstance(frm, str) or frm not in self.accounts:
            return self.err(422, "unknown-account")
        if not isinstance(to, str) or to not in self.accounts:
            return self.err(422, "unknown-account")
        fee = fee_of(amount)
        if self.accounts[frm] < amount + fee:
            return self.err(422, "insufficient-funds")
        self.accounts[frm] -= amount + fee
        self.accounts[to] += amount
        self.collected += fee
        i = self.newid()
        t = {"id": i, "from": frm, "to": to, "amount": fmt(amount), "fee": fmt(fee)}
        self.transfers[i] = t
        return 201, {"transfer": t}


def serve():
    from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
    from urllib.parse import urlsplit

    led = Ledger()

    class H(BaseHTTPRequestHandler):
        protocol_version = "HTTP/1.1"

        def setup(self):
            super().setup()
            import socket
            self.request.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1)

        def log_message(self, *a):
            pass

        def run(self):
            n = int(self.headers.get("Content-Length") or 0)
            raw = self.rfile.read(n) if n else b""
            headers = {k.lower(): v for k, v in self.headers.items()}
            try:
                status, obj = led.handle(self.command, urlsplit(self.path).path, None, headers, raw)
            except Exception:
                status, obj = 422, {"error": "invalid-amount"}
            data = json.dumps(obj, separators=(",", ":")).encode("utf-8")
            self.send_response(status)
            self.send_header("Content-Type", "application/json; charset=utf-8")
            self.send_header("Content-Length", str(len(data)))
            self.end_headers()
            self.wfile.write(data)

        do_GET = do_POST = run

    class S(ThreadingHTTPServer):
        daemon_threads = True
        request_queue_size = 64

    srv = S(("127.0.0.1", int(os.environ["PORT"])), H)
    signal.signal(signal.SIGTERM, lambda *a: os._exit(0))
    srv.serve_forever()


if __name__ == "__main__":
    serve()
