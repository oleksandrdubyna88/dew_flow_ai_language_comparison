// Values of the five types, exact decimal arithmetic (scaled bigint, four fraction
// digits), the conversions from JSON of R25-R28 and the JSON text writers of R15.

import type { Json } from './json.ts';

export const SCALE_DIGITS = 4;
const SCALE = 10n ** BigInt(SCALE_DIGITS);
const INT64_MIN = -(2n ** 63n);
const INT64_MAX = 2n ** 63n - 1n;
const DECIMAL_LIMIT = 1_000_000_000n * SCALE; // a magnitude below 1 000 000 000
const MAX_EXPONENT = 400;

export interface Dec {
  readonly kind: 'dec';
  readonly scaled: bigint; // the value times 10^4
}

export type Value = null | boolean | string | bigint | Dec | string[];
export type BaseType = 'integer' | 'decimal' | 'string' | 'boolean';
export interface TypeSpec {
  readonly base: BaseType;
  readonly nullable: boolean;
}

export const INTEGER: TypeSpec = { base: 'integer', nullable: false };
export const DECIMAL: TypeSpec = { base: 'decimal', nullable: false };
export const STRING: TypeSpec = { base: 'string', nullable: false };
export const BOOLEAN: TypeSpec = { base: 'boolean', nullable: false };
export const INTEGER_OR_NULL: TypeSpec = { base: 'integer', nullable: true };
export const STRING_OR_NULL: TypeSpec = { base: 'string', nullable: true };

export function dec(scaled: bigint): Dec {
  return { kind: 'dec', scaled };
}

export function isDec(v: Value): v is Dec {
  return typeof v === 'object' && v !== null && !Array.isArray(v);
}

// ---- Conversion from JSON (3.6). null result = not convertible (an `argument` failure). ----

export type Converted = { ok: true; value: Value } | { ok: false };

const BAD: Converted = { ok: false };
// The integer grammar of R26: for a string, and for the written text of a JSON number
// (a number with a fraction part or an exponent is outside it).
const INTEGER_GRAMMAR = /^-?[0-9]+$/;
const DECIMAL_GRAMMAR = /^(-?)([0-9]+)(?:\.([0-9]+))?$/;
const NUMBER_PARTS = /^(-?)([0-9]+)(?:\.([0-9]+))?(?:[eE]([+-]?[0-9]+))?$/;

function good(value: Value): Converted {
  return { ok: true, value };
}

function inInt64(n: bigint): boolean {
  return n >= INT64_MIN && n <= INT64_MAX;
}

function toInteger(j: Json): Converted {
  let digits: string;
  if (j.t === 'num') digits = j.raw;
  else if (j.t === 'str') digits = j.v;
  else return BAD;
  if (!INTEGER_GRAMMAR.test(digits)) return BAD;
  const n = BigInt(digits);
  return inInt64(n) ? good(n) : BAD;
}

// Exact scaled value of  sign digits [. fraction] [e exponent], or null when it has more
// than four significant fraction digits or is out of the decimal range.
function scaledFromParts(neg: boolean, whole: string, fraction: string, exponent: number): bigint | null {
  const digits = BigInt(whole + fraction);
  const scale = fraction.length - exponent; // value = digits / 10^scale
  let scaled: bigint;
  if (scale <= SCALE_DIGITS) {
    scaled = digits * 10n ** BigInt(SCALE_DIGITS - scale);
  } else {
    const divisor = 10n ** BigInt(scale - SCALE_DIGITS);
    if (digits % divisor !== 0n) return null;
    scaled = digits / divisor;
  }
  if (scaled >= DECIMAL_LIMIT) return null;
  return neg ? -scaled : scaled;
}

function decimalFromMatch(m: RegExpExecArray, exponent: number): Converted {
  const scaled = scaledFromParts(m[1] === '-', m[2] ?? '', m[3] ?? '', exponent);
  return scaled === null ? BAD : good(dec(scaled));
}

function toDecimal(j: Json): Converted {
  if (j.t === 'str') {
    const m = DECIMAL_GRAMMAR.exec(j.v);
    return m === null ? BAD : decimalFromMatch(m, 0);
  }
  if (j.t !== 'num') return BAD;
  const m = NUMBER_PARTS.exec(j.raw);
  if (m === null) return BAD;
  const exponent = Number(m[4] ?? '0');
  if (Math.abs(exponent) > MAX_EXPONENT) return BAD;
  return decimalFromMatch(m, exponent);
}

// V8 makes a long substring of a bigger string a "sliced string" that keeps the whole parent
// (here the request body) alive. A string the registry keeps is copied out of its parent.
function detach(text: string): string {
  return text.length < 16 ? text : (' ' + text).slice(1);
}

function toBase(base: BaseType, j: Json): Converted {
  switch (base) {
    case 'integer':
      return toInteger(j);
    case 'decimal':
      return toDecimal(j);
    case 'string':
      return j.t === 'str' ? good(detach(j.v)) : BAD;
    case 'boolean':
      return j.t === 'bool' ? good(j.v) : BAD;
  }
}

export function convert(type: TypeSpec, j: Json): Converted {
  if (j.t === 'null') return type.nullable ? good(null) : BAD;
  return toBase(type.base, j);
}

// ---- Decimal arithmetic and rounding (R8) ----

export function addDec(a: Dec, b: Dec): Dec {
  return dec(a.scaled + b.scaled);
}

// Rounds to `digits` fraction digits (0..4), halves away from zero.
export function roundDec(value: Dec, digits: number): Dec {
  const unit = 10n ** BigInt(SCALE_DIGITS - digits);
  const magnitude = value.scaled < 0n ? -value.scaled : value.scaled;
  let steps = magnitude / unit;
  if ((magnitude % unit) * 2n >= unit) steps += 1n;
  const rounded = steps * unit;
  return dec(value.scaled < 0n ? -rounded : rounded);
}

export function decInRange(d: Dec): boolean {
  return d.scaled > -DECIMAL_LIMIT && d.scaled < DECIMAL_LIMIT;
}

export function int64InRange(n: bigint): boolean {
  return inInt64(n);
}

// ---- JSON text writers (R15) ----

function decimalText(d: Dec): string {
  const negative = d.scaled < 0n;
  const magnitude = negative ? -d.scaled : d.scaled;
  const whole = magnitude / SCALE;
  const fraction = (magnitude % SCALE).toString().padStart(SCALE_DIGITS, '0').replace(/0+$/, '');
  const sign = negative ? '-' : '';
  return fraction === '' ? `${sign}${whole}` : `${sign}${whole}.${fraction}`;
}

export function valueText(v: Value): string {
  if (v === null) return 'null';
  if (typeof v === 'boolean') return v ? 'true' : 'false';
  if (typeof v === 'string') return JSON.stringify(v);
  if (typeof v === 'bigint') return v.toString();
  if (Array.isArray(v)) return `[${v.map((s) => JSON.stringify(s)).join(',')}]`;
  return decimalText(v);
}
