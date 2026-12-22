// The frame format of section 3.1: request parsing and reply encoding.

import type { Value } from './value.ts';

const CR = 0x0d;
const LF = 0x0a;
const STAR = 0x2a;
const DOLLAR = 0x24;
const ZERO = 0x30;
const NINE = 0x39;

// Bounds of the parser itself. The spec's limits are far below them; a frame beyond them is not a
// request of any test, and the connection is closed instead of buffering without end.
const MAX_ELEMENTS = 1024;
const MAX_BULK = 4 * 1024 * 1024;
const MAX_NUMBER_DIGITS = 9;

// A parse step that cannot finish: it needs more bytes (up to `total` in all), or the input is not a frame.
type Stop = { readonly kind: 'need'; readonly total: number } | { readonly kind: 'bad' };

export type ParseResult = { readonly kind: 'frame'; readonly args: Buffer[]; readonly end: number } | Stop;

type NumberResult = { readonly kind: 'number'; readonly value: number; readonly next: number } | Stop;

type BulkResult = { readonly kind: 'bulk'; readonly payload: Buffer; readonly next: number } | Stop;

const BAD: Stop = { kind: 'bad' };

/** Read decimal digits and the CR LF after them, starting at `pos`. */
function readNumber(buf: Buffer, pos: number, max: number): NumberResult {
  let value = 0;
  let i = pos;
  while (i < buf.length && buf[i] !== CR) {
    const b = buf[i];
    if (b < ZERO || b > NINE || i - pos >= MAX_NUMBER_DIGITS) return BAD;
    value = value * 10 + (b - ZERO);
    i += 1;
  }
  if (i === pos) return i < buf.length ? BAD : { kind: 'need', total: i + 1 };
  if (i + 1 >= buf.length) return { kind: 'need', total: i + 2 };
  if (buf[i + 1] !== LF || value > max) return BAD;
  if (buf[pos] === ZERO && i - pos > 1) return BAD;
  return { kind: 'number', value, next: i + 2 };
}

/** Read one bulk string whose `$` is at `pos`. */
function readBulk(buf: Buffer, pos: number): BulkResult {
  if (pos >= buf.length) return { kind: 'need', total: pos + 1 };
  if (buf[pos] !== DOLLAR) return BAD;
  const len = readNumber(buf, pos + 1, MAX_BULK);
  if (len.kind !== 'number') return len;
  const end = len.next + len.value;
  if (end + 2 > buf.length) return { kind: 'need', total: end + 2 };
  if (buf[end] !== CR || buf[end + 1] !== LF) return BAD;
  return { kind: 'bulk', payload: buf.subarray(len.next, end), next: end + 2 };
}

/**
 * Parse one array frame that starts at offset 0 of `buf`. `need` says how many bytes the buffer
 * must hold before another try can make progress, so a large value that arrives in many pieces is
 * not parsed again with each piece.
 */
export function parseFrame(buf: Buffer): ParseResult {
  if (buf.length === 0) return { kind: 'need', total: 1 };
  if (buf[0] !== STAR) return BAD;
  const count = readNumber(buf, 1, MAX_ELEMENTS);
  if (count.kind !== 'number') return count;
  if (count.value < 1) return BAD;
  const args: Buffer[] = [];
  let pos = count.next;
  for (let i = 0; i < count.value; i += 1) {
    const bulk = readBulk(buf, pos);
    if (bulk.kind !== 'bulk') return bulk;
    args.push(bulk.payload);
    pos = bulk.next;
  }
  return { kind: 'frame', args, end: pos };
}

/**
 * The bytes that arrived on one connection and have not been consumed. Chunks are joined only when
 * enough bytes for the next frame are there, so the cost stays linear in the bytes received.
 */
export class FrameReader {
  private chunks: Buffer[] = [];
  private available = 0;
  private need = 0;

  push(chunk: Buffer): void {
    this.chunks.push(chunk);
    this.available += chunk.length;
  }

  /** The next whole frame's elements, or null when the frame is not whole yet, or 'bad'. */
  next(): Buffer[] | null | 'bad' {
    if (this.available === 0 || this.available < this.need) return null;
    const buf = this.flatten();
    const result = parseFrame(buf);
    if (result.kind === 'bad') return 'bad';
    if (result.kind === 'need') {
      this.need = result.total;
      return null;
    }
    this.consume(buf, result.end);
    return result.args;
  }

  private flatten(): Buffer {
    if (this.chunks.length > 1) this.chunks = [Buffer.concat(this.chunks, this.available)];
    return this.chunks[0];
  }

  private consume(buf: Buffer, end: number): void {
    this.need = 0;
    this.available -= end;
    this.chunks = this.available === 0 ? [] : [buf.subarray(end)];
  }
}

// ---- replies ----

const CRLF = Buffer.from('\r\n', 'latin1');

export const PONG = Buffer.from('+PONG\r\n', 'latin1');
export const OK = Buffer.from('+OK\r\n', 'latin1');
export const NULL_BULK = Buffer.from('$-1\r\n', 'latin1');
export const ERR_NOT_INTEGER = error('ERR value is not an integer or out of range');
export const ERR_OVERFLOW = error('ERR increment or decrement would overflow');

/** A reply is a list of buffers that are written one after another. */
export type Reply = Buffer[];

export function error(text: string): Buffer {
  return Buffer.from(`-${text}\r\n`, 'latin1');
}

export function integer(n: number): Buffer {
  return Buffer.from(`:${n}\r\n`, 'latin1');
}

export function integerText(text: string): Buffer {
  return Buffer.from(`:${text}\r\n`, 'latin1');
}

/** A bulk string reply. A long value is written as it is, between its head and its CR LF. */
export function bulk(value: Value): Reply {
  const head = `$${value.length}\r\n`;
  if (typeof value === 'string') return [Buffer.from(`${head}${value}\r\n`, 'latin1')];
  return [Buffer.from(head, 'latin1'), value, CRLF];
}
