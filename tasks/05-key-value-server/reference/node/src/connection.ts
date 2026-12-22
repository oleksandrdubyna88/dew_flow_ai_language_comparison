// One client connection: read frames, run them in order, write the replies with backpressure.

import type { Socket } from 'node:net';
import { now } from './clock.ts';
import { execute } from './commands.ts';
import { FrameReader, error } from './protocol.ts';
import type { Reply } from './protocol.ts';
import type { Store } from './store.ts';

const INTERNAL_ERROR = error('ERR internal error');

/** Write the parts of one reply. Answers false when the socket's queue is full (R26). */
function writeReply(socket: Socket, reply: Reply): boolean {
  let ok = true;
  for (const part of reply) ok = socket.write(part);
  return ok;
}

/**
 * Serve one socket. Replies go out in the order of the frames. When the write queue is full, the
 * connection stops running frames and stops reading until the queue drains, so one slow reader
 * holds only a bounded amount of memory and never stops another connection.
 */
export function serve(socket: Socket, store: Store, onClose: () => void): void {
  const reader = new FrameReader();
  let blocked = false; // the write queue is full: no frame runs until 'drain'
  let ended = false; // the client closed its sending half (R27)
  let closed = false;

  /** Run one request. A fault inside a command answers an error and keeps the connection. */
  function run(frame: Buffer[]): Reply {
    try {
      return execute(store, frame, now());
    } catch (err) {
      process.stderr.write(`command failed: ${String(err)}\n`);
      return [INTERNAL_ERROR];
    }
  }

  /** Run the whole frames in the buffer. Answers false when it stopped for a full write queue. */
  function runFrames(): boolean {
    for (;;) {
      const frame = reader.next();
      if (frame === null) return true;
      if (frame === 'bad') {
        socket.destroy();
        return true;
      }
      if (!writeReply(socket, run(frame))) return false;
    }
  }

  function pump(): void {
    if (closed) return;
    socket.cork();
    try {
      blocked = !runFrames();
    } finally {
      socket.uncork();
    }
    if (closed) return;
    if (blocked) socket.pause();
    else if (ended) socket.end();
    else socket.resume();
  }

  socket.on('data', (chunk: Buffer) => {
    reader.push(chunk);
    if (!blocked) pump();
  });
  socket.on('drain', () => {
    if (!blocked) return;
    blocked = false;
    pump();
  });
  socket.on('end', () => {
    ended = true;
    if (!blocked) pump();
  });
  socket.on('error', () => {
    socket.destroy();
  });
  socket.on('close', () => {
    closed = true;
    onClose();
  });
}
