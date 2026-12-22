// A small JSON parser that keeps every number as its written text, so that 64-bit
// integers and decimals are never rounded through a double. It is iterative (an explicit
// stack), so a deeply nested body cannot overflow the call stack. Objects are Maps, so
// a member called "__proto__" or "constructor" is only a key. A repeated key: the last wins.

export type Json =
  | { readonly t: 'null' }
  | { readonly t: 'bool'; readonly v: boolean }
  | { readonly t: 'num'; readonly raw: string }
  | { readonly t: 'str'; readonly v: string }
  | { readonly t: 'arr'; readonly v: Json[] }
  | { readonly t: 'obj'; readonly v: Map<string, Json> };

type Frame =
  | { readonly kind: 'arr'; readonly items: Json[] }
  | { readonly kind: 'obj'; readonly map: Map<string, Json>; key: string };

const NUMBER = /-?(?:0|[1-9][0-9]*)(?:\.[0-9]+)?(?:[eE][+-]?[0-9]+)?/y;
// characters a string may hold as they are: not a control character, not " and not \
const PLAIN_RUN = /[\u0020\u0021\u0023-\u005b\u005d-\uffff]*/y;
const HEX4 = /^[0-9a-fA-F]{4}$/;
const SIMPLE_ESCAPES: Readonly<Record<string, string>> = {
  '"': '"', '\\': '\\', '/': '/', b: '\b', f: '\f', n: '\n', r: '\r', t: '\t',
};

const NULL_VALUE: Json = { t: 'null' };
const TRUE_VALUE: Json = { t: 'bool', v: true };
const FALSE_VALUE: Json = { t: 'bool', v: false };

export class JsonSyntaxError extends Error {}

class Reader {
  readonly text: string;
  pos = 0;

  constructor(text: string) {
    this.text = text;
  }

  fail(what: string): never {
    throw new JsonSyntaxError(`${what} at ${this.pos}`);
  }

  skipWhitespace(): void {
    const t = this.text;
    let p = this.pos;
    while (p < t.length) {
      const c = t.charCodeAt(p);
      if (c !== 0x20 && c !== 0x09 && c !== 0x0a && c !== 0x0d) break;
      p++;
    }
    this.pos = p;
  }

  peek(): string {
    return this.text.charAt(this.pos);
  }

  expect(ch: string): void {
    if (this.peek() !== ch) this.fail(`expected ${ch}`);
    this.pos++;
  }

  readString(): string {
    this.expect('"');
    let out = '';
    for (;;) {
      PLAIN_RUN.lastIndex = this.pos;
      const run = PLAIN_RUN.exec(this.text);
      if (run !== null) out += run[0];
      this.pos = PLAIN_RUN.lastIndex;
      const c = this.peek();
      if (c === '"') {
        this.pos++;
        return out;
      }
      if (c !== '\\') this.fail('bad string');
      out += this.readEscape();
    }
  }

  private readEscape(): string {
    this.pos++; // the backslash
    const c = this.peek();
    if (c === 'u') {
      const hex = this.text.slice(this.pos + 1, this.pos + 5);
      if (!HEX4.test(hex)) this.fail('bad unicode escape');
      this.pos += 5;
      return String.fromCharCode(parseInt(hex, 16));
    }
    const simple = Object.hasOwn(SIMPLE_ESCAPES, c) ? SIMPLE_ESCAPES[c] : undefined;
    if (simple === undefined) this.fail('bad escape');
    this.pos++;
    return simple;
  }

  readScalar(): Json {
    const c = this.peek();
    if (c === '"') return { t: 'str', v: this.readString() };
    if (this.text.startsWith('true', this.pos)) return this.literal(4, TRUE_VALUE);
    if (this.text.startsWith('false', this.pos)) return this.literal(5, FALSE_VALUE);
    if (this.text.startsWith('null', this.pos)) return this.literal(4, NULL_VALUE);
    NUMBER.lastIndex = this.pos;
    const m = NUMBER.exec(this.text);
    if (m === null) this.fail('unexpected character');
    this.pos = NUMBER.lastIndex;
    return { t: 'num', raw: m[0] };
  }

  private literal(length: number, value: Json): Json {
    this.pos += length;
    return value;
  }
}

// Reads the start of a value. Returns a finished scalar or empty container, or null when
// a non-empty container was opened (its frame is pushed and its first element is next).
function startValue(r: Reader, stack: Frame[]): Json | null {
  r.skipWhitespace();
  const c = r.peek();
  if (c === '[') {
    r.pos++;
    r.skipWhitespace();
    if (r.peek() === ']') {
      r.pos++;
      return { t: 'arr', v: [] };
    }
    stack.push({ kind: 'arr', items: [] });
    return null;
  }
  if (c === '{') {
    r.pos++;
    r.skipWhitespace();
    if (r.peek() === '}') {
      r.pos++;
      return { t: 'obj', v: new Map() };
    }
    stack.push({ kind: 'obj', map: new Map(), key: readKey(r) });
    return null;
  }
  return r.readScalar();
}

function readKey(r: Reader): string {
  r.skipWhitespace();
  const key = r.readString();
  r.skipWhitespace();
  r.expect(':');
  return key;
}

// Puts a finished value into the open container on top of the stack.
// Returns true when another element follows (the caller reads it next), false when the
// container is closed (its value is then in `closed`).
type Step = { more: true } | { more: false; closed: Json };

function attach(r: Reader, top: Frame, value: Json): Step {
  r.skipWhitespace();
  const c = r.peek();
  if (top.kind === 'arr') {
    top.items.push(value);
    if (c === ',') {
      r.pos++;
      return { more: true };
    }
    if (c !== ']') r.fail('expected , or ]');
    r.pos++;
    return { more: false, closed: { t: 'arr', v: top.items } };
  }
  top.map.set(top.key, value);
  if (c === ',') {
    r.pos++;
    top.key = readKey(r);
    return { more: true };
  }
  if (c !== '}') r.fail('expected , or }');
  r.pos++;
  return { more: false, closed: { t: 'obj', v: top.map } };
}

export function parseJson(text: string): Json {
  const r = new Reader(text);
  const stack: Frame[] = [];
  let current: Json | null = startValue(r, stack);
  for (;;) {
    if (current === null) {
      current = startValue(r, stack);
      continue;
    }
    const top = stack.at(-1);
    if (top === undefined) break;
    const step = attach(r, top, current);
    if (step.more) {
      current = null;
    } else {
      stack.pop();
      current = step.closed;
    }
  }
  r.skipWhitespace();
  if (r.pos !== text.length) r.fail('extra text');
  return current;
}
