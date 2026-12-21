// The four pages that show a price or open times, opened through an edge that holds a snapshot while its API is gone.
//
// Every test here is tagged @snapshot and runs in the `forms-snapshot` project (playwright.config.ts), whose browser reaches the third
// edge of the run, EDGE_SNAPSHOT_ORIGIN. scripts/web-e2e.sh and CI's `web` job start it behind a forwarder to the real API, wait until
// it has taken a snapshot (its own log line), stop the forwarder, and wait until it answers a read with X-Data-As-Of: so the five public
// reads of the edge come from its snapshot (the fresh database has the seeded lan opening hours and catalog, no car catalog and no
// vehicle price), and a quote is the edge's 503 (a booking is taken in: it needs the snapshot's open times). The pages say so, and say when the data is from.
//
// The edge limits its offline answers per client IP, 30 a minute for `catalog-read` (availability and the lan price list) and 30 a minute
// for `quote-calculate`, and this edge's budget is its own: no other spec uses it. This file's tests and the global setup, which are
// all one address (the Playwright container, or the runner), make (the edge has a database, so it takes the lan booking the second test
// sends in: 1 of the 5 bookings it allows each client in 15 minutes, and it is never sent on, since this edge's API is gone for good):
//   catalog-read     the global setup's probe of the lan price list (1), the lan booking page's availability (1) and the car booking
//                    page's (1): 3 of 30 a minute
//   quote-calculate  the lan quote page's price (1) and the car quote page's (1): 2 of 30 a minute
// Each page also sends a beacon, which the edge answers 503 (not a read it serves): not in either budget.
import type { Page } from '@playwright/test';
import { contrastFailures, scrollToTop, settled } from './contrast-audit';
import { expect, test } from './fixtures';
import { axeViolations, hydrated } from './lan-helpers';
import { pageUrl } from './sites';

const BANNER =
  "We can't reach our booking system right now. You can still browse and send us a consultation request, and we'll answer once it's back. Other requests may not go through, so please try again later, or email us at jackson@actionjacksoninstalls.com.";
const BECAUSE = "because our booking system wasn't answering when we checked.";

// The edge writes the snapshot's instant as UTC ISO 8601 with 7 fraction digits and a Z.
const AS_OF = /^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d{1,7})?Z$/;

// The instant as a customer reads it, written here from Intl's parts and not by the app's own formatter: Chicago, "Central Time".
function central(header: string): string {
  const instant = new Date(header.replace(/(\.\d{3})\d*Z$/, '$1Z'));
  const zone = 'America/Chicago';
  const date = new Intl.DateTimeFormat('en-US', { timeZone: zone, weekday: 'long', year: 'numeric', month: 'long', day: 'numeric' }).format(instant);
  const parts = new Intl.DateTimeFormat('en-US', { timeZone: zone, hour: 'numeric', minute: '2-digit', hour12: true }).formatToParts(instant);
  const part = (type: string): string => parts.find((p) => p.type === type)!.value;
  return `${date} at ${part('hour')}:${part('minute')} ${part('dayPeriod')} Central Time`;
}

// Starts waiting for the answer to a read of the edge, and gives its X-Data-As-Of. Call it before the action that asks.
function snapshotHeader(page: Page, pathname: string): Promise<string> {
  return page
    .waitForResponse((response) => new URL(response.url()).pathname === pathname)
    .then((response) => {
      const value = response.headers()['x-data-as-of'];
      expect(value, `X-Data-As-Of of ${pathname}`).toMatch(AS_OF);
      expect(response.status()).toBe(200);
      return value;
    });
}

// The contrast audit reads a full-page screenshot with the text boxes in page coordinates, and the header is sticky.
async function audits(page: Page, browser: import('@playwright/test').Browser): Promise<void> {
  await scrollToTop(page);
  await settled(page);
  expect(await axeViolations(page)).toEqual([]);
  expect(await contrastFailures(page, browser)).toEqual([]);
}

async function bannerIsOn(page: Page): Promise<void> {
  const banner = page.locator('aj-offline-banner [role="status"]');
  await expect(banner).toHaveText(BANNER);
  await expect(banner.locator('a')).toHaveAttribute('href', 'mailto:jackson@actionjacksoninstalls.com');
}

