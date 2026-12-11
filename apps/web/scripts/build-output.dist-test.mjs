// Checks the output of `npm run build` (run it after the build: npm run test:dist). node --test, no dependency.
import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { existsSync, readFileSync, readdirSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import { test } from 'node:test';
import { fileURLToPath } from 'node:url';

const root = resolve(dirname(fileURLToPath(import.meta.url)), '..');
const dist = join(root, 'dist');
const registry = JSON.parse(readFileSync(resolve(root, '../../contracts/sites.json'), 'utf8'));
const PUBLIC = ['main', 'lan', 'car', 'dev'];
const hostOf = (key) => registry.sites.find((s) => s.key === key).hosts.find((h) => h === 'actionjacksoninstalls.com' || h.endsWith('.actionjacksoninstalls.com'));

function htmlFiles(dir) {
  return readdirSync(dir, { withFileTypes: true }).flatMap((entry) => {
    const path = join(dir, entry.name);
    if (entry.isDirectory()) return htmlFiles(path);
    return entry.name.endsWith('.html') ? [path] : [];
  });
}
const read = (path) => readFileSync(path, 'utf8');

// The inline executable scripts of a page, found independently of scripts/csp.mjs: every <script> with no src whose
// type is missing, text/javascript or module.
function inlineScripts(html) {
  return [...html.matchAll(/<script\b([^>]*)>([\s\S]*?)<\/script>/gi)]
    .filter(([, attrs]) => !/\bsrc\s*=/i.test(attrs))
    .filter(([, attrs]) => {
      const type = /\btype\s*=\s*"?([^"\s>]*)/i.exec(attrs)?.[1]?.toLowerCase() ?? '';
      return type === '' || type === 'text/javascript' || type === 'module';
    })
    .map(([, , text]) => text);
}

for (const key of [...PUBLIC, 'admin']) {
  test(`${key}: every built page has one CSP meta, first in head, listing exactly its inline scripts`, () => {
    const files = htmlFiles(join(dist, key, 'browser'));
    assert.ok(files.length > 0);
    for (const file of files) {
      const html = read(file);
      const metas = html.match(/<meta[^>]*http-equiv="Content-Security-Policy"[^>]*>/gi) ?? [];
      assert.equal(metas.length, 1, file);
      assert.ok(/<head[^>]*><meta http-equiv="Content-Security-Policy"/.test(html), `${file}: the policy is not the first child of head`);
      const policy = /content="([^"]*)"/.exec(metas[0])[1];
      const expected = new Set(inlineScripts(html).map((text) => `'sha256-${createHash('sha256').update(text, 'utf8').digest('base64')}'`));
      const actual = policy.split(' ').filter((token) => token.startsWith("'sha256-"));
      assert.deepEqual(new Set(actual), expected, file);
      assert.ok(policy.startsWith("script-src 'self'"), file);
      assert.ok(!policy.includes('unsafe-inline') && !policy.includes('unsafe-eval'), file);
    }
  });
}

for (const key of PUBLIC) {
  test(`${key}: has 404.html (not 404/), robots.txt and a sitemap of real routes on its production host`, () => {
    const browser = join(dist, key, 'browser');
    const host = hostOf(key);
    assert.ok(existsSync(join(browser, 'index.html')));
    assert.match(read(join(browser, '404.html')), /<h1>Page not found<\/h1>/);
    assert.equal(existsSync(join(browser, '404')), false);
    assert.equal(read(join(browser, 'robots.txt')), `User-agent: *\nAllow: /\nSitemap: https://${host}/sitemap.xml\n`);
    const urls = [...read(join(browser, 'sitemap.xml')).matchAll(/<loc>([^<]*)<\/loc>/g)].map((m) => m[1]);
    assert.ok(urls.includes(`https://${host}/`));
    assert.ok(urls.every((url) => url.startsWith(`https://${host}/`) && !url.includes('404')), urls.join(' '));
  });

  test(`${key}: the home page names its canonical URL and the 404 page is noindex`, () => {
    const browser = join(dist, key, 'browser');
    assert.ok(read(join(browser, 'index.html')).includes(`<link rel="canonical" href="https://${hostOf(key)}/">`));
    assert.ok(read(join(browser, '404.html')).includes('<meta name="robots" content="noindex">'));
  });
}

