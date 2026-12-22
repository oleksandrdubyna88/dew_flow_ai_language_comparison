// The HTTP layer: read the body with the 4 096-byte check of R24, route the five requests of R14, write the reply (R15).

import http from 'node:http';
import type { IncomingMessage, ServerResponse } from 'node:http';
import { Ledger, NOT_FOUND } from './ledger.ts';
import type { Reply } from './ledger.ts';

const BODY_LIMIT = 4096;
const SEGMENT = /^\/(accounts|transfers)\/([^/?#]*)$/;

// Reads the whole body so the connection stays usable. Keeps at most BODY_LIMIT bytes: resolves null when there were more.
function readBody(req: IncomingMessage): Promise<Buffer | null> {
  return new Promise((resolve, reject) => {
    const chunks: Buffer[] = [];
    let size = 0;
    let done = false;
    req.on('data', (chunk: Buffer) => {
      size += chunk.length;
      if (size <= BODY_LIMIT) {
        chunks.push(chunk);
      }
    });
    req.on('end', () => {
      done = true;
      resolve(size > BODY_LIMIT ? null : Buffer.concat(chunks));
    });
    req.on('error', reject);
    req.on('close', () => {
      if (!done) {
        reject(new Error('connection closed before the body ended'));
      }
    });
  });
}

function send(res: ServerResponse, reply: Reply): void {
  const data = Buffer.from(reply.text, 'utf8');
  res.writeHead(reply.status, {
    'content-type': 'application/json; charset=utf-8',
    'content-length': data.length,
  });
  res.end(data);
}

function header(req: IncomingMessage, name: string): string | undefined {
  const value = req.headers[name];
  return Array.isArray(value) ? value.join(', ') : value;
}

function route(ledger: Ledger, req: IncomingMessage, body: Buffer | null): Reply {
  const method = req.method ?? '';
  const url = req.url ?? '';
  if (method === 'POST' && url === '/accounts') {
    return ledger.createAccount(body);
  }
  if (method === 'POST' && url === '/transfers') {
    return ledger.postTransfer(header(req, 'idempotency-key'), body);
  }
  if (method === 'GET' && url === '/fees') {
    return ledger.getFees();
  }
  return routeById(ledger, method, url);
}

function routeById(ledger: Ledger, method: string, url: string): Reply {
  const match = SEGMENT.exec(url);
  if (method !== 'GET' || match === null) {
    return NOT_FOUND;
  }
  const id = match[2] ?? '';
  return match[1] === 'accounts' ? ledger.getAccount(id) : ledger.getTransfer(id);
}

async function handle(ledger: Ledger, req: IncomingMessage, res: ServerResponse): Promise<void> {
  const body = await readBody(req);
  send(res, route(ledger, req, body));
}

// A request that fails ends only its own connection (the error is logged to standard error).
function failRequest(req: IncomingMessage, error: unknown): void {
  console.error('request failed:', error instanceof Error ? error.message : error);
  req.socket.destroy();
}

export function createServer(): http.Server {
  const ledger = new Ledger();
  const server = http.createServer((req, res) => {
    res.on('error', () => undefined);
    handle(ledger, req, res).catch((error: unknown) => {
      failRequest(req, error);
    });
  });
  server.keepAliveTimeout = 0;
  server.on('clientError', (_error, socket) => {
    socket.destroy();
  });
  return server;
}
