#!/usr/bin/python3 -I
import json, random, re, sys, os
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import ref, brute

def run_ref(stream):
    p = ref.Processor(); out = []
    for k, t, v in stream:
        out += p.feed(k, t, v)
    out += p.flush()
    return out

# the visible samples: all events in order, all expected stdout lines in order
def sample_events(inf):
    ev = []
    for m in re.finditer(r'^send stdin (.*)$', open(inf).read(), re.M):
        line = m.group(1)
        line = re.sub(r' split \d+ pause \w+$', '', line)
        for s in re.findall(r'"((?:[^"\\]|\\.)*)"', line):
            s = bytes(s, 'utf-8').decode('unicode_escape')
            for part in s.split("\n"):
                if part:
                    o = json.loads(part); ev.append((o["key"], o["ts"], o["value"]))
    return ev
def sample_expected(outf):
    res = []
    for m in re.finditer(r'^recv stdout "((?:[^"\\]|\\.)*)"$', open(outf).read(), re.M):
        res.append(bytes(m.group(1), 'utf-8').decode('unicode_escape'))
    return res
for n in ("s01","s02","s03","s04"):
    ev = sample_events("samples/%s.in" % n); exp = sample_expected("samples/%s.out" % n)
    got = run_ref(ev); bru = brute.run(ev)
    assert got == exp, (n, got, exp)
    assert bru == exp, (n, "brute", bru, exp)
    print(n, "ok", len(ev), "events", len(exp), "lines")

rnd = random.Random(7)
N = 0
for it in range(4000):
    nk = rnd.choice([1, 2, 3, 5])
    keys = ["a", "b", "B", "_", "k.1", "k1", "k10", "k-1", "z"][:max(nk, 1)] if rnd.random() < .5 else [rnd.choice("abcAB_.-") + str(rnd.randint(0, 3)) for _ in range(nk)]
    n = rnd.randint(0, 40)
    t = rnd.choice([0, 100, 4000, 9000])
    stream = []
    for _ in range(n):
        mode = rnd.random()
        if mode < .5: t += rnd.randint(0, 3000)
        elif mode < .7: t += rnd.randint(3000, 20000)
        elif mode < .9: t = max(0, t - rnd.randint(0, 7000))
        else: t = rnd.choice([0, 4999, 5000, 9999, 10000, 14999, 15000])
        stream.append((rnd.choice(keys), t, rnd.randint(-10, 10)))
    a, b = run_ref(stream), brute.run(stream)
    assert a == b, (stream, a, b)
    N += 1
print("random streams equal:", N)
