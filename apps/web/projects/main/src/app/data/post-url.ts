import { siteByKey, siteUrl } from '@aj/shared';

// A post's path and absolute address. In a file of their own, away from the posts' text (posts.ts), so a page that only needs an
// address (the About page's structured data) does not load every post.
export const postPath = (slug: string): string => `/blog/${slug}`;

export const absolutePostUrl = (slug: string): string => siteUrl(siteByKey('main'), postPath(slug));
