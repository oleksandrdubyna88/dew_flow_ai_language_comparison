// The ledger: accounts, transfers, idempotency keys and the collected fees (R1 to R10, R19 to R25).
// Every method runs to its end without waiting, so on the single event-loop thread each request is applied whole (R26).

import { randomUUID } from 'node:crypto';
import { feeOf, formatMoney, parseMoney } from './money.ts';

export interface Reply {
  readonly status: number;
  readonly text: string;
}

interface Account {
  readonly id: string;
  balance: bigint;
}

interface Transfer {
  readonly id: string;
  readonly from: string;
  readonly to: string;
  readonly amount: bigint;
  readonly fee: bigint;
}

interface KeyRecord {
  readonly body: Buffer;
  readonly reply: Reply;
}

const KEY_GRAMMAR = /^[A-Za-z0-9._~-]{1,64}$/;

export function errorReply(status: number, code: string): Reply {
  return { status, text: JSON.stringify({ error: code }) };
}

export const NOT_FOUND: Reply = errorReply(404, 'not-found');
const TOO_LARGE: Reply = errorReply(413, 'payload-too-large');

// The members of a request body as a map. Anything that is not a JSON object has no members (such a body is never tested, R27).
function membersOf(body: Buffer): ReadonlyMap<string, unknown> {
  let parsed: unknown;
  try {
    parsed = JSON.parse(body.toString('utf8'));
  } catch {
    return new Map();
  }
  if (typeof parsed !== 'object' || parsed === null || Array.isArray(parsed)) {
    return new Map();
  }
  return new Map(Object.entries(parsed));
}

// R18: equal only when both are JSON strings with the same characters; any other value equals nothing.
function sameString(a: unknown, b: unknown): boolean {
  return typeof a === 'string' && typeof b === 'string' && a === b;
}

export class Ledger {
  private readonly accounts = new Map<string, Account>();
  private readonly transfers = new Map<string, Transfer>();
  private readonly keys = new Map<string, KeyRecord>();
  private collected = 0n;

  // POST /accounts (R19, R20). `body` is null when it was longer than the limit of R24.
  createAccount(body: Buffer | null): Reply {
    if (body === null) {
      return TOO_LARGE;
    }
    const opening = parseMoney(membersOf(body).get('openingBalance'));
    if (opening === null) {
      return errorReply(422, 'invalid-amount');
    }
    const account: Account = { id: this.freshId(this.accounts), balance: opening };
    this.accounts.set(account.id, account);
    return { status: 201, text: JSON.stringify({ account: this.accountJson(account) }) };
  }

  // GET /accounts/<id> (R21)
  getAccount(id: string): Reply {
    const account = this.accounts.get(id);
    if (account === undefined) {
      return NOT_FOUND;
    }
    return { status: 200, text: JSON.stringify({ account: this.accountJson(account) }) };
  }

  // POST /transfers (R9, R10, R19, R22). `keyHeader` is the raw header value or undefined.
  postTransfer(keyHeader: string | undefined, body: Buffer | null): Reply {
    if (body === null) {
      return TOO_LARGE;
    }
    if (keyHeader === undefined || !KEY_GRAMMAR.test(keyHeader)) {
      return errorReply(400, 'idempotency-key-missing');
    }
    const record = this.keys.get(keyHeader);
    if (record !== undefined) {
      return body.equals(record.body) ? record.reply : errorReply(409, 'idempotency-key-mismatch');
    }
    const reply = this.applyTransfer(body);
    this.keys.set(keyHeader, { body, reply });
    return reply;
  }

  // GET /transfers/<id> (R23)
  getTransfer(id: string): Reply {
    const transfer = this.transfers.get(id);
    if (transfer === undefined) {
      return NOT_FOUND;
    }
    return { status: 200, text: JSON.stringify({ transfer: this.transferJson(transfer) }) };
  }

  // GET /fees (R25)
  getFees(): Reply {
    return { status: 200, text: JSON.stringify({ fees: { collected: formatMoney(this.collected) } }) };
  }

  // The checks of R19 after the key: amount, same account, unknown account (from, then to), funds. Then R5.
  private applyTransfer(body: Buffer): Reply {
    const members = membersOf(body);
    const amount = parseMoney(members.get('amount'));
    if (amount === null || amount === 0n) {
      return errorReply(422, 'invalid-amount');
    }
    const fromId = members.get('from');
    const toId = members.get('to');
    if (sameString(fromId, toId)) {
      return errorReply(422, 'same-account');
    }
    const from = this.accountByMember(fromId);
    const to = this.accountByMember(toId);
    if (from === undefined || to === undefined) {
      return errorReply(422, 'unknown-account');
    }
    const fee = feeOf(amount);
    if (from.balance < amount + fee) {
      return errorReply(422, 'insufficient-funds');
    }
    return this.commitTransfer(from, to, amount, fee);
  }

  private commitTransfer(from: Account, to: Account, amount: bigint, fee: bigint): Reply {
    from.balance -= amount + fee;
    to.balance += amount;
    this.collected += fee;
    const transfer: Transfer = { id: this.freshId(this.transfers), from: from.id, to: to.id, amount, fee };
    this.transfers.set(transfer.id, transfer);
    return { status: 201, text: JSON.stringify({ transfer: this.transferJson(transfer) }) };
  }

  private accountByMember(value: unknown): Account | undefined {
    return typeof value === 'string' ? this.accounts.get(value) : undefined;
  }

  private freshId(taken: Map<string, unknown>): string {
    let id = randomUUID();
    while (taken.has(id)) {
      id = randomUUID();
    }
    return id;
  }

  private accountJson(account: Account): { id: string; balance: string } {
    return { id: account.id, balance: formatMoney(account.balance) };
  }

  private transferJson(transfer: Transfer): Record<string, string> {
    return {
      id: transfer.id,
      from: transfer.from,
      to: transfer.to,
      amount: formatMoney(transfer.amount),
      fee: formatMoney(transfer.fee),
    };
  }
}
