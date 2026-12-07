// The blog's build step, run by hand (`scripts/node.sh npm run blog`) when a post changes: converts the Markdown files of
// projects/main/content/blog/ into projects/main/src/app/data/posts.generated.json, which is committed, so the browser never
// parses Markdown and the app imports plain data. scripts/blog.test.mjs fails when the JSON is not what the files give now.
//
// A post is <slug>.md: a front matter block (title, date as YYYY-MM-DD, summary), then Markdown. The slug is the file name
// and must be lower case words joined by single hyphens. Raw HTML in the Markdown is escaped, never passed through, and a
// link or image with any scheme but http, https or mailto loses its address. An image that looks like a file of this site must be
// one of projects/main/public, of a type the edge serves, or the build fails. The title is the page's h1, so the body has
// no "#" heading. Anything wrong makes the script exit non-zero and name the file. Needs `marked` (a devDependency).
import { existsSync, mkdirSync, readFileSync, readdirSync, statSync, writeFileSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { Marked } from 'marked';

const here = dirname(fileURLToPath(import.meta.url));
export const CONTENT_DIR = resolve(here, '../projects/main/content/blog');
// The files the site serves as they are (angular.json copies this folder): a post's image is one of them.
export const PUBLIC_DIR = resolve(here, '../projects/main/public');
export const GENERATED_FILE = resolve(here, '../projects/main/src/app/data/posts.generated.json');

const SLUG = /^[a-z0-9]+(-[a-z0-9]+)*$/;
const FIELDS = ['title', 'date', 'summary'];
const MAX = { title: 150, summary: 300 };
const CONTROL = /\p{Cc}/u;

// A real calendar date written exactly YYYY-MM-DD, in 2000 to 2099 (the range the rest of the project accepts).
export function isRealDate(text) {
  const match = /^(\d{4})-(\d{2})-(\d{2})$/.exec(text);
  if (!match) return false;
  const [year, month, day] = match.slice(1).map(Number);
  if (year < 2000 || year > 2099) return false;
  const date = new Date(Date.UTC(year, month - 1, day));
  return date.getUTCFullYear() === year && date.getUTCMonth() === month - 1 && date.getUTCDate() === day;
}

// "---", "key: value" lines, "---", then the body. A value is bare text, or JSON text in double quotes when it
// starts with a quote. Either way the value is trimmed afterwards, so leading and trailing spaces never survive.
export function parseFrontMatter(file, text) {
  const lines = text.replace(/\r\n?/g, '\n').split('\n');
  if (lines[0] !== '---') throw new Error(`${file}: the file must start with a front matter block ("---" on the first line)`);
  const end = lines.indexOf('---', 1);
  if (end === -1) throw new Error(`${file}: the front matter block is not closed (no second "---" line)`);
  const fields = {};
  for (const [index, line] of lines.slice(1, end).entries()) {
    if (line.trim() === '') continue;
    const colon = line.indexOf(':');
    const key = colon === -1 ? '' : line.slice(0, colon).trim();
    if (!/^[a-z]+$/.test(key)) throw new Error(`${file}: front matter line ${index + 1} is not "key: value"`);
    if (!FIELDS.includes(key)) throw new Error(`${file}: unknown front matter field "${key}" (use ${FIELDS.join(', ')})`);
    if (Object.hasOwn(fields, key)) throw new Error(`${file}: front matter field "${key}" is given twice`);
    let value = line.slice(colon + 1).trim();
    if (value.startsWith('"')) {
      try {
        value = JSON.parse(value);
      } catch {
        throw new Error(`${file}: the "${key}" value starts with a quote but is not valid JSON text`);
      }
      if (typeof value !== 'string') throw new Error(`${file}: the "${key}" value is not text`);
    }
    fields[key] = value;
  }
  return { fields, body: lines.slice(end + 1).join('\n') };
}

function validateFields(file, fields) {
  for (const key of FIELDS) {
    if (typeof fields[key] !== 'string' || fields[key].trim() === '') throw new Error(`${file}: front matter field "${key}" is missing or empty`);
    if (CONTROL.test(fields[key])) throw new Error(`${file}: front matter field "${key}" has a control character`);
    if (key in MAX && fields[key].length > MAX[key]) throw new Error(`${file}: front matter field "${key}" is over ${MAX[key]} characters`);
  }
  if (!isRealDate(fields.date)) throw new Error(`${file}: front matter field "date" must be a real date written YYYY-MM-DD (2000 to 2099), not "${fields.date}"`);
}

const escapeHtml = (text, keepEntities = false) =>
  String(text)
    .replace(keepEntities ? /&(?!#?\w+;)/g : /&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;').replace(/"/g, '&quot;').replace(/'/g, '&#39;');

// Only http, https and mailto, or an address with no scheme (relative to the site).
function safeUrl(href) {
  try {
    return ['http:', 'https:', 'mailto:'].includes(new URL(href, 'https://relative.invalid/').protocol);
  } catch {
    return false;
  }
}

// The image types the edge serves (SiteFiles.cs answers a 404 for a file whose extension is not in ASP.NET's content type table), the ones
// a post can use: a file of another type would build here and show broken there.
const IMAGE_TYPES = new Set(['.png', '.jpg', '.jpeg', '.gif', '.webp', '.avif', '.svg']);

// A path of this site is `/`, then plain segments: letters, digits, `_`, `-` and `.` inside a name, never a segment that starts with a dot
// (the edge refuses a hidden name and `..`), no query, no fragment, no escape and no space.
const IMAGE_PATH = /^\/[A-Za-z0-9_-][A-Za-z0-9._-]*(\/[A-Za-z0-9_-][A-Za-z0-9._-]*)*$/;

// An image address is either another place (a scheme, or `//host`: never fetched, since the edge's CSP is `img-src 'self' data:`, so its
// alt text stands in) or a file of this site (projects/main/public, which angular.json copies as it is). Anything else, so any address
// that looks like one of this site's files (`/rack`, `/pic.png?x`, `rack.png`, `/a/../b.png`), must be exactly such a file of a type the
// edge serves, or the build fails naming the post, instead of a post that quietly shows a word where its picture should be.
function localImage(file, href, publicDir) {
  if (href.startsWith('//') || /^[A-Za-z][A-Za-z0-9+.-]*:/.test(href)) return false;
  const path = IMAGE_PATH.test(href) ? join(publicDir, href) : null;
  const type = /\.[A-Za-z0-9]+$/.exec(href)?.[0].toLowerCase();
  if (!path || !IMAGE_TYPES.has(type) || !existsSync(path) || !statSync(path).isFile()) {
    throw new Error(
      `${file}: the image "${href}" is not a file of projects/main/public (an image is written /<name>.<ext> with ${[...IMAGE_TYPES].join(', ')} as the type, and the file lives there)`,
    );
  }
  return true;
}

function makeMarked(file, publicDir) {
  return new Marked({
    gfm: true,
    renderer: {
      html: ({ text }) => escapeHtml(text),
      // After an inline <code>, <kbd>, <pre> or <script> tag marked keeps the following text as typed (`escaped: true`), and its default
      // text renderer then prints it unescaped, so escaping here, always, is right. An entity the author typed (`&amp;`) stays one, as in
      // marked's own escape, and a character reference only ever decodes to text, never to a tag.
      text(token) {
        return token.tokens ? this.parser.parseInline(token.tokens) : escapeHtml(token.text, true);
      },
      // The sanitizer behind [innerHTML] strips a form control, so a task list's state is written as text.
      checkbox: ({ checked }) => (checked ? '[x] ' : '[ ] '),
      link(token) {
        const text = this.parser.parseInline(token.tokens);
        // A fragment-only link would resolve against the page's <base href="/"> to the hub, and the headings have no ids to point at.
        if (!safeUrl(token.href) || token.href.trim().startsWith('#')) return text;
        const title = token.title ? ` title="${escapeHtml(token.title)}"` : '';
        return `<a href="${escapeHtml(token.href)}"${title}>${text}</a>`;
      },
      image(token) {
        const alt = escapeHtml(this.parser.parseInline(token.tokens ?? [], this.parser.textRenderer) || token.text, true);
        if (!localImage(file, token.href, publicDir)) return alt;
        const title = token.title ? ` title="${escapeHtml(token.title)}"` : '';
        return `<img src="${escapeHtml(token.href)}" alt="${alt}"${title}>`;
      },
    },
  });
}

function render(file, body, publicDir) {
  const marked = makeMarked(file, publicDir);
  const tokens = marked.lexer(body);
  marked.walkTokens(tokens, (token) => {
    if (token.type === 'heading' && token.depth === 1) {
      throw new Error(`${file}: the body has a "#" heading (h1); the title is the page's h1, so start at "##"`);
    }
  });
  return marked.parser(tokens).trim();
}

// `entries` is [{ file, text }]: the file name (<slug>.md) and its content. Newest first, ties by slug.
export function buildPosts(entries, publicDir = PUBLIC_DIR) {
  const seen = new Set();
  const posts = entries.map(({ file, text }) => {
    const match = /^(.*)\.md$/.exec(file);
    if (!match || !SLUG.test(match[1])) {
      throw new Error(`${file}: the file name must be <slug>.md, with a slug of lower case words joined by single hyphens (${SLUG})`);
    }
    const slug = match[1];
    if (seen.has(slug)) throw new Error(`${file}: duplicate slug "${slug}"`);
    seen.add(slug);
    const { fields, body } = parseFrontMatter(file, text);
    validateFields(file, fields);
    return { slug, title: fields.title.trim(), date: fields.date, summary: fields.summary.trim(), html: render(file, body, publicDir) };
  });
  return posts.sort((a, b) => (a.date === b.date ? (a.slug < b.slug ? -1 : 1) : a.date < b.date ? 1 : -1));
}

// Every file of the folder must be a post, so a stray file or a typo in an extension is an error, never a post that is silently missing.
// A folder that does not exist (a checkout keeps no empty one) or holds only a .gitkeep is zero posts.
export function readEntries(dir) {
  if (!existsSync(dir)) return [];
  return readdirSync(dir)
    .filter((file) => file !== '.gitkeep')
    .sort()
    .map((file) => {
      if (!file.endsWith('.md')) throw new Error(`${file}: only <slug>.md files belong in ${dir}`);
      return { file, text: readFileSync(join(dir, file), 'utf8') };
    });
}

export const renderPosts = (posts) => `${JSON.stringify(posts, null, 2)}\n`;

export function generate(dir = CONTENT_DIR, out = GENERATED_FILE) {
  const posts = buildPosts(readEntries(dir));
  mkdirSync(dirname(out), { recursive: true });
  writeFileSync(out, renderPosts(posts));
  return posts;
}

if (process.argv[1] && resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  try {
    const posts = generate();
    console.log(`blog: ${posts.length} post${posts.length === 1 ? '' : 's'}`);
  } catch (error) {
    console.error(`blog: ${error.message}`);
    process.exit(1);
  }
}
