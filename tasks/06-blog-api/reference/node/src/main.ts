// Blog API: the HTTP server, its configuration (R14, R17) and its stop (R16).
import http from 'node:http';
import type { IncomingMessage, ServerResponse } from 'node:http';
import { errorBody } from './errors.ts';
import type { Reply } from './handlers.ts';
import { createTokenService } from './jwt.ts';
import { handleRequest } from './router.ts';
import type { Services } from './router.ts';
import { Store } from './store.ts';

// A request body is at most 65 536 bytes (R46); more than this is cut off.
const MAX_BODY_BYTES = 1 << 20;
const SHUTDOWN_FORCE_MS = 500;

interface Config {
  port: number;
  secret: string;
  ttlSeconds: number;
}

function readConfig(env: NodeJS.ProcessEnv): Config {
  const port = Number(env['PORT']);
  const secret = env['JWT_SECRET'];
  const ttl = env['TOKEN_TTL_SECONDS'] ?? '';
  if (!Number.isInteger(port) || port < 0 || port > 65_535) throw new Error('PORT is missing or not a port number');
  if (secret === undefined || secret === '') throw new Error('JWT_SECRET is missing');
  if (!/^[0-9]{1,6}$/.test(ttl) || Number(ttl) < 1) throw new Error('TOKEN_TTL_SECONDS is missing or not a number');
  return { port, secret, ttlSeconds: Number(ttl) };
}

function parseJson(chunks: Buffer[]): unknown {
  if (chunks.length === 0) return undefined;
  try {
    return JSON.parse(Buffer.concat(chunks).toString('utf8'));
  } catch {
    return undefined;
  }
}

function sendReply(res: ServerResponse, reply: Reply): void {
  if (reply.status === 204 || reply.body === undefined) {
    res.writeHead(reply.status);
    res.end();
    return;
  }
  const json = JSON.stringify(reply.body);
  res.writeHead(reply.status, {
    'content-type': 'application/json; charset=utf-8',
    'content-length': Buffer.byteLength(json, 'utf8'),
  });
  res.end(json, 'utf8');
}

// The whole body is read first; then the request is answered in one synchronous step,
// so concurrent requests are applied one at a time, each whole (R40).
function serve(services: Services, req: IncomingMessage, res: ServerResponse): void {
  const chunks: Buffer[] = [];
  let size = 0;
  req.on('error', () => undefined);
  res.on('error', () => undefined);
  req.on('data', (chunk: Buffer) => {
    size += chunk.length;
    if (size > MAX_BODY_BYTES) req.destroy();
    else chunks.push(chunk);
  });
  req.on('end', () => {
    const request = {
      method: req.method ?? '',
      target: req.url ?? '',
      authorization: req.headers.authorization,
      body: parseJson(chunks),
    };
    sendReply(res, handleRequest(request, services));
  });
}

function stopOnSignal(server: http.Server): void {
  let stopping = false;
  const stop = (): void => {
    if (stopping) return;
    stopping = true;
    // Exit 0 once the listener and the open connections are closed; the timer is the
    // limit for a connection that does not close.
    server.close(() => process.exit(0));
    server.closeIdleConnections();
    setTimeout(() => {
      server.closeAllConnections();
      process.exit(0);
    }, SHUTDOWN_FORCE_MS).unref();
  };
  process.on('SIGTERM', stop);
  process.on('SIGINT', stop);
}

function main(): void {
  const config = readConfig(process.env);
  const services: Services = { store: new Store(), tokens: createTokenService(config.secret, config.ttlSeconds) };
  const server = http.createServer((req, res) => serve(services, req, res));
  // A kept-alive connection stays open until the client closes it (R18).
  server.keepAliveTimeout = 0;
  server.headersTimeout = 0;
  server.requestTimeout = 0;
  server.on('clientError', (_error, socket) => {
    if (socket.writable) socket.end(`HTTP/1.1 400 Bad Request\r\ncontent-type: application/json; charset=utf-8\r\nconnection: close\r\n\r\n${JSON.stringify(errorBody('bad request'))}`);
    else socket.destroy();
  });
  stopOnSignal(server);
  server.listen(config.port);
}

main();
