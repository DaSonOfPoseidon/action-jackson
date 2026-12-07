import { POSTS, absolutePostUrl, formatPostDate, isPostSlug, postBySlug, postPath } from './posts';

describe('the blog posts', () => {
  it('has at least the starter post, newest first, ties by slug', () => {
    expect(POSTS.length).toBeGreaterThanOrEqual(1);
    const sorted = [...POSTS].sort((a, b) => (a.date === b.date ? a.slug.localeCompare(b.slug) : b.date.localeCompare(a.date)));
    expect(POSTS.map((p) => p.slug)).toEqual(sorted.map((p) => p.slug));
  });

  it('has a unique slug, a date and the text of every post', () => {
    expect(new Set(POSTS.map((p) => p.slug)).size).toBe(POSTS.length);
    for (const post of POSTS) {
      expect(post.slug).toMatch(/^[a-z0-9]+(-[a-z0-9]+)*$/);
      expect(post.date).toMatch(/^\d{4}-\d{2}-\d{2}$/);
      expect(post.title).toBeTruthy();
      expect(post.summary).toBeTruthy();
      expect(post.html).toBeTruthy();
    }
  });

  it('finds a post by its exact slug only', () => {
    const first = POSTS[0];
    expect(postBySlug(first.slug)).toBe(first);
    expect(isPostSlug(first.slug)).toBe(true);
    for (const slug of [first.slug.toUpperCase(), `${first.slug}/`, ` ${first.slug}`, '', 'no-such-post', 'constructor', '__proto__', 'toString', 'hasOwnProperty']) {
      expect(postBySlug(slug), slug).toBeUndefined();
      expect(isPostSlug(slug), slug).toBe(false);
    }
    expect(postBySlug(undefined)).toBeUndefined();
    expect(postBySlug(null)).toBeUndefined();
  });

  it('writes a post path and its absolute address on the production host', () => {
    expect(postPath('a-post')).toBe('/blog/a-post');
    expect(absolutePostUrl('a-post')).toBe('https://actionjacksoninstalls.com/blog/a-post');
  });
});

describe('formatPostDate', () => {
  it('writes a date-only text as the same day in long form, whatever the time zone', () => {
    expect(formatPostDate('2026-12-03')).toBe('December 3, 2026');
    expect(formatPostDate('2026-01-01')).toBe('January 1, 2026');
    expect(formatPostDate('2026-12-31')).toBe('December 31, 2026');
    expect(formatPostDate('2028-02-29')).toBe('February 29, 2028');
  });

  it('refuses text that is not a real date instead of showing another day', () => {
    for (const text of ['2026-02-30', '2026-1-5', '', 'tomorrow', '2026-12-03T00:00:00Z']) {
      expect(() => formatPostDate(text), text).toThrow();
    }
  });
});
