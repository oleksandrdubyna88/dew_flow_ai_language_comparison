// The window state machine: sections 3.2 and 3.3 of the spec. Event time only; it never looks at a clock.
import type { StreamEvent } from './parse.ts';

const WINDOW = 10_000; // W
const SLIDE = 5_000; // S
const LATENESS = 3_000; // L

// Per-window aggregate (R10, R16): never the events themselves (R22, R23).
interface Win {
  start: number;
  count: number;
  sum: bigint;
  min: bigint;
  max: bigint;
  owner: KeyState;
}

// A live key with its existing windows (1 to 3, R22).
interface KeyState {
  key: string;
  wins: Win[];
}

export type Emit = (line: string) => void;

export class Engine {
  private haveMax = false;
  private maxTs = 0; // M
  private accepted = 0;
  private late = 0;
  // Live keys. A key that is not live (never seen, or expired) is not here.
  private readonly keys = new Map<string, KeyState>();
  // The existing windows by start. Only a few starts exist at once (about four).
  private readonly byStart = new Map<number, Win[]>();
  private readonly emit: Emit;

  constructor(emit: Emit) {
    this.emit = emit;
  }

  // R11: one event, in arrival order.
  handle(ev: StreamEvent): void {
    if (this.haveMax && ev.ts < this.maxTs - LATENESS) {
      this.late++;
      this.emit(`{"type":"late","key":"${ev.key}","ts":${ev.ts}}\n`);
      return;
    }
    this.accepted++;
    const state = this.stateOf(ev.key);
    const first = ev.ts - (ev.ts % SLIDE); // floor to a multiple of S (ts is never negative)
    this.add(state, first, ev.value);
    this.add(state, first - SLIDE, ev.value);
    if (!this.haveMax || ev.ts > this.maxTs) {
      this.haveMax = true;
      this.maxTs = ev.ts;
      this.closeUpTo(this.maxTs - LATENESS); // R12
    }
  }

  // R15: close everything, expire every key, write the end line.
  flush(): void {
    this.closeUpTo(Infinity);
    this.emit(`{"type":"end","accepted":${this.accepted},"late":${this.late}}\n`);
  }

  private stateOf(key: string): KeyState {
    let state = this.keys.get(key);
    if (state === undefined) {
      state = { key, wins: [] };
      this.keys.set(key, state);
    }
    return state;
  }

  private add(state: KeyState, start: number, value: bigint): void {
    for (const w of state.wins) {
      if (w.start === start) {
        w.count++;
        w.sum += value;
        if (value < w.min) w.min = value;
        if (value > w.max) w.max = value;
        return;
      }
    }
    const win: Win = { start, count: 1, sum: value, min: value, max: value, owner: state };
    state.wins.push(win);
    this.startList(start).push(win);
  }

  private startList(start: number): Win[] {
    let list = this.byStart.get(start);
    if (list === undefined) {
      list = [];
      this.byStart.set(start, list);
    }
    return list;
  }

  // Closes every window whose end is at or below `watermark`: window lines by start, then key (R12);
  // then the expired lines of the keys left without a window, by key (R13).
  private closeUpTo(watermark: number): void {
    const starts = this.closableStarts(watermark);
    if (starts.length === 0) return;
    const emptied: KeyState[] = [];
    for (const start of starts) this.closeStart(start, emptied);
    // Keys are ASCII, so the default string order is the byte order of R14.
    emptied.sort((a, b) => (a.key < b.key ? -1 : 1));
    for (const state of emptied) {
      this.keys.delete(state.key);
      this.emit(`{"type":"expired","key":"${state.key}"}\n`);
    }
  }

  private closableStarts(watermark: number): number[] {
    const starts: number[] = [];
    for (const start of this.byStart.keys()) {
      if (start + WINDOW <= watermark) starts.push(start);
    }
    return starts.sort((a, b) => a - b);
  }

  private closeStart(start: number, emptied: KeyState[]): void {
    const list = this.byStart.get(start);
    if (list === undefined) return;
    this.byStart.delete(start);
    list.sort((a, b) => (a.owner.key < b.owner.key ? -1 : 1));
    for (const w of list) {
      this.emit(
        `{"type":"window","key":"${w.owner.key}","start":${start},"end":${start + WINDOW},` +
          `"count":${w.count},"sum":${w.sum},"min":${w.min},"max":${w.max}}\n`,
      );
      this.release(w, emptied);
    }
  }

  private release(w: Win, emptied: KeyState[]): void {
    const wins = w.owner.wins;
    wins.splice(wins.indexOf(w), 1);
    if (wins.length === 0) emptied.push(w.owner);
  }
}
