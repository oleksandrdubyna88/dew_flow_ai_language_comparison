#!/usr/bin/python3 -I
"""An independent, literal, quadratic oracle for task 07, built from the definitions of R10-R15 (sets of accepted events, no heap, no counters).
Used by diff.py to cross-check ref.py's Processor on random streams. PRIVATE."""
W, S, L = 10000, 5000, 3000


def windows_of(events, key_filter=None):
    """all windows (key, a) that contain at least one of the accepted events, with their aggregates"""
    res = {}
    for k, ts, v in events:
        f = ts - (ts % S)
        for a in (f - S, f):
            res.setdefault((k, a), []).append(v)
    return res


def run(stream):
    """stream: list of (key, ts, value). Returns the list of output lines (without ready), flush included."""
    out = []
    accepted = []   # accepted events in order
    M = None
    late = 0
    wm_old = None
    for k, ts, v in stream:
        if M is not None and ts < M - L:
            late += 1
            out.append('{"type":"late","key":"%s","ts":%d}\n' % (k, ts))
            continue
        accepted.append((k, ts, v))
        if M is None or ts > M:
            before = windows_of(accepted)  # includes the new event
            M = ts
            wm_new = M - L
            closing = sorted((a, kk.encode(), kk) for (kk, a) in before if a + W <= wm_new and (wm_old is None or a + W > wm_old))
            for a, _, kk in closing:
                vals = before[(kk, a)]
                # content = every accepted event of key kk in [a, a+W)
                vals = [vv for (k2, t2, vv) in accepted if k2 == kk and a <= t2 < a + W]
                out.append('{"type":"window","key":"%s","start":%d,"end":%d,"count":%d,"sum":%d,"min":%d,"max":%d}\n' % (kk, a, a + W, len(vals), sum(vals), min(vals), max(vals)))
            keys_before = {kk for (kk, a) in before if a + W > (wm_old if wm_old is not None else -10**30)}
            keys_after = {kk for (kk, a) in before if a + W > wm_new}
            for kk in sorted(keys_before - keys_after, key=lambda x: x.encode()):
                out.append('{"type":"expired","key":"%s"}\n' % kk)
            wm_old = wm_new
    # flush: windows existing now = those with a + W > current watermark
    wm = None if M is None else M - L
    allw = windows_of(accepted)
    existing = sorted((a, kk.encode(), kk) for (kk, a) in allw if wm is None or a + W > wm)
    for a, _, kk in existing:
        vals = [vv for (k2, t2, vv) in accepted if k2 == kk and a <= t2 < a + W]
        out.append('{"type":"window","key":"%s","start":%d,"end":%d,"count":%d,"sum":%d,"min":%d,"max":%d}\n' % (kk, a, a + W, len(vals), sum(vals), min(vals), max(vals)))
    for kk in sorted({kk for (a, _, kk) in existing}, key=lambda x: x.encode()):
        out.append('{"type":"expired","key":"%s"}\n' % kk)
    out.append('{"type":"end","accepted":%d,"late":%d}\n' % (len(accepted), late))
    return out
