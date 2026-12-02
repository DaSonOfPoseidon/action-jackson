// The telemetry beacon of the public sites, through a real edge, on the lan site (lan.localhost): every public site gets the
// same code from the shared library (projects/shared/src/lib/telemetry), and its unit specs cover the cases (what is sent
// and when, the caps, Global Privacy Control, a fetch that omits credentials and never sendBeacon, prerender).
//
// Two edges serve the same build (playwright.config.ts), and a test is tagged in its title:
//   @down  on the API-down edge: the beacon is answered 503, and the page must show nothing of it.
//   @up    on the edge with the API: the beacon is answered 204 with no cookie.
// Headless Chromium's User-Agent says so, and the API reads such a visitor as a bot: it answers 204 and writes nothing, so
// these tests look at the request and the answer, never at the database.
//
// The beacon's rate limit is 60 a minute per client IP, which every @up test of the run shares, and every lan page that is left
// sends one. This file's @up tests send exactly 3 (a view, then the vitals, in the first; one batch in the cookie test);
// lan-forms, lan-quote and lan-book send about one each per test; the total stays far below 60 in the minute.
import type { Page } from '@playwright/test';
import { expect, test } from './fixtures';
import { axeViolations, hydrated } from './lan-helpers';
import { pageUrl } from './sites';

const HOST = 'lan.localhost';
const BEACON = pageUrl(HOST, '/api/lan/beacon');
const METRICS = ['LCP', 'INP', 'CLS', 'FCP', 'TTFB'];

const isBeaconPost = (request: { url(): string; method(): string }) => request.url() === BEACON && request.method() === 'POST';

// Makes the page send what it has queued now, as it does when it is left: a pagehide event runs the page's own listener.
const leave = (page: Page) => page.evaluate(() => window.dispatchEvent(new Event('pagehide')));

test.describe('the telemetry beacon', () => {
  test('sends a page view 10 seconds after it, then the web vitals when the page is left, with no cookie and nothing stored @up', async ({
    page,
    context,
    watched,
  }) => {
    test.setTimeout(60_000);
    const viewRequest = page.waitForRequest(isBeaconPost, { timeout: 30_000 });
    const viewAnswer = page.waitForResponse((response) => isBeaconPost(response.request()), { timeout: 30_000 });
    await page.goto(pageUrl(HOST, '/about'));
    await hydrated(page);

    const first = await viewRequest;
    // The only thing queued is the view: no referrer (the page was opened directly), the path and no query.
    expect(JSON.parse(first.postData() ?? '')).toEqual({ events: [{ type: 'view', path: '/about' }] });
    const answered = await viewAnswer;
    expect(answered.status()).toBe(204);
    expect(await answered.headerValue('set-cookie')).toBeNull();
    expect(answered.headers()['cache-control']).toContain('no-store');

    const vitalsRequest = page.waitForRequest(isBeaconPost, { timeout: 30_000 });
    const vitalsAnswer = page.waitForResponse((response) => isBeaconPost(response.request()), { timeout: 30_000 });
    await leave(page);
    const vitals = JSON.parse((await vitalsRequest).postData() ?? '') as { events: { type: string; path: string; metric: string; value: number }[] };
    expect(vitals.events.length).toBeGreaterThan(0);
    for (const event of vitals.events) {
      expect(event).toMatchObject({ type: 'vital', path: '/about' });
      expect(METRICS).toContain(event.metric);
      expect(event.value).toBeGreaterThanOrEqual(0);
    }
    expect(vitals.events.map((event) => event.metric)).toEqual(expect.arrayContaining(['FCP', 'TTFB']));
    expect((await vitalsAnswer).status()).toBe(204);

    // No cookie came back, and the page keeps nothing.
    expect(await context.cookies()).toEqual([]);
    expect(await page.evaluate(() => ({ cookie: document.cookie, local: localStorage.length, session: sessionStorage.length }))).toEqual({
      cookie: '',
      local: 0,
      session: 0,
    });
    expect(await watched.problems()).toEqual([]);
  });

  test('sends no Cookie header, even to a visitor who holds a cookie for the host @up', async ({ page, context, watched }) => {
    test.setTimeout(60_000);
    // A cookie of the host from elsewhere (a legacy site's token): navigator.sendBeacon would send it, a credentials-omit fetch does not.
    await context.addCookies([{ name: 'adminRefreshToken', value: 'legacy-token', domain: HOST, path: '/' }]);
    const document = page.waitForRequest((request) => request.url() === pageUrl(HOST, '/about'), { timeout: 30_000 });
    const beaconRequest = page.waitForRequest(isBeaconPost, { timeout: 30_000 });
    await page.goto(pageUrl(HOST, '/about'));
    await hydrated(page);
    await leave(page);

    // The cookie is really sent to the host (the page's own request carries it), and the beacon's request carries none.
    expect((await (await document).allHeaders())['cookie']).toContain('adminRefreshToken=legacy-token');
    const request = await beaconRequest;
    expect(request.headers()['cookie']).toBeUndefined();
    expect((await request.allHeaders())['cookie']).toBeUndefined();
    expect((await request.response())?.status()).toBe(204);
    expect(await watched.problems()).toEqual([]);
  });

  test('a page whose beacon is answered 503 shows nothing of it: no banner, no console error, axe clean @down', async ({ page, watched }) => {
    const answer = page.waitForResponse((response) => isBeaconPost(response.request()), { timeout: 30_000 });
    await page.goto(pageUrl(HOST, '/about'));
    await hydrated(page);
    await leave(page);
    expect((await answer).status()).toBe(503);

    // The offline banner is for a call the visitor made, never the beacon's: its live region stays empty and hidden.
    await expect(page.locator('[role="status"]')).toHaveText('');
    await expect(page.getByRole('heading', { level: 1 })).toBeVisible();
    expect(await axeViolations(page)).toEqual([]);
    expect(await watched.problems()).toEqual([]);
  });
});
