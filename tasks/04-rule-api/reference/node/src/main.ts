// Task 04, the Rule API: an HTTP/1.1 server on node:http, no packages.
// One thread runs everything. A request is handled start to finish in one synchronous
// block, so the steps of two rules never interleave (R29).

import { randomBytes } from 'node:crypto';
import http from 'node:http';
import type { IncomingMessage, ServerResponse } from 'node:http';
import type { Socket } from 'node:net';
import { parseJson } from './json.ts';
import type { Json } from './json.ts';
import { REGISTRY } from './registry.ts';
import { errorBody, evaluateRule, keepResults, objectBody, resultsBody } from './rules.ts';
import type { KeptResults } from './rules.ts';

const CONTENT_TYPE = 'application/json; charset=utf-8';
const MAX_BODY_BYTES = 1024 * 1024; // the tests stay below 8 192 (R35); this only guards memory
const OBJECT_NAME = /^\/objects\/(.*)$/s;
const RULE_TOKEN = /^\/rules\/(.*)$/s;

// token -> the results answered under it (R24); the body is written again, byte for byte,
// when the token is read back.
const issued = new Map<string, KeptResults>();
let tokenCounter = 0;

function newToken(): string {
  tokenCounter += 1;
  // sequence number (unique for sure) + random part; only characters of R19
  return `${tokenCounter.toString(36)}-${randomBytes(9).toString('base64url')}`;
}

function reply(res: ServerResponse, status: number, body: string): void {
  if (res.headersSent || res.writableEnded) return;
  res.writeHead(status, { 'content-type': CONTENT_TYPE, 'content-length': Buffer.byteLength(body) });
  res.end(body);
}

function replyError(res: ServerResponse, status: number, code: string): void {
  reply(res, status, errorBody(code, null));
}

function pathOf(req: IncomingMessage): string {
  const url = req.url ?? '/';
  const q = url.indexOf('?');
  return q < 0 ? url : url.slice(0, q);
}

// ---- the three requests ----

function stepsOf(body: Json): Json[] | null {
  if (body.t !== 'obj') return null;
  const steps = body.v.get('steps');
  return steps !== undefined && steps.t === 'arr' && steps.v.length > 0 ? steps.v : null;
}

function postRule(res: ServerResponse, raw: Buffer): void {
  let steps: Json[] | null;
  try {
    steps = stepsOf(parseJson(new TextDecoder('utf-8', { fatal: true }).decode(raw)));
  } catch {
    steps = null; // not valid UTF-8 or not valid JSON (R30: not tested)
  }
  if (steps === null) {
    replyError(res, 400, 'bad-request');
    return;
  }
  const outcome = evaluateRule(steps);
  if (!outcome.ok) {
    reply(res, outcome.failure.status, errorBody(outcome.failure.code, outcome.step));
    return;
  }
  const token = newToken();
  const kept = keepResults(outcome.values);
  issued.set(token, kept);
  reply(res, 200, resultsBody(token, kept));
}

function getObject(res: ServerResponse, name: string): void {
  const obj = REGISTRY.get(name);
  if (obj === undefined) reply(res, 404, errorBody('unknown-object', null));
  else reply(res, 200, objectBody(obj));
}

function getRule(res: ServerResponse, token: string): void {
  const kept = issued.get(token);
  if (kept === undefined) reply(res, 404, errorBody('unknown-rule', null));
  else reply(res, 200, resultsBody(token, kept));
}

function route(req: IncomingMessage, res: ServerResponse, body: Buffer): void {
  const path = pathOf(req);
  if (req.method === 'POST' && path === '/rules') {
    postRule(res, body);
    return;
  }
  const objectMatch = req.method === 'GET' ? OBJECT_NAME.exec(path) : null;
  if (objectMatch !== null) {
    getObject(res, objectMatch[1] ?? '');
    return;
  }
  const ruleMatch = req.method === 'GET' ? RULE_TOKEN.exec(path) : null;
  if (ruleMatch !== null) {
    getRule(res, ruleMatch[1] ?? '');
    return;
  }
  replyError(res, 404, 'not-found');
}

// ---- reading the body, and the server ----

function handle(req: IncomingMessage, res: ServerResponse): void {
  const chunks: Buffer[] = [];
  let size = 0;
  let tooLarge = false;
  req.on('data', (chunk: Buffer) => {
    size += chunk.length;
    if (size > MAX_BODY_BYTES) tooLarge = true;
    else chunks.push(chunk);
  });
  req.on('error', () => {
    res.destroy();
  });
  req.on('end', () => {
    if (tooLarge) {
      res.setHeader('connection', 'close');
      replyError(res, 413, 'payload-too-large');
      return;
    }
    try {
      route(req, res, Buffer.concat(chunks));
    } catch (e) {
      console.error('request failed:', e);
      replyError(res, 500, 'internal');
    }
  });
}

function onConnection(socket: Socket): void {
  socket.on('error', () => {
    socket.destroy();
  });
}

function onClientError(err: Error, socket: Socket): void {
  if (socket.writable) {
    const body = errorBody('bad-request', null);
    socket.end(
      `HTTP/1.1 400 Bad Request\r\ncontent-type: ${CONTENT_TYPE}\r\ncontent-length: ${Buffer.byteLength(body)}\r\n` +
        `connection: close\r\n\r\n${body}`,
    );
  } else {
    socket.destroy(err);
  }
}

function startServer(port: number): http.Server {
  const server = http.createServer(
    // no keep-alive, header or request timeouts: a client may idle between requests
    { keepAliveTimeout: 0, headersTimeout: 0, requestTimeout: 0, connectionsCheckingInterval: 0x7fffffff },
    handle,
  );
  server.on('connection', onConnection);
  server.on('clientError', onClientError);
  server.listen(port, '127.0.0.1');
  return server;
}

// SIGTERM (R11): stop accepting, drop every connection (idle keep-alive ones too), exit 0.
function installShutdown(server: http.Server): void {
  const stop = (): void => {
    server.close(() => {
      process.exit(0);
    });
    server.closeAllConnections();
    setTimeout(() => {
      process.exit(0);
    }, 1000).unref();
  };
  process.on('SIGTERM', stop);
  process.on('SIGINT', stop);
}

function main(): void {
  const port = Number(process.env['PORT']);
  if (!Number.isInteger(port) || port < 0 || port > 65535) {
    console.error('PORT must hold a TCP port number');
    process.exit(2);
  }
  const server = startServer(port);
  installShutdown(server);
  // an error in one connection or request never ends the program
  process.on('uncaughtException', (e) => {
    console.error('uncaught:', e);
  });
}

main();
