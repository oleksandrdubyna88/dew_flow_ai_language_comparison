#!/usr/bin/python3 -I
"""Reference solution for task 04 (Rule API), from the draft spec docs/spec-04 04-rule-api.md. PRIVATE.
`python3 -I ref.py` is the HTTP server (PORT); `import ref` gives the pure `RuleApi` the generator drives with fake rule tokens.
Decimals are exact (decimal.Decimal), integers are Python ints; JSON is read with parse_float=Decimal.
"""
import json
import os
import re
import signal
import threading
import uuid
from decimal import Decimal, ROUND_HALF_UP

INT_RE = re.compile(r"-?[0-9]+")
DEC_RE = re.compile(r"-?[0-9]+(\.[0-9]+)?")


class Fail(Exception):
    def __init__(self, code, status):
        self.code, self.status = code, status


class Arg(Exception):
    pass


class OpFail(Exception):
    pass


def jdump(o):
    if o is None:
        return "null"
    if o is True:
        return "true"
    if o is False:
        return "false"
    if isinstance(o, int):
        return str(o)
    if isinstance(o, Decimal):
        return format(o, "f")
    if isinstance(o, str):
        return json.dumps(o, ensure_ascii=False)
    if isinstance(o, list):
        return "[" + ",".join(jdump(x) for x in o) + "]"
    if isinstance(o, dict):
        return "{" + ",".join(json.dumps(k) + ":" + jdump(v) for k, v in o.items()) + "}"
    raise TypeError(type(o))


def loads(text):
    return json.loads(text, parse_float=Decimal)


def conv(v, typ, nullable):
    if v is None:
        if nullable:
            return None
        raise Arg()
    if typ == "integer":
        if isinstance(v, bool):
            raise Arg()
        if isinstance(v, int):
            return v
        if isinstance(v, str) and INT_RE.fullmatch(v):
            return int(v)
        raise Arg()
    if typ == "decimal":
        if isinstance(v, bool):
            raise Arg()
        if isinstance(v, (int, Decimal)):
            return Decimal(v)
        if isinstance(v, str) and DEC_RE.fullmatch(v):
            return Decimal(v)
        raise Arg()
    if typ == "string":
        if isinstance(v, str):
            return v
        raise Arg()
    if typ == "boolean":
        if isinstance(v, bool):
            return v
        raise Arg()
    raise AssertionError(typ)


TYPES = {
    "registry": {
        "id": ("prop", "integer", False, False),
        "size": ("prop", "integer", False, False),
        "find": ("op", [("id", "integer", False)]),
        "names": ("op", []),
    },
    "gauge": {
        "id": ("prop", "integer", False, False),
        "label": ("prop", "string", True, True),
        "unit": ("prop", "string", False, False),
        "reading": ("prop", "decimal", False, True),
        "offset": ("prop", "decimal", False, True),
        "enabled": ("prop", "boolean", False, True),
        "corrected": ("op", []),
        "rounded": ("op", [("digits", "integer", False)]),
        "shift": ("op", [("delta", "decimal", False)]),
        "reset": ("op", []),
    },
    "counter": {
        "id": ("prop", "integer", False, False),
        "label": ("prop", "string", True, True),
        "count": ("prop", "integer", False, False),
        "stride": ("prop", "integer", False, True),
        "limit": ("prop", "integer", True, True),
        "increment": ("op", []),
        "cap": ("op", [("limit", "integer", True)]),
        "reset": ("op", []),
    },
}
PROP_ORDER = {t: [n for n, d in m.items() if d[0] == "prop"] for t, m in TYPES.items()}
NAMES = ["registry", "boiler", "attic", "visits", "tickets"]


