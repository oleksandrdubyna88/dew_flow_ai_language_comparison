// The route table of R20 and the dispatch of one request: match, authenticate (R8), run.
import { ApiError, errorBody, notFound, unauthorized } from './errors.ts';
import * as h from './handlers.ts';
import type { Ctx, Handler, Reply } from './handlers.ts';
import type { TokenService } from './jwt.ts';
import type { Store, User } from './store.ts';

type AuthMode = 'required' | 'optional' | 'none';

interface Route {
  readonly method: string;
  readonly pattern: readonly string[];
  readonly auth: AuthMode;
  readonly handler: Handler;
}

function route(method: string, path: string, auth: AuthMode, handler: Handler): Route {
  return { method, pattern: path.split('/').slice(1), auth, handler };
}

const ROUTES: readonly Route[] = [
  route('POST', '/api/users', 'none', h.register),
  route('POST', '/api/users/login', 'none', h.login),
  route('GET', '/api/user', 'required', h.currentUser),
  route('GET', '/api/profiles/:username', 'optional', h.getProfile),
  route('POST', '/api/profiles/:username/follow', 'required', h.followProfile),
  route('DELETE', '/api/profiles/:username/follow', 'required', h.unfollowProfile),
  route('POST', '/api/articles', 'required', h.createArticle),
  route('GET', '/api/articles/:slug', 'optional', h.getArticle),
  route('PUT', '/api/articles/:slug', 'required', h.updateArticle),
  route('DELETE', '/api/articles/:slug', 'required', h.deleteArticle),
  route('GET', '/api/articles', 'optional', h.listArticles),
  route('GET', '/api/tags', 'none', h.listTags),
  route('POST', '/api/articles/:slug/comments', 'required', h.createComment),
  route('GET', '/api/articles/:slug/comments', 'optional', h.listComments),
  route('DELETE', '/api/articles/:slug/comments/:id', 'required', h.deleteComment),
];

export interface RawRequest {
  readonly method: string;
  readonly target: string; // path and query as sent
  readonly authorization: string | undefined;
  readonly body: unknown; // the parsed JSON body, undefined when none or not JSON
}

export interface Services {
  readonly store: Store;
  readonly tokens: TokenService;
}

// Returns the named path parameters when the pattern fits, else null.
function matchPath(pattern: readonly string[], segments: readonly string[]): Record<string, string> | null {
  if (pattern.length !== segments.length) return null;
  const params: Record<string, string> = {};
  for (let i = 0; i < pattern.length; i++) {
    if (pattern[i].startsWith(':')) params[pattern[i].slice(1)] = segments[i];
    else if (pattern[i] !== segments[i]) return null;
  }
  return params;
}

function parseQuery(text: string): Map<string, string> {
  const query = new Map<string, string>();
  if (text === '') return query;
  for (const pair of text.split('&')) {
    const eq = pair.indexOf('=');
    const name = eq < 0 ? pair : pair.slice(0, eq);
    if (!query.has(name)) query.set(name, eq < 0 ? '' : pair.slice(eq + 1));
  }
  return query;
}

// R8: the user a valid token names. A header of another form, an invalid token or
// an unknown user is 401 on a required and on an optional endpoint alike.
interface Auth {
  user: User | null;
  token: string | null;
}

function authenticate(mode: AuthMode, header: string | undefined, services: Services, nowSeconds: number): Auth {
  if (mode === 'none') return { user: null, token: null };
  if (header === undefined) {
    if (mode === 'required') throw unauthorized();
    return { user: null, token: null };
  }
  if (!header.startsWith('Token ')) throw unauthorized();
  const token = header.slice('Token '.length);
  const username = services.tokens.verify(token, nowSeconds);
  const user = username === null ? undefined : services.store.findUser(username);
  if (user === undefined) throw unauthorized();
  return { user, token };
}

function dispatch(request: RawRequest, services: Services, now: Date): Reply {
  const question = request.target.indexOf('?');
  const path = question < 0 ? request.target : request.target.slice(0, question);
  const query = parseQuery(question < 0 ? '' : request.target.slice(question + 1));
  const segments = path.split('/').slice(1);
  for (const candidate of ROUTES) {
    if (candidate.method !== request.method) continue;
    const params = matchPath(candidate.pattern, segments);
    if (params === null) continue;
    const auth = authenticate(candidate.auth, request.authorization, services, Math.floor(now.getTime() / 1000));
    const ctx: Ctx = { ...services, params, query, body: request.body, requester: auth.user, token: auth.token, now };
    return candidate.handler(ctx);
  }
  throw notFound();
}

// Never throws: every failure becomes an error reply (R23); an unexpected one is a 500.
export function handleRequest(request: RawRequest, services: Services): Reply {
  try {
    return dispatch(request, services, new Date());
  } catch (error) {
    if (error instanceof ApiError) return { status: error.status, body: errorBody(error.message) };
    process.stderr.write(`unexpected error: ${error instanceof Error ? (error.stack ?? error.message) : String(error)}\n`);
    return { status: 500, body: errorBody('internal error') };
  }
}
