// The car site's pages, opened through the real edge by Host name car.localhost. What each page must show is written out here on
// purpose, not imported from the app.
import type { Page } from '@playwright/test';
import { contrastFailures, settled } from './contrast-audit';
import { edgeOrigin, isBeacon, pageUrl } from './sites';
import { expect, test } from './fixtures';
import { axeViolations, hydrated } from './lan-helpers';

const HOST = 'car.localhost';
const PRODUCTION = 'car.actionjacksoninstalls.com';
const SUFFIX = 'Action Jackson Installs';

interface Route {
  readonly path: string;
  readonly h1: string;
  readonly title: string;
  // The number of questions in the page's FAQ (home and service pages).
  readonly faqs?: number;
}

const ROUTES: readonly Route[] = [
  { path: '/', h1: 'Make the drive yours.', title: `Home · ${SUFFIX}`, faqs: 4 },
  { path: '/about', h1: 'About the shop.', title: `About · ${SUFFIX}` },
  { path: '/services/car-audio', h1: 'Car audio', title: `Car audio · ${SUFFIX}`, faqs: 2 },
  { path: '/services/remote-start', h1: 'Remote start', title: `Remote start · ${SUFFIX}`, faqs: 2 },
  { path: '/services/security', h1: 'Security and dash cams', title: `Security and dash cams · ${SUFFIX}`, faqs: 2 },
  { path: '/services/lighting', h1: 'Lighting and accessories', title: `Lighting and accessories · ${SUFFIX}`, faqs: 2 },
  { path: '/get-started', h1: 'Get started.', title: `Get started · ${SUFFIX}` },
  { path: '/quote', h1: 'Get a quote.', title: `Get a quote · ${SUFFIX}` },
  { path: '/book', h1: 'Book an appointment.', title: `Book an appointment · ${SUFFIX}` },
];

const SERVICE_LINKS = [
  { name: 'Car audio', href: '/services/car-audio' },
  { name: 'Remote start', href: '/services/remote-start' },
  { name: 'Security and dash cams', href: '/services/security' },
  { name: 'Lighting and accessories', href: '/services/lighting' },
] as const;

const primaryNav = (page: Page) => page.getByRole('navigation', { name: 'Primary' });

