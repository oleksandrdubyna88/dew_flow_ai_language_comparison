#!/usr/bin/python3 -I
"""Reference solution for task 10 (DAG job scheduler), from the draft spec docs/specs-daemon 10-dag-scheduler.md. PRIVATE.
`python3 -I ref.py` is the TCP server (PORT, SLOTS, CLOCK); `import ref` gives the pure `Sched` engine (heap-based).
brute.py is an independent literal engine used by diff.py to cross-check it.
"""
import asyncio
import heapq
import json
import os
import signal
import sys
import time

PENDING, READY, RUNNING, BACKOFF, SUCCEEDED, FAILED, SKIPPED, CANCELLED = "pending", "ready", "running", "backoff", "succeeded", "failed", "skipped", "cancelled"
FINAL = (SUCCEEDED, FAILED, SKIPPED, CANCELLED)


class Job:
    __slots__ = ("id", "pos", "dag", "deps", "dependents", "unmet", "D", "T", "R", "results", "state", "attempts", "ready_since", "until", "due")


class Dag:
    __slots__ = ("id", "seq", "base", "cap", "jobs", "byid")


def s(x):
    return json.dumps(x)


class Sched:
    def __init__(self, k=1):
        self.k = k
        self.now = 0
        self.dags = []
        self.byid = {}
        self.running = 0
        self.readyq = []     # (ready_since, seq, pos, job)  lazy
        self.events = []     # (time, kind, tiebreak, job)  kind 0 = attempt end, 1 = backoff end ; lazy
        self.counter = 0

    # ---- requests
    def submit(self, req):
        dag = req["dag"]
        if dag in self.byid:
            return "duplicate-dag"
        jobs = req["jobs"]
        ids = set()
        for j in jobs:
            if j["id"] in ids:
                return "duplicate-job"
            ids.add(j["id"])
        for j in jobs:
            for d in j["deps"]:
                if d not in ids:
                    return "unknown-dependency"
        # cycle: Kahn
        indeg = {j["id"]: len(set(j["deps"])) for j in jobs}
        outs = {j["id"]: [] for j in jobs}
        for j in jobs:
            for d in set(j["deps"]):
                outs[d].append(j["id"])
        stack = [i for i, n in indeg.items() if n == 0]
        seen = 0
        while stack:
            i = stack.pop()
            seen += 1
            for o in outs[i]:
                indeg[o] -= 1
                if indeg[o] == 0:
                    stack.append(o)
        if seen != len(jobs):
            return "cycle"
        d = Dag()
        d.id, d.seq, d.base, d.cap = dag, len(self.dags) + 1, req["backoff"]["base"], req["backoff"]["cap"]
        d.jobs, d.byid = [], {}
        for pos, j in enumerate(jobs):
            x = Job()
            x.id, x.pos, x.dag = j["id"], pos, d
            x.deps = list(dict.fromkeys(j["deps"]))
            x.dependents = []
            x.D, x.T, x.R, x.results = j["duration"], j["timeout"], j["retries"], j["results"]
            x.state, x.attempts, x.ready_since, x.until, x.due = PENDING, [], None, None, None
            d.jobs.append(x)
            d.byid[x.id] = x
        for x in d.jobs:
            x.unmet = len(x.deps)
            for dep in x.deps:
                d.byid[dep].dependents.append(x)
        self.dags.append(d)
        self.byid[d.id] = d
        for x in d.jobs:
            if x.unmet == 0:
                self.make_ready(x, self.now)
        self.schedule(self.now)
        return None

    def make_ready(self, x, t):
        x.state, x.ready_since = READY, t
        heapq.heappush(self.readyq, (t, x.dag.seq, x.pos, id(x), x))

    def schedule(self, t):
        while self.running < self.k and self.readyq:
            rs, seq, pos, _, x = heapq.heappop(self.readyq)
            if x.state != READY or x.ready_since != rs:
                continue
            n = len(x.attempts) + 1
            span = x.D if (x.T == 0 or x.T >= x.D) else x.T
            x.state, x.due = RUNNING, t + span
            x.attempts.append([n, t, None, None])
            self.running += 1
            self.counter += 1
            heapq.heappush(self.events, (x.due, 0, self.counter, x))

    def instant(self, t):
        """R24 at time t"""
        # (1) attempts ending at t
        ended = []
        while self.events and self.events[0][0] == t and self.events[0][1] == 0:
            _, _, _, x = heapq.heappop(self.events)
            if x.state == RUNNING and x.due == t:
                ended.append(x)
        newly_ready, to_skip = [], []
        for x in ended:
            n = len(x.attempts)
            a = x.attempts[-1]
            outcome = x.results[min(n, len(x.results)) - 1]
            timed_out = x.T != 0 and x.T < x.D
            res = "timeout" if timed_out else outcome
            a[2], a[3] = t, res
            self.running -= 1
            if res == "ok":
                x.state = SUCCEEDED
                newly_ready.append(x)       # its dependents may become ready (step 3)
            elif n <= x.R:
                x.state = BACKOFF
                x.until = t + min(x.dag.base * (1 << (n - 1)), x.dag.cap)
                self.counter += 1
                heapq.heappush(self.events, (x.until, 1, self.counter, x))
            else:
                x.state = FAILED
                to_skip.append(x)
        # (2) backoffs ending at t (a backoff of 0 that began above ends here)
        while self.events and self.events[0][0] == t:
            _, kind, _, x = heapq.heappop(self.events)
            if kind == 1 and x.state == BACKOFF and x.until == t:
                self.make_ready(x, t)
        # (3) propagation through the DAG
        for x in newly_ready:
            for y in x.dependents:
                if y.state == PENDING:
                    y.unmet -= 1
                    if y.unmet == 0:
                        self.make_ready(y, t)
        stack = list(to_skip)
        while stack:
            x = stack.pop()
            for y in x.dependents:
                if y.state == PENDING:
                    y.state = SKIPPED
                    stack.append(y)
        # (4)
        self.schedule(t)

    def next_due(self):
        while self.events:
            t, kind, _, x = self.events[0]
            if (kind == 0 and x.state == RUNNING and x.due == t) or (kind == 1 and x.state == BACKOFF and x.until == t):
                return t
            heapq.heappop(self.events)
        return None

    def advance(self, target):
        """process every due instant <= target in order; the clock then reads target"""
        while True:
            t = self.next_due()
            if t is None or t > target:
                break
            self.now = t
            self.instant(t)
        self.now = max(self.now, target)

    def tick(self, ms):
        self.advance(self.now + ms)
        return self.now

    def cancel(self, dag, schedule=True):
        d = self.byid.get(dag)
        if d is None:
            return "unknown-dag"
        t = self.now
        for x in d.jobs:
            if x.state in FINAL:
                continue
            if x.state == RUNNING:
                a = x.attempts[-1]
                a[2], a[3] = t, "cancelled"
                self.running -= 1
            x.state = CANCELLED
        if schedule:
            self.schedule(t)
        return None

    def report_text(self, d):
        js = []
        for x in d.jobs:
            at = ",".join('{"n":%d,"start":%d,"end":%s,"result":%s}' % (a[0], a[1], "null" if a[2] is None else a[2], "null" if a[3] is None else '"%s"' % a[3]) for a in x.attempts)
            js.append('{"id":%s,"state":"%s","attempts":[%s]}' % (s(x.id), x.state, at))
        done = all(x.state in FINAL for x in d.jobs)
        return '{"dag":%s,"now":%d,"done":%s,"jobs":[%s]}' % (s(d.id), self.now, "true" if done else "false", ",".join(js))

    def sigterm_lines(self):
        # R7 (2026-11-12): every non-final job of every DAG is cancelled at once at t; no scheduling step, no attempt starts at the stop.
        for d in self.dags:
            self.cancel(d.id, schedule=False)
        return [self.report_text(d) + "\n" for d in self.dags]

    # ---- one request line -> one reply line
    def handle(self, line):
        req = json.loads(line)
        cmd = req["cmd"]
        if cmd == "submit":
            e = self.submit(req)
            return '{"ok":false,"error":"%s"}\n' % e if e else '{"ok":true}\n'
        if cmd == "tick":
            return '{"ok":true,"now":%d}\n' % self.tick(req["ms"])
        if cmd == "cancel":
            e = self.cancel(req["dag"])
            return '{"ok":false,"error":"%s"}\n' % e if e else '{"ok":true}\n'
        if cmd == "report":
            d = self.byid.get(req["dag"])
            if d is None:
                return '{"ok":false,"error":"unknown-dag"}\n'
            return '{"ok":true,"report":%s}\n' % self.report_text(d)
        raise AssertionError(cmd)


