// All state of the service lives here, in memory (R1). The process is one thread
// and a request is applied whole in one synchronous step (R40), so no lock is needed.
// Maps are used wherever a key comes from a client: "__proto__" is a valid username.
import { createHash } from 'node:crypto';
import { slugBase } from './text.ts';

export interface User {
  readonly username: string;
  readonly email: string;
  readonly passwordDigest: Buffer;
}

export interface Comment {
  readonly id: number;
  readonly body: string;
  readonly createdAt: string; // updatedAt is equal (R13)
  readonly author: string;
}

export interface Article {
  readonly slug: string;
  title: string;
  description: string;
  body: string;
  readonly tagList: readonly string[];
  readonly createdAt: string;
  updatedAt: string;
  readonly author: string;
  readonly comments: Map<number, Comment>;
}

export interface NewArticle {
  title: string;
  description: string;
  body: string;
  tagList: string[];
  author: string;
  now: string;
}

export interface ArticlePage {
  page: Article[];
  total: number;
}

export function digestPassword(password: string): Buffer {
  return createHash('sha256').update(password, 'utf8').digest();
}

export class Store {
  private readonly users = new Map<string, User>();
  private readonly usersByEmail = new Map<string, User>();
  private readonly follows = new Map<string, Set<string>>();
  private readonly articles: Article[] = []; // in creation order
  private readonly articlesBySlug = new Map<string, Article>();
  private readonly tagCounts = new Map<string, number>();
  private sortedTags: string[] | null = [];
  private nextCommentId = 1;

  // ---- users and follows

  findUser(username: string): User | undefined {
    return this.users.get(username);
  }

  findUserByEmail(email: string): User | undefined {
    return this.usersByEmail.get(email);
  }

  addUser(username: string, email: string, password: string): User {
    const user: User = { username, email, passwordDigest: digestPassword(password) };
    this.users.set(username, user);
    this.usersByEmail.set(email, user);
    return user;
  }

  isFollowing(follower: string | null, followee: string): boolean {
    if (follower === null) return false;
    return this.follows.get(follower)?.has(followee) ?? false;
  }

  follow(follower: string, followee: string): void {
    const followed = this.follows.get(follower);
    if (followed === undefined) this.follows.set(follower, new Set([followee]));
    else followed.add(followee);
  }

  unfollow(follower: string, followee: string): void {
    this.follows.get(follower)?.delete(followee);
  }

  // ---- articles

  findArticle(slug: string): Article | undefined {
    return this.articlesBySlug.get(slug);
  }

  // R11: the base, or the base with the smallest k >= 2 that is free.
  private freeSlug(title: string): string {
    const base = slugBase(title);
    if (!this.articlesBySlug.has(base)) return base;
    let k = 2;
    while (this.articlesBySlug.has(`${base}-${k}`)) k++;
    return `${base}-${k}`;
  }

  addArticle(input: NewArticle): Article {
    const article: Article = {
      slug: this.freeSlug(input.title),
      title: input.title,
      description: input.description,
      body: input.body,
      tagList: input.tagList,
      createdAt: input.now,
      updatedAt: input.now,
      author: input.author,
      comments: new Map(),
    };
    this.articles.push(article);
    this.articlesBySlug.set(article.slug, article);
    for (const tag of article.tagList) this.tagCounts.set(tag, (this.tagCounts.get(tag) ?? 0) + 1);
    this.sortedTags = null;
    return article;
  }

  removeArticle(article: Article): void {
    this.articles.splice(this.articles.lastIndexOf(article), 1);
    this.articlesBySlug.delete(article.slug);
    for (const tag of article.tagList) this.dropTag(tag);
    this.sortedTags = null;
  }

  private dropTag(tag: string): void {
    const count = (this.tagCounts.get(tag) ?? 0) - 1;
    if (count > 0) this.tagCounts.set(tag, count);
    else this.tagCounts.delete(tag);
  }

  // R35: newest first, filtered, then the window; total counts every match.
  listArticles(tag: string | undefined, author: string | undefined, offset: number, limit: number): ArticlePage {
    const page: Article[] = [];
    let total = 0;
    for (let i = this.articles.length - 1; i >= 0; i--) {
      const article = this.articles[i];
      if (tag !== undefined && !article.tagList.includes(tag)) continue;
      if (author !== undefined && article.author !== author) continue;
      if (total >= offset && page.length < limit) page.push(article);
      total++;
    }
    return { page, total };
  }

  // R36: tags are ASCII, so the default string order is the byte order.
  tags(): string[] {
    if (this.sortedTags === null) this.sortedTags = [...this.tagCounts.keys()].sort();
    return this.sortedTags;
  }

  // ---- comments

  addComment(article: Article, body: string, author: string, now: string): Comment {
    const comment: Comment = { id: this.nextCommentId++, body, createdAt: now, author };
    article.comments.set(comment.id, comment);
    return comment;
  }
}
