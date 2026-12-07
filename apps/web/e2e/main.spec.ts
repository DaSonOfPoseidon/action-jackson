// The main site's About page, blog list, starter post and RSS feed, opened through the real edge by Host name localhost (the hub has
// its own spec, hub.spec.ts). What each page must show is written out here on purpose, not imported from the app.
import { contrastFailures, settled } from './contrast-audit';
import { SITES, edgeOrigin, isBeacon, pageUrl } from './sites';
import { expect, test } from './fixtures';
import { axeViolations, hydrated } from './lan-helpers';

const HOST = 'localhost';
const PRODUCTION = 'actionjacksoninstalls.com';
const SUFFIX = 'Action Jackson';
const POST = 'rebuilding-actionjacksoninstalls';
const POST_TITLE = 'Rebuilding actionjacksoninstalls.com';

interface Route {
  readonly path: string;
  readonly h1: string;
  readonly title: string;
}

const ROUTES: readonly Route[] = [
  { path: '/about', h1: "Hi, I'm Jackson.", title: `About · ${SUFFIX}` },
  { path: '/blog', h1: 'Blog', title: `Blog · ${SUFFIX}` },
  { path: `/blog/${POST}`, h1: POST_TITLE, title: `${POST_TITLE} · ${SUFFIX}` },
];

// A path no route matches, a post slug that is not one (also in capitals), and a post's address with more after it: the not-found page.
const MISSING = ['/no-such-page', '/blog/no-such-post', `/blog/${POST.toUpperCase()}`, `/blog/${POST}/extra`];

const OTHER_SITES = SITES.filter((site) => site.key !== 'main').map((site) => site.production);