def serve():
    k = int(os.environ.get("SLOTS", "1"))
    real = os.environ.get("CLOCK") == "real"
    eng = Sched(k)
    t0 = [0.0]

    def clock():
        return int((time.monotonic() - t0[0]) * 1000)

    def catch_up():
        if real:
            eng.advance(clock())

    async def handle(reader, writer):
        buf = b""
        try:
            while True:
                data = await reader.read(65536)
                if not data:
                    break
                buf += data
                out = []
                while True:
                    i = buf.find(b"\n")
                    if i < 0:
                        break
                    line, buf = buf[:i], buf[i + 1:]
                    catch_up()
                    if real:
                        eng.now = max(eng.now, clock())
                    out.append(eng.handle(line.decode("utf-8")))
                if out:
                    writer.write("".join(out).encode("utf-8"))
                    await writer.drain()
        except (ConnectionError, asyncio.IncompleteReadError):
            pass
        finally:
            try:
                writer.close()
            except Exception:
                pass

    async def ticker():
        while True:
            await asyncio.sleep(0.005)
            catch_up()

    def on_term():
        catch_up()
        if real:
            eng.now = max(eng.now, clock())
        sys.stdout.write("".join(eng.sigterm_lines()))
        sys.stdout.flush()
        os._exit(0)

    async def main():
        srv = await asyncio.start_server(handle, "127.0.0.1", int(os.environ["PORT"]), backlog=512)
        t0[0] = time.monotonic()
        asyncio.get_running_loop().add_signal_handler(signal.SIGTERM, on_term)
        if real:
            asyncio.ensure_future(ticker())
        async with srv:
            await srv.serve_forever()

    asyncio.run(main())


if __name__ == "__main__":
    serve()
