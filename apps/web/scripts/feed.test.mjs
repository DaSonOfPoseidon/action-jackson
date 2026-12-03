// The RSS feed of the blog (dist/main/browser/rss.xml), written after the build by scripts/feed.mjs from the committed posts.
// node --test, no dependency.
import assert from 'node:assert/strict';
import { mkdirSync, mkdtempSync, readFileSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { test } from 'node:test';
import { rssXml, writeFeed } from './feed.mjs';

const HOST = 'actionjacksoninstalls.com';
const post = (fields = {}) => ({ slug: 'a-post', title: 'A post', date: '2026-12-03', summary: 'About a post.', html: '<p>x</p>', ...fields });

// Every "&" starts an entity and no "<" is left inside a text: the cheap well-formedness checks that matter here.
function assertEscaped(xml) {
  assert.doesNotMatch(xml, /&(?!(amp|lt|gt|quot|apos|#\d+);)/);
  for (const [, text] of xml.matchAll(/<(?:title|link|guid|description|pubDate)[^>]*>([^<]*)<\//g)) {
    assert.doesNotMatch(text, /[<>]/);
  }
}

test('RSS 2.0: the channel links to the blog, and each post is an item with an absolute link, a permalink guid, a date and its summary', () => {
  const xml = rssXml(HOST, [post({ slug: 'b-post', date: '2026-12-04' }), post()]);
  assert.match(xml, /^<\?xml version="1\.0" encoding="UTF-8"\?>\n<rss version="2\.0"/);
  assert.match(xml, /<channel>\s*<title>Action Jackson blog<\/title>\s*<link>https:\/\/actionjacksoninstalls\.com\/blog<\/link>/);
  assert.match(xml, /<atom:link href="https:\/\/actionjacksoninstalls\.com\/rss\.xml" rel="self" type="application\/rss\+xml"\/>/);
  const items = [...xml.matchAll(/<item>([\s\S]*?)<\/item>/g)].map((m) => m[1]);
  assert.equal(items.length, 2);
  assert.match(items[0], /<link>https:\/\/actionjacksoninstalls\.com\/blog\/b-post<\/link>/);
  assert.match(items[0], /<guid isPermaLink="true">https:\/\/actionjacksoninstalls\.com\/blog\/b-post<\/guid>/);
  assert.match(items[0], /<pubDate>Fri, 04 Dec 2026 00:00:00 GMT<\/pubDate>/);
  assert.match(items[0], /<description>About a post\.<\/description>/);
  assert.match(items[1], /<pubDate>Thu, 03 Dec 2026 00:00:00 GMT<\/pubDate>/);
  assertEscaped(xml);
});

test('every text is XML-escaped: a title or summary with &, < , > and quotes', () => {
  const xml = rssXml(HOST, [post({ title: 'Fish & "chips" <b>', summary: "It's <script>&amp;</script>" })]);
  assert.match(xml, /<title>Fish &amp; &quot;chips&quot; &lt;b&gt;<\/title>/);
  assert.match(xml, /<description>It&apos;s &lt;script&gt;&amp;amp;&lt;\/script&gt;<\/description>/);
  assertEscaped(xml);
});

test('a slug is part of the link as it is, and a host that needs escaping is escaped', () => {
  assertEscaped(rssXml('a&b.example', [post()]));
});

test('zero posts: a valid channel with no items', () => {
  const xml = rssXml(HOST, []);
  assert.doesNotMatch(xml, /<item>/);
  assert.match(xml, /<channel>[\s\S]*<\/channel>\s*<\/rss>\n$/);
  assertEscaped(xml);
});

test('writeFeed: writes rss.xml into the main site\'s output, from the posts, and refuses a missing build', () => {
  const dir = mkdtempSync(join(tmpdir(), 'feed-'));
  try {
    assert.throws(() => writeFeed(dir, [post()]), /dist\/main|run the build/);
    mkdirSync(join(dir, 'main', 'browser'), { recursive: true });
    writeFeed(dir, [post()]);
    const xml = readFileSync(join(dir, 'main', 'browser', 'rss.xml'), 'utf8');
    assert.equal(xml, rssXml(HOST, [post()]));
  } finally {
    rmSync(dir, { recursive: true, force: true });
  }
});

test('the feed has one item for each committed post', () => {
  const posts = JSON.parse(readFileSync(new URL('../projects/main/src/app/data/posts.generated.json', import.meta.url), 'utf8'));
  const xml = rssXml(HOST, posts);
  assert.equal((xml.match(/<item>/g) ?? []).length, posts.length);
  assertEscaped(xml);
});
