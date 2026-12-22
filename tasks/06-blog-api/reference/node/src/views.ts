// The JSON shapes of replies (R5, R9, R12, R13). Null is always written (R22).
import type { Article, Comment, Store, User } from './store.ts';

export interface ProfileView {
  username: string;
  bio: null;
  image: null;
  following: boolean;
}

export function profileView(store: Store, username: string, requester: User | null): ProfileView {
  const following = store.isFollowing(requester === null ? null : requester.username, username);
  return { username, bio: null, image: null, following };
}

export function userView(user: User, token: string): object {
  return { user: { username: user.username, email: user.email, bio: null, image: null, token } };
}

export function articleInner(store: Store, article: Article, requester: User | null): object {
  return {
    slug: article.slug,
    title: article.title,
    description: article.description,
    body: article.body,
    tagList: article.tagList,
    createdAt: article.createdAt,
    updatedAt: article.updatedAt,
    author: profileView(store, article.author, requester),
  };
}

export function commentInner(store: Store, comment: Comment, requester: User | null): object {
  return {
    id: comment.id,
    body: comment.body,
    createdAt: comment.createdAt,
    updatedAt: comment.createdAt,
    author: profileView(store, comment.author, requester),
  };
}