test('admin: client-rendered, so index.html is its only page (plus the CSR copy), noindex, Disallow robots, no sitemap', () => {
  const browser = join(dist, 'admin', 'browser');
  const pages = htmlFiles(browser).map((file) => file.slice(browser.length + 1)).sort();
  assert.ok(pages.every((page) => page === 'index.html' || page === 'index.csr.html'), pages.join(' '));
  assert.ok(pages.includes('index.html'));
  assert.ok(read(join(browser, 'index.html')).includes('<meta name="robots" content="noindex, nofollow">'));
  assert.equal(read(join(browser, 'robots.txt')), 'User-agent: *\nDisallow: /\n');
  assert.equal(existsSync(join(browser, 'sitemap.xml')), false);
  assert.equal(existsSync(join(browser, '404.html')), false);
});

// The dev site is the portfolio: its pages are real files (the edge serves a folder's index.html), one for each project, and its
// resume PDF is copied from projects/dev/public.
test('dev: has a page for each of its routes and for each of the 14 projects, the resume PDF, and lists them all in the sitemap', () => {
  const browser = join(dist, 'dev', 'browser');
  const host = hostOf('dev');
  const projects = JSON.parse(read(resolve(root, 'projects/dev/src/app/data/projects.json')));
  assert.equal(projects.length, 14);
  const routes = ['', 'projects', ...projects.map((project) => `projects/${project.slug}`), 'about', 'resume'];
  for (const route of routes) {
    assert.ok(existsSync(join(browser, route, 'index.html')), `${route || '/'} has no index.html`);
  }
  assert.equal(readFileSync(join(browser, 'resume.pdf')).subarray(0, 5).toString('latin1'), '%PDF-');
  const urls = [...read(join(browser, 'sitemap.xml')).matchAll(/<loc>([^<]*)<\/loc>/g)].map((m) => m[1]);
  for (const route of routes) {
    assert.ok(urls.includes(`https://${host}/${route}`), `the sitemap lacks /${route}`);
  }
  assert.equal(urls.length, routes.length, urls.join(' '));
  // A project's page has its title as the one h1 and names its own canonical URL.
  for (const project of projects) {
    const html = read(join(browser, 'projects', project.slug, 'index.html'));
    assert.equal((html.match(/<h1[ >]/g) ?? []).length, 1, project.slug);
    assert.ok(html.includes(`<link rel="canonical" href="https://${host}/projects/${project.slug}">`), project.slug);
  }
});

// The main site: the hub, the About page, the blog list and one page for each post (real files: the edge serves a folder's
// index.html), the photo, and the RSS feed, which the sitemap does not list.
test('main: has a page for the hub, about, the blog and each post, the photo and the feed, and lists exactly the pages in the sitemap', () => {
  const browser = join(dist, 'main', 'browser');
  const host = hostOf('main');
  const posts = JSON.parse(read(resolve(root, 'projects/main/src/app/data/posts.generated.json')));
  assert.ok(posts.length >= 1);
  const routes = ['', 'about', 'blog', ...posts.map((post) => `blog/${post.slug}`)];
  const urls = [...read(join(browser, 'sitemap.xml')).matchAll(/<loc>([^<]*)<\/loc>/g)].map((m) => m[1]);
  assert.deepEqual([...urls].sort(), routes.map((route) => `https://${host}/${route}`).sort(), 'the sitemap is not exactly the routes and the posts');
  assert.equal(readFileSync(join(browser, 'jackson.jpg')).subarray(0, 2).toString('hex'), 'ffd8');
  for (const route of routes) {
    const html = read(join(browser, route, 'index.html'));
    assert.equal((html.match(/<h1[ >]/g) ?? []).length, 1, `/${route}: not one h1`);
    assert.ok(html.includes(`<link rel="canonical" href="https://${host}/${route}">`), `/${route}: no canonical`);
    assert.ok(html.includes('<link rel="alternate" type="application/rss+xml" title="Action Jackson blog" href="/rss.xml">'), `/${route}: no feed link`);
  }
  assert.match(read(join(browser, '404.html')), /<link rel="alternate" type="application\/rss\+xml"/);
  // Structured data: a Person on About, a BlogPosting on each post.
  assert.match(read(join(browser, 'about', 'index.html')), /"@type":"Person"/);
  for (const post of posts) {
    const html = read(join(browser, 'blog', post.slug, 'index.html'));
    assert.match(html, /"@type":"BlogPosting"/, post.slug);
    assert.ok(html.includes(`<time datetime="${post.date}">`), post.slug);
  }
  // Every image of a post is a file of the build (the blog pipeline checks it exists in projects/main/public).
  for (const post of posts) {
    for (const [, src] of post.html.matchAll(/<img src="([^"]+)"/g)) {
      assert.ok(existsSync(join(browser, src)), `${post.slug}: the image ${src} is not in the build`);
    }
  }
  // The blog list links every post.
  const list = read(join(browser, 'blog', 'index.html'));
  for (const post of posts) {
    assert.ok(list.includes(`href="/blog/${post.slug}"`), `the blog list lacks ${post.slug}`);
  }
});

