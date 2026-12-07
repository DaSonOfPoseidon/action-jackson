// Post-build step, run after scripts/seo.mjs: writes the blog's RSS 2.0 feed, dist/main/browser/rss.xml, from the committed
// posts (projects/main/src/app/data/posts.generated.json, made by scripts/blog.mjs). One <item> for each post, with an absolute
// link, a permalink guid, a pubDate (RFC 822, 00:00 UTC of the post's day) and the summary as its description. Every text is
// XML-escaped. The feed is not in the sitemap (seo.mjs lists only the routes Angular prerendered). The host is the main site's
// production host from contracts/sites.json, the file the edge reads. No dependency.
import { existsSync, readFileSync, writeFileSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { productionHost } from './seo.mjs';

const here = dirname(fileURLToPath(import.meta.url));
const POSTS_FILE = resolve(here, '../projects/main/src/app/data/posts.generated.json');
const REGISTRY_FILE = resolve(here, '../../../contracts/sites.json');

export const FEED_TITLE = 'Action Jackson blog';
const FEED_DESCRIPTION = 'Notes from Jackson Keithley on building the Action Jackson sites and the things around them.';

const xmlEscape = (text) =>
  String(text).replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;').replace(/"/g, '&quot;').replace(/'/g, '&apos;');

// "Thu, 03 Dec 2026 00:00:00 GMT": the post's day (YYYY-MM-DD) at 00:00 UTC, which Date.prototype.toUTCString writes in RFC 822 form.
const pubDate = (date) => new Date(`${date}T00:00:00Z`).toUTCString();

export function rssXml(host, posts) {
  const origin = `https://${host}`;
  const items = posts
    .map((post) => {
      const link = `${origin}/blog/${post.slug}`;
      return [
        '    <item>',
        `      <title>${xmlEscape(post.title)}</title>`,
        `      <link>${xmlEscape(link)}</link>`,
        `      <guid isPermaLink="true">${xmlEscape(link)}</guid>`,
        `      <pubDate>${pubDate(post.date)}</pubDate>`,
        `      <description>${xmlEscape(post.summary)}</description>`,
        '    </item>',
        '',
      ].join('\n');
    })
    .join('');
  return [
    '<?xml version="1.0" encoding="UTF-8"?>',
    '<rss version="2.0" xmlns:atom="http://www.w3.org/2005/Atom">',
    '  <channel>',
    `    <title>${xmlEscape(FEED_TITLE)}</title>`,
    `    <link>${xmlEscape(`${origin}/blog`)}</link>`,
    `    <description>${xmlEscape(FEED_DESCRIPTION)}</description>`,
    '    <language>en-us</language>',
    `    <atom:link href="${xmlEscape(`${origin}/rss.xml`)}" rel="self" type="application/rss+xml"/>`,
    `${items}  </channel>`,
    '</rss>',
    '',
  ].join('\n');
}

export function mainHost() {
  const registry = JSON.parse(readFileSync(REGISTRY_FILE, 'utf8'));
  const site = registry.sites.find((s) => s.key === 'main');
  if (!site) throw new Error('contracts/sites.json has no main site');
  return productionHost(site);
}

export function writeFeed(distRoot, posts) {
  const browser = join(distRoot, 'main', 'browser');
  if (!existsSync(browser)) throw new Error(`${browser} does not exist (dist/main/browser): run the build first`);
  writeFileSync(join(browser, 'rss.xml'), rssXml(mainHost(), posts));
}

if (process.argv[1] && resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  try {
    const posts = JSON.parse(readFileSync(POSTS_FILE, 'utf8'));
    writeFeed(resolve(process.argv[2] ?? 'dist'), posts);
    console.log(`feed: ${posts.length} post${posts.length === 1 ? '' : 's'}`);
  } catch (error) {
    console.error(`feed: ${error.message}`);
    process.exit(1);
  }
}