test.describe('car pages', () => {
  for (const route of ROUTES) {
    test.describe(route.path, () => {
      test('answers 200 with its h1, title, description, canonical and og tags, and runs clean', async ({ page, watched }) => {
        const response = await page.goto(pageUrl(HOST, route.path));
        expect(response?.status()).toBe(200);
        await expect(page).toHaveTitle(route.title);
        await expect(page.getByRole('heading', { level: 1 })).toHaveText(route.h1);
        await expect(page.locator('main#main')).toBeVisible();
        const canonical = `https://${PRODUCTION}${route.path}`;
        await expect(page.locator('link[rel="canonical"]')).toHaveAttribute('href', canonical);
        await expect(page.locator('meta[property="og:url"]')).toHaveAttribute('content', canonical);
        await expect(page.locator('meta[property="og:title"]')).toHaveAttribute('content', route.title);
        await expect(page.locator('meta[name="description"]')).toHaveAttribute('content', /^\S+( \S+){4,}/);
        expect(await watched.problems()).toEqual([]);
      });

      test('makes no request to /api/ while it loads (invariant 6), the beacon aside', async ({ page }) => {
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

      test('loads Archivo from its own origin and no other typeface', async ({ page }) => {
        const fonts: string[] = [];
        page.on('requestfinished', (request) => {
          if (request.resourceType() === 'font') {
            fonts.push(request.url());
          }
        });
        await page.goto(pageUrl(HOST, route.path), { waitUntil: 'networkidle' });
        await page.evaluate(() => document.fonts.ready);
        expect(fonts.length).toBeGreaterThan(0);
        for (const url of fonts) {
          expect(new URL(url).origin).toBe(`http://${HOST}`);
        }
        const names = fonts.map((url) => new URL(url).pathname.toLowerCase());
        expect(names.some((name) => name.includes('archivo')), 'Archivo is requested').toBe(true);
        for (const other of ['unbounded', 'outfit', 'syne', 'figtree', 'bricolage', 'instrument', 'plex', 'mono']) {
          expect(names.filter((name) => name.includes(other)), other).toEqual([]);
        }
        const loaded = await page.evaluate(() => ({
          wide: document.fonts.check('800 1em Archivo'),
          faces: [...document.fonts].filter((face) => face.status === 'loaded').map((face) => face.family.replace(/"/g, '')),
        }));
        expect(loaded.wide).toBe(true);
        expect(loaded.faces).toEqual(['Archivo']);
      });

      test('has no horizontal scroll at 320px wide', async ({ page }) => {
        await page.setViewportSize({ width: 320, height: 640 });
        await page.goto(pageUrl(HOST, route.path));
        await expect(page.getByRole('heading', { level: 1 })).toBeVisible();
        const overflow = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
        expect(overflow).toBeLessThanOrEqual(0);
      });

      for (const width of [320, 1280]) {
        test(`axe finds no violation at ${width}px, with the menu closed and open`, async ({ page }) => {
          await page.setViewportSize({ width, height: width === 320 ? 640 : 800 });
          await page.goto(pageUrl(HOST, route.path));
          await expect(page.getByRole('heading', { level: 1 })).toBeVisible();
          await hydrated(page);
          expect(await axeViolations(page)).toEqual([]);

          // Open the menu the way this width shows it: the Services menu on a wide screen, the menu button on a narrow one.
          const toggle = page.locator(width === 320 ? 'summary.menu-toggle' : 'summary.services-toggle');
          await toggle.click();
          await expect(toggle.locator('xpath=..')).toHaveJSProperty('open', true);
          expect(await axeViolations(page)).toEqual([]);
        });
      }

      test('every link on it that stays on the site resolves', async ({ page, request }) => {
        await page.goto(pageUrl(HOST, route.path));
        const hrefs = await page.locator('a[href]').evaluateAll((anchors) => anchors.map((a) => a.getAttribute('href') ?? ''));
        const internal = [...new Set(hrefs.filter((href) => href.startsWith('/')).map((href) => href.split('#')[0] || '/'))];
        expect(internal).toContain('/get-started');
        expect(internal).toContain('/quote');
        for (const path of internal) {
          const response = await request.get(edgeOrigin() + path, { headers: { Host: HOST } });
          expect(response.status(), path).toBe(200);
        }
        // The site stands alone: no link leaves it.
        expect(hrefs.filter((href) => /^https?:/.test(href))).toEqual([]);
      });

      test('shows its content with JavaScript off: the navigation links and every question', async ({ browser }) => {
        const context = await browser.newContext({ javaScriptEnabled: false });
        try {
          const page = await context.newPage();
          await page.goto(pageUrl(HOST, route.path));
          await expect(page.getByRole('heading', { level: 1 })).toHaveText(route.h1);
          // The menus are closed <details>: their links are in the page and open with a click, no script needed.
          await expect(page.locator('header a[href="/quote"]').first()).toBeAttached();
          for (const link of SERVICE_LINKS) {
            await expect(page.locator(`header a[href="${link.href}"]`).first()).toBeAttached();
          }
          if (route.faqs) {
            await expect(page.locator('details.faq-item')).toHaveCount(route.faqs);
            await expect(page.locator('details.faq-item p').first()).toBeAttached();
          }
          await page.setViewportSize({ width: 1280, height: 800 });
          await page.locator('summary.services-toggle').click();
          await expect(page.locator('details.services-menu a', { hasText: 'Remote start' })).toBeVisible();
        } finally {
          await context.close();
        }
      });
    });
  }

  test('the header has the name, the services menu, About, Book and the Get a quote button, and no strip of links above it', async ({ page }) => {
    await page.setViewportSize({ width: 1280, height: 800 });
    await page.goto(pageUrl(HOST));
    const header = page.locator('header');
    await expect(header.getByRole('link', { name: 'Action Jackson Installs' })).toHaveAttribute('href', '/');
    const nav = primaryNav(page);
    await expect(nav.locator('summary.services-toggle')).toHaveText('Services');
    await expect(nav.getByRole('link', { name: 'About', exact: true })).toHaveAttribute('href', '/about');
    await expect(nav.getByRole('link', { name: 'Book', exact: true })).toHaveAttribute('href', '/book');
    await expect(nav.getByRole('link', { name: 'Get a quote', exact: true })).toHaveAttribute('href', '/quote');
    await expect(page.getByRole('navigation', { name: 'Action Jackson sites' })).toHaveCount(0);
    expect((await header.locator('.site-bar').boundingBox())?.y).toBe(0);
  });

  test('the Services menu opens with the keyboard, lists the four services and closes with Escape', async ({ page }) => {
    await page.setViewportSize({ width: 1280, height: 800 });
    await page.goto(pageUrl(HOST));
    await hydrated(page);
    const menu = page.locator('details.services-menu');
    const toggle = menu.locator('summary');
    await toggle.focus();
    await expect(menu).not.toHaveJSProperty('open', true);
    for (const link of SERVICE_LINKS) {
      await expect(menu.getByRole('link', { name: link.name, exact: true })).toBeHidden();
    }
    await page.keyboard.press('Enter');
    await expect(menu).toHaveJSProperty('open', true);
    for (const link of SERVICE_LINKS) {
      await expect(menu.getByRole('link', { name: link.name, exact: true })).toHaveAttribute('href', link.href);
      await expect(menu.getByRole('link', { name: link.name, exact: true })).toBeVisible();
    }
    await page.keyboard.press('Tab');
    await expect(menu.getByRole('link', { name: 'Car audio', exact: true })).toBeFocused();
    await page.keyboard.press('Escape');
    await expect(menu).not.toHaveJSProperty('open', true);
    await expect(toggle).toBeFocused();
  });

  test('the mobile menu opens, lists every link, closes with Escape, and closes when a link is followed', async ({ page }) => {
    await page.setViewportSize({ width: 390, height: 844 });
    await page.goto(pageUrl(HOST));
    await hydrated(page);
    const menu = page.locator('details.mobile-menu');
    const toggle = menu.locator('summary');
    await expect(toggle).toBeVisible();
    await expect(toggle).toHaveAccessibleName('Menu');
    await expect(menu.getByRole('link', { name: 'About', exact: true })).toBeHidden();
    await toggle.focus();
    await page.keyboard.press('Enter');
    await expect(menu).toHaveJSProperty('open', true);
    for (const name of ['Home', ...SERVICE_LINKS.map((link) => link.name), 'About', 'Book', 'Get started', 'Get a quote']) {
      await expect(menu.getByRole('link', { name, exact: true })).toBeVisible();
    }
    await page.keyboard.press('Escape');
    await expect(menu).not.toHaveJSProperty('open', true);
    await expect(toggle).toBeFocused();

    await toggle.click();
    await menu.getByRole('link', { name: 'About', exact: true }).click();
    await expect(page).toHaveURL(pageUrl(HOST, '/about'));
    await expect(page.getByRole('heading', { level: 1 })).toHaveText('About the shop.');
    await expect(menu).not.toHaveJSProperty('open', true);
  });

  test('the footer has the year, the placeholder service area and the links, in one slim row', async ({ page }) => {
    await page.goto(pageUrl(HOST));
    const footer = page.locator('footer');
    await expect(footer).toContainText(`© ${new Date().getFullYear()} Action Jackson Installs. PLACEHOLDER service area.`);
    for (const link of SERVICE_LINKS) {
      await expect(footer.getByRole('link', { name: link.name, exact: true })).toHaveAttribute('href', link.href);
    }
    await expect(footer.getByRole('link', { name: 'About', exact: true })).toHaveAttribute('href', '/about');
    await expect(footer.getByRole('link', { name: 'Get started', exact: true })).toHaveAttribute('href', '/get-started');
    // One slim row: the footer is a band, not a block of columns.
    expect((await footer.boundingBox())!.height).toBeLessThan(140);
  });

  test('the home page runs from the headline and its dial to the services, the quote panel and the questions', async ({ page }) => {
    await page.setViewportSize({ width: 1440, height: 900 });
    await page.goto(pageUrl(HOST));
    const headings = await page.getByRole('heading', { level: 2 }).allTextContents();
    expect(headings).toEqual(['What we install', 'Start with the car.', 'Questions']);
    await expect(page.locator('details.job .job-name')).toHaveText(SERVICE_LINKS.map((link) => link.name));
    await expect(page.locator('details.job').first()).toHaveJSProperty('open', true);
    await expect(page.locator('details.job .job-price')).toHaveText(Array(4).fill('from $PLACEHOLDER'));
    await expect(page.locator('.quote-panel h3')).toHaveText(['Priced at once', 'A request']);
    await expect(page.getByRole('link', { name: 'See the services' })).toHaveAttribute('href', '/#services');
  });

  test('on a phone the row hides its price and the opened panel shows it, and See the services scrolls to the services', async ({ page }) => {
    await page.setViewportSize({ width: 390, height: 844 });
    await page.goto(pageUrl(HOST));
    await hydrated(page);
    await expect(page.locator('details.job .job-price').first()).toBeHidden();
    await expect(page.locator('details.job').first().locator('.job-price-inline')).toBeVisible();
    await expect(page.locator('details.job').first().locator('.job-price-inline')).toHaveText('from $PLACEHOLDER.');
    // The router keeps the fragment's scroll (anchorScrolling), instead of sending the page back to the top.
    await page.getByRole('link', { name: 'See the services' }).click();
    await expect(page).toHaveURL(/#services$/);
    await expect.poll(() => page.evaluate(() => window.scrollY)).toBeGreaterThan(200);
  });

  test('the dial is whole static SVG: four arcs, 51 ticks, a needle, and a link for each service (also with JavaScript off)', async ({ browser }) => {
    const context = await browser.newContext({ javaScriptEnabled: false, viewport: { width: 1440, height: 900 } });
    try {
      const page = await context.newPage();
      await page.goto(pageUrl(HOST));
      const dial = page.locator('svg.dial');
      await expect(dial).toBeVisible();
      await expect(dial.locator('path.dial-arc')).toHaveCount(4);
      await expect(dial.locator('line.dial-tick')).toHaveCount(51);
      await expect(dial.locator('g.dial-needle')).toHaveCount(1);
      const labels = dial.locator('a.dial-label');
      await expect(labels).toHaveCount(4);
      await expect(labels.locator('.dial-name')).toHaveText(['Car audio', 'Remote start', 'Security', 'Lighting']);
      expect(await labels.evaluateAll((els) => els.map((el) => el.getAttribute('href')))).toEqual(SERVICE_LINKS.map((link) => link.href));
    } finally {
      await context.close();
    }
  });

  test('nothing of the dial is drawn below its own box, so the lede and the buttons are under it and never over it', async ({ page }) => {
    await page.setViewportSize({ width: 1440, height: 900 });
    await page.goto(pageUrl(HOST));
    const overflow = await page.locator('svg.dial').evaluate((svg) =>
      [...svg.querySelectorAll<SVGGraphicsElement>('path, line, circle, rect, polygon')]
        .map((el) => el.getBBox())
        .filter((box) => box.y + box.height > 500.5)
        .length,
    );
    expect(overflow).toBe(0);
    const dial = (await page.locator('svg.dial').boundingBox())!;
    const lede = (await page.locator('.hero .lede').boundingBox())!;
    expect(lede.y).toBeGreaterThanOrEqual(dial.y + dial.height - 1);
  });

  test('on a short page the footer sits at the bottom of the window, and the page does not scroll for it', async ({ page }) => {
    await page.setViewportSize({ width: 1440, height: 900 });
    // The three form pages are taller than a window; the not-found page is short.
    for (const path of ['/no-such-page']) {
      await page.goto(pageUrl(HOST, path));
      await expect(page.getByRole('heading', { level: 1 })).toBeVisible();
      const footer = (await page.locator('footer').boundingBox())!;
      expect(Math.round(footer.y + footer.height), path).toBe(900);
      expect(await page.evaluate(() => document.documentElement.scrollHeight), path).toBe(900);
    }
  });

  test('the gap between one section of a page and the next is the same everywhere on it', async ({ page }) => {
    for (const size of [{ width: 1440, height: 900 }, { width: 390, height: 844 }]) {
      await page.setViewportSize(size);
      for (const route of ROUTES) {
        await page.goto(pageUrl(HOST, route.path));
        await expect(page.getByRole('heading', { level: 1 })).toBeVisible();
        const gaps = await page.locator('main > * > section').evaluateAll((sections) =>
          sections.slice(1).map((section, index) => Math.round(section.getBoundingClientRect().top - sections[index].getBoundingClientRect().bottom)),
        );
        // The home page has four sections, a service page five, and the about page and a form page two.
        const expected =
          route.path === '/'
            ? 3
            : ['/about', '/get-started', '/quote', '/book'].includes(route.path)
              ? 1
              : route.path.startsWith('/services/')
                ? 4
                : 0;
        expect(gaps.length, route.path).toBe(expected);
        for (const gap of gaps) {
          expect(gap, `${route.path} at ${size.width}: ${gaps.join(', ')}`).toBe(gaps[0]);
          expect(gap, `${route.path} at ${size.width}`).toBeGreaterThanOrEqual(40);
          expect(gap, `${route.path} at ${size.width}`).toBeLessThanOrEqual(80);
        }
      }
    }
  });

  test('a label of the dial opens its service page without a page load', async ({ page }) => {
    await page.setViewportSize({ width: 1440, height: 900 });
    await page.goto(pageUrl(HOST));
    await hydrated(page);
    await page.evaluate(() => ((window as unknown as { __kept: boolean }).__kept = true));
    await page.locator('svg.dial a.dial-label', { hasText: 'Remote start' }).click();
    await expect(page).toHaveURL(pageUrl(HOST, '/services/remote-start'));
    await expect(page.getByRole('heading', { level: 1 })).toHaveText('Remote start');
    expect(await page.evaluate(() => (window as unknown as { __kept?: boolean }).__kept)).toBe(true);
  });

  test('on a phone the dial\'s labels are a list of the same four links, and on a desktop the list is hidden', async ({ page }) => {
    await page.setViewportSize({ width: 390, height: 844 });
    await page.goto(pageUrl(HOST));
    await expect(page.locator('svg.dial')).toBeVisible();
    await expect(page.locator('svg.dial a.dial-label').first()).toBeHidden();
    const list = page.getByRole('list', { name: 'Services' });
    await expect(list).toBeVisible();
    await expect(list.getByRole('link')).toHaveText(SERVICE_LINKS.map((link) => link.name));
    expect(await list.getByRole('link').evaluateAll((els) => els.map((el) => el.getAttribute('href')))).toEqual(SERVICE_LINKS.map((link) => link.href));

    await page.setViewportSize({ width: 1440, height: 900 });
    await expect(list).toBeHidden();
    await expect(page.locator('svg.dial a.dial-label').first()).toBeVisible();
  });

  test('the needle sweeps once when the page loads, and never with reduced motion', async ({ page }) => {
    await page.goto(pageUrl(HOST));
    const animations = await page.evaluate(() =>
      document.getAnimations().map((a) => ({ name: (a as CSSAnimation).animationName, iterations: a.effect?.getComputedTiming().iterations })),
    );
    expect(animations.filter((a) => a.name === 'dial-sweep')).toEqual([{ name: 'dial-sweep', iterations: 1 }]);

    await page.emulateMedia({ reducedMotion: 'reduce' });
    await page.goto(pageUrl(HOST));
    await expect(page.getByRole('heading', { level: 1 })).toBeVisible();
    const running = await page.evaluate(() => document.getAnimations().filter((a) => a.effect?.getComputedTiming().activeDuration !== 0).length);
    expect(running).toBe(0);
    // The needle points straight up: its transform is none.
    expect(await page.locator('g.dial-needle').evaluate((el) => getComputedStyle(el).animationName)).toBe('none');
  });

  test('the service pages say what they cover and keep the placeholder ballpark', async ({ page }) => {
    const covers: Record<string, string[]> = {
      '/services/car-audio': ['Head units', 'Speakers', 'Amps', 'Subwoofers', 'Sound treatment'],
      '/services/remote-start': ['Remote start', 'Keyless entry'],
      '/services/security': ['Alarms', 'Trackers', 'Dash cams'],
      '/services/lighting': ['Interior lighting', 'Exterior lighting', 'Backup cameras'],
    };
    for (const [path, items] of Object.entries(covers)) {
      await page.goto(pageUrl(HOST, path));
      await expect(page.locator('ul.covers li')).toHaveText(items);
      await expect(page.locator('.price-line')).toContainText('from $PLACEHOLDER');
      await expect(page.locator('ul.others li')).toHaveCount(3);
    }
  });

  test('a question opens on a click and its answer is in the HTML before it is opened', async ({ page }) => {
    await page.goto(pageUrl(HOST, '/services/security'));
    const first = page.locator('details.faq-item').first();
    await expect(first).not.toHaveJSProperty('open', true);
    await expect(first.locator('p')).toBeAttached();
    await first.locator('summary').click();
    await expect(first).toHaveJSProperty('open', true);
    await expect(first.locator('p')).toBeVisible();
  });

  test('the form pages have a form and no PLACEHOLDER', async ({ page }) => {
    for (const path of ['/get-started', '/quote', '/book']) {
      await page.goto(pageUrl(HOST, path));
      await expect(page.locator('main form.cform')).toHaveCount(1);
      await expect(page.locator('main .ph')).toHaveCount(0);
      expect(await page.locator('main').innerText(), path).not.toMatch(/PLACEHOLDER|not ready yet/);
    }
  });

  // axe cannot judge text on a gradient or a translucent layer, so this reads the pixels behind every piece of text (see
  // contrast-audit.ts): the darkest and the lightest point behind it must both pass AAA. The dial's text sits on the page colour
  // inside the arcs; this proves no tick or ring is behind it.
  for (const [name, size] of [
    ['desktop', { width: 1440, height: 900 }],
    ['mobile', { width: 390, height: 844 }],
  ] as const) {
    test(`every piece of text meets AAA against what is drawn behind it, ${name}`, async ({ page, browser }) => {
      test.setTimeout(120_000);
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

  test('says nothing about a reply time, a free service, an email in the inbox or a discount', async ({ page }) => {
    const claims = [/within \d+/i, /24 hours/i, /no obligations?/i, /free (consultation|quote|estimate)/i, /discount/i, /check your inbox/i, /we('ll| will) email/i];
    for (const route of ROUTES) {
      await page.goto(pageUrl(HOST, route.path));
      const text = await page.locator('body').innerText();
      const html = await page.content();
      for (const claim of claims) {
        expect(text, `${route.path} ${claim}`).not.toMatch(claim);
        expect(html, `${route.path} ${claim}`).not.toMatch(claim);
      }
    }
  });

  test('says a quote is a request unless the vehicle is on the price list and we supply the parts', async ({ page }) => {
    await page.goto(pageUrl(HOST));
    const panel = page.locator('.quote-panel');
    await expect(panel).toContainText('Your vehicle and every service you choose are on our price list, and we supply the parts.');
    await expect(panel).toContainText('Your quote comes to us as a request, and we price it.');
  });

  test('the structured data is in the HTML: the business on every page, the questions on the home page, and the service, breadcrumbs and questions on a service page', async ({ page }) => {
    const blocks = async (path: string) => {
      await page.goto(pageUrl(HOST, path));
      const texts = await page.locator('script[type="application/ld+json"]').allTextContents();
      return texts.map((text) => JSON.parse(text) as { '@type': string; mainEntity?: unknown[]; itemListElement?: { item?: string }[]; url?: string });
    };
    const home = await blocks('/');
    expect(home.map((b) => b['@type']).sort()).toEqual(['FAQPage', 'LocalBusiness']);
    expect(home.find((b) => b['@type'] === 'LocalBusiness')?.url).toBe(`https://${PRODUCTION}/`);
    for (const route of ROUTES.filter((r) => r.path.startsWith('/services/'))) {
      const found = await blocks(route.path);
      expect(found.map((b) => b['@type']).sort(), route.path).toEqual(['BreadcrumbList', 'FAQPage', 'LocalBusiness', 'Service']);
      expect(found.find((b) => b['@type'] === 'FAQPage')?.mainEntity, route.path).toHaveLength(route.faqs!);
      const crumbs = found.find((b) => b['@type'] === 'BreadcrumbList')!.itemListElement!;
      expect(crumbs.at(-1)?.item, route.path).toBe(`https://${PRODUCTION}${route.path}`);
    }
    const about = await blocks('/about');
    expect(about.map((b) => b['@type'])).toEqual(['LocalBusiness']);
    // Navigating inside the app replaces the page's blocks instead of piling them up.
    await page.goto(pageUrl(HOST, '/services/lighting'));
    await hydrated(page);
    await page.locator('footer').getByRole('link', { name: 'Car audio', exact: true }).click();
    await expect(page.getByRole('heading', { level: 1 })).toHaveText('Car audio');
    const after = (await page.locator('script[type="application/ld+json"]').allTextContents()).map((t) => JSON.parse(t)['@type']);
    expect(after.sort()).toEqual(['BreadcrumbList', 'FAQPage', 'LocalBusiness', 'Service']);
    const crumb = (await page.locator('script[type="application/ld+json"]').allTextContents()).map((t) => JSON.parse(t)).find((b) => b['@type'] === 'BreadcrumbList');
    expect(crumb.itemListElement.at(-1).item).toBe(`https://${PRODUCTION}/services/car-audio`);
  });

  test('the sitemap lists exactly the public routes of ROUTES, and not the not-found page', async ({ request }) => {
    const response = await request.get(`${edgeOrigin()}/sitemap.xml`, { headers: { Host: HOST } });
    expect(response.status()).toBe(200);
    const locs = [...(await response.text()).matchAll(/<loc>([^<]+)<\/loc>/g)].map((m) => m[1]).sort();
    expect(locs).toEqual(ROUTES.map((r) => `https://${PRODUCTION}${r.path}`).sort());
  });

  test('a missing path shows the not-found page inside the car frame', async ({ page, watched }) => {
    const url = pageUrl(HOST, '/no-such-page');
    const response = await page.goto(url);
    expect(response?.status()).toBe(404);
    await expect(page.getByRole('heading', { level: 1 })).toHaveText('Page not found');
    await expect(page.locator('header').getByRole('link', { name: 'Action Jackson Installs' })).toBeVisible();
    await expect(page.locator('footer')).toContainText('PLACEHOLDER service area.');
    expect(await watched.problems([url])).toEqual([]);
  });

  test('the skip link and offline banner are in the frame, with the skip link first', async ({ page }) => {
    await page.goto(pageUrl(HOST));
    await expect(page.locator('[role="status"]')).toHaveCount(1);
    await page.keyboard.press('Tab');
    await expect(page.locator('a.skip-link')).toBeFocused();
  });

  test('the API is down in this run: the pages still render, and the offline banner stays empty because nothing calls the API', async ({ page }) => {
    await page.goto(pageUrl(HOST, '/services/security'));
    await expect(page.getByRole('heading', { level: 1 })).toBeVisible();
    await expect(page.locator('[role="status"]')).toHaveText('');
  });

  test('keyboard focus is visible on the header links, the buttons and the menu toggles', async ({ page }) => {
    await page.setViewportSize({ width: 1280, height: 800 });
    await page.goto(pageUrl(HOST));
    const rings: string[] = [];
    for (let i = 0; i < 9; i += 1) {
      await page.keyboard.press('Tab');
      rings.push(
        await page.evaluate(() => {
          const el = document.activeElement as HTMLElement;
          const style = getComputedStyle(el);
          return style.outlineStyle !== 'none' && parseFloat(style.outlineWidth) >= 2 ? 'ring' : `no-ring: ${el.outerHTML.slice(0, 60)}`;
        }),
      );
    }
    expect(rings.filter((ring) => ring !== 'ring')).toEqual([]);
  });
});

// The two forms on the API-down edge: what they are before the API is needed, their client checks, and what they say when the API
// cannot be reached. Nothing here posts to a real API (e2e/car-forms.spec.ts does, with the tunnel listener and an address of its own).
const FORMS = [
  { path: '/get-started', h1: 'Get started.', submit: 'Send my request', prefix: 'cf', problems: '6 problems to fix' },
  { path: '/quote', h1: 'Get a quote.', submit: 'Get my quote', prefix: 'qf', problems: '7 problems to fix' },
] as const;
const OFFLINE = "We can't reach our booking system right now. You can still browse; please try again later.";
// The page banner (OfflineBanner): true whether or not the edge holds a snapshot, with the address linked. The forms print the short sentence above in their own slots.
const BANNER =
  "We can't reach our booking system right now. You can still browse and send us a consultation request, and we'll answer once it's back. Other requests may not go through, so please try again later, or email us at jackson@actionjacksoninstalls.com.";

const summary = (page: Page) => page.locator('.summary');
const alertRegion = (page: Page) => page.locator('aj-form-status [role="alert"]');

// Opens a form and waits until the app has switched it on (the button is disabled in the prerendered page).
async function openForm(page: Page, form: (typeof FORMS)[number]): Promise<void> {
  await page.goto(pageUrl(HOST, form.path));
  await expect(page.getByRole('button', { name: form.submit })).toBeEnabled({ timeout: 15_000 });
}

// A valid vehicle, one service and the contact: what both forms need (the quote also needs who supplies the parts).
async function fillValid(page: Page, prefix: string): Promise<void> {
  await page.locator(`#${prefix}-year`).fill('2019');
  await page.locator(`#${prefix}-make`).fill('Honda');
  await page.locator(`#${prefix}-model`).fill('Civic');
  await page.locator(`#${prefix}-service-0`).check();
  await page.locator(`#${prefix}-name`).fill('Ada Lovelace');
  await page.locator(`#${prefix}-email`).fill('ada@example.com');
}

test.describe('the car forms, before the API is needed', () => {
  for (const form of FORMS) {
    test.describe(form.path, () => {
      test('is in the prerendered page with its button off, and with JavaScript off nothing can be sent', async ({ browser }) => {
        const context = await browser.newContext({ javaScriptEnabled: false });
        try {
          const page = await context.newPage();
          const sent: string[] = [];
          page.on('request', (request) => {
            if (request.method() !== 'GET') {
              sent.push(`${request.method()} ${request.url()}`);
            }
          });
          await page.goto(pageUrl(HOST, form.path));
          await expect(page.getByRole('heading', { level: 1 })).toHaveText(form.h1);
          await expect(page.locator('form.cform')).toHaveAttribute('method', 'post');
          await expect(page.getByRole('button', { name: form.submit })).toBeDisabled();
          await expect(page.locator('.cf-wait')).toContainText('needs JavaScript');
          await expect(page.locator('.cf-wait a[href^="mailto:"]')).toBeVisible();
          // Enter in a field submits nothing: a disabled submit button blocks it, so no GET puts the email in the URL.
          await page.locator(`#${form.prefix}-email`).fill('someone@example.com');
          await page.keyboard.press('Enter');
          await page.waitForTimeout(500);
          expect(page.url()).toBe(pageUrl(HOST, form.path));
          expect(sent).toEqual([]);
        } finally {
          await context.close();
        }
      });

      test('an empty submit lists what is missing, focuses the summary, marks the fields and sends nothing', async ({ page, watched }) => {
        const api: string[] = [];
        page.on('request', (request) => {
          if (new URL(request.url()).pathname.startsWith('/api/') && !isBeacon(new URL(request.url()).pathname)) {
            api.push(request.url());
          }
        });
        await openForm(page, form);
        await expect(page.locator('.cf-wait')).toHaveCount(0);
        await page.getByRole('button', { name: form.submit }).click();
        await expect(summary(page)).toBeFocused();
        await expect(summary(page).getByRole('heading', { level: 2 })).toHaveText(form.problems);
        await expect(page.locator(`#${form.prefix}-name-error`)).toHaveText('Error: Enter your name.');
        await expect(page.locator(`#${form.prefix}-name`)).toHaveAttribute('aria-invalid', 'true');
        await expect(page.locator(`#${form.prefix}-phone`)).not.toHaveAttribute('aria-invalid', 'true');
        // A link takes the keyboard to its field, and a group's link to its first box.
        await summary(page).getByRole('link', { name: /^Email/ }).click();
        await expect(page.locator(`#${form.prefix}-email`)).toBeFocused();
        await summary(page).getByRole('link', { name: /^Services/ }).click();
        await expect(page.locator(`#${form.prefix}-service-0`)).toBeFocused();
        expect(api).toEqual([]);
        expect(await watched.problems()).toEqual([]);
      });

      test('keeps the trap field out of reach: not focusable, not announced, off screen and not display: none', async ({ page }) => {
        await openForm(page, form);
        await expect(page.getByRole('textbox', { name: 'Leave this field blank' })).toHaveCount(0);
        await expect(page.locator('.cf-trap')).toHaveAttribute('aria-hidden', 'true');
        await expect(page.locator(`#${form.prefix}-honeypot`)).toHaveAttribute('tabindex', '-1');
        const box = await page.locator(`#${form.prefix}-honeypot`).boundingBox();
        expect(box).not.toBeNull();
        expect(box!.x + box!.width).toBeLessThan(0);
        expect(await page.locator(`#${form.prefix}-honeypot`).evaluate((el) => getComputedStyle(el).display)).not.toBe('none');
      });

      for (const [width, height] of [
        [320, 640],
        [640, 800],
      ] as const) {
        test(`has no horizontal scroll at ${width}px wide with the errors showing, and its choices wrap beside their boxes`, async ({ page }) => {
          await page.setViewportSize({ width, height });
          await openForm(page, form);
          await page.getByRole('button', { name: form.submit }).click();
          await expect(summary(page)).toBeVisible();
          const overflow = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
          expect(overflow).toBeLessThanOrEqual(0);
          // A checkbox or radio and its label are on one line: the box is at the start of the first line of its text.
          const misplaced = await page.locator('label.cf-choice').evaluateAll((labels) =>
            labels.flatMap((label) => {
              const box = label.querySelector('input')!.getBoundingClientRect();
              const text = label.querySelector('span')!.getBoundingClientRect();
              const sameLine = text.top < box.bottom && box.top < text.top + 28;
              const beside = box.right <= text.left + 1;
              return sameLine && beside ? [] : [`${label.textContent!.trim().slice(0, 30)}: ${JSON.stringify({ box: [box.left, box.top], text: [text.left, text.top] })}`];
            }),
          );
          expect(misplaced).toEqual([]);
        });
      }

      for (const width of [320, 1280]) {
        test(`axe finds no violation at ${width}px, empty and with the errors showing`, async ({ page }) => {
          await page.setViewportSize({ width, height: width === 320 ? 640 : 800 });
          await openForm(page, form);
          await hydrated(page);
          expect(await axeViolations(page)).toEqual([]);
          await page.getByRole('button', { name: form.submit }).click();
          await expect(summary(page)).toBeFocused();
          expect(await axeViolations(page)).toEqual([]);
        });
      }

      for (const [name, size] of [
        ['desktop', { width: 1440, height: 900 }],
        ['mobile', { width: 390, height: 844 }],
      ] as const) {
        test(`every piece of text meets AAA against what is drawn behind it, with the errors and the offline notice showing, ${name}`, async ({ page, browser }) => {
          test.setTimeout(120_000);
          await page.setViewportSize(size);
          await openForm(page, form);
          await page.getByRole('button', { name: form.submit }).click();
          await expect(summary(page)).toBeFocused();
          await settled(page);
          expect(await contrastFailures(page, browser)).toEqual([]);

          // The offline state: the form is valid, and the API cannot be reached.
          await fillValid(page, form.prefix);
          if (form.path === '/quote') {
            await page.locator('#qf-equipment-0').check();
          }
          await page.getByRole('button', { name: form.submit }).click();
          await expect(alertRegion(page)).toContainText(OFFLINE);
          if (form.path === '/quote') {
            // The price panel answers on its own (after its 500 ms, and the API's 503): the page is read once it has stopped changing.
            await expect(page.locator('.qf-price')).toContainText("The price can't be shown right now.");
          }
          await settled(page);
          expect(await contrastFailures(page, browser)).toEqual([]);
        });
      }
    });
  }

  test('the consultation form says the API is down, in the form and in the frame, keeps every value, and can be sent again', async ({ page, watched }) => {
    const api: string[] = [];
    page.on('request', (request) => {
      const url = new URL(request.url());
      if (url.pathname.startsWith('/api/') && !isBeacon(url.pathname)) {
        api.push(`${request.method()} ${url.pathname}`);
      }
    });
    await openForm(page, FORMS[0]);
    await fillValid(page, 'cf');
    await page.locator('#cf-trim').fill('EX-L');
    const send = page.getByRole('button', { name: 'Send my request' });
    await send.click();
    await expect(alertRegion(page)).toContainText(OFFLINE);
    await expect(page.locator('aj-offline-banner [role="status"]')).toHaveText(BANNER);
    await expect(page.locator('#cf-name')).toHaveValue('Ada Lovelace');
    await expect(page.locator('#cf-year')).toHaveValue('2019');
    await expect(page.locator('#cf-trim')).toHaveValue('EX-L');
    await expect(page.locator('#cf-service-0')).toBeChecked();
    await expect(send).toBeEnabled();
    // Sent again, it asks again: the form was not locked by the failure, and a double click sends once.
    await send.dblclick();
    await expect.poll(() => api.length).toBe(2);
    await expect(alertRegion(page)).toContainText(OFFLINE);
    expect(api).toEqual(['POST /api/car/consultations', 'POST /api/car/consultations']);
    expect(await watched.problems([pageUrl(HOST, '/api/car/consultations')])).toEqual([]);
  });

  test('the quote form asks for the price once the inputs settle, says it cannot show one while the API is down (never $0), and sends once for a double click', async ({ page }) => {
    const api: string[] = [];
    page.on('request', (request) => {
      const url = new URL(request.url());
      if (url.pathname.startsWith('/api/') && !isBeacon(url.pathname)) {
        api.push(`${request.method()} ${url.pathname}`);
      }
    });
    await openForm(page, FORMS[1]);
    const panel = page.locator('.qf-price');
    await expect(panel).toContainText('Enter your vehicle, choose a service and tell us who supplies the parts to see the price.');
    await fillValid(page, 'qf');
    // No equipment answer yet: nothing is asked.
    await page.waitForTimeout(900);
    expect(api).toEqual([]);
    await page.locator('#qf-equipment-0').check();
    await expect(panel).toContainText("The price can't be shown right now.");
    await expect(panel).not.toContainText('$');
    expect(api).toEqual(['POST /api/car/quotes/calculate']);
    await expect(panel.getByRole('button', { name: 'Try again' })).toBeVisible();

    await page.getByRole('button', { name: 'Get my quote' }).dblclick();
    await expect(alertRegion(page)).toContainText(OFFLINE);
    expect(api.filter((call) => call === 'POST /api/car/quotes')).toEqual(['POST /api/car/quotes']);
  });
});

// The booking form (/book) on the API-down edge: what it is before the API is needed, its client checks, and what it says when the API
// cannot be reached. e2e/car-forms.spec.ts books an install against a real API.
const BOOK = 'Book my appointment';

async function openBook(page: Page): Promise<void> {
  await page.goto(pageUrl(HOST, '/book'));
  await expect(page.getByRole('button', { name: BOOK })).toBeEnabled({ timeout: 15_000 });
}

function trackApi(page: Page): string[] {
  const api: string[] = [];
  page.on('request', (request) => {
    const url = new URL(request.url());
    if (url.pathname.startsWith('/api/') && !isBeacon(url.pathname)) {
      api.push(`${request.method()} ${url.pathname}`);
    }
  });
  return api;
}

test.describe('the car booking form, before the API is needed', () => {
  test('is in the prerendered page with its button off, and with JavaScript off nothing can be sent', async ({ browser }) => {
    const context = await browser.newContext({ javaScriptEnabled: false });
    try {
      const page = await context.newPage();
      const sent: string[] = [];
      page.on('request', (request) => {
        if (request.method() !== 'GET') {
          sent.push(`${request.method()} ${request.url()}`);
        }
      });
      await page.goto(pageUrl(HOST, '/book'));
      await expect(page.getByRole('heading', { level: 1 })).toHaveText('Book an appointment.');
      await expect(page.locator('form.cform')).toHaveAttribute('method', 'post');
      await expect(page.getByRole('button', { name: BOOK })).toBeDisabled();
      await expect(page.locator('.cf-wait')).toContainText('needs JavaScript');
      await page.locator('#bf-email').fill('someone@example.com');
      await page.keyboard.press('Enter');
      await page.waitForTimeout(500);
      expect(page.url()).toBe(pageUrl(HOST, '/book'));
      expect(sent).toEqual([]);
    } finally {
      await context.close();
    }
  });

  test('an empty submit lists what is missing, focuses the summary and sends nothing; the trap field is out of reach', async ({ page, watched }) => {
    const api = trackApi(page);
    await openBook(page);
    await expect(page.locator('.cf-trap')).toHaveAttribute('aria-hidden', 'true');
    await expect(page.locator('#bf-honeypot')).toHaveAttribute('tabindex', '-1');
    await page.getByRole('button', { name: BOOK }).click();
    await expect(summary(page)).toBeFocused();
    await expect(summary(page).getByRole('heading', { level: 2 })).toHaveText('4 problems to fix');
    await expect(summary(page).getByRole('link')).toHaveText([
      'Quote number: Enter the 8-digit quote number.',
      'Email: Enter your email address.',
      'Appointment type: Choose a consultation or an install.',
      'Day: Choose a day.',
    ]);
    await expect(page.locator('#bf-quote-number')).toHaveAttribute('aria-invalid', 'true');
    expect(api).toEqual([]);
    expect(await watched.problems()).toEqual([]);
  });

  test('says the open times cannot be reached for a consultation, shows no day, and asks again with Try again', async ({ page }) => {
    const api = trackApi(page);
    await openBook(page);
    await page.locator('#bf-kind-0').check();
    await expect(page.locator('.bf-length')).toHaveText('A consultation takes 1 hour.');
    await expect(page.locator('.bf-slots-live')).toContainText(OFFLINE);
    await expect(page.locator('button.bf-day')).toHaveCount(0);
    await page.locator('#bf-slots-retry').click();
    await expect.poll(() => api.length).toBe(2);
    expect(api).toEqual(['GET /api/car/availability', 'GET /api/car/availability']);
  });

  test('asks the length of an install once, says it cannot be reached, and asks for no open times without it', async ({ page }) => {
    const api = trackApi(page);
    await openBook(page);
    await page.locator('#bf-kind-1').check();
    await expect(page.locator('.bf-length')).toContainText('Enter your quote number and email to see how long the install takes.');
    await page.locator('#bf-quote-number').fill('12345678');
    await page.locator('#bf-email').fill('ada@example.com');
    await expect(page.locator('.bf-length')).toContainText(OFFLINE);
    await expect(page.locator('#bf-length-retry')).toBeVisible();
    await expect(page.locator('#bf-earlier')).toHaveCount(0);
    await page.waitForTimeout(900);
    expect(api).toEqual(['POST /api/car/appointments/length']);
  });

  test('has no horizontal scroll at 320px wide with the errors showing, and its choices wrap beside their boxes', async ({ page }) => {
    await page.setViewportSize({ width: 320, height: 640 });
    await openBook(page);
    await page.locator('#bf-kind-0').check();
    await page.getByRole('button', { name: BOOK }).click();
    await expect(summary(page)).toBeVisible();
    expect(await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)).toBeLessThanOrEqual(0);
    const misplaced = await page.locator('label.cf-choice').evaluateAll((labels) =>
      labels.flatMap((label) => {
        const box = label.querySelector('input')!.getBoundingClientRect();
        const text = label.querySelector('span')!.getBoundingClientRect();
        const sameLine = text.top < box.bottom && box.top < text.top + 28;
        const beside = box.right <= text.left + 1;
        return sameLine && beside ? [] : [label.textContent!.trim().slice(0, 30)];
      }),
    );
    expect(misplaced).toEqual([]);
  });

  for (const width of [320, 1280]) {
    test(`axe finds no violation at ${width}px: empty, with the errors showing, and with each kind chosen and the API down`, async ({ page }) => {
      await page.setViewportSize({ width, height: width === 320 ? 640 : 800 });
      await openBook(page);
      await hydrated(page);
      expect(await axeViolations(page)).toEqual([]);
      await page.getByRole('button', { name: BOOK }).click();
      await expect(summary(page)).toBeFocused();
      expect(await axeViolations(page)).toEqual([]);
      await page.locator('#bf-kind-0').check();
      await expect(page.locator('.bf-slots-live')).toContainText(OFFLINE);
      expect(await axeViolations(page)).toEqual([]);
      await page.locator('#bf-kind-1').check();
      await page.locator('#bf-quote-number').fill('12345678');
      await page.locator('#bf-email').fill('ada@example.com');
      await expect(page.locator('.bf-length')).toContainText(OFFLINE);
      expect(await axeViolations(page)).toEqual([]);
    });
  }

  for (const [name, size] of [
    ['desktop', { width: 1440, height: 900 }],
    ['mobile', { width: 390, height: 844 }],
  ] as const) {
    test(`every piece of text meets AAA against what is drawn behind it, with the errors, the consultation and the install offline, ${name}`, async ({ page, browser }) => {
      test.setTimeout(120_000);
      await page.setViewportSize(size);
      await openBook(page);
      await page.getByRole('button', { name: BOOK }).click();
      await expect(summary(page)).toBeFocused();
      await settled(page);
      expect(await contrastFailures(page, browser)).toEqual([]);

      await page.locator('#bf-kind-0').check();
      await expect(page.locator('.bf-slots-live')).toContainText(OFFLINE);
      await settled(page);
      expect(await contrastFailures(page, browser)).toEqual([]);

      await page.locator('#bf-kind-1').check();
      await page.locator('#bf-quote-number').fill('12345678');
      await page.locator('#bf-email').fill('ada@example.com');
      await expect(page.locator('.bf-length')).toContainText(OFFLINE);
      await settled(page);
      expect(await contrastFailures(page, browser)).toEqual([]);
    });
  }
});
