// The one store for all connections. Keys are Latin-1 strings: a Latin-1 string holds one byte per
// character, so any byte sequence maps to one string and back without loss. Values are held as
// value.ts says.
//
// Only the event loop touches the store, and every command runs whole inside one callback, so
// commands never interleave (R25).

import type { Value } from './value.ts';

export interface Entry {
  readonly key: string;
  value: Value;
  /** Expiry instant in ms of the monotonic clock (clock.ts), or 0 when the entry has none. */
  expiry: number;
}

export class Store {
  private readonly entries = new Map<string, Entry>();
  // Only the entries that carry an expiry, so a sweep does not walk the whole store.
  private readonly expiring = new Set<Entry>();

  /** The live entry for a key. An entry whose instant has passed is removed here and not returned. */
  find(key: string, now: number): Entry | undefined {
    const entry = this.entries.get(key);
    if (entry === undefined) return undefined;
    if (entry.expiry !== 0 && entry.expiry <= now) {
      this.remove(entry);
      return undefined;
    }
    return entry;
  }

  /** Store a value under a key; any old expiry is dropped, then the new one (0 = none) is set. */
  set(key: string, value: Value, expiry: number, now: number): void {
    const entry = this.find(key, now);
    if (entry === undefined) {
      this.insert({ key, value, expiry: 0 }, expiry);
      return;
    }
    entry.value = value;
    this.setExpiry(entry, expiry);
  }

  /** Remove the live entry of a key. Answers true when there was one. */
  delete(key: string, now: number): boolean {
    const entry = this.find(key, now);
    if (entry === undefined) return false;
    this.remove(entry);
    return true;
  }

  setExpiry(entry: Entry, expiry: number): void {
    entry.expiry = expiry;
    if (expiry === 0) this.expiring.delete(entry);
    else this.expiring.add(entry);
  }

  /** Remove every entry whose instant has passed. Answers how many it removed. */
  sweep(now: number): number {
    let removed = 0;
    for (const entry of this.expiring) {
      if (entry.expiry <= now) {
        this.remove(entry);
        removed += 1;
      }
    }
    return removed;
  }

  get size(): number {
    return this.entries.size;
  }

  private insert(entry: Entry, expiry: number): void {
    this.entries.set(entry.key, entry);
    this.setExpiry(entry, expiry);
  }

  private remove(entry: Entry): void {
    this.entries.delete(entry.key);
    this.expiring.delete(entry);
  }
}