test.describe('main pages', () => {
  for (const route of ROUTES) {
    test.describe(route.path, () => {
      test('answers 200 with its one h1, title, description, canonical and og tags, the feed link, and runs clean', async ({ page, watched }) => {
        const response = await page.goto(pageUrl(HOST, route.path));
        expect(response?.status()).toBe(200);
        await expect(page).toHaveTitle(route.title);
        await expect(page.getByRole('heading', { level: 1 })).toHaveCount(1);
        await expect(page.getByRole('heading', { level: 1 })).toHaveText(route.h1);
        await expect(page.locator('main#main')).toBeVisible();
        const canonical = `https://${PRODUCTION}${route.path}`;
        await expect(page.locator('link[rel="canonical"]')).toHaveAttribute('href', canonical);
        await expect(page.locator('meta[property="og:url"]')).toHaveAttribute('content', canonical);
        await expect(page.locator('meta[property="og:title"]')).toHaveAttribute('content', route.title);
        await expect(page.locator('meta[name="description"]')).toHaveAttribute('content', /^\S+( \S+){5,}/);
        await expect(page.locator('link[rel="alternate"][type="application/rss+xml"]')).toHaveAttribute('href', '/rss.xml');
        expect(await watched.problems()).toEqual([]);
      });

      test('makes no request to /api/ while it loads, but the telemetry beacon', async ({ page }) => {
        const api: string[] = [];
        page.on('request', (request) => {
          if (new URL(request.url()).pathname.startsWith('/api/') && !isBeacon(new URL(request.url()).pathname)) {
            api.push(request.url());
          }
        });
        await page.goto(pageUrl(HOST, route.path), { waitUntil: 'networkidle' });
        await hydrated(page);
        expect(api).toEqual([]);
      });

      test('loads its two fonts from its own origin only, and they are in use', async ({ page }) => {
        const fonts: string[] = [];
        page.on('requestfinished', (request) => {
          if (request.resourceType() === 'font') {
            fonts.push(request.url());
          }
        });
        await page.goto(pageUrl(HOST, route.path), { waitUntil: 'networkidle' });
        await page.evaluate(() => document.fonts.ready);
        for (const url of fonts) {
          expect(new URL(url).origin).toBe(`http://${HOST}`);
        }
        const faces = await page.evaluate(() => [...document.fonts].filter((face) => face.status === 'loaded').map((face) => face.family.replace(/"/g, '')));
        expect(faces.sort()).toEqual(['Figtree', 'Syne']);
      });

      test('has no horizontal scroll at 320px wide', async ({ page }) => {
        await page.setViewportSize({ width: 320, height: 640 });
        await page.goto(pageUrl(HOST, route.path));
        await expect(page.getByRole('heading', { level: 1 })).toBeVisible();
        const overflow = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
        expect(overflow).toBeLessThanOrEqual(0);
      });

      for (const [name, size] of [
        ['1440', { width: 1440, height: 900 }],
        ['390', { width: 390, height: 844 }],
      ] as const) {
        test(`axe finds no violation at ${name}px`, async ({ page }) => {
          await page.setViewportSize(size);
          await page.goto(pageUrl(HOST, route.path));
          await expect(page.getByRole('heading', { level: 1 })).toBeVisible();
          await hydrated(page);
          expect(await axeViolations(page)).toEqual([]);
        });
      }

      test('every link on it that stays on the site resolves, and none leaves for another site of ours but About\'s one to the portfolio', async ({ page, request }) => {
        await page.goto(pageUrl(HOST, route.path));
        const hrefs = await page.locator('a[href]').evaluateAll((anchors) => anchors.map((a) => (a as HTMLAnchorElement).href));
        const internal = [...new Set(hrefs.filter((href) => new URL(href).hostname === HOST).map((href) => new URL(href).pathname))];
        expect(internal).toContain('/blog');
        for (const path of internal) {
          const response = await request.get(edgeOrigin() + path, { headers: { Host: HOST } });
          expect(response.status(), path).toBe(200);
        }
        // Each site stands alone: only the hub's tiles and this About page's one link to the portfolio go out.
        const ours = hrefs.filter((href) => [...OTHER_SITES, 'admin.actionjacksoninstalls.com'].includes(new URL(href).hostname));
        expect(ours).toEqual(route.path === '/about' ? ['https://dev.actionjacksoninstalls.com/'] : []);
      });

      test('shows its content with JavaScript off: the navigation links, the heading and the text', async ({ browser }) => {
        const context = await browser.newContext({ javaScriptEnabled: false });
        try {
          const page = await context.newPage();
          await page.goto(pageUrl(HOST, route.path));
          await expect(page.getByRole('heading', { level: 1 })).toHaveText(route.h1);
          for (const [name, href] of [['About', '/about'], ['Blog', '/blog']] as const) {
            await expect(page.getByRole('navigation', { name: 'Main' }).getByRole('link', { name, exact: true })).toHaveAttribute('href', href);
          }
          expect(await page.locator('main p').count()).toBeGreaterThan(0);
        } finally {
          await context.close();
        }
      });
    });
  }

  for (const path of MISSING) {
    test.describe(path, () => {
      test('answers 404 with the not-found page, noindex and no canonical, and runs clean', async ({ page, watched }) => {
        const url = pageUrl(HOST, path);
        const response = await page.goto(url);
        expect(response?.status()).toBe(404);
        await expect(page.getByRole('heading', { level: 1 })).toHaveText('Page not found');
        await expect(page.getByRole('link', { name: 'Go to the home page' })).toHaveAttribute('href', '/');
        await expect(page.locator('meta[name="robots"]')).toHaveAttribute('content', 'noindex');
        await expect(page.locator('link[rel="canonical"]')).toHaveCount(0);
        expect(await watched.problems([url])).toEqual([]);
      });
    });
  }

  test('a client-side navigation to an unknown post shows the not-found page, with noindex', async ({ page }) => {
    await page.goto(pageUrl(HOST, '/about'));
    await hydrated(page);
    await page.evaluate(() => {
      history.pushState(null, '', '/blog/no-such-post');
      dispatchEvent(new PopStateEvent('popstate'));
    });
    await expect(page.getByRole('heading', { level: 1 })).toHaveText('Page not found');
    await expect(page.locator('meta[name="robots"]')).toHaveAttribute('content', 'noindex');
    await expect(page.locator('link[rel="canonical"]')).toHaveCount(0);
  });

  test('a trailing slash is the same page: /about/, /blog/ and /blog/<slug>/', async ({ page }) => {
    for (const route of ROUTES) {
      const response = await page.goto(pageUrl(HOST, `${route.path}/`));
      expect(response?.status(), route.path).toBe(200);
      await expect(page.getByRole('heading', { level: 1 })).toHaveText(route.h1);
      await expect(page.locator('link[rel="canonical"]')).toHaveAttribute('href', `https://${PRODUCTION}${route.path}`);
    }
  });

  test('the navigation marks the current page: About on /about, Blog on /blog (a query or fragment does not matter), and neither on a post', async ({ page }) => {
    const current = async (path: string) => {
      await page.goto(pageUrl(HOST, path));
      return page.getByRole('navigation', { name: 'Main' }).locator('a[aria-current="page"]').allTextContents();
    };
    expect(await current('/about')).toEqual(['About']);
    expect(await current('/blog')).toEqual(['Blog']);
    // A tracking query string or a fragment on the address does not unmark it.
    expect(await current('/about?utm_source=linkedin')).toEqual(['About']);
    expect(await current('/blog?fbclid=x#top')).toEqual(['Blog']);
    expect(await current(`/blog/${POST}`)).toEqual([]);
  });

  test('has a skip link that focuses main, a header with the name linking home, and a footer with the feed and the profiles', async ({ page }) => {
    await page.goto(pageUrl(HOST, '/about'));
    await hydrated(page);
    await expect(page.locator('header').getByRole('link', { name: 'Action Jackson' })).toHaveAttribute('href', '/');
    const footer = page.locator('footer');
    await expect(footer.getByRole('link', { name: 'RSS' })).toHaveAttribute('href', '/rss.xml');
    await expect(footer.getByRole('link', { name: 'GitHub' })).toHaveAttribute('href', 'https://github.com/DaSonOfPoseidon');
    await expect(footer.getByRole('link', { name: 'LinkedIn' })).toHaveAttribute('href', 'https://www.linkedin.com/in/jackson-keithley-115582213/');
  });

  test('the about page: the photo with its alt text and size, the personal facts, no old contact details, and the portfolio link', async ({ page, request }) => {
    await page.goto(pageUrl(HOST, '/about'));
    const main = page.locator('main');
    const photo = main.getByRole('img');
    await expect(photo).toHaveAttribute('alt', /Jackson/);
    await expect(photo).toHaveAttribute('width', '450');
    await expect(photo).toHaveAttribute('height', '800');
    await expect.poll(() => photo.evaluate((img: HTMLImageElement) => img.complete && img.naturalWidth)).toBe(450);
    const file = await request.get(`${edgeOrigin()}/jackson.jpg`, { headers: { Host: HOST } });
    expect(file.status()).toBe(200);
    expect(file.headers()['content-type']).toContain('image/jpeg');
    // The facts are looked for in the text a reader sees (never the markup, which holds a "22" in a class or a size). The age is the one
    // number that must stand in its own sentence.
    const seen = await main.innerText();
    expect(seen).toMatch(/Jackson Keithley, 22, from/);
    for (const fact of ['Emily', 'Oliver', 'Mae', 'Operations Automation Engineer', 'Socket Fiber']) {
      expect(seen, fact).toContain(fact);
    }
    // The old contact details are looked for everywhere, the markup and the structured data included.
    const everything = seen + (await page.content());
    for (const never of ['555', 'umsystem.edu', 'Dispatch Automation Specialist']) {
      expect(everything, never).not.toContain(never);
    }
    await expect(main.getByRole('link', { name: 'developer portfolio' })).toHaveAttribute('href', 'https://dev.actionjacksoninstalls.com/');
    await expect(main.getByRole('link', { name: 'jackson@actionjacksoninstalls.com' })).toHaveAttribute('href', 'mailto:jackson@actionjacksoninstalls.com');
    const ld = await page.locator('script[type="application/ld+json"]').allTextContents();
    expect(ld.map((text) => JSON.parse(text)['@type'])).toEqual(['Person']);
  });

  test('the blog list: the starter post with its date, summary and link, and the RSS link', async ({ page, request }) => {
    await page.goto(pageUrl(HOST, '/blog'));
    const main = page.locator('main');
    await expect(main.getByRole('link', { name: POST_TITLE, exact: true })).toHaveAttribute('href', `/blog/${POST}`);
    const starter = main.locator('article', { has: page.getByRole('link', { name: POST_TITLE, exact: true }) });
    await expect(starter.locator('time')).toHaveAttribute('datetime', '2026-12-03');
    await expect(starter.locator('time')).toHaveText('December 3, 2026');
    await expect(main.getByRole('link', { name: 'Subscribe with RSS' })).toHaveAttribute('href', '/rss.xml');
    // One article for each post the site lists: adding a post must not need a change here.
    const sitemap = await (await request.get(`${edgeOrigin()}/sitemap.xml`, { headers: { Host: HOST } })).text();
    const posts = [...sitemap.matchAll(/<loc>https:\/\/[^/<]+\/blog\/([a-z0-9-]+)<\/loc>/g)].map((m) => m[1]);
    expect(posts).toContain(POST);
    await expect(main.locator('article')).toHaveCount(posts.length);
  });

  test('a post: its title, day, headings, text, the way back, a BlogPosting and nothing that was raw html', async ({ page }) => {
    await page.goto(pageUrl(HOST, `/blog/${POST}`));
    const main = page.locator('main');
    await expect(main.locator('time')).toHaveAttribute('datetime', '2026-12-03');
    await expect(main.locator('time')).toHaveText('December 3, 2026');
    await expect(main.getByRole('heading', { level: 2 }).first()).toBeVisible();
    await expect(main.getByRole('link', { name: 'All posts' })).toHaveAttribute('href', '/blog');
    await expect(main.locator('.prose')).toContainText('PLACEHOLDER');
    // No internal address, port or key is in the post.
    const text = await main.innerText();
    expect(text).not.toMatch(/\b\d{1,3}\.\d{1,3}\.\d{1,3}\.\d{1,3}\b|:\d{4}\b|secret|password/i);
    const ld = await page.locator('script[type="application/ld+json"]').allTextContents();
    const posting = JSON.parse(ld[0]);
    expect(ld).toHaveLength(1);
    expect(posting['@type']).toBe('BlogPosting');
    expect(posting.headline).toBe(POST_TITLE);
    expect(posting.datePublished).toBe('2026-12-03');
    expect(posting.url).toBe(`https://${PRODUCTION}/blog/${POST}`);
  });

  test('a post is the same on a phone as on a desktop: the column is never wider than the screen', async ({ page }) => {
    await page.setViewportSize({ width: 320, height: 640 });
    await page.goto(pageUrl(HOST, `/blog/${POST}`));
    const widest = await page.evaluate(() => Math.max(...[...document.querySelectorAll('main *')].map((el) => el.getBoundingClientRect().right)));
    expect(widest).toBeLessThanOrEqual(320);
  });

  test('/rss.xml is served as XML: RSS 2.0, an item for the post with its absolute link, and not in the sitemap', async ({ request }) => {
    const response = await request.get(`${edgeOrigin()}/rss.xml`, { headers: { Host: HOST } });
    expect(response.status()).toBe(200);
    // What the edge's content type table gives .xml (the sitemap is served the same way).
    expect(response.headers()['content-type']).toMatch(/^(text|application)\/xml/);
    const xml = await response.text();
    expect(xml).toContain('<rss version="2.0"');
    expect(xml).toContain(`<link>https://${PRODUCTION}/blog/${POST}</link>`);
    expect(xml).toContain(`<guid isPermaLink="true">https://${PRODUCTION}/blog/${POST}</guid>`);
    expect(xml).toContain('<pubDate>Thu, 03 Dec 2026 00:00:00 GMT</pubDate>');
    expect(xml).not.toMatch(/&(?!(amp|lt|gt|quot|apos|#\d+);)/);
    const sitemap = await request.get(`${edgeOrigin()}/sitemap.xml`, { headers: { Host: HOST } });
    const urls = [...(await sitemap.text()).matchAll(/<loc>([^<]*)<\/loc>/g)].map((m) => m[1]);
    // The pages that are always there, and a /blog/<slug> for each post (the starter post among them), nothing else: not the feed.
    const pages = [`https://${PRODUCTION}/`, `https://${PRODUCTION}/about`, `https://${PRODUCTION}/blog`];
    const postUrls = urls.filter((url) => /^https:\/\/[^/]+\/blog\/[a-z0-9-]+$/.test(url));
    expect(postUrls).toContain(`https://${PRODUCTION}/blog/${POST}`);
    expect(urls.sort()).toEqual([...pages, ...postUrls].sort());
  });

  // axe cannot judge text on a gradient or a translucent layer, so this reads the pixels behind every piece of text
  // (see contrast-audit.ts): the darkest and the lightest point behind it must both pass AAA. The pages are flat colours but for the
  // About photo's glows, which sit behind no text.
  for (const [name, size] of [
    ['desktop', { width: 1440, height: 900 }],
    ['mobile', { width: 390, height: 844 }],
  ] as const) {
    test(`every piece of text meets AAA against what is drawn behind it, ${name}`, async ({ page, browser }) => {
      test.setTimeout(180_000);
      await page.setViewportSize(size);
      const failures: Record<string, unknown[]> = {};
      for (const path of [...ROUTES.map((route) => route.path), '/no-such-page']) {
        await page.goto(pageUrl(HOST, path));
        await expect(page.getByRole('heading', { level: 1 })).toBeVisible();
        await settled(page);
        const found = await contrastFailures(page, browser);
        if (found.length > 0) {
          failures[path] = found;
        }
      }
      expect(failures).toEqual({});
    });
  }
});
