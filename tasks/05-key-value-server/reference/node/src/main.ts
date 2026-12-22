// Key-value server over TCP. See the task 05 spec.

import net from 'node:net';
import type { Socket } from 'node:net';
import { now } from './clock.ts';
import { serve } from './connection.ts';
import { Store } from './store.ts';

const SWEEP_INTERVAL_MS = 1000; // R24 allows 10 s; one second keeps the store small
const WRITE_QUEUE_BYTES = 64 * 1024;

function readPort(): number {
  const port = Number(process.env.PORT);
  if (!Number.isInteger(port) || port < 0 || port > 65535) {
    process.stderr.write('PORT is not a valid port number\n');
    process.exit(2);
  }
  return port;
}

function main(): void {
  const store = new Store();
  const sockets = new Set<Socket>();

  const server = net.createServer(
    { allowHalfOpen: true, noDelay: true, highWaterMark: WRITE_QUEUE_BYTES },
    (socket) => {
      sockets.add(socket);
      serve(socket, store, () => sockets.delete(socket));
    },
  );
  // A server error, such as running out of file descriptors on accept, is logged and the server
  // keeps serving the connections it has.
  server.on('error', (err) => {
    process.stderr.write(`server error: ${err.message}\n`);
  });

  setInterval(() => store.sweep(now()), SWEEP_INTERVAL_MS);

  // R6, R7: leave at once, with every connection open. The exit closes what is left.
  process.on('SIGTERM', () => {
    for (const socket of sockets) socket.destroy();
    process.exit(0);
  });

  server.listen(readPort());
}

main();
