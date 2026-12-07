import postsJson from './posts.generated.json';

export { absolutePostUrl, postPath } from './post-url';

// The blog's posts, from posts.generated.json (made from content/blog/*.md by scripts/blog.mjs, newest first; a test fails
// when the file is out of date). The accessors below are the one place that decides how a post is found and shown, so the
// list, a post's own page, the routes and the structured data agree. The html was made at build time from Markdown with raw
// HTML escaped; the post page still gives it to Angular's sanitizer.

export interface Post {
  readonly slug: string;
  readonly title: string;
  // YYYY-MM-DD, a calendar date with no time or zone.
  readonly date: string;
  readonly summary: string;
  readonly html: string;
}

export const POSTS: readonly Post[] = postsJson as readonly Post[];

const BY_SLUG: ReadonlyMap<string, Post> = new Map(POSTS.map((post) => [post.slug, post]));

// The slug is untrusted (the address): only an exact slug of a post finds one, never "constructor" or a different case.
export function postBySlug(slug: string | null | undefined): Post | undefined {
  return slug == null ? undefined : BY_SLUG.get(slug);
}

export function isPostSlug(slug: string | null | undefined): boolean {
  return postBySlug(slug) !== undefined;
}

// A post's date is a day, not a moment: it is read as that day at 00:00 UTC and written in UTC, so no visitor's time zone
// can move it to the day before. Anything that is not a real YYYY-MM-DD is refused.
const DATE_FORMAT = new Intl.DateTimeFormat('en-US', { timeZone: 'UTC', dateStyle: 'long' });

export function formatPostDate(date: string): string {
  const match = /^(\d{4})-(\d{2})-(\d{2})$/.exec(date);
  const instant = match ? Date.UTC(Number(match[1]), Number(match[2]) - 1, Number(match[3])) : Number.NaN;
  const parsed = new Date(instant);
  if (!match || Number.isNaN(instant) || parsed.getUTCMonth() !== Number(match[2]) - 1 || parsed.getUTCDate() !== Number(match[3])) {
    throw new Error(`"${date}" is not a date written YYYY-MM-DD`);
  }
  return DATE_FORMAT.format(parsed);
}
