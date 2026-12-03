// The dev site's portfolio pages, opened through the real edge by Host name dev.localhost. What each page must show is written
// out here on purpose, not imported from the app.
import { contrastFailures, settled } from './contrast-audit';
import { SITES, edgeOrigin, isBeacon, pageUrl } from './sites';
import { expect, test } from './fixtures';
import { axeViolations, hydrated } from './lan-helpers';

const HOST = 'dev.localhost';
const PRODUCTION = 'dev.actionjacksoninstalls.com';
const SUFFIX = 'Action Jackson Developer Portfolio';

interface Route {
  readonly path: string;
  readonly h1: string;
  readonly title: string;
}

// slug, title, and whether the code is private (no GitHub link at all).
const PROJECTS = [
  ['jobscraper', 'JobScraper', true],
  ['terptracker', 'TerpTracker', false],
  ['action-jackson-installs', 'Action Jackson Installs', false],
  ['cloudflare-tunnel-manager', 'Cloudflare Tunnel Manager', false],
  ['repo-manager', 'Repo Manager', false],
  ['developer-portfolio', 'Developer Portfolio', false],
  ['calendarbuddy', 'CalendarBuddy', true],
  ['assigner', 'ASSigner', true],
  ['browseshield', 'BrowseShield', false],
  ['maybemap', 'MaybeMap', false],
  ['pokedex', 'Pokedex', false],
  ['debt-calculator', 'DebtCalculator', false],
  ['obdcracker', 'OBDCracker', false],
  ['techavailfeed', 'TechAvailFeed', false],
] as const;

// The four featured projects, in the order Jackson chose: the home page gives them a row each and links to them, and to no other.
const HIGHLIGHTED = ['browseshield', 'calendarbuddy', 'obdcracker', 'techavailfeed'] as const;

const ROUTES: readonly Route[] = [
  { path: '/', h1: 'Jackson Keithley', title: `Home · ${SUFFIX}` },
  { path: '/projects', h1: 'Projects', title: `Projects · ${SUFFIX}` },
  ...PROJECTS.map(([slug, title]) => ({ path: `/projects/${slug}`, h1: title, title: `${title} · ${SUFFIX}` })),
  { path: '/about', h1: 'About', title: `About · ${SUFFIX}` },
  { path: '/resume', h1: 'Jackson Keithley', title: `Resume · ${SUFFIX}` },
];

// A path no route matches, and a project slug that is not one: both are the not-found page, with a 404 from the edge.
const MISSING = ['/no-such-page', '/projects/no-such-project'];

const OTHER_SITES = SITES.filter((site) => site.key !== 'dev').map((site) => site.production);

