// The TCP side: one handler per connection, a carry-over buffer per connection,
// and every error contained in its own connection (R5, R8).
import net from 'node:net';
import { handleLine } from './handler.ts';
import { LineSplitter } from './lines.ts';
import type { Scheduler } from './scheduler.ts';
import { BadRequest } from './wire.ts';

export interface Hub {
  server: net.Server;
  sockets: Set<net.Socket>;
}

// Serves one piece of input: every complete line gets one reply; all replies
// of the piece go out in one write. Returns false when the connection must be dropped.
function serve(
  socket: net.Socket,
  splitter: LineSplitter,
  chunk: Buffer,
  scheduler: Scheduler,
  realMode: boolean,
  afterWork: () => void,
): boolean {
  const replies: string[] = [];
  let ok: boolean;
  try {
    ok = splitter.feed(chunk, (line) => {
      try {
        replies.push(handleLine(scheduler, line, realMode));
        return true;
      } catch (err) {
        if (!(err instanceof BadRequest)) console.error('request failed:', err);
        return false; // R27: unspecified input; only this connection is dropped
      }
    });
  } finally {
    afterWork();
  }
  writeReplies(socket, replies);
  return ok;
}

function writeReplies(socket: net.Socket, replies: string[]): void {
  if (replies.length === 0 || !socket.writable) return;
  const flushed = socket.write(replies.join(''));
  if (flushed) return;
  // The client is slow to read: stop reading its requests until its buffer drains.
  socket.pause();
  socket.once('drain', () => socket.resume());
}

function attach(hub: Hub, socket: net.Socket, scheduler: Scheduler, realMode: boolean, afterWork: () => void): void {
  hub.sockets.add(socket);
  socket.setNoDelay(true);
  const splitter = new LineSplitter();
  socket.on('data', (chunk: Buffer) => {
    if (!serve(socket, splitter, chunk, scheduler, realMode, afterWork)) socket.destroy();
  });
  socket.on('error', () => socket.destroy());
  socket.on('close', () => hub.sockets.delete(socket));
}

export function createHub(scheduler: Scheduler, realMode: boolean, afterWork: () => void): Hub {
  const hub: Hub = { server: net.createServer(), sockets: new Set() };
  hub.server.on('connection', (socket) => attach(hub, socket, scheduler, realMode, afterWork));
  hub.server.on('error', (err) => console.error('server error:', err));
  return hub;
}

export function closeAll(hub: Hub): void {
  hub.server.close();
  for (const socket of [...hub.sockets]) socket.destroy();
}
