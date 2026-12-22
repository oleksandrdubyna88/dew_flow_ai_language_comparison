// One handler per endpoint of R20. A handler runs after authentication (the 401
// checks of R24) and throws an ApiError for every other error, in the order R24 gives.
import { timingSafeEqual } from 'node:crypto';
import { badCredentials, forbidden, invalid, notFound, taken, unauthorized } from './errors.ts';
import { digestPassword } from './store.ts';
import type { Article, Comment, Store, User } from './store.ts';
import type { TokenService } from './jwt.ts';
import {
  isAnyText,
  isArticleBody,
  isCommentBody,
  isDescription,
  isEmail,
  isJsonObject,
  isPassword,
  isTag,
  isTitle,
  isUsername,
} from './text.ts';
import type { JsonObject } from './text.ts';
import { articleInner, commentInner, profileView, userView } from './views.ts';

export interface Ctx {
  readonly store: Store;
  readonly tokens: TokenService;
  readonly params: Readonly<Record<string, string>>;
  readonly query: ReadonlyMap<string, string>;
  readonly body: unknown;
  readonly requester: User | null;
  readonly token: string | null;
  readonly now: Date;
}

export interface Reply {
  status: number;
  body?: object;
}

export type Handler = (ctx: Ctx) => Reply;

const DEFAULT_LIMIT = 20;
const MAX_LIMIT = 100;
const MAX_OFFSET = 10_000;
const MAX_TAGS = 10;

// ---- reading the request body

// The object under `key` of the body object; anything else counts as no members.
function members(body: unknown, key: string): JsonObject {
  if (!isJsonObject(body) || !Object.hasOwn(body, key)) return {};
  const inner = body[key];
  return isJsonObject(inner) ? inner : {};
}

function readText(source: JsonObject, name: string, check: (value: unknown) => value is string): string {
  const value = Object.hasOwn(source, name) ? source[name] : undefined;
  if (!check(value)) throw invalid(name);
  return value;
}

// A member marked `?`: absent is fine, present must meet its rule.
function readOptionalText(
  source: JsonObject,
  name: string,
  check: (value: unknown) => value is string,
): string | undefined {
  if (!Object.hasOwn(source, name)) return undefined;
  return readText(source, name, check);
}

// R10, R12: 0 to 10 tags given, each valid; a repeated tag keeps its first position.
function readTagList(source: JsonObject): string[] {
  if (!Object.hasOwn(source, 'tagList')) return [];
  const value = source['tagList'];
  if (!Array.isArray(value) || value.length > MAX_TAGS) throw invalid('tagList');
  const tags: string[] = [];
  for (const tag of value as unknown[]) {
    if (!isTag(tag)) throw invalid('tagList');
    if (!tags.includes(tag)) tags.push(tag);
  }
  return tags;
}

// ---- the requester and the path

function needRequester(ctx: Ctx): User {
  if (ctx.requester === null) throw unauthorized();
  return ctx.requester;
}

function needUser(ctx: Ctx): User {
  const user = ctx.store.findUser(ctx.params['username']);
  if (user === undefined) throw notFound();
  return user;
}

function needArticle(ctx: Ctx): Article {
  const article = ctx.store.findArticle(ctx.params['slug']);
  if (article === undefined) throw notFound();
  return article;
}

function needAuthor(author: string, requester: User): void {
  if (author !== requester.username) throw forbidden();
}

function issueToken(ctx: Ctx, user: User): string {
  return ctx.tokens.issue(user.username, Math.floor(ctx.now.getTime() / 1000));
}

// ---- users

export const register: Handler = (ctx) => {
  const source = members(ctx.body, 'user');
  const username = readText(source, 'username', isUsername);
  const email = readText(source, 'email', isEmail);
  const password = readText(source, 'password', isPassword);
  if (ctx.store.findUser(username) !== undefined) throw taken('username');
  if (ctx.store.findUserByEmail(email) !== undefined) throw taken('email');
  const user = ctx.store.addUser(username, email, password);
  return { status: 201, body: userView(user, issueToken(ctx, user)) };
};

export const login: Handler = (ctx) => {
  const source = members(ctx.body, 'user');
  const email = readText(source, 'email', isAnyText);
  const password = readText(source, 'password', isAnyText);
  const user = ctx.store.findUserByEmail(email);
  if (user === undefined) throw badCredentials();
  if (!timingSafeEqual(user.passwordDigest, digestPassword(password))) throw badCredentials();
  return { status: 200, body: userView(user, issueToken(ctx, user)) };
};

export const currentUser: Handler = (ctx) => {
  const user = needRequester(ctx);
  // R27: the token is the one the request carried.
  return { status: 200, body: userView(user, ctx.token ?? '') };
};

