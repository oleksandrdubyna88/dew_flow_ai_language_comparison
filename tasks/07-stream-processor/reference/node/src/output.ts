// Standard output: lines are collected and written in blocks, and always before the program waits (R9).
const BLOCK = 64 * 1024;

export class Output {
  private pending = '';
  private blocked = false;
  private onDrain: (() => void) | null = null;

  constructor() {
    process.stdout.on('drain', () => {
      this.blocked = false;
      const cb = this.onDrain;
      this.onDrain = null;
      if (cb !== null) cb();
    });
    // A reader that went away must not crash the program with an unhandled error (R5, R6 still exit 0).
    process.stdout.on('error', () => {
      process.exit(0);
    });
  }

  line(text: string): void {
    this.pending += text;
    if (this.pending.length >= BLOCK) this.flush();
  }

  // Writes what is collected. Returns false when the pipe asks the writer to wait.
  flush(): boolean {
    if (this.pending.length === 0) return !this.blocked;
    const text = this.pending;
    this.pending = '';
    if (!process.stdout.write(text, 'latin1')) this.blocked = true;
    return !this.blocked;
  }

  // Calls `cb` once the pipe has drained (at once when it is not blocked).
  whenDrained(cb: () => void): void {
    if (!this.blocked) cb();
    else this.onDrain = cb;
  }

  // Writes the rest, waits until it is out, then exits with status 0 (R5, R6).
  finish(): void {
    const text = this.pending;
    this.pending = '';
    process.stdout.write(text, 'latin1', () => {
      process.exit(0);
    });
  }
}
