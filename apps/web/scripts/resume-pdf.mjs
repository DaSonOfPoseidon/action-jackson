// Prints the dev site's resume page to the PDF the site serves at /resume.pdf. Run it through scripts/resume-pdf.sh (repo root),
// which runs it in the pinned Playwright image after `npm run build`; never during the build itself, which runs in a plain
// Node image (and on the Pi deploy) with no browser installed. The result is committed: the build only copies it.
//
// It serves apps/web/dist/dev/browser with a tiny static server, opens /resume with print media (the page's @media print
// stylesheet makes it white paper and dark ink), waits for the fonts, saves a US Letter PDF to projects/dev/public/resume.pdf
// and writes the SHA-256 of resume.json's bytes to projects/dev/resume-pdf.sha256. resume-pdf.test.mjs fails once resume.json
// no longer matches that hash, so the PDF cannot quietly go stale.
import { createHash } from 'node:crypto';
import { existsSync, readFileSync, statSync, writeFileSync, mkdirSync } from 'node:fs';
import { createServer } from 'node:http';
import { dirname, extname, join, normalize, resolve, sep } from 'node:path';
import { fileURLToPath } from 'node:url';

const root = resolve(dirname(fileURLToPath(import.meta.url)), '..');
export const RESUME_JSON = join(root, 'projects/dev/src/app/data/resume.json');
export const PDF_FILE = join(root, 'projects/dev/public/resume.pdf');
export const HASH_FILE = join(root, 'projects/dev/resume-pdf.sha256');
const SITE = join(root, 'dist/dev/browser');

// The SHA-256 (hex) of the resume data's exact bytes.
export const sha256 = (bytes) => createHash('sha256').update(bytes).digest('hex');
export const resumeSha256 = () => sha256(readFileSync(RESUME_JSON));

const TYPES = { '.html': 'text/html; charset=utf-8', '.css': 'text/css', '.js': 'text/javascript', '.woff2': 'font/woff2', '.json': 'application/json' };

// A static server for the built site: a folder serves its index.html, nothing leaves `dir`.
function serve(dir) {
  return createServer((request, response) => {
    const path = decodeURIComponent(new URL(request.url, 'http://localhost').pathname);
    let file = normalize(join(dir, path));
    if (file !== dir && !file.startsWith(dir + sep)) {
      response.writeHead(403).end();
      return;
    }
    if (existsSync(file) && statSync(file).isDirectory()) file = join(file, 'index.html');
    if (!existsSync(file)) {
      response.writeHead(404).end();
      return;
    }
    response.writeHead(200, { 'content-type': TYPES[extname(file)] ?? 'application/octet-stream' });
    response.end(readFileSync(file));
  });
}

async function main() {
  if (!existsSync(join(SITE, 'resume', 'index.html'))) {
    throw new Error('dist/dev/browser/resume/index.html is missing: build the apps first (scripts/node.sh npm run build)');
  }
  const { chromium } = await import('@playwright/test');
  const server = serve(SITE);
  await new Promise((done) => server.listen(0, '127.0.0.1', done));
  const browser = await chromium.launch();
  try {
    const page = await browser.newPage();
    await page.emulateMedia({ media: 'print' });
    await page.goto(`http://127.0.0.1:${server.address().port}/resume`, { waitUntil: 'networkidle' });
    await page.evaluate(() => document.fonts.ready);
    // The page's own @page rule (Letter, 0.5in margins) decides the paper; `format` is the fallback.
    const pdf = await page.pdf({ format: 'Letter', printBackground: true, preferCSSPageSize: true });
    mkdirSync(dirname(PDF_FILE), { recursive: true });
    writeFileSync(PDF_FILE, pdf);
    writeFileSync(HASH_FILE, resumeSha256() + '\n');
    console.log(`resume-pdf: wrote ${PDF_FILE} (${pdf.length} bytes) and ${HASH_FILE}`);
  } finally {
    await browser.close();
    server.close();
  }
}

if (process.argv[1] && resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  main().catch((error) => {
    console.error(`resume-pdf: ${error.message}`);
    process.exit(1);
  });
}
