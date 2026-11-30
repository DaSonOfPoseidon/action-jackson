// The path an admin page comes back to after sign-in is carried in the sign-in page's `next` query parameter, which is
// untrusted input (invariant 1): a link can name anything. Only a same-origin path is ever followed.

const MAX_LENGTH = 2048;

// A C0 control character (a tab, a new line), a delete character or a backslash. Browsers read "\" as "/" in a URL, so
// "/\evil.com" is "//evil.com", and a control character is stripped from a URL before it is parsed.
const FORBIDDEN = /[\u0000-\u001f\u007f\\]/;

const LOGIN_PATH = '/login';

// The sanitised `next`: a same-origin path with its query and fragment, or "/". It starts with exactly one "/", has no
// backslash or control character before or after decoding, resolves against `origin` to that same origin, and is not the
// sign-in page itself. Anything else is "/".
export function safeNextPath(next: string | null | undefined, origin: string): string {
  if (typeof next !== 'string' || next.length === 0 || next.length > MAX_LENGTH) {
    return '/';
  }
  if (!next.startsWith('/') || next.startsWith('//') || FORBIDDEN.test(next)) {
    return '/';
  }
  let decoded: string;
  try {
    decoded = decodeURIComponent(next);
  } catch {
    return '/';
  }
  if (decoded.startsWith('//') || FORBIDDEN.test(decoded)) {
    return '/';
  }
  let url: URL;
  try {
    url = new URL(next, origin);
  } catch {
    return '/';
  }
  // The resolved path is what is followed: dot segments ("/..//evil.com") are already gone from it.
  if (url.origin !== new URL(origin).origin || url.pathname.startsWith('//')) {
    return '/';
  }
  if (url.pathname === LOGIN_PATH || url.pathname === LOGIN_PATH + '/') {
    return '/';
  }
  return url.pathname + url.search + url.hash;
}

// The sign-in page's address for a page that needs a session: it comes back to `path`, once sanitised.
export function loginUrl(path: string, origin: string): string {
  return `${LOGIN_PATH}?next=${encodeURIComponent(safeNextPath(path, origin))}`;
}
