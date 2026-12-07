// The blog pipeline: Markdown posts (projects/main/content/blog/*.md) become the committed JSON the main app imports
// (projects/main/src/app/data/posts.generated.json). node --test, no dependency but marked (a devDependency).
import assert from 'node:assert/strict';
import { mkdirSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join } from 'node:path';
import { test } from 'node:test';
import { CONTENT_DIR, GENERATED_FILE, buildPosts, generate, parseFrontMatter, readEntries, renderPosts } from './blog.mjs';

const post = (fields = {}, body = 'Hello.\n') => {
  const front = { title: 'A title', date: '2026-12-03', summary: 'A summary.', ...fields };
  const lines = Object.entries(front)
    .filter(([, value]) => value !== undefined)
    .map(([key, value]) => `${key}: ${value}`);
  return { text: `---\n${lines.join('\n')}\n---\n\n${body}` };
};
const entry = (file, fields, body) => ({ file, ...post(fields, body) });
const fails = (entries, pattern) => assert.throws(() => buildPosts(entries), pattern);

test('front matter: reads title, date and summary, and the body after it', () => {
  const parsed = parseFrontMatter('a.md', '---\ntitle: Hello, world\ndate: 2026-12-03\nsummary: "A: summary, quoted"\n---\n\nBody **here**.\n');
  assert.deepEqual(parsed.fields, { title: 'Hello, world', date: '2026-12-03', summary: 'A: summary, quoted' });
  assert.equal(parsed.body.trim(), 'Body **here**.');
});

test('front matter: a missing block, a missing field, an empty field, an unknown field or a repeated field is refused, naming the file', () => {
  fails([{ file: 'a.md', text: 'No front matter.\n' }], /a\.md.*front matter/s);
  fails([entry('b.md', { title: undefined })], /b\.md.*title/s);
  fails([entry('c.md', { date: undefined })], /c\.md.*date/s);
  fails([entry('d.md', { summary: undefined })], /d\.md.*summary/s);
  fails([entry('e.md', { title: '' })], /e\.md.*title/s);
  fails([entry('f.md', { colour: 'red' })], /f\.md.*colour/s);
  fails([{ file: 'g.md', text: '---\ntitle: A\ntitle: B\ndate: 2026-12-03\nsummary: S\n---\n\nx\n' }], /g\.md.*title/s);
  fails([{ file: 'h.md', text: '---\ntitle: A\ndate: 2026-12-03\nsummary: S\n\nx\n' }], /h\.md.*front matter/s);
});

test('dates: only a real calendar date as YYYY-MM-DD', () => {
  for (const date of ['2026-02-30', '2026-1-5', '2026-13-01', '2026-00-10', '2026-12-32', '26-12-03', '2026-12-03T00:00:00Z', 'tomorrow', '1999-12-31', '2100-01-01']) {
    fails([entry('p.md', { date })], /p\.md.*date/s);
  }
  assert.equal(buildPosts([entry('p.md', { date: '2028-02-29' })])[0].date, '2028-02-29');
  fails([entry('p.md', { date: '2027-02-29' })], /p\.md.*date/s);
});

