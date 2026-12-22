#!/usr/bin/python3 -I
"""Reference solution for task 05 (key-value server with expiry), from the draft spec docs/spec-05 05-key-value-server.md. PRIVATE.
`python3 -I ref.py` is the TCP server (PORT, asyncio); `import ref` gives the pure `Kv` the generator drives with a virtual clock.
"""
import asyncio
import os
import re
import signal
import time

I64_MIN, I64_MAX = -(2 ** 63), 2 ** 63 - 1
INT_TEXT = re.compile(rb"0|-?[1-9][0-9]*")
DEC = re.compile(rb"[1-9][0-9]*")

OK = b"+OK\r\n"
NULL = b"$-1\r\n"


def bulk(b):
    return b"$%d\r\n" % len(b) + b + b"\r\n"


def is_int_text(v):
    return INT_TEXT.fullmatch(v) is not None and I64_MIN <= int(v) <= I64_MAX


class Kv:
    def __init__(self):
        self.d = {}   # key -> [value, expiry_ms or None]

    def live(self, key, now):
        e = self.d.get(key)
        if e is None:
            return None
        if e[1] is not None and e[1] <= now:
            del self.d[key]
            return None
        return e

    def purge(self, now):
        for k in [k for k, e in self.d.items() if e[1] is not None and e[1] <= now - 1000]:
            del self.d[k]

    def run(self, args, now):
        """args: list of bytes (a request frame); now: milliseconds. Returns the reply bytes."""
        name = args[0].upper()
        a = args[1:]
        if name == b"PING":
            return b"+PONG\r\n"
        if name == b"SET":
            exp = None
            if len(a) == 4:
                opt = a[2].upper()
                life = int(a[3])
                exp = now + (life * 1000 if opt == b"EX" else life)
            self.d[a[0]] = [a[1], exp]
            return OK
        if name == b"GET":
            e = self.live(a[0], now)
            return NULL if e is None else bulk(e[0])
        if name == b"DEL":
            n = 0
            for k in a:
                if self.live(k, now) is not None:
                    del self.d[k]
                    n += 1
            return b":%d\r\n" % n
        if name in (b"EXPIRE", b"PEXPIRE"):
            e = self.live(a[0], now)
            if e is None:
                return b":0\r\n"
            life = int(a[1])
            e[1] = now + (life * 1000 if name == b"EXPIRE" else life)
            return b":1\r\n"
        if name == b"INCR":
            e = self.live(a[0], now)
            if e is None:
                self.d[a[0]] = [b"1", None]
                return b":1\r\n"
            if not is_int_text(e[0]):
                return b"-ERR value is not an integer or out of range\r\n"
            v = int(e[0])
            if v == I64_MAX:
                return b"-ERR increment or decrement would overflow\r\n"
            e[0] = b"%d" % (v + 1)
            return b":%d\r\n" % (v + 1)
        raise AssertionError(name)


def parse_frame(buf):
    """(args, consumed) for the first complete frame of buf, or None when incomplete"""
    if not buf:
        return None
    assert buf[:1] == b"*"
    i = buf.find(b"\r\n")
    if i < 0:
        return None
    n = int(buf[1:i])
    pos = i + 2
    args = []
    for _ in range(n):
        j = buf.find(b"\r\n", pos)
        if j < 0:
            return None
        assert buf[pos:pos + 1] == b"$"
        ln = int(buf[pos + 1:j])
        start = j + 2
        if len(buf) < start + ln + 2:
            return None
        args.append(bytes(buf[start:start + ln]))
        pos = start + ln + 2
    return args, pos


def serve():
    kv = Kv()
    clock = lambda: int(time.monotonic() * 1000)

    async def handle(reader, writer):
        buf = bytearray()
        try:
            while True:
                data = await reader.read(65536)
                if not data:
                    break
                buf += data
                while True:
                    fr = parse_frame(buf)
                    if fr is None:
                        break
                    args, used = fr
                    del buf[:used]
                    writer.write(kv.run(args, clock()))
                    await writer.drain()
        except (ConnectionError, asyncio.IncompleteReadError):
            pass
        finally:
            try:
                writer.close()
            except Exception:
                pass

    async def sweeper():
        while True:
            await asyncio.sleep(1.0)
            kv.purge(clock())

    async def main():
        srv = await asyncio.start_server(handle, "127.0.0.1", int(os.environ["PORT"]), backlog=512)
        asyncio.get_running_loop().add_signal_handler(signal.SIGTERM, lambda: os._exit(0))
        asyncio.ensure_future(sweeper())
        async with srv:
            await srv.serve_forever()

    asyncio.run(main())


if __name__ == "__main__":
    serve()
