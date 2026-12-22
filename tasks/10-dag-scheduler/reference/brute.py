#!/usr/bin/python3 -I
"""An independent, literal scheduler for task 10: no heaps, no counters; every instant scans every job and applies the four steps of R24 as
written. Same interface as ref.Sched (handle(line) -> reply, sigterm_lines()). Used by diff.py. PRIVATE."""
import json


class B:
    def __init__(self, k=1):
        self.k = k
        self.now = 0
        self.dags = []          # dict(id, seq, base, cap, jobs=[dict])

    def find(self, dag):
        for d in self.dags:
            if d["id"] == dag:
                return d
        return None

    def alljobs(self):
        return [j for d in self.dags for j in d["jobs"]]

    def running_count(self):
        return sum(1 for j in self.alljobs() if j["state"] == "running")

    def submit(self, req):
        if self.find(req["dag"]):
            return "duplicate-dag"
        ids = [j["id"] for j in req["jobs"]]
        if len(set(ids)) != len(ids):
            return "duplicate-job"
        for j in req["jobs"]:
            if any(x not in ids for x in j["deps"]):
                return "unknown-dependency"
        # a cycle exists iff repeatedly removing jobs with no remaining dependency does not remove all
        left = {j["id"]: set(j["deps"]) for j in req["jobs"]}
        while True:
            free = [i for i, d in left.items() if not d]
            if not free:
                break
            for i in free:
                del left[i]
            for d in left.values():
                d.difference_update(free)
        if left:
            return "cycle"
        jobs = []
        for pos, j in enumerate(req["jobs"]):
            jobs.append(dict(id=j["id"], pos=pos, deps=set(j["deps"]), D=j["duration"], T=j["timeout"], R=j["retries"], results=j["results"],
                             state="ready" if not j["deps"] else "pending", ready_at=self.now if not j["deps"] else None, att=[], until=None))
        self.dags.append(dict(id=req["dag"], seq=len(self.dags) + 1, base=req["backoff"]["base"], cap=req["backoff"]["cap"], jobs=jobs))
        self.schedule(self.now)
        return None

    def schedule(self, t):
        while self.running_count() < self.k:
            cands = [(j["ready_at"], d["seq"], j["pos"], d, j) for d in self.dags for j in d["jobs"] if j["state"] == "ready"]
            if not cands:
                break
            _, _, _, d, j = min(cands, key=lambda c: c[:3])
            j["state"] = "running"
            j["att"].append(dict(n=len(j["att"]) + 1, start=t, end=None, res=None))

    def end_of(self, j):
        a = j["att"][-1]
        span = j["D"] if (j["T"] == 0 or j["T"] >= j["D"]) else j["T"]
        return a["start"] + span

    def next_instant(self):
        ts = []
        for j in self.alljobs():
            if j["state"] == "running":
                ts.append(self.end_of(j))
            elif j["state"] == "backoff":
                ts.append(j["until"])
        return min(ts) if ts else None

    def instant(self, t):
        for d in self.dags:
            for j in d["jobs"]:
                if j["state"] == "running" and self.end_of(j) == t:
                    n = len(j["att"])
                    a = j["att"][-1]
                    timeout = j["T"] != 0 and j["T"] < j["D"]
                    outcome = j["results"][min(n, len(j["results"])) - 1]
                    a["end"], a["res"] = t, ("timeout" if timeout else outcome)
                    if a["res"] == "ok":
                        j["state"] = "succeeded"
                    elif n <= j["R"]:
                        j["state"], j["until"] = "backoff", t + min(d["base"] * 2 ** (n - 1), d["cap"])
                    else:
                        j["state"] = "failed"
        for d in self.dags:
            for j in d["jobs"]:
                if j["state"] == "backoff" and j["until"] == t:
                    j["state"], j["ready_at"] = "ready", t
        changed = True
        while changed:
            changed = False
            for d in self.dags:
                st = {j["id"]: j["state"] for j in d["jobs"]}
                for j in d["jobs"]:
                    if j["state"] != "pending":
                        continue
                    if any(st[x] in ("failed", "skipped") for x in j["deps"]):
                        j["state"] = "skipped"
                        changed = True
                    elif all(st[x] == "succeeded" for x in j["deps"]):
                        j["state"], j["ready_at"] = "ready", t
                        changed = True
        self.schedule(t)

    def tick(self, ms):
        target = self.now + ms
        while True:
            t = self.next_instant()
            if t is None or t > target:
                break
            self.now = t
            self.instant(t)
        self.now = target
        return self.now

    def cancel(self, dag, schedule=True):
        d = self.find(dag)
        if d is None:
            return "unknown-dag"
        for j in d["jobs"]:
            if j["state"] in ("succeeded", "failed", "skipped", "cancelled"):
                continue
            if j["state"] == "running":
                a = j["att"][-1]
                a["end"], a["res"] = self.now, "cancelled"
            j["state"] = "cancelled"
        if schedule:
            self.schedule(self.now)
        return None

    def report_text(self, d):
        js = []
        for j in d["jobs"]:
            at = ",".join('{"n":%d,"start":%d,"end":%s,"result":%s}' % (a["n"], a["start"], "null" if a["end"] is None else a["end"], "null" if a["res"] is None else '"%s"' % a["res"]) for a in j["att"])
            js.append('{"id":"%s","state":"%s","attempts":[%s]}' % (j["id"], j["state"], at))
        done = all(j["state"] in ("succeeded", "failed", "skipped", "cancelled") for j in d["jobs"])
        return '{"dag":"%s","now":%d,"done":%s,"jobs":[%s]}' % (d["id"], self.now, "true" if done else "false", ",".join(js))

    def sigterm_lines(self):
        for d in self.dags:
            self.cancel(d["id"])
        return [self.report_text(d) + "\n" for d in self.dags]

    def sigterm_lines_alt(self):
        """cancel everything first, then schedule once: no job can start during the stop"""
        for d in self.dags:
            self.cancel(d["id"], schedule=False)
        return [self.report_text(d) + "\n" for d in self.dags]

    def handle(self, line):
        req = json.loads(line)
        c = req["cmd"]
        if c == "submit":
            e = self.submit(req)
            return '{"ok":false,"error":"%s"}\n' % e if e else '{"ok":true}\n'
        if c == "tick":
            return '{"ok":true,"now":%d}\n' % self.tick(req["ms"])
        if c == "cancel":
            e = self.cancel(req["dag"])
            return '{"ok":false,"error":"%s"}\n' % e if e else '{"ok":true}\n'
        if c == "report":
            d = self.find(req["dag"])
            if d is None:
                return '{"ok":false,"error":"unknown-dag"}\n'
            return '{"ok":true,"report":%s}\n' % self.report_text(d)
        raise AssertionError(c)
