#!/usr/bin/python3 -I
import json, os, random, re, sys
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import ref, brute

def unq(s):
    return bytes(s, "utf-8").decode("unicode_escape")

for n in ("s01", "s02", "s03", "s04"):
    inp = open("samples/%s.in" % n).read(); out = open("samples/%s.out" % n).read()
    k = int(re.search(r'^env SLOTS "(\d+)"', inp, re.M).group(1))
    sends = [unq(m.group(1)) for m in re.finditer(r'^send c1 "((?:[^"\\]|\\.)*)"', inp, re.M)]
    c1 = [unq(m.group(1)) for m in re.finditer(r'^recv c1 "((?:[^"\\]|\\.)*)"', out, re.M)]
    so = [unq(m.group(1)) for m in re.finditer(r'^recv stdout "((?:[^"\\]|\\.)*)"', out, re.M)]
    for E in (ref.Sched(k), brute.B(k)):
        got = [E.handle(s.rstrip("\n")) for s in sends]
        assert got == c1, (n, type(E), got, c1)
        assert E.sigterm_lines() == so, (n, type(E), E.sigterm_lines(), so)
    print(n, "ok", len(sends), "requests")

rnd = random.Random(5)
def rand_dag(i, nj):
    jobs = []
    ids = ["j%d" % x for x in range(nj)]
    for x in range(nj):
        deps = [d for d in ids[:x] if rnd.random() < .3]
        if deps and rnd.random() < .2: deps.append(deps[0])
        jobs.append({"id": ids[x], "deps": deps, "duration": rnd.choice([1, 5, 10, 50, 100]), "timeout": rnd.choice([0, 0, 3, 10, 50, 100, 200]), "retries": rnd.randint(0, 3),
                     "results": [rnd.choice(["ok", "fail"]) for _ in range(rnd.randint(1, 3))]})
    return {"cmd": "submit", "dag": "d%d" % i, "backoff": {"base": rnd.choice([0, 1, 10, 100]), "cap": rnd.choice([0, 5, 50, 1000])}, "jobs": jobs}
N = 0
for it in range(1500):
    k = rnd.choice([1, 2, 3, 5])
    A, B = ref.Sched(k), brute.B(k)
    nd = 0
    for step in range(rnd.randint(1, 25)):
        r = rnd.random()
        if r < .25:
            req = rand_dag(nd if rnd.random() < .9 else 0, rnd.randint(1, 7)); nd += 1
            if rnd.random() < .1 and req["jobs"]: req["jobs"][0]["deps"].append("j9")      # unknown dep
        elif r < .65: req = {"cmd": "tick", "ms": rnd.choice([1, 3, 10, 49, 100, 300, 1000])}
        elif r < .8: req = {"cmd": "cancel", "dag": "d%d" % rnd.randint(0, max(nd, 1))}
        else: req = {"cmd": "report", "dag": "d%d" % rnd.randint(0, max(nd, 1))}
        line = json.dumps(req, separators=(",", ":"))
        a, b = A.handle(line), B.handle(line)
        assert a == b, (line, a, b)
    sa, sb = A.sigterm_lines(), B.sigterm_lines()
    assert sa == sb
    N += 1
print("random runs equal:", N)
