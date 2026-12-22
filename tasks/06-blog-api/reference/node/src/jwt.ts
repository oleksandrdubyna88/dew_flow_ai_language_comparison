// HS256 tokens by hand from the standard library (R6, R7).
import { createHmac, timingSafeEqual } from 'node:crypto';
import { isJsonObject } from './text.ts';
import type { JsonObject } from './text.ts';

const HEADER_PART = Buffer.from('{"alg":"HS256","typ":"JWT"}', 'utf8').toString('base64url');
const PART_ALPHABET = /^[A-Za-z0-9_-]+$/;
const SIGNATURE_BYTES = 32;
const utf8 = new TextDecoder('utf-8', { fatal: true, ignoreBOM: true });

export interface TokenService {
  issue(username: string, nowSeconds: number): string;
  // The username a valid token names, or null when the token is invalid for
  // any reason of R7 except that the user may not exist (the caller checks that).
  verify(token: string, nowSeconds: number): string | null;
}

export function createTokenService(secret: string, ttlSeconds: number): TokenService {
  const key = Buffer.from(secret, 'utf8');

  function sign(signingInput: string): Buffer {
    return createHmac('sha256', key).update(signingInput, 'ascii').digest();
  }

  function issue(username: string, nowSeconds: number): string {
    const payload = JSON.stringify({ sub: username, iat: nowSeconds, exp: nowSeconds + ttlSeconds });
    const payloadPart = Buffer.from(payload, 'utf8').toString('base64url');
    const signature = sign(`${HEADER_PART}.${payloadPart}`).toString('base64url');
    return `${HEADER_PART}.${payloadPart}.${signature}`;
  }

  function verify(token: string, nowSeconds: number): string | null {
    const parts = splitToken(token);
    if (parts === null) return null;
    const [headerPart, payloadPart, signaturePart] = parts;
    if (!hasAlgorithm(headerPart)) return null;
    if (!signatureMatches(sign(`${headerPart}.${payloadPart}`), signaturePart)) return null;
    return subjectIfLive(payloadPart, nowSeconds);
  }

  return { issue, verify };
}

function splitToken(token: string): [string, string, string] | null {
  const parts = token.split('.');
  if (parts.length !== 3) return null;
  const [first, second, third] = parts;
  if (!PART_ALPHABET.test(first) || !PART_ALPHABET.test(second) || !PART_ALPHABET.test(third)) return null;
  return [first, second, third];
}

// R7: a part is the exact base64url encoding of the bytes it decodes to. A length of
// 4k+1 cannot encode bytes, and a last character that sets unused bits would decode to
// the same bytes as another spelling; the round trip rejects both.
function decodeBytes(part: string): Buffer | null {
  if (part.length % 4 === 1) return null;
  const bytes = Buffer.from(part, 'base64url');
  return bytes.toString('base64url') === part ? bytes : null;
}

function parseObject(json: string): JsonObject | null {
  try {
    const value: unknown = JSON.parse(json);
    return isJsonObject(value) ? value : null;
  } catch {
    return null;
  }
}

function decodeObject(part: string): JsonObject | null {
  const bytes = decodeBytes(part);
  if (bytes === null) return null;
  try {
    return parseObject(utf8.decode(bytes));
  } catch {
    return null;
  }
}

// R7: `exp` must be written as decimal digits with an optional '-', no fraction part and
// no exponent. The written form is read from the raw JSON text, not from the number.
const INTEGER_TEXT = /^-?[0-9]+$/;

function expSource(json: string): { payload: JsonObject; exp: string | null } | null {
  const sources = new Map<object, string>();
  let value: unknown;
  try {
    value = JSON.parse(json, function (this: object, key: string, v: unknown, context?: { source?: string }) {
      if (key === 'exp' && typeof v === 'number' && context?.source !== undefined) sources.set(this, context.source);
      return v;
    });
  } catch {
    return null;
  }
  if (!isJsonObject(value)) return null;
  return { payload: value, exp: sources.get(value) ?? null };
}

function hasAlgorithm(headerPart: string): boolean {
  const header = decodeObject(headerPart);
  return header !== null && header.alg === 'HS256';
}

function signatureMatches(expected: Buffer, signaturePart: string): boolean {
  const given = decodeBytes(signaturePart);
  if (given === null || given.length !== SIGNATURE_BYTES) return false;
  return timingSafeEqual(given, expected);
}

function subjectIfLive(payloadPart: string, nowSeconds: number): string | null {
  const bytes = decodeBytes(payloadPart);
  if (bytes === null) return null;
  let text: string;
  try {
    text = utf8.decode(bytes);
  } catch {
    return null;
  }
  const parsed = expSource(text);
  if (parsed === null || parsed.exp === null || !INTEGER_TEXT.test(parsed.exp)) return null;
  if (typeof parsed.payload['sub'] !== 'string') return null;
  // BigInt: the written integer may be longer than a double holds.
  if (BigInt(parsed.exp) <= BigInt(nowSeconds)) return null;
  return parsed.payload['sub'];
}
