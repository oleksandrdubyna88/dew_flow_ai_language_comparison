// The commands of section 3.2. Each handler gets the arguments after the command name.

import {
  ERR_NOT_INTEGER,
  ERR_OVERFLOW,
  NULL_BULK,
  OK,
  PONG,
  bulk,
  error,
  integer,
  integerText,
} from './protocol.ts';
import type { Reply } from './protocol.ts';
import type { Store } from './store.ts';
import { shortText, toValue } from './value.ts';

type Handler = (store: Store, args: Buffer[], now: number) => Reply;

const INT64_MAX = 9223372036854775807n;
const INT64_MIN = -9223372036854775808n;
const INTEGER_TEXT = /^(?:0|-?[1-9][0-9]*)$/;
const LIFETIME = /^[1-9][0-9]{0,15}$/;

function key(arg: Buffer): string {
  return arg.toString('latin1');
}

/** Upper-case the ASCII letters only (R11). */
function asciiUpper(text: string): string {
  return text.replace(/[a-z]/g, (c) => String.fromCharCode(c.charCodeAt(0) - 32));
}

/** A lifetime is a positive integer in decimal digits (R14). Answers undefined for anything else. */
function parseLifetime(arg: Buffer): number | undefined {
  const text = arg.toString('latin1');
  return LIFETIME.test(text) ? Number(text) : undefined;
}

function wrongArity(name: string): Reply {
  return [error(`ERR wrong number of arguments for '${name}' command`)];
}

const UNKNOWN_COMMAND = error('ERR unknown command');
const NOT_A_LIFETIME: Reply = [error('ERR invalid expire time')];

function ping(): Reply {
  return [PONG];
}

function set(store: Store, args: Buffer[], now: number): Reply {
  if (args.length !== 2 && args.length !== 4) return wrongArity('set');
  let expiry = 0;
  if (args.length === 4) {
    const unit = asciiUpper(args[2].toString('latin1'));
    const life = parseLifetime(args[3]);
    if ((unit !== 'EX' && unit !== 'PX') || life === undefined) return [error('ERR syntax error')];
    expiry = now + (unit === 'EX' ? life * 1000 : life);
  }
  store.set(key(args[0]), toValue(args[1]), expiry, now);
  return [OK];
}

function get(store: Store, args: Buffer[], now: number): Reply {
  if (args.length !== 1) return wrongArity('get');
  const entry = store.find(key(args[0]), now);
  return entry === undefined ? [NULL_BULK] : bulk(entry.value);
}

function del(store: Store, args: Buffer[], now: number): Reply {
  if (args.length < 1) return wrongArity('del');
  let removed = 0;
  for (const arg of args) {
    if (store.delete(key(arg), now)) removed += 1;
  }
  return [integer(removed)];
}

function expireWith(unitMs: number, name: string): Handler {
  return (store, args, now) => {
    if (args.length !== 2) return wrongArity(name);
    const life = parseLifetime(args[1]);
    if (life === undefined) return NOT_A_LIFETIME;
    const entry = store.find(key(args[0]), now);
    if (entry === undefined) return [integer(0)];
    store.setExpiry(entry, now + life * unitMs);
    return [integer(1)];
  };
}

function incr(store: Store, args: Buffer[], now: number): Reply {
  if (args.length !== 1) return wrongArity('incr');
  const entry = store.find(key(args[0]), now);
  // 20 characters hold the longest integer text, "-9223372036854775808"; a longer value is not one.
  const current = entry === undefined ? '0' : shortText(entry.value, 20);
  if (current === undefined || !INTEGER_TEXT.test(current)) return [ERR_NOT_INTEGER];
  const number = BigInt(current);
  if (number < INT64_MIN || number > INT64_MAX) return [ERR_NOT_INTEGER];
  if (number === INT64_MAX) return [ERR_OVERFLOW];
  const text = (number + 1n).toString();
  if (entry === undefined) store.set(key(args[0]), text, 0, now);
  else entry.value = text;
  return [integerText(text)];
}

const HANDLERS = new Map<string, Handler>([
  ['PING', ping],
  ['SET', set],
  ['GET', get],
  ['DEL', del],
  ['EXPIRE', expireWith(1000, 'expire')],
  ['PEXPIRE', expireWith(1, 'pexpire')],
  ['INCR', incr],
]);

/** Run one request (the elements of one frame) and answer its reply. */
export function execute(store: Store, frame: Buffer[], now: number): Reply {
  const handler = HANDLERS.get(asciiUpper(frame[0].toString('latin1')));
  if (handler === undefined) return [UNKNOWN_COMMAND];
  return handler(store, frame.slice(1), now);
}