test.describe('pages that show data from the edge\'s snapshot', () => {
  test('the lan quote shows a price with the time of its snapshot, and the banner @snapshot', async ({ page, browser, watched }) => {
    await page.goto(pageUrl('lan.localhost', '/quote'));
    await expect(page.getByRole('button', { name: 'Get My Quote' })).toBeEnabled({ timeout: 15_000 });
    await hydrated(page);
    await page.getByRole('radio', { name: /^Drops Only/ }).check();
    const header = snapshotHeader(page, '/api/lan/quotes/calculate');
    await page.getByRole('textbox', { name: 'Cat6 runs' }).fill('2');
    const when = central(await header);

    const price = page.locator('.qf-price');
    // A real price from the seeded catalog, formatted by the page: a dollar amount, never $0.00.
    await expect(price.locator('[data-row="total"] dd')).toHaveText(/^\$(?!0\.00$)\d[\d,]*\.\d{2}$/);
    await expect(price.locator('.qf-price-asof')).toHaveText(`These prices are from our last update, ${when}, ${BECAUSE}`);
    await bannerIsOn(page);
    await audits(page, browser);
    expect((await watched.problems()).filter((problem) => !/status of 503/.test(problem))).toEqual([]);
  });

  test('the lan booking page lists open times with the time of its snapshot, and a submit is taken in by the edge @snapshot', async ({ page, browser }) => {
    await page.goto(pageUrl('lan.localhost', '/book'));
    await expect(page.getByRole('button', { name: 'Book Appointment' })).toBeEnabled({ timeout: 15_000 });
    await hydrated(page);
    const header = snapshotHeader(page, '/api/lan/availability');
    await page.getByRole('radio', { name: /^Site Survey/ }).check();
    const when = central(await header);

    await expect(page.locator('button.bf-day').first()).toBeVisible();
    await expect(page.locator('.bf-slots-note')).toHaveText(`These open times are from our last update, ${when}, ${BECAUSE}`);
    await bannerIsOn(page);
    await audits(page, browser);

    // The booking itself is not an offline read: the edge has a database and a usable snapshot, so it takes the request in (a 202) and the
    // page says it is received and not confirmed. (The edge's API is gone for good, so it is never sent on; e2e/offline-queue.spec.ts runs the
    // whole way.)
    await page.getByRole('textbox', { name: 'Quote number' }).fill('12345678');
    await page.getByRole('textbox', { name: 'Email on the quote' }).fill('ada@example.com');
    await page.locator('button.bf-day').first().click();
    await page.locator('input[name="bf-time"]').first().check();
    await page.getByRole('button', { name: 'Book Appointment' }).click();
    const sent = page.locator('.cf-sent');
    await expect(sent.getByRole('heading', { level: 2 })).toHaveText('Request received');
    await expect(sent.locator('p.cf-queued')).toHaveCount(2);
    await bannerIsOn(page);
    expect(page.url()).toBe(pageUrl('lan.localhost', '/book'));
  });

  test('the car quote says it is a request we price, and the time of the snapshot that said so @snapshot', async ({ page, browser }) => {
    await page.goto(pageUrl('car.localhost', '/quote'));
    await expect(page.getByRole('button', { name: 'Get my quote' })).toBeEnabled({ timeout: 15_000 });
    const header = snapshotHeader(page, '/api/car/quotes/calculate');
    await page.locator('#qf-year').fill('2019');
    await page.locator('#qf-make').fill('Honda');
    await page.locator('#qf-model').fill('Civic');
    await page.locator('#qf-service-0').check();
    await page.locator('#qf-equipment-0').check();
    const when = central(await header);

    const price = page.locator('.qf-price');
    // The fresh database has no vehicle price, so the answer is a request: no amount, the sentence of a request, and the note.
    await expect(price).toContainText('This one comes to us as a request, and we price it.');
    await expect(price).not.toContainText('$');
    await expect(price.locator('.qf-price-asof')).toHaveText(`This answer is from our last update, ${when}, ${BECAUSE}`);
    await bannerIsOn(page);
    await audits(page, browser);
  });

  test('the car booking page lists a consultation\'s open times with the time of its snapshot @snapshot', async ({ page, browser }) => {
    await page.goto(pageUrl('car.localhost', '/book'));
    await expect(page.getByRole('button', { name: 'Book my appointment' })).toBeEnabled({ timeout: 15_000 });
    const header = snapshotHeader(page, '/api/car/availability');
    await page.locator('#bf-kind-0').check();
    const when = central(await header);

    await expect(page.locator('button.bf-day').first()).toBeVisible();
    await expect(page.locator('.bf-slots-note')).toHaveText(`These open times are from our last update, ${when}, ${BECAUSE}`);
    await bannerIsOn(page);
    await audits(page, browser);
  });
});