// ---- profiles

export const getProfile: Handler = (ctx) => {
  const target = needUser(ctx);
  return { status: 200, body: { profile: profileView(ctx.store, target.username, ctx.requester) } };
};

export const followProfile: Handler = (ctx) => {
  const me = needRequester(ctx);
  const target = needUser(ctx);
  ctx.store.follow(me.username, target.username);
  return { status: 200, body: { profile: profileView(ctx.store, target.username, me) } };
};

export const unfollowProfile: Handler = (ctx) => {
  const me = needRequester(ctx);
  const target = needUser(ctx);
  ctx.store.unfollow(me.username, target.username);
  return { status: 200, body: { profile: profileView(ctx.store, target.username, me) } };
};

// ---- articles

export const createArticle: Handler = (ctx) => {
  const me = needRequester(ctx);
  const source = members(ctx.body, 'article');
  const title = readText(source, 'title', isTitle);
  const description = readText(source, 'description', isDescription);
  const body = readText(source, 'body', isArticleBody);
  const tagList = readTagList(source);
  const now = ctx.now.toISOString();
  const article = ctx.store.addArticle({ title, description, body, tagList, author: me.username, now });
  return { status: 201, body: { article: articleInner(ctx.store, article, me) } };
};

export const getArticle: Handler = (ctx) => {
  const article = needArticle(ctx);
  return { status: 200, body: { article: articleInner(ctx.store, article, ctx.requester) } };
};

export const updateArticle: Handler = (ctx) => {
  const me = needRequester(ctx);
  const article = needArticle(ctx);
  needAuthor(article.author, me);
  const source = members(ctx.body, 'article');
  const title = readOptionalText(source, 'title', isTitle);
  const description = readOptionalText(source, 'description', isDescription);
  const body = readOptionalText(source, 'body', isArticleBody);
  // All three are valid: now the change is applied whole.
  if (title !== undefined) article.title = title;
  if (description !== undefined) article.description = description;
  if (body !== undefined) article.body = body;
  article.updatedAt = ctx.now.toISOString();
  return { status: 200, body: { article: articleInner(ctx.store, article, me) } };
};

export const deleteArticle: Handler = (ctx) => {
  const me = needRequester(ctx);
  const article = needArticle(ctx);
  needAuthor(article.author, me);
  ctx.store.removeArticle(article);
  return { status: 204 };
};

function numberParam(query: ReadonlyMap<string, string>, name: string, fallback: number, max: number): number {
  const text = query.get(name);
  // Decimal digits of any length (R47), leading zeros included: Number reads them as a value.
  if (text === undefined || !/^[0-9]+$/.test(text)) return fallback;
  return Math.min(Number(text), max);
}

export const listArticles: Handler = (ctx) => {
  const offset = numberParam(ctx.query, 'offset', 0, MAX_OFFSET);
  const limit = Math.max(1, numberParam(ctx.query, 'limit', DEFAULT_LIMIT, MAX_LIMIT));
  const { page, total } = ctx.store.listArticles(ctx.query.get('tag'), ctx.query.get('author'), offset, limit);
  const articles = page.map((article) => articleInner(ctx.store, article, ctx.requester));
  return { status: 200, body: { articles, articlesCount: total } };
};

export const listTags: Handler = (ctx) => {
  return { status: 200, body: { tags: ctx.store.tags() } };
};

// ---- comments

export const createComment: Handler = (ctx) => {
  const me = needRequester(ctx);
  const article = needArticle(ctx);
  const source = members(ctx.body, 'comment');
  const body = readText(source, 'body', isCommentBody);
  const comment = ctx.store.addComment(article, body, me.username, ctx.now.toISOString());
  return { status: 201, body: { comment: commentInner(ctx.store, comment, me) } };
};

export const listComments: Handler = (ctx) => {
  const article = needArticle(ctx);
  // Comment ids rise with creation, and a Map keeps insertion order: ascending id.
  const comments = [...article.comments.values()].map((comment) => commentInner(ctx.store, comment, ctx.requester));
  return { status: 200, body: { comments } };
};

// The id of a path is decimal digits; any other text names no comment.
function findComment(article: Article, idText: string): Comment | undefined {
  if (!/^[0-9]+$/.test(idText)) return undefined;
  return article.comments.get(Number(idText));
}

export const deleteComment: Handler = (ctx) => {
  const me = needRequester(ctx);
  const article = needArticle(ctx);
  const comment = findComment(article, ctx.params['id']);
  if (comment === undefined) throw notFound();
  needAuthor(comment.author, me);
  article.comments.delete(comment.id);
  return { status: 204 };
};
