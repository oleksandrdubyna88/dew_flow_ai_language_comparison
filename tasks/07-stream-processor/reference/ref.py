#!/usr/bin/python3 -I
"""Reference solution for task 07 (stream processor with sliding windows), from the draft spec docs/specs-daemon 07-stream-processor.md.
PRIVATE. `python3 -I ref.py` reads stdin / writes stdout; `import ref` gives the pure `Processor` (used by the generator) and, in
brute.py, an independent set-based oracle checks it on random streams.
"""
import heapq
import json
import os
import re
import signal
import sys

W, S, L = 10000, 5000, 3000
READY = '{"type":"ready"}\n'


class Processor:
    def __init__(self):
        self.M = None
        self.win = {}          # (key, start) -> [count, sum, min, max]
        self.nwin = {}         # key -> number of existing windows (live keys only)
        self.heap = []         # (start, keybytes, key)
        self.accepted = 0
        self.late = 0

    @staticmethod
    def wline(key, a, w):
        return '{"type":"window","key":"%s","start":%d,"end":%d,"count":%d,"sum":%d,"min":%d,"max":%d}\n' % (key, a, a + W, w[0], w[1], w[2], w[3])

    def feed(self, key, ts, value):
        """process one event, return the output lines it causes"""
        out = []
        if self.M is not None and ts < self.M - L:
            self.late += 1
            return ['{"type":"late","key":"%s","ts":%d}\n' % (key, ts)]
        self.accepted += 1
        f = ts - (ts % S)
        for a in (f, f - S):
            w = self.win.get((key, a))
            if w is None:
                self.win[(key, a)] = [1, value, value, value]
                self.nwin[key] = self.nwin.get(key, 0) + 1
                heapq.heappush(self.heap, (a, key.encode(), key))
            else:
                w[0] += 1
                w[1] += value
                w[2] = min(w[2], value)
                w[3] = max(w[3], value)
        if self.M is None or ts > self.M:
            self.M = ts
            wm = self.M - L
            gone = []
            while self.heap and self.heap[0][0] + W <= wm:
                a, kb, key2 = heapq.heappop(self.heap)
                w = self.win.pop((key2, a))
                out.append(self.wline(key2, a, w))
                self.nwin[key2] -= 1
                if self.nwin[key2] == 0:
                    gone.append((kb, key2))
                    del self.nwin[key2]
            for kb, key2 in sorted(gone):
                out.append('{"type":"expired","key":"%s"}\n' % key2)
        return out

    def flush(self):
        out = []
        items = sorted(((a, key.encode(), key) for (key, a) in self.win))
        for a, kb, key in items:
            out.append(self.wline(key, a, self.win[(key, a)]))
        for kb, key in sorted((k.encode(), k) for k in self.nwin):
            out.append('{"type":"expired","key":"%s"}\n' % key)
        out.append('{"type":"end","accepted":%d,"late":%d}\n' % (self.accepted, self.late))
        self.win.clear()
        self.nwin.clear()
        self.heap.clear()
        return out


def parse_line(line):
    obj = json.loads(line)
    return obj["key"], obj["ts"], obj["value"]


def main():
    p = Processor()
    out = sys.stdout.buffer

    def emit(lines):
        if lines:
            out.write("".join(lines).encode("ascii"))
            out.flush()

    def on_term(*a):
        emit(p.flush())
        os._exit(0)

    signal.signal(signal.SIGTERM, on_term)
    emit([READY])
    buf = b""
    fd = sys.stdin.fileno()
    while True:
        chunk = os.read(fd, 65536)
        if not chunk:
            break
        buf += chunk
        lines_out = []
        while True:
            i = buf.find(b"\n")
            if i < 0:
                break
            line, buf = buf[:i], buf[i + 1:]
            key, ts, value = parse_line(line)
            lines_out.extend(p.feed(key, ts, value))
        emit(lines_out)
    emit(p.flush())
    sys.exit(0)


if __name__ == "__main__":
    main()
