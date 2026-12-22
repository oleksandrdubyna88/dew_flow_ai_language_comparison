// The clock of R20. Virtual mode has no clock code: time moves only by tick.
// Real mode counts milliseconds on the monotonic clock since readiness, and one
// timer (never one per attempt) wakes the scheduler at the next due instant.
import type { Scheduler } from './scheduler.ts';

const MAX_TIMER_MS = 2_000_000_000; // setTimeout keeps delays below 2^31 - 1

export function makeMonotonicReader(): () => number {
  const base = performance.now();
  return () => Math.floor(performance.now() - base);
}

export class WakeUp {
  private readonly scheduler: Scheduler;
  private readonly read: () => number;
  private timer: NodeJS.Timeout | null = null;

  constructor(scheduler: Scheduler, read: () => number) {
    this.scheduler = scheduler;
    this.read = read;
  }

  // Arms the one timer for the next due instant. Call after anything that can add one.
  arm(): void {
    this.cancel();
    const next = this.scheduler.nextDue();
    if (next === null) return;
    const delay = Math.min(Math.max(next - this.read(), 1), MAX_TIMER_MS);
    this.timer = setTimeout(() => {
      this.timer = null;
      this.scheduler.sync();
      this.arm();
    }, delay);
  }

  cancel(): void {
    if (this.timer !== null) clearTimeout(this.timer);
    this.timer = null;
  }
}