class RuleApi:
    def __init__(self, newtoken=lambda: "r" + uuid.uuid4().hex):
        self.newtoken = newtoken
        self.lock = threading.Lock()
        self.rules = {}
        self.obj = {
            "registry": ("registry", {"id": 1}),
            "boiler": ("gauge", {"id": 9007199254740993, "label": "boiler room", "unit": "C", "reading": Decimal("21.5"), "offset": Decimal("-0.25"), "enabled": True}),
            "attic": ("gauge", {"id": 72057594037927937, "label": None, "unit": "C", "reading": Decimal("-3.75"), "offset": Decimal("0.5"), "enabled": False}),
            "visits": ("counter", {"id": 1000000007, "label": "front door", "count": 0, "stride": 1, "limit": None}),
            "tickets": ("counter", {"id": 9223372036854775807, "label": "day pass", "count": 10, "stride": 5, "limit": 25}),
        }

    # ---- reading
    def prop(self, name, p):
        typ, st = self.obj[name]
        if typ == "registry" and p == "size":
            return 5
        return st[p]

    def props_of(self, name):
        typ, st = self.obj[name]
        return {p: self.prop(name, p) for p in PROP_ORDER[typ]}

    # ---- steps
    def step(self, s):
        name = s.get("object")
        if not isinstance(name, str) or name not in self.obj:
            raise Fail("unknown-object", 404)
        typ, st = self.obj[name]
        table = TYPES[typ]
        kind = "get" if "get" in s else "set" if "set" in s else "call"
        member = s[kind]
        if not isinstance(member, str) or member not in table:
            raise Fail("unknown-member", 404)
        d = table[member]
        if kind in ("get", "set") and d[0] == "op":
            raise Fail("not-a-property", 400)
        if kind == "call" and d[0] == "prop":
            raise Fail("not-callable", 400)
        if kind == "get":
            return self.prop(name, member)
        if kind == "set":
            if not d[3]:
                raise Fail("read-only", 400)
            if "value" not in s:
                raise Fail("argument", 400)
            try:
                v = conv(s["value"], d[1], d[2])
            except Arg:
                raise Fail("argument", 400)
            st[member] = v
            return v
        params = d[1]
        args = s.get("args", [])
        if isinstance(args, list) and len(args) != len(params):
            raise Fail("arity", 400)
        if not isinstance(args, list):
            raise Fail("argument", 400)
        try:
            vals = [conv(a, p[1], p[2]) for a, p in zip(args, params)]
        except Arg:
            raise Fail("argument", 400)
        try:
            return self.operate(name, typ, st, member, vals)
        except OpFail:
            raise Fail("operation", 422)

    def operate(self, name, typ, st, op, a):
        if typ == "registry":
            if op == "names":
                return list(NAMES)
            for n, (t2, s2) in self.obj.items():
                if s2["id"] == a[0]:
                    return n
            raise OpFail()
        if typ == "gauge":
            if op == "corrected":
                return st["reading"] + st["offset"]
            if op == "rounded":
                if a[0] < 0 or a[0] > 4:
                    raise OpFail()
                return (st["reading"] + st["offset"]).quantize(Decimal(1).scaleb(-a[0]), rounding=ROUND_HALF_UP)
            if op == "shift":
                if not st["enabled"]:
                    raise OpFail()
                st["reading"] = st["reading"] + a[0]
                return st["reading"]
            if op == "reset":
                st["reading"], st["offset"] = Decimal(0), Decimal(0)
                return None
        if typ == "counter":
            if op == "increment":
                if st["limit"] is not None and st["count"] + st["stride"] > st["limit"]:
                    raise OpFail()
                st["count"] += st["stride"]
                return st["count"]
            if op == "cap":
                st["limit"] = a[0]
                return st["limit"]
            if op == "reset":
                st["count"] = 0
                return None
        raise AssertionError((typ, op))

    # ---- requests
    def handle(self, method, path, query, headers, body):
        with self.lock:
            seg = path.split("/")[1:]
            if method == "POST" and seg == ["rules"]:
                results = []
                for i, s in enumerate(body["steps"]):
                    try:
                        results.append({"value": self.step(s)})
                    except Fail as f:
                        return f.status, {"error": f.code, "step": i}
                tok = self.newtoken()
                obj = {"rule": tok, "results": results}
                self.rules[tok] = obj
                return 200, obj
            if method == "GET" and len(seg) == 2 and seg[0] == "objects":
                if seg[1] not in self.obj:
                    return 404, {"error": "unknown-object", "step": None}
                return 200, {"name": seg[1], "type": self.obj[seg[1]][0], "properties": self.props_of(seg[1])}
            if method == "GET" and len(seg) == 2 and seg[0] == "rules":
                if seg[1] not in self.rules:
                    return 404, {"error": "unknown-rule", "step": None}
                return 200, self.rules[seg[1]]
            return 404, {"error": "unknown-object", "step": None}


def serve():
    from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
    from urllib.parse import unquote, urlsplit

    api = RuleApi()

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
            body = loads(raw.decode("utf-8")) if raw else None
            status, obj = api.handle(self.command, unquote(urlsplit(self.path).path), None, {}, body)
            data = jdump(obj).encode("utf-8")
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
