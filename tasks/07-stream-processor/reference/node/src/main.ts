// Task 07, stream processor: reads event lines on standard input, writes window, late, expired and end lines.
import { Engine } from './engine.ts';
import { parseLine } from './parse.ts';
import { Output } from './output.ts';

const LF = 0x0a;

const out = new Output();
const engine = new Engine((line) => {
  out.line(line);
});
let stopping = false;
// The part of a line that has arrived without its line feed (R8). At most 255 bytes by R7.
let carry: Buffer = Buffer.alloc(0);

function processLine(buf: Buffer, from: number, to: number): void {
  const ev = parseLine(buf, from, to);
  if (ev !== null) engine.handle(ev);
}

// Takes one piece of input of any size and cut anywhere (R8). Complete lines are processed in order.
function onData(chunk: Buffer): void {
  if (stopping) return;
  let from = 0;
  let lf = chunk.indexOf(LF, from);
  if (lf >= 0 && carry.length > 0) {
    const joined = Buffer.concat([carry, chunk.subarray(0, lf)]);
    carry = Buffer.alloc(0);
    processLine(joined, 0, joined.length);
    from = lf + 1;
    lf = chunk.indexOf(LF, from);
  }
  while (lf >= 0) {
    processLine(chunk, from, lf);
    from = lf + 1;
    lf = chunk.indexOf(LF, from);
  }
  if (from < chunk.length) carry = Buffer.concat([carry, chunk.subarray(from)]);
  pushOutput();
}

// Writes the output of this piece now (R9); stops reading while the pipe is full.
function pushOutput(): void {
  if (out.flush()) return;
  process.stdin.pause();
  out.whenDrained(() => {
    if (!stopping) process.stdin.resume();
  });
}

// End of input (R5) and SIGTERM (R6) end the same way (R15). Only the first one counts.
function stop(): void {
  if (stopping) return;
  stopping = true;
  engine.flush();
  out.finish();
}

function main(): void {
  process.on('SIGTERM', stop);
  // R4: the ready line comes first, before any input is read.
  out.line('{"type":"ready"}\n');
  out.flush();
  process.stdin.on('data', onData);
  process.stdin.on('end', stop);
  process.stdin.on('error', stop);
}

main();
