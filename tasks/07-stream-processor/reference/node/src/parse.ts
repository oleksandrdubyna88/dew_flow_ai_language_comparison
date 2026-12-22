// Reads one input line (R7) straight from the bytes. No JSON.parse: `value` needs all 64 bits (R17),
// and a key made from a slice of a big input string would keep that whole string alive.

export interface StreamEvent {
  key: string;
  ts: number;
  value: bigint;
}

interface Cursor {
  buf: Buffer;
  pos: number;
  end: number;
}

const QUOTE = 0x22;
const MINUS = 0x2d;
const COLON = 0x3a;
const COMMA = 0x2c;
const OPEN = 0x7b;
const CLOSE = 0x7d;
const ZERO = 0x30;
const NINE = 0x39;
// Digits that always fit a double exactly; longer numbers go through BigInt.
const SAFE_DIGITS = 15;

function skipSpace(c: Cursor): void {
  while (c.pos < c.end) {
    const b = c.buf[c.pos];
    if (b !== 0x20 && b !== 0x09 && b !== 0x0d) return;
    c.pos++;
  }
}

function take(c: Cursor, byte: number): boolean {
  skipSpace(c);
  if (c.pos >= c.end || c.buf[c.pos] !== byte) return false;
  c.pos++;
  return true;
}

// A string without escapes (a member name or a key). Returns a fresh, flat string.
function readString(c: Cursor): string | null {
  if (!take(c, QUOTE)) return null;
  const from = c.pos;
  while (c.pos < c.end && c.buf[c.pos] !== QUOTE) c.pos++;
  if (c.pos >= c.end) return null;
  const text = c.buf.toString('latin1', from, c.pos);
  c.pos++;
  return text;
}

// An integer token: optional '-', then digits; this says where the parts of the last one are.
interface Token {
  negative: boolean;
  from: number; // first digit
  to: number; // after the last digit
}

function scanInteger(c: Cursor, t: Token): boolean {
  skipSpace(c);
  t.negative = c.pos < c.end && c.buf[c.pos] === MINUS;
  if (t.negative) c.pos++;
  t.from = c.pos;
  while (c.pos < c.end && c.buf[c.pos] >= ZERO && c.buf[c.pos] <= NINE) c.pos++;
  t.to = c.pos;
  return t.to > t.from;
}

// At most 16 digits: exact in a double (ts is at most 10^15).
function tokenNumber(buf: Buffer, t: Token): number {
  let n = 0;
  for (let i = t.from; i < t.to; i++) n = n * 10 + (buf[i] - ZERO);
  return n;
}

// Up to 19 digits and a sign: BigInt keeps every digit (R17).
function tokenBigInt(buf: Buffer, t: Token): bigint {
  if (t.to - t.from <= SAFE_DIGITS) {
    const n = tokenNumber(buf, t);
    return BigInt(t.negative ? -n : n);
  }
  const digits = BigInt(buf.toString('latin1', t.from, t.to));
  return t.negative ? -digits : digits;
}

interface Members {
  key: string | null;
  ts: number;
  value: bigint | null;
}

function readMember(c: Cursor, m: Members, t: Token): boolean {
  const name = readString(c);
  if (name === null || !take(c, COLON)) return false;
  if (name === 'key') {
    m.key = readString(c);
    return m.key !== null;
  }
  if (!scanInteger(c, t)) return false;
  if (name === 'ts') m.ts = tokenNumber(c.buf, t);
  else if (name === 'value') m.value = tokenBigInt(c.buf, t);
  else return false;
  return true;
}

// Parses buf[from, to) (the line without its line feed). Returns null for a line R7 does not allow
// (R18 says that never happens in a test; the program then skips the line and goes on).
export function parseLine(buf: Buffer, from: number, to: number): StreamEvent | null {
  const c: Cursor = { buf, pos: from, end: to };
  const m: Members = { key: null, ts: -1, value: null };
  const t: Token = { negative: false, from: 0, to: 0 };
  if (!take(c, OPEN)) return null;
  for (;;) {
    if (!readMember(c, m, t)) return null;
    if (take(c, COMMA)) continue;
    if (take(c, CLOSE)) break;
    return null;
  }
  if (m.key === null || m.ts < 0 || m.value === null) return null;
  return { key: m.key, ts: m.ts, value: m.value };
}
