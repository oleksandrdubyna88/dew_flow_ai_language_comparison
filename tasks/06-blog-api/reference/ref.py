#!/usr/bin/python3 -I
"""Reference solution for task 06 (Blog API), written from the draft spec docs/specs-web 06-blog-api.md. PRIVATE, never shown to an agent.

Two uses: `python3 -I ref.py` is the HTTP server (PORT, JWT_SECRET, TOKEN_TTL_SECONDS); `import ref` gives the pure model `Blog`
that the held-out generator drives with a symbolic clock and symbolic tokens (so the expected transcripts are computed from this logic,
then cross-checked by hand-written expectations in gen.py and by the visible samples).
"""
import base64
import hashlib
import hmac
import json
import os
import re
import signal
import sys
import threading
import time

HEADER_B64 = "eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9"
B64URL = re.compile(r"^[A-Za-z0-9_-]+$")
USERNAME = re.compile(r"^[A-Za-z0-9_]+$")
TAGCH = re.compile(r"^[A-Za-z0-9_-]+$")
ALNUM = re.compile(r"[A-Za-z0-9]")


def b64u(b):
    return base64.urlsafe_b64encode(b).rstrip(b"=").decode("ascii")


def unb64u(s):
    return base64.urlsafe_b64decode(s + "=" * (-len(s) % 4))


def sign(secret, payload_b64, header_b64=HEADER_B64):
    mac = hmac.new(secret.encode("utf-8"), (header_b64 + "." + payload_b64).encode("ascii"), hashlib.sha256).digest()
    return b64u(mac)


def make_token(secret, sub, iat, exp):
    payload = b64u(json.dumps({"sub": sub, "iat": iat, "exp": exp}, separators=(",", ":")).encode("utf-8"))
    return HEADER_B64 + "." + payload + "." + sign(secret, payload)


def verify_real(secret, token, now_s, users):
    """R7. Returns the username or None."""
    parts = token.split(".")
    if len(parts) != 3 or not all(parts) or not all(B64URL.match(p) for p in parts):
        return None
    try:
        # R7 (2026-11-12): each part is the exact base64url encoding of its bytes (no length 4k+1, no set unused bits).
        if any(b64u(unb64u(p)) != p for p in parts):
            return None
        header = json.loads(unb64u(parts[0]))
        if not isinstance(header, dict) or header.get("alg") != "HS256":
            return None
        want = hmac.new(secret.encode("utf-8"), (parts[0] + "." + parts[1]).encode("ascii"), hashlib.sha256).digest()
        if not hmac.compare_digest(unb64u(parts[2]), want):
            return None
        payload = json.loads(unb64u(parts[1]))
    except Exception:
        return None
    if not isinstance(payload, dict):
        return None
    sub, exp = payload.get("sub"), payload.get("exp")
    if not isinstance(sub, str) or sub not in users:
        return None
    if isinstance(exp, bool) or not isinstance(exp, int) or not exp > now_s:
        return None
    return sub