test('slugs: the file name, lower case words with single hyphens; anything else is refused', () => {
  assert.equal(buildPosts([entry('my-first-post-2.md')])[0].slug, 'my-first-post-2');
  for (const file of ['My-Post.md', 'my_post.md', 'my--post.md', '-post.md', 'post-.md', 'my post.md', '.md', 'post.markdown', 'post.txt']) {
    fails([entry(file)], new RegExp(file.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')));
  }
});

test('slugs: two posts with one slug are refused', () => {
  fails([entry('same.md'), entry('same.md')], /same\.md.*duplicate/si);
});

test('posts come out newest first, ties broken by slug', () => {
  const posts = buildPosts([
    entry('b-old.md', { date: '2026-01-01' }),
    entry('z-new.md', { date: '2026-12-03' }),
    entry('a-new.md', { date: '2026-12-03' }),
    entry('m-mid.md', { date: '2026-06-15' }),
  ]);
  assert.deepEqual(posts.map((p) => p.slug), ['a-new', 'z-new', 'm-mid', 'b-old']);
  assert.deepEqual(Object.keys(posts[0]), ['slug', 'title', 'date', 'summary', 'html']);
});

test('markdown becomes html; the title is never part of the body', () => {
  const [one] = buildPosts([entry('p.md', { title: 'T' }, '## Section\n\nSome *text* with `code` and a [link](https://example.com/a?b=1&c=2).\n\n- one\n- two\n\n> quote\n')]);
  assert.match(one.html, /<h2>Section<\/h2>/);
  assert.match(one.html, /<em>text<\/em>/);
  assert.match(one.html, /<code>code<\/code>/);
  assert.match(one.html, /<a href="https:\/\/example\.com\/a\?b=1&amp;c=2">link<\/a>/);
  assert.match(one.html, /<li>one<\/li>/);
  assert.match(one.html, /<blockquote>/);
  assert.doesNotMatch(one.html, /<h1/);
});

test('a "#" heading in the body is refused: the title is the page\'s h1', () => {
  fails([entry('p.md', {}, '# Another h1\n')], /p\.md.*h1|p\.md.*heading/is);
});

test('raw html in the markdown is escaped as text, never passed through', () => {
  const [one] = buildPosts([
    entry(
      'p.md',
      {},
      'Text <script>alert(1)</script> and <img src=x onerror=alert(1)> and <b>bold</b>.\n\n<div onclick="x()">block</div>\n\n<!-- a comment -->\n\n```html\n<script>alert(2)</script>\n```\n',
    ),
  ]);
  assert.doesNotMatch(one.html, /<script/i);
  assert.doesNotMatch(one.html, /<img/i);
  assert.doesNotMatch(one.html, /<div/i);
  assert.doesNotMatch(one.html, /<b>/i);
  assert.doesNotMatch(one.html, /<!--/);
  assert.match(one.html, /&lt;script&gt;alert\(1\)&lt;\/script&gt;/);
  assert.match(one.html, /&lt;img src=x onerror=alert\(1\)&gt;/);
  assert.match(one.html, /&lt;script&gt;alert\(2\)&lt;\/script&gt;/);
});

test('raw html after an inline <code>, <kbd>, <pre> or <script> tag is escaped too (marked keeps text there as it is)', () => {
  const [one] = buildPosts([
    entry('p.md', {}, 'x <code>a < b & c > d <img src=x onerror=alert(1) </code> y <kbd><svg onload=alert(1)</kbd> z <script>1</script> <b>q</b> a &amp; b\n'),
  ]);
  assert.doesNotMatch(one.html, /<(?!\/?(p|em|strong)\b)[a-z]/i, `only the markdown's own tags: ${one.html}`);
  assert.match(one.html, /&lt;img src=x onerror=alert\(1\) &lt;\/code&gt;/);
  assert.match(one.html, /&lt;svg onload=alert\(1\)&lt;\/kbd&gt;/);
  // Text is escaped once: an ampersand typed as an entity stays an entity.
  assert.match(one.html, /a &amp; b/);
  assert.doesNotMatch(one.html, /&amp;amp;/);
});

// A throwaway stand-in for projects/main/public holding the files the test names.
function withPublic(files, run) {
  const dir = mkdtempSync(join(tmpdir(), 'public-'));
  try {
    for (const file of files) {
      if (file === 'sub') continue;
      mkdirSync(dirname(join(dir, file)), { recursive: true });
      writeFileSync(join(dir, file), 'x');
    }
    mkdirSync(join(dir, 'sub'), { recursive: true });
    return run(dir);
  } finally {
    rmSync(dir, { recursive: true, force: true });
  }
}

test('a link or image with a script, data or other unsafe scheme, a remote image and a fragment-only link lose their address', () => {
  withPublic(['pic.png'], (publicDir) => {
    const [one] = buildPosts(
      [
        entry('p.md', {}, '[a](javascript:alert(1)) [b](data:text/html;base64,AAAA) [c](JaVaScRiPt:alert(1)) ![d](javascript:alert(1)) [e](mailto:a@b.co) [f](/blog) ![g](https://example.com/g.png "G") ![h](/pic.png "H") ![i](//evil.example/x.png) [j](#later)\n'),
      ],
      publicDir,
    );
    assert.doesNotMatch(one.html, /javascript:/i);
    assert.doesNotMatch(one.html, /data:/i);
    assert.match(one.html, /<a href="mailto:a@b\.co">e<\/a>/);
    assert.match(one.html, /<a href="\/blog">f<\/a>/);
    // A remote image would be blocked by the edge's CSP (img-src 'self' data:), so only a file of this site stays an image; a link that
    // is only a #fragment would go to the hub (the page's base is "/"), so it is plain text.
    assert.doesNotMatch(one.html, /example\.com|evil\.example/);
    assert.match(one.html, /<\/a> g <img src="\/pic\.png" alt="h" title="H"> i j<\/p>/);
    assert.doesNotMatch(one.html, /href="#/);
  });
});

test('an image of this site must be a file of projects/main/public, or the build fails naming the post', () => {
  withPublic(['pic.png', 'photo.JPG', 'sub/deep.webp', 'rack', 'rack.heic', '.hidden.png', 'my pic.png'], (publicDir) => {
    assert.throws(() => buildPosts([entry('p.md', {}, '![x](/missing.png)\n')], publicDir), /p\.md.*\/missing\.png/s);
    // Anything that looks like a file of this site (no scheme, or one slash then a path) is held to the rule, never quietly turned into
    // its alt text: a query, a parent folder, an escape, a missing slash or extension, a name with a space, a dot-prefixed name, a file
    // the edge does not serve (it answers a 404 for a type outside its table) and a folder all fail the build, naming the post and the path.
    for (const href of ['/pic.png?x=1', '/pic.png#a', '/a/../pic.png', '/../etc/passwd', '/%2e%2e/x.png', '/my%20pic.png', '/my pic.png', '/rack', '/rack.heic', '/.hidden.png', '/sub', '/sub/', '/', '/./pic.png', 'pic.png', './pic.png', '../pic.png', '\\pic.png', '/\\pic.png']) {
      assert.throws(() => buildPosts([entry('p.md', {}, `![x](<${href}>)\n`)], publicDir), (error) => error.message.includes('p.md') && error.message.includes(href), href);
    }
    // A picture that is on another host or in another scheme is never fetched: its alt text stands in, as before.
    for (const href of ['https://example.com/a.png', 'http://example.com/a.png', '//evil.example/x.png', 'data:image/png;base64,AAAA', 'javascript:alert(1)']) {
      assert.equal(buildPosts([entry('p.md', {}, `![x](${href})\n`)], publicDir)[0].html, '<p>x</p>', href);
    }
    assert.equal(buildPosts([entry('p.md', {}, '![x](/pic.png)\n')], publicDir)[0].html, '<p><img src="/pic.png" alt="x"></p>');
    // A type the edge serves, in any case, and a file in a folder.
    assert.match(buildPosts([entry('p.md', {}, '![x](/photo.JPG)\n')], publicDir)[0].html, /<img src="\/photo\.JPG"/);
    assert.match(buildPosts([entry('p.md', {}, '![x](/sub/deep.webp)\n')], publicDir)[0].html, /<img src="\/sub\/deep\.webp"/);
  });
});

test('an image\'s alt text is plain text with its entities kept, and a task list shows its state as text', () => {
  withPublic(['r.png'], (publicDir) => {
    const [one] = buildPosts([entry('p.md', {}, '![the *new* rack &amp; switch](/r.png)\n\n- [x] done\n- [ ] todo\n')], publicDir);
    assert.match(one.html, /alt="the new rack &amp; switch"/);
    assert.doesNotMatch(one.html, /<input/);
    assert.match(one.html, /<li>\[x\] done<\/li>/);
    assert.match(one.html, /<li>\[ \] todo<\/li>/);
  });
});

test('zero posts: an empty list, an empty file and a build that still works', () => {
  assert.deepEqual(buildPosts([]), []);
  const dir = mkdtempSync(join(tmpdir(), 'blog-'));
  try {
    const out = join(dir, 'posts.json');
    assert.deepEqual(generate(dir, out), []);
    assert.equal(readFileSync(out, 'utf8'), '[]\n');
  } finally {
    rmSync(dir, { recursive: true, force: true });
  }
});

test('a missing content folder, or one with only a .gitkeep, is zero posts', () => {
  const dir = mkdtempSync(join(tmpdir(), 'blog-'));
  try {
    assert.deepEqual(readEntries(join(dir, 'nowhere')), []);
    writeFileSync(join(dir, '.gitkeep'), '');
    assert.deepEqual(readEntries(dir), []);
  } finally {
    rmSync(dir, { recursive: true, force: true });
  }
});

test('generate: reads the folder, refuses a file that is not .md, and writes what renderPosts says', () => {
  const dir = mkdtempSync(join(tmpdir(), 'blog-'));
  try {
    writeFileSync(join(dir, 'one.md'), post({ title: 'One' }).text);
    writeFileSync(join(dir, 'two.md'), post({ title: 'Two', date: '2027-01-01' }).text);
    const out = join(dir, 'out', 'posts.json');
    const posts = generate(dir, out);
    assert.deepEqual(posts.map((p) => p.slug), ['two', 'one']);
    assert.equal(readFileSync(out, 'utf8'), renderPosts(posts));
    writeFileSync(join(dir, 'notes.txt'), 'x');
    assert.throws(() => readEntries(dir), /notes\.txt/);
  } finally {
    rmSync(dir, { recursive: true, force: true });
  }
});

test('the committed JSON is what the .md files give now', () => {
  const expected = renderPosts(buildPosts(readEntries(CONTENT_DIR)));
  assert.equal(readFileSync(GENERATED_FILE, 'utf8'), expected, 'a post changed: run scripts/node.sh npm run blog');
});

test('the committed posts have the expected shape', () => {
  const posts = JSON.parse(readFileSync(GENERATED_FILE, 'utf8'));
  assert.ok(posts.length >= 1);
  for (const p of posts) {
    assert.match(p.slug, /^[a-z0-9]+(-[a-z0-9]+)*$/);
    assert.match(p.date, /^\d{4}-\d{2}-\d{2}$/);
    assert.ok(p.title && p.summary && p.html);
  }
});
