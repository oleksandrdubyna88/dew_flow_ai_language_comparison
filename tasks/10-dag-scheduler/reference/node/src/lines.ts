// Cuts a byte stream into lines at line feeds (R8). A line may arrive in any
// number of pieces; the unfinished part is carried over to the next piece.

const LF = 10;
const MAX_HELD = 1_048_576 + 1; // R9: a request line is at most 1 048 576 bytes, its line feed counted
const COMPACT_AFTER = 256; // join the held pieces when there are this many

export class LineSplitter {
  private parts: Buffer[] = [];
  private held = 0;

  // Calls onLine for every complete line of the piece, in order. onLine returns false to stop.
  // Returns false when the stream must be dropped (a line too long, or onLine asked to stop).
  feed(chunk: Buffer, onLine: (line: string) => boolean): boolean {
    let from = 0;
    for (let i = chunk.indexOf(LF, from); i >= 0; i = chunk.indexOf(LF, from)) {
      const line = this.takeLine(chunk.subarray(from, i));
      from = i + 1;
      if (!onLine(line)) return false;
    }
    return this.keepRest(chunk.subarray(from));
  }

  private takeLine(last: Buffer): string {
    if (this.parts.length === 0) return last.toString('utf8');
    const whole = Buffer.concat([...this.parts, last]);
    this.parts = [];
    this.held = 0;
    return whole.toString('utf8');
  }

  private keepRest(rest: Buffer): boolean {
    if (rest.length === 0) return true;
    this.held += rest.length;
    if (this.held > MAX_HELD) return false;
    this.parts.push(Buffer.from(rest)); // a copy, so the big read buffer is not kept alive
    if (this.parts.length > COMPACT_AFTER) this.parts = [Buffer.concat(this.parts)];
    return true;
  }
}
