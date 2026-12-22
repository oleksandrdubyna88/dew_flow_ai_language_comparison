// Text rules of the spec (R2, R4, R10, R13): lengths count Unicode code points,
// character sets are exact, nothing is trimmed or folded.

export type JsonObject = Record<string, unknown>;

export function isJsonObject(value: unknown): value is JsonObject {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

// The number of code points of a string; a valid surrogate pair counts one.
export function codePointLength(text: string): number {
  let count = 0;
  for (let i = 0; i < text.length; i++) {
    const unit = text.charCodeAt(i);
    const isHigh = unit >= 0xd800 && unit <= 0xdbff;
    if (isHigh && i + 1 < text.length) {
      const next = text.charCodeAt(i + 1);
      if (next >= 0xdc00 && next <= 0xdfff) i++;
    }
    count++;
  }
  return count;
}

function textBetween(value: unknown, min: number, max: number): value is string {
  if (typeof value !== 'string') return false;
  // A string longer than 2 * max code units cannot be within max code points.
  if (value.length > max * 2) return false;
  const length = codePointLength(value);
  return length >= min && length <= max;
}

const USERNAME_CHARS = /^[A-Za-z0-9_]+$/;
const TAG_CHARS = /^[A-Za-z0-9_-]+$/;
const ALPHANUMERIC = /[A-Za-z0-9]/;

export function isUsername(value: unknown): value is string {
  return textBetween(value, 1, 32) && USERNAME_CHARS.test(value);
}

export function isEmail(value: unknown): value is string {
  if (!textBetween(value, 3, 254)) return false;
  const at = value.indexOf('@');
  return at > 0 && at < value.length - 1 && at === value.lastIndexOf('@');
}

export function isPassword(value: unknown): value is string {
  return textBetween(value, 8, 72);
}

export function isTitle(value: unknown): value is string {
  return textBetween(value, 1, 120) && ALPHANUMERIC.test(value);
}

export function isDescription(value: unknown): value is string {
  return textBetween(value, 1, 500);
}

export function isArticleBody(value: unknown): value is string {
  return textBetween(value, 1, 10_000);
}

export function isCommentBody(value: unknown): value is string {
  return textBetween(value, 1, 2_000);
}

export function isTag(value: unknown): value is string {
  return textBetween(value, 1, 32) && TAG_CHARS.test(value);
}

// Any JSON string; used by the login, whose lengths are not examined (R24).
export function isAnyText(value: unknown): value is string {
  return typeof value === 'string';
}

// R11: the base of a slug. Every maximal run of characters outside a-z, A-Z and
// 0-9 becomes one '-', letters are lower-cased, a '-' at either end is removed.
export function slugBase(title: string): string {
  return title
    .replace(/[^A-Za-z0-9]+/g, '-')
    .toLowerCase()
    .replace(/^-+|-+$/g, '');
}