test.describe('dev pages', () => {
  for (const route of ROUTES) {
    test.describe(route.path, () => {
      test('answers 200 with its one h1, title, description, canonical and og tags, and runs clean', async ({ page, watched }) => {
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
        expect(await watched.problems()).toEqual([]);
      });

      test('makes no request to /api/ while it loads', async ({ page }) => {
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
        const names = fonts.map((url) => new URL(url).pathname.toLowerCase());
        expect(names.some((name) => name.includes('bricolage')), 'Bricolage Grotesque is requested').toBe(true);
        expect(names.some((name) => name.includes('instrument')), 'Instrument Sans is requested').toBe(true);
        // No other family of ours, and no monospace type.
        expect(names.filter((name) => ['syne', 'figtree', 'unbounded', 'outfit', 'mono', 'plex'].some((other) => name.includes(other)))).toEqual([]);
        const faces = await page.evaluate(() => [...document.fonts].filter((face) => face.status === 'loaded').map((face) => face.family.replace(/"/g, '')));
        expect(faces).toEqual(expect.arrayContaining(['Bricolage Grotesque', 'Instrument Sans']));
        expect(faces.sort()).toEqual(['Bricolage Grotesque', 'Instrument Sans']);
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

      test('every link on it that stays on the site resolves, and none leaves for another site of ours', async ({ page, request }) => {
        await page.goto(pageUrl(HOST, route.path));
        const hrefs = await page.locator('a[href]').evaluateAll((anchors) => anchors.map((a) => (a as HTMLAnchorElement).href));
        const internal = [...new Set(hrefs.filter((href) => new URL(href).hostname === HOST).map((href) => new URL(href).pathname))];
        expect(internal).toContain('/projects');
        for (const path of internal) {
          const response = await request.get(edgeOrigin() + path, { headers: { Host: HOST } });
          expect(response.status(), path).toBe(200);
        }
        // Each site stands alone: the only links to a host of another of our sites are a project's own live site. The Action Jackson
        // Installs project's live site is the business site, so its page has that one link, written out here.
        const ours = hrefs.filter((href) => [...OTHER_SITES, 'admin.actionjacksoninstalls.com'].includes(new URL(href).hostname));
        expect(ours).toEqual(route.path === '/projects/action-jackson-installs' ? ['https://actionjacksoninstalls.com/'] : []);
      });

      test('shows its content with JavaScript off: the navigation links and the heading', async ({ browser }) => {
        const context = await browser.newContext({ javaScriptEnabled: false });
        try {
          const page = await context.newPage();
          await page.goto(pageUrl(HOST, route.path));
          await expect(page.getByRole('heading', { level: 1 })).toHaveText(route.h1);
          for (const [name, href] of [['Home', '/'], ['Projects', '/projects'], ['About', '/about'], ['Resume', '/resume']] as const) {
            await expect(page.getByRole('navigation', { name: 'Main' }).getByRole('link', { name, exact: true })).toHaveAttribute('href', href);
          }
          // The main text is in the page, not behind script: at least a paragraph or a list.
          expect(await page.locator('main p, main li').count()).toBeGreaterThan(0);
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

      for (const [name, size] of [
        ['1440', { width: 1440, height: 900 }],
        ['390', { width: 390, height: 844 }],
      ] as const) {
        test(`axe finds no violation at ${name}px`, async ({ page }) => {
          await page.setViewportSize(size);
          await page.goto(pageUrl(HOST, path));
          await expect(page.getByRole('heading', { level: 1 })).toBeVisible();
          await hydrated(page);
          expect(await axeViolations(page)).toEqual([]);
        });
      }
    });
  }

  test('a client-side navigation to an unknown project shows the not-found page, with noindex', async ({ page }) => {
    await page.goto(pageUrl(HOST));
    await hydrated(page);
    // The address changes with no page load, and the router (which listens for popstate) takes it from there: the way a visitor's
    // back button or a link the router handles gets to a path the app has no page for.
    await page.evaluate(() => {
      history.pushState(null, '', '/projects/no-such-project');
      dispatchEvent(new PopStateEvent('popstate'));
    });
    await expect(page.getByRole('heading', { level: 1 })).toHaveText('Page not found');
    await expect(page.locator('meta[name="robots"]')).toHaveAttribute('content', 'noindex');
    await expect(page.locator('link[rel="canonical"]')).toHaveCount(0);
  });

  test('the navigation marks the current page: Home on /, Projects on a project, About, Resume', async ({ page }) => {
    const current = async (path: string) => {
      await page.goto(pageUrl(HOST, path));
      return page.getByRole('navigation', { name: 'Main' }).locator('a[aria-current="page"]').allTextContents();
    };
    expect(await current('/')).toEqual(['Home']);
    expect(await current('/projects')).toEqual(['Projects']);
    expect(await current('/projects/jobscraper')).toEqual(['Projects']);
    expect(await current('/about')).toEqual(['About']);
    expect(await current('/resume')).toEqual(['Resume']);
  });

  test('the home page: the name in two lines, the intro, the two buttons, the facts, a row for each highlighted project and a link to all', async ({ page }) => {
    await page.goto(pageUrl(HOST));
    const h1 = page.getByRole('heading', { level: 1 });
    await expect(h1.locator('span')).toHaveText('Keithley');
    await expect(page.locator('main')).toContainText(
      "I build web and desktop apps, data pipelines and self-hosted infrastructure, mostly to take repetitive work off people's hands.",
    );
    const download = page.getByRole('link', { name: 'Download resume (PDF)' });
    await expect(download).toHaveAttribute('href', '/resume.pdf');
    await expect(download).toHaveAttribute('download', 'Jackson_Keithley_Resume.pdf');
    await expect(page.locator('.hero').getByRole('link', { name: 'Email me' })).toHaveAttribute('href', /^mailto:[^@\s]+@[^@\s]+$/);
    await expect(page.locator('.facts')).toContainText('Operations Automation Engineer at Socket Fiber');
    await expect(page.locator('.facts')).toContainText('University of Missouri, December 2026');
    // Each highlighted project is a row with a link to its page.
    for (const slug of HIGHLIGHTED) {
      const title = PROJECTS.find(([s]) => s === slug)![1];
      await expect(page.getByRole('link', { name: `Read about ${title}` })).toHaveAttribute('href', `/projects/${slug}`);
    }
    await expect(page.locator('article.feat')).toHaveCount(4);
    await expect(page.locator('article.feat.flip')).toHaveCount(2);
    // Only the highlighted projects are on the home page: no index of the others, and a link to all of them.
    await expect(page.locator('ul.index')).toHaveCount(0);
    await expect(page.getByRole('heading', { name: 'More projects' })).toHaveCount(0);
    const projectLinks = await page.locator('main a[href^="/projects/"]').evaluateAll((els) => els.map((el) => el.getAttribute('href')));
    expect(projectLinks.sort()).toEqual(HIGHLIGHTED.map((slug) => `/projects/${slug}`).sort());
    await expect(page.getByRole('link', { name: `See all ${PROJECTS.length} projects` })).toHaveAttribute('href', '/projects');
    // The contact block.
    await expect(page.getByRole('heading', { level: 2, name: 'Hiring for automation or full-stack work?' })).toBeVisible();
    await expect(page.locator('.contact').getByRole('link', { name: 'GitHub' })).toHaveAttribute('href', 'https://github.com/DaSonOfPoseidon');
  });

  test('the projects page groups all fourteen by kind, in order, each a link to its page', async ({ page }) => {
    await page.goto(pageUrl(HOST, '/projects'));
    await expect(page.getByRole('heading', { level: 2 })).toHaveText(['Built at work', 'Personal', 'Homelab', 'Coursework']);
    const hrefs = await page.locator('ul.index li a').evaluateAll((els) => els.map((el) => el.getAttribute('href')));
    expect([...hrefs].sort()).toEqual(PROJECTS.map(([slug]) => `/projects/${slug}`).sort());
  });

  test('a private project has no GitHub link at all, and a public one has', async ({ page }) => {
    for (const [slug, , isPrivate] of PROJECTS) {
      await page.goto(pageUrl(HOST, `/projects/${slug}`));
      const github = page.locator('a[href*="github.com"]');
      if (isPrivate) {
        await expect(github, slug).toHaveCount(0);
        expect(await page.content(), slug).not.toContain('github.com');
        await expect(page.locator('main')).toContainText('Private code');
      } else {
        await expect(github, slug).toHaveCount(1);
        await expect(github.first(), slug).toHaveAttribute('href', new RegExp(`^https://github\\.com/DaSonOfPoseidon/`));
      }
    }
  });

  test('a project page: tagline, kind and access words, features, stack, and the way back to all projects', async ({ page }) => {
    await page.goto(pageUrl(HOST, '/projects/terptracker'));
    const main = page.locator('main');
    await expect(main).toContainText('Terpene-powered strain analysis and recommendations');
    await expect(main).toContainText('Personal');
    await expect(main).toContainText('Live site and source');
    await expect(main.getByRole('link', { name: 'Visit the live site' })).toHaveAttribute('href', 'https://terps.actionjacksoninstalls.com');
    await expect(main.getByRole('heading', { name: 'What it does' })).toBeVisible();
    expect(await main.locator('ul.plain li').count()).toBeGreaterThan(0);
    await expect(main.getByRole('heading', { name: 'Built with' })).toBeVisible();
    await expect(main.getByRole('link', { name: 'All projects' })).toHaveAttribute('href', '/projects');
  });

  test('the resume page has the contact line, experience with highlights, education and certifications, and the download', async ({ page }) => {
    await page.goto(pageUrl(HOST, '/resume'));
    const main = page.locator('main');
    await expect(main).toContainText('Full-Stack Developer & Automation Engineer');
    for (const heading of ['Summary', 'Experience', 'Education', 'Skills', 'Certifications']) {
      await expect(main.getByRole('heading', { level: 2, name: heading })).toBeVisible();
    }
    await expect(main).toContainText('Operations Automation Engineer');
    await expect(main).toContainText('February 2026 to Present');
    await expect(main).toContainText('Bachelor of Science in Information Technology, University of Missouri');
    await expect(main.getByRole('link', { name: 'Download resume (PDF)' })).toHaveAttribute('href', '/resume.pdf');
  });

  test('printed, the resume is white paper with no header, footer or download button, and the condensed lists show', async ({ page }) => {
    await page.goto(pageUrl(HOST, '/resume'));
    await page.emulateMedia({ media: 'print' });
    await expect(page.locator('header.top')).toBeHidden();
    await expect(page.locator('footer')).toBeHidden();
    await expect(page.getByRole('link', { name: 'Download resume (PDF)' })).toBeHidden();
    await expect(page.locator('#skills')).toBeHidden();
    await expect(page.locator('#skills-print')).toBeVisible();
    await expect(page.locator('#projects-print')).toBeVisible();
    expect(await page.evaluate(() => getComputedStyle(document.body).backgroundColor)).toBe('rgb(255, 255, 255)');
    expect(await page.evaluate(() => getComputedStyle(document.querySelector('main p')!).color)).toBe('rgb(17, 17, 17)');
    // Screen again: the same page has them the other way round.
    await page.emulateMedia({ media: 'screen' });
    await expect(page.locator('header.top')).toBeVisible();
    await expect(page.locator('#skills')).toBeVisible();
    await expect(page.locator('#skills-print')).toBeHidden();
  });

  test('/resume.pdf is served as a PDF', async ({ request }) => {
    const response = await request.get(`${edgeOrigin()}/resume.pdf`, { headers: { Host: HOST } });
    expect(response.status()).toBe(200);
    expect(response.headers()['content-type']).toContain('application/pdf');
    const body = await response.body();
    expect(body.subarray(0, 5).toString('latin1')).toBe('%PDF-');
    expect(body.length).toBeGreaterThan(10_000);
  });

  test('the sitemap lists the pages and every project, and not the PDF or the 404 page', async ({ request }) => {
    const response = await request.get(`${edgeOrigin()}/sitemap.xml`, { headers: { Host: HOST } });
    const urls = [...(await response.text()).matchAll(/<loc>([^<]*)<\/loc>/g)].map((m) => m[1]);
    expect(urls.sort()).toEqual(ROUTES.map((route) => `https://${PRODUCTION}${route.path}`).sort());
  });

  // axe cannot judge text on a gradient or a translucent layer, so this reads the pixels behind every piece of text
  // (see contrast-audit.ts): the darkest and the lightest point behind it must both pass AAA. The page has only flat colours, so
  // this is the check that nothing sits on a tint it should not (muted text on a violet plate, say).
  for (const [name, size] of [
    ['desktop', { width: 1440, height: 900 }],
    ['mobile', { width: 390, height: 844 }],
  ] as const) {
    test(`every piece of text meets AAA against what is drawn behind it, ${name}`, async ({ page, browser }) => {
      test.setTimeout(180_000);
      await page.setViewportSize(size);
      const failures: Record<string, unknown[]> = {};
      for (const path of [...ROUTES.map((route) => route.path), ...MISSING]) {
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