// The hub is the front door: its script, and the chunks that script imports statically, hold none of the lazy pages' text (the About
// paragraphs, a post's title). A dynamic import() is not followed: that is the lazy part.
test("main: the hub's initial scripts hold no text of the About page or of a post", () => {
  const browser = join(dist, 'main', 'browser');
  const posts = JSON.parse(read(resolve(root, 'projects/main/src/app/data/posts.generated.json')));
  const entry = /<script\b[^>]*\bsrc="([^"]+\.js)"/.exec(read(join(browser, 'index.html')))?.[1];
  assert.ok(entry, 'the hub has no script');
  const seen = new Set();
  const queue = [entry.replace(/^\//, '')];
  while (queue.length > 0) {
    const file = queue.pop();
    if (seen.has(file)) continue;
    seen.add(file);
    const code = read(join(browser, file));
    for (const [, from] of code.matchAll(/(?:\bfrom|\bimport)\s*"\.\/([^"]+\.js)"/g)) queue.push(from);
    for (const sentinel of ['Operations Automation Engineer', 'Oliver and Mae', ...posts.map((post) => post.title)]) {
      assert.ok(!code.includes(sentinel), `${file} (loaded by the hub) holds "${sentinel}"`);
    }
  }
});

// The car site's booking page is lazy: the home page's script, and the chunks that script imports statically, hold none of its text.
test("car: the home page's initial scripts hold no text of the booking form", () => {
  const browser = join(dist, 'car', 'browser');
  const entry = /<script\b[^>]*\bsrc="([^"]+\.js)"/.exec(read(join(browser, 'index.html')))?.[1];
  assert.ok(entry, 'the car home page has no script');
  const seen = new Set();
  const queue = [entry.replace(/^\//, '')];
  while (queue.length > 0) {
    const file = queue.pop();
    if (seen.has(file)) continue;
    seen.add(file);
    const code = read(join(browser, file));
    for (const [, from] of code.matchAll(/(?:\bfrom|\bimport)\s*"\.\/([^"]+\.js)"/g)) queue.push(from);
    for (const sentinel of ['Loading open times', 'Checking how long the install takes', 'Choose a consultation or an install']) {
      assert.ok(!code.includes(sentinel), `${file} (loaded by the car home page) holds "${sentinel}"`);
    }
  }
  // The sentinels are in the build at all: a renamed string would make the check above pass for nothing.
  const lazy = readdirSync(browser).filter((name) => name.endsWith('.js') && !seen.has(name));
  assert.ok(lazy.some((name) => read(join(browser, name)).includes('Loading open times')), 'no lazy chunk holds the booking text');
});

test('main: rss.xml is RSS 2.0 with one item for each post, absolute https links and escaped text, and is not in the sitemap', () => {
  const browser = join(dist, 'main', 'browser');
  const host = hostOf('main');
  const posts = JSON.parse(read(resolve(root, 'projects/main/src/app/data/posts.generated.json')));
  const xml = read(join(browser, 'rss.xml'));
  assert.match(xml, /^<\?xml version="1\.0" encoding="UTF-8"\?>\n<rss version="2\.0"/);
  assert.doesNotMatch(xml, /&(?!(amp|lt|gt|quot|apos|#\d+);)/, 'an unescaped &');
  const items = [...xml.matchAll(/<item>([\s\S]*?)<\/item>/g)].map((m) => m[1]);
  assert.equal(items.length, posts.length);
  for (const [index, post] of posts.entries()) {
    assert.ok(items[index].includes(`<link>https://${host}/blog/${post.slug}</link>`), post.slug);
    assert.ok(items[index].includes(`<guid isPermaLink="true">https://${host}/blog/${post.slug}</guid>`), post.slug);
  }
  assert.ok(!read(join(browser, 'sitemap.xml')).includes('rss.xml'));
});