class RealClock:
    def stamp(self):
        t = time.time()
        ms = int(t * 1000)
        return time.strftime("%Y-%m-%dT%H:%M:%S", time.gmtime(ms // 1000)) + ".%03dZ" % (ms % 1000)

    def now_s(self):
        return int(time.time())


class RealTokens:
    def __init__(self, secret, ttl, clock):
        self.secret, self.ttl, self.clock = secret, ttl, clock

    def issue(self, username):
        iat = self.clock.now_s()
        return make_token(self.secret, username, iat, iat + self.ttl)

    def verify(self, token, users):
        return verify_real(self.secret, token, self.clock.now_s(), users)


def clen(s):
    return len(s)  # Python str: code points


class Blog:
    """The state and the rules of the spec. handle() gets a parsed request and returns (status, JSON-able object or None)."""

    def __init__(self, clock, tokens):
        self.clock, self.tokens = clock, tokens
        self.users = {}          # username -> dict(email, password)
        self.emails = {}         # email -> username
        self.follows = set()     # (follower, followed)
        self.articles = []       # list of dict in creation order (existing only)
        self.next_comment = 1
        self.lock = threading.Lock()

    # ---- helpers
    def err(self, status, msg):
        return status, {"errors": {"body": [msg]}}

    def profile_inner(self, username, requester):
        return {"username": username, "bio": None, "image": None, "following": requester is not None and (requester, username) in self.follows}

    def user_obj(self, username, token):
        u = self.users[username]
        return {"user": {"username": username, "email": u["email"], "bio": None, "image": None, "token": token}}

    def article_inner(self, a, requester):
        return {"slug": a["slug"], "title": a["title"], "description": a["description"], "body": a["body"], "tagList": list(a["tagList"]),
                "createdAt": a["createdAt"], "updatedAt": a["updatedAt"], "author": self.profile_inner(a["author"], requester)}

    def comment_inner(self, c, requester):
        return {"id": c["id"], "body": c["body"], "createdAt": c["createdAt"], "updatedAt": c["updatedAt"], "author": self.profile_inner(c["author"], requester)}

    def find_article(self, slug):
        for a in self.articles:
            if a["slug"] == slug:
                return a
        return None

    def slug_for(self, title):
        base = re.sub(r"[^a-z0-9]+", "-", re.sub(r"[A-Z]", lambda m: m.group(0).lower(), title))
        # characters of A-Z became a-z first; every maximal run of other characters becomes one "-"
        base = base.strip("-")
        existing = {a["slug"] for a in self.articles}
        if base not in existing:
            return base
        k = 2
        while "%s-%d" % (base, k) in existing:
            k += 1
        return "%s-%d" % (base, k)

    # ---- validation of body members
    @staticmethod
    def text_ok(v, lo, hi):
        return isinstance(v, str) and lo <= clen(v) <= hi

    def valid_username(self, v):
        return self.text_ok(v, 1, 32) and USERNAME.match(v) is not None

    def valid_email(self, v):
        return self.text_ok(v, 3, 254) and v.count("@") == 1 and not v.startswith("@") and not v.endswith("@")

    def valid_password(self, v):
        return self.text_ok(v, 8, 72)

    def valid_title(self, v):
        return self.text_ok(v, 1, 120) and ALNUM.search(v) is not None

    def valid_tags(self, v):
        if not isinstance(v, list) or len(v) > 10:
            return False
        return all(self.text_ok(t, 1, 32) and TAGCH.match(t) for t in v)

    # ---- the request
    def handle(self, method, path, query, headers, body):
        """headers: dict lower-case name -> value; body: parsed JSON (any type) or None."""
        with self.lock:
            return self._handle(method, path, query, headers, body)

    def _auth(self, headers, mode):
        """returns (requester, error) ; mode none|optional|required"""
        if mode == "none":
            return None, None
        h = headers.get("authorization")
        if h is None:
            return (None, None) if mode == "optional" else (None, self.err(401, "unauthorized"))
        if not h.startswith("Token "):
            return None, self.err(401, "unauthorized")
        who = self.tokens.verify(h[6:], self.users)
        if who is None:
            return None, self.err(401, "unauthorized")
        return who, None

    def _handle(self, method, path, query, headers, body):
        seg = [s for s in path.split("/")[1:]]
        route, mode = self._route(method, seg)
        if route is None:
            return self.err(404, "not found")
        requester, e = self._auth(headers, mode)
        if e:
            return e
        headers = dict(headers, __method=method)
        return getattr(self, "r_" + route)(seg, query, requester, body, headers)

    def _route(self, m, s):
        n = len(s)
        if s[:1] != ["api"]:
            return None, None
        if (m, n, s[1:2]) == ("POST", 2, ["users"]):
            return "register", "none"
        if (m, s[1:]) == ("POST", ["users", "login"]):
            return "login", "none"
        if (m, s[1:]) == ("GET", ["user"]):
            return "me", "required"
        if s[1:2] == ["profiles"] and n == 3 and m == "GET":
            return "profile", "optional"
        if s[1:2] == ["profiles"] and n == 4 and s[3] == "follow" and m in ("POST", "DELETE"):
            return "follow", "required"
        if s[1:] == ["articles"] and m == "POST":
            return "article_create", "required"
        if s[1:] == ["articles"] and m == "GET":
            return "article_list", "optional"
        if s[1:] == ["tags"] and m == "GET":
            return "tags", "none"
        if s[1:2] == ["articles"] and n == 3:
            if m == "GET":
                return "article_get", "optional"
            if m == "PUT":
                return "article_put", "required"
            if m == "DELETE":
                return "article_delete", "required"
        if s[1:2] == ["articles"] and n == 4 and s[3] == "comments":
            if m == "POST":
                return "comment_create", "required"
            if m == "GET":
                return "comment_list", "optional"
        if s[1:2] == ["articles"] and n == 5 and s[3] == "comments" and m == "DELETE":
            return "comment_delete", "required"
        return None, None

    @staticmethod
    def member(body, wrapper):
        inner = body.get(wrapper) if isinstance(body, dict) else None
        return inner if isinstance(inner, dict) else {}

    def r_register(self, seg, query, requester, body, headers):
        u = self.member(body, "user")
        for f, ok in (("username", self.valid_username), ("email", self.valid_email), ("password", self.valid_password)):
            if f not in u or not ok(u[f]):
                return self.err(422, f + " is invalid")
        if u["username"] in self.users:
            return self.err(422, "username is taken")
        if u["email"] in self.emails:
            return self.err(422, "email is taken")
        self.users[u["username"]] = {"email": u["email"], "password": u["password"]}
        self.emails[u["email"]] = u["username"]
        return 201, self.user_obj(u["username"], self.tokens.issue(u["username"]))

    def r_login(self, seg, query, requester, body, headers):
        u = self.member(body, "user")
        for f in ("email", "password"):
            if f not in u or not isinstance(u[f], str):
                return self.err(422, f + " is invalid")
        name = self.emails.get(u["email"])
        if name is None or self.users[name]["password"] != u["password"]:
            return self.err(422, "email or password is invalid")
        return 200, self.user_obj(name, self.tokens.issue(name))

    def r_me(self, seg, query, requester, body, headers):
        return 200, self.user_obj(requester, headers["authorization"][6:])

    def r_profile(self, seg, query, requester, body, headers):
        if seg[2] not in self.users:
            return self.err(404, "not found")
        return 200, {"profile": self.profile_inner(seg[2], requester)}

    def r_follow(self, seg, query, requester, body, headers):
        target = seg[2]
        if target not in self.users:
            return self.err(404, "not found")
        if headers["__method"] == "POST":
            self.follows.add((requester, target))
        else:
            self.follows.discard((requester, target))
        return 200, {"profile": self.profile_inner(target, requester)}

    def r_article_create(self, seg, query, requester, body, headers):
        a = self.member(body, "article")
        for f, ok in (("title", self.valid_title), ("description", lambda v: self.text_ok(v, 1, 500)), ("body", lambda v: self.text_ok(v, 1, 10000))):
            if f not in a or not ok(a[f]):
                return self.err(422, f + " is invalid")
        if "tagList" in a and not self.valid_tags(a["tagList"]):
            return self.err(422, "tagList is invalid")
        tags = []
        for t in a.get("tagList", []):
            if t not in tags:
                tags.append(t)
        now = self.clock.stamp()
        rec = {"slug": self.slug_for(a["title"]), "title": a["title"], "description": a["description"], "body": a["body"], "tagList": tags,
               "createdAt": now, "updatedAt": now, "author": requester, "comments": []}
        self.articles.append(rec)
        return 201, {"article": self.article_inner(rec, requester)}

    def r_article_get(self, seg, query, requester, body, headers):
        a = self.find_article(seg[2])
        if a is None:
            return self.err(404, "not found")
        return 200, {"article": self.article_inner(a, requester)}

    def r_article_put(self, seg, query, requester, body, headers):
        a = self.find_article(seg[2])
        if a is None:
            return self.err(404, "not found")
        if a["author"] != requester:
            return self.err(403, "forbidden")
        m = self.member(body, "article")
        for f, ok in (("title", self.valid_title), ("description", lambda v: self.text_ok(v, 1, 500)), ("body", lambda v: self.text_ok(v, 1, 10000))):
            if f in m and not ok(m[f]):
                return self.err(422, f + " is invalid")
        for f in ("title", "description", "body"):
            if f in m:
                a[f] = m[f]
        a["updatedAt"] = self.clock.stamp()
        return 200, {"article": self.article_inner(a, requester)}

    def r_article_delete(self, seg, query, requester, body, headers):
        a = self.find_article(seg[2])
        if a is None:
            return self.err(404, "not found")
        if a["author"] != requester:
            return self.err(403, "forbidden")
        self.articles.remove(a)
        return 204, None

    def r_article_list(self, seg, query, requester, body, headers):
        res = list(reversed(self.articles))
        if "tag" in query:
            res = [a for a in res if query["tag"] in a["tagList"]]
        if "author" in query:
            res = [a for a in res if a["author"] == query["author"]]
        offset = int(query.get("offset", "0"))
        limit = int(query.get("limit", "20"))
        page = res[offset:offset + limit]
        return 200, {"articles": [self.article_inner(a, requester) for a in page], "articlesCount": len(res)}

    def r_tags(self, seg, query, requester, body, headers):
        tags = set()
        for a in self.articles:
            tags.update(a["tagList"])
        return 200, {"tags": sorted(tags, key=lambda t: t.encode("utf-8"))}

    def r_comment_create(self, seg, query, requester, body, headers):
        a = self.find_article(seg[2])
        if a is None:
            return self.err(404, "not found")
        c = self.member(body, "comment")
        if "body" not in c or not self.text_ok(c["body"], 1, 2000):
            return self.err(422, "body is invalid")
        now = self.clock.stamp()
        rec = {"id": self.next_comment, "body": c["body"], "createdAt": now, "updatedAt": now, "author": requester}
        self.next_comment += 1
        a["comments"].append(rec)
        return 201, {"comment": self.comment_inner(rec, requester)}

    def r_comment_list(self, seg, query, requester, body, headers):
        a = self.find_article(seg[2])
        if a is None:
            return self.err(404, "not found")
        return 200, {"comments": [self.comment_inner(c, requester) for c in sorted(a["comments"], key=lambda c: c["id"])]}

    def r_comment_delete(self, seg, query, requester, body, headers):
        a = self.find_article(seg[2])
        if a is None:
            return self.err(404, "not found")
        c = next((c for c in a["comments"] if str(c["id"]) == seg[4]), None)
        if c is None:
            return self.err(404, "not found")
        if c["author"] != requester:
            return self.err(403, "forbidden")
        a["comments"].remove(c)
        return 204, None


# ------------------------------------------------------------------------------------------------------------------ the server
def serve():
    from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
    from urllib.parse import parse_qsl, urlsplit

    secret = os.environ["JWT_SECRET"]
    ttl = int(os.environ["TOKEN_TTL_SECONDS"])
    clock = RealClock()
    blog = Blog(clock, RealTokens(secret, ttl, clock))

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
            sp = urlsplit(self.path)
            query = dict(parse_qsl(sp.query, keep_blank_values=True))
            headers = {k.lower(): v for k, v in self.headers.items()}
            body = None
            if raw:
                try:
                    body = json.loads(raw.decode("utf-8"))
                except Exception:
                    body = None
            status, obj = blog.handle(self.command, sp.path, query, headers, body)
            self.send_response(status)
            if obj is None:
                self.end_headers()
                return
            data = json.dumps(obj, separators=(",", ":"), ensure_ascii=False).encode("utf-8")
            self.send_header("Content-Type", "application/json; charset=utf-8")
            self.send_header("Content-Length", str(len(data)))
            self.end_headers()
            self.wfile.write(data)

        do_GET = do_POST = do_PUT = do_DELETE = run

    class S(ThreadingHTTPServer):
        daemon_threads = True
        request_queue_size = 64

    srv = S(("127.0.0.1", int(os.environ["PORT"])), H)
    signal.signal(signal.SIGTERM, lambda *a: os._exit(0))
    srv.serve_forever()


if __name__ == "__main__":
    serve()
