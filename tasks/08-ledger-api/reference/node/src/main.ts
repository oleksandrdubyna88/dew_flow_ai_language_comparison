// Task 08, the ledger API: listen on PORT, serve until SIGTERM, then close and exit 0 (R11 to R13).

import type { Server } from 'node:http';
import { createServer } from './server.ts';

const EXIT_DEADLINE_MS = 3000;

function portFromEnvironment(): number {
  const port = Number(process.env['PORT']);
  if (!Number.isInteger(port) || port < 0 || port > 65535) {
    throw new Error('PORT must hold a TCP port number');
  }
  return port;
}

// Close the listener and every connection (idle keep-alive ones too), then exit 0; a timer backs this up.
function stopOnTerm(server: Server): void {
  process.on('SIGTERM', () => {
    setTimeout(() => process.exit(0), EXIT_DEADLINE_MS).unref();
    server.close(() => process.exit(0));
    server.closeAllConnections();
  });
}

// An error that escapes a handler is logged; it never ends the service.
function surviveErrors(): void {
  process.on('uncaughtException', (error) => {
    console.error('uncaught exception:', error);
  });
  process.on('unhandledRejection', (reason) => {
    console.error('unhandled rejection:', reason);
  });
}

function main(): void {
  const server = createServer();
  surviveErrors();
  stopOnTerm(server);
  server.listen(portFromEnvironment(), '127.0.0.1');
}

main();
