// The edge takes a consultation request and a booking in while its API is gone, and sends them when the API is back.
//
// Every test here is tagged @queue and runs in the `forms-queue` project (playwright.config.ts), after `forms-snapshot`. Its browser
// reaches the fourth edge of the run, EDGE_QUEUE_ORIGIN, which holds a snapshot of the real API and reaches the API through a forwarder with a
// control port (EDGE_QUEUE_CONTROL: scripts/web-e2e.sh and CI's `web` job start it). The two tests are one story, in order:
//   1. the forwarder is cut (POST /cut) and the spec waits until the edge answers a read from its snapshot (X-Data-As-Of: its breaker
//      is Down, which is the proof the cut worked), then a consultation and a booking are sent through the pages. Each is answered 202
//      with X-Queued: true and the page says "Request received". The booking names a quote that does not exist, so the API will refuse it
//      for good: "we have your request" is still true, because the refusal is kept for the admin (offline_refusals), not dropped;
//   2. the forwarder is restored (POST /restore), and the spec polls, as the admin, until the consultation is in the admin's list and the
//      booking in the list of refusals the API kept; then, in the admin's pages, it finds that refusal by this run's own email, opens it,
//      reads the reason and the quote number, and marks it as answered (which removes it). Nothing is waited for with a sleep: each wait
//      is on the thing it needs.
// The admin's pages run in a browser of their own (a second browser maps the host names to the edge in front of the API and its
// tunnel listener, the only one the admin's Secure cookies work on), signed in as the run's admin.
//
// Budgets (every address is one this file alone uses; the limits are the queue edge's own, 3 consultations and 5 bookings in 15 minutes
// for each client, and the API skips its own limits for what the edge replays):
//   queue edge, the browser's address   1 consultation (of 3), 1 booking (of 5), about 5 reads of the lan price list while the cut is
//                                       checked (of the 30 a minute) and 1 availability read for the booking page (of 30 a minute)
//   192.0.2.30 (tunnel listener)        1 sign-in of the shared admin account (E2E_ADMIN_PASSWORD), about 30 admin calls (of 100 in 15 minutes):
//                                       the polls (the API's reads of the two lists, one every 2 seconds at most), then the refused requests'
//                                       list (twice: opened, and again after the removal), the one request, the removal, axe at both pages
import { randomBytes } from 'node:crypto';
import { request } from 'node:http';
import { chromium, type Page } from '@playwright/test';
import { expect, test } from './fixtures';
import { axeViolations, hydrated } from './lan-helpers';
import { apiEdgeTunnelOrigin, pageUrl, queueControlOrigin, queueEdgeOrigin } from './sites';

const TOKEN = randomBytes(4).toString('hex');
// A name is letters, spaces, apostrophes and hyphens only (the edge applies the API's validator): the token as letters.
const NAME = `Queue ${[...TOKEN].map((digit) => String.fromCharCode(103 + parseInt(digit, 16))).join('')}`;
const CONSULTATION_EMAIL = `queue-consult-${TOKEN}@example.test`;
const BOOKING_EMAIL = `queue-book-${TOKEN}@example.test`;
// No quote has this number: the API refuses the booking when it is replayed (404) and keeps the refusal.
const NO_SUCH_QUOTE = '00000000';
const ADMIN_ADDRESS = '192.0.2.30';

const BANNER =
  "We can't reach our booking system right now. You can still browse and send us a consultation request, and we'll answer once it's back. Other requests may not go through, so please try again later, or email us at jackson@actionjacksoninstalls.com.";
const CONSULTATION_RECEIVED = "We have your request. Our booking system isn't answering right now, so we'll email you once it's back.";
const BOOKING_NOT_CONFIRMED =
  "This time isn't confirmed yet: our booking system isn't answering right now. We'll email you once it's back, to confirm it or to find another time.";

function required<T>(value: T | undefined, name: string): T {
  if (value === undefined) {
    throw new Error(`${name} is not set: scripts/web-e2e.sh and the CI web job set it for the queue edge`);
  }
  return value;
}

// A call to the forwarder's control port (a plain HTTP request: the Playwright request context is not the point here).
function control(path: string, method: 'GET' | 'POST'): Promise<string> {
  const origin = required(queueControlOrigin(), 'EDGE_QUEUE_CONTROL');
  return new Promise((resolve, reject) => {
    const call = request(origin + path, { method, timeout: 5_000, agent: false }, (response) => {
      const chunks: Buffer[] = [];
      response.on('data', (chunk: Buffer) => chunks.push(chunk));
      response.on('end', () => {
        const text = Buffer.concat(chunks).toString('utf8');
        return response.statusCode === 200 ? resolve(text) : reject(new Error(`${method} ${path}: ${response.statusCode} ${text}`));
      });
    });
    call.on('timeout', () => call.destroy(new Error(`${method} ${path} timed out`)));
    call.on('error', reject);
    call.end();
  });
}

// The headers of a read of the queue edge, asked the way a client reaches it (Host: lan.localhost).
function readHeaders(path: string): Promise<{ status: number; headers: Record<string, string | string[] | undefined> }> {
  const origin = required(queueEdgeOrigin(), 'EDGE_QUEUE_ORIGIN');
  return new Promise((resolve, reject) => {
    const call = request(origin + path, { headers: { Host: 'lan.localhost' }, timeout: 5_000, agent: false }, (response) => {
      response.resume();
      response.on('end', () => resolve({ status: response.statusCode ?? 0, headers: response.headers }));
    });
    call.on('timeout', () => call.destroy(new Error('timeout')));
    call.on('error', reject);
    call.end();
  });
}

const banner = (page: Page) => page.locator('aj-offline-banner [role="status"]');

test.describe.configure({ mode: 'serial' });

test.describe('a request sent while the API is gone is kept by the edge and reaches the API when it is back', () => {
  test('the edge takes a consultation and a booking in, and the pages say they are received @queue', async ({ page, watched }) => {
    test.setTimeout(120_000);
    expect(await control('/state', 'GET')).toBe('up');
    expect(await control('/cut', 'POST')).toBe('cut');
    // The proof of the cut is the edge's own: its breaker is Down once a read comes back from its snapshot (the first one may already be, the
    // connect that is refused marks it).
    await expect
      .poll(async () => (await readHeaders('/api/lan/quotes/pricing')).headers['x-data-as-of'] !== undefined, { timeout: 30_000, intervals: [1_000] })
      .toBe(true);

    // A consultation, through the page.
    await page.goto(pageUrl('lan.localhost', '/get-started'));
    await expect(page.getByRole('button', { name: 'Submit Consultation Request' })).toBeEnabled({ timeout: 15_000 });
    await hydrated(page);
    await page.getByRole('textbox', { name: 'Name', exact: true }).fill(NAME);
    await page.getByRole('textbox', { name: 'Email', exact: true }).fill(CONSULTATION_EMAIL);
    await page.getByRole('combobox', { name: 'Square footage' }).selectOption('1,500-2,500');
    await page.getByRole('checkbox', { name: 'Networking' }).check();
    const consultation = page.waitForResponse((response) => new URL(response.url()).pathname === '/api/lan/consultations');
    await page.getByRole('button', { name: 'Submit Consultation Request' }).click();
    const queued = await consultation;
    expect(queued.status(), await queued.text()).toBe(202);
    expect(queued.headers()['x-queued']).toBe('true');
    expect(queued.headers()['cache-control']).toBe('no-store');
    expect(await queued.json()).toEqual({ queued: true });

    const sent = page.locator('.cf-sent');
    await expect(sent.getByRole('heading', { level: 2 })).toHaveText('Request received');
    await expect(sent.getByRole('heading', { level: 2 })).toBeFocused();
    await expect(sent.locator('p.cf-queued')).toHaveText([CONSULTATION_RECEIVED]);
    expect(await sent.innerText()).not.toMatch(/number|reference|confirmed|booked/i);
    await expect(page.locator('form.cform')).toHaveCount(0);
    await expect(banner(page)).toHaveText(BANNER);

    // A booking of a quote that does not exist, through the page, for the first open time the snapshot offers.
    await page.goto(pageUrl('lan.localhost', '/book'));
    await expect(page.getByRole('button', { name: 'Book Appointment' })).toBeEnabled({ timeout: 15_000 });
    await hydrated(page);
    await page.getByRole('radio', { name: /^Site Survey/ }).check();
    await page.getByRole('textbox', { name: 'Quote number' }).fill(NO_SUCH_QUOTE);
    await page.getByRole('textbox', { name: 'Email on the quote' }).fill(BOOKING_EMAIL);
    await page.locator('button.bf-day').first().click();
    await page.locator('input[name="bf-time"]').first().check();
    const booking = page.waitForResponse((response) => new URL(response.url()).pathname === '/api/lan/appointments');
    await page.getByRole('button', { name: 'Book Appointment' }).click();
    const bookingQueued = await booking;
    expect(bookingQueued.status(), await bookingQueued.text()).toBe(202);
    expect(bookingQueued.headers()['x-queued']).toBe('true');
    expect(bookingQueued.headers()['cache-control']).toBe('no-store');
    const answer = (await bookingQueued.json()) as Record<string, unknown>;
    expect(Object.keys(answer)).toEqual(['queued', 'kind', 'startsAt', 'endsAt']);
    expect(answer['kind']).toBe('survey');
    expect(answer['startsAt']).toMatch(/^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}Z$/);

    const bookingSent = page.locator('.cf-sent');
    await expect(bookingSent.getByRole('heading', { level: 2 })).toHaveText('Request received');
    const paragraphs = bookingSent.locator('p.cf-queued');
    await expect(paragraphs).toHaveCount(2);
    await expect(paragraphs.nth(0)).toHaveText(/^We have your booking request for Site Survey, .+ Central Time\.$/);
    await expect(paragraphs.nth(1)).toHaveText(BOOKING_NOT_CONFIRMED);
    expect(await bookingSent.innerText()).not.toMatch(/reference|booked\b|\d{8}/i);
    await expect(banner(page)).toHaveText(BANNER);
    expect((await watched.problems()).filter((problem) => !/status of 503/.test(problem))).toEqual([]);
  });

  test('when the API is back the consultation is in the admin\'s list, and the refused booking is in the refused requests, where the admin answers it @queue', async () => {
    test.setTimeout(180_000);
    expect(await control('/restore', 'POST')).toBe('up');

    // The admin, in a browser whose host names go to the edge in front of the API (its tunnel listener, which tells the API the request
    // came over https). The address is this file's own, so no other test's budget is touched.
    const tunnel = required(apiEdgeTunnelOrigin(), 'EDGE_API_TUNNEL_ORIGIN');
    const password = required(process.env['E2E_ADMIN_PASSWORD'], 'E2E_ADMIN_PASSWORD');
    const hostPort = new URL(tunnel).host;
    const browser = await chromium.launch({ args: [`--host-resolver-rules=MAP *.localhost ${hostPort},MAP localhost ${hostPort}`] });
    try {
      const context = await browser.newContext({ extraHTTPHeaders: { 'CF-Connecting-IP': ADMIN_ADDRESS } });
      const page = await context.newPage();
      await page.goto(pageUrl('admin.localhost', '/login'));
      await hydrated(page);
      const signedIn = page.waitForResponse((response) => new URL(response.url()).pathname === '/api/admin/auth/login' && response.request().method() === 'POST');
      await page.getByLabel('Email').fill('e2e-admin@example.test');
      await page.getByLabel('Password').fill(password);
      await page.getByRole('button', { name: 'Sign in', exact: true }).click();
      expect((await signedIn).ok()).toBe(true);

      const read = (path: string) =>
        page.evaluate(async (target) => {
          const response = await fetch(target);
          return { status: response.status, body: (await response.json()) as { items: Record<string, unknown>[] } };
        }, path);

      // The consultation: the API made a request of it, with the name the visitor typed.
      await expect
        .poll(async () => (await read(`/api/admin/consultations?q=${encodeURIComponent(CONSULTATION_EMAIL)}`)).body.items.length, {
          timeout: 120_000,
          intervals: [2_000],
        })
        .toBe(1);
      const consultations = (await read(`/api/admin/consultations?q=${encodeURIComponent(CONSULTATION_EMAIL)}`)).body.items;
      expect(consultations[0]).toMatchObject({ site: 'lan', name: NAME, email: CONSULTATION_EMAIL });

      // The booking: refused for good (no such quote) and kept, with what the visitor sent, for the admin to answer by hand.
      await expect
        .poll(
          async () => (await read('/api/admin/offline-refusals')).body.items.filter((item) => item['email'] === BOOKING_EMAIL).length,
          { timeout: 120_000, intervals: [2_000] },
        )
        .toBe(1);
      const refusals = (await read('/api/admin/offline-refusals')).body.items.filter((item) => item['email'] === BOOKING_EMAIL);
      expect(refusals[0]).toMatchObject({ site: 'lan', kind: 'booking', status: 404, email: BOOKING_EMAIL });
      // The consultation was taken, not refused: it is not in the list of refusals.
      expect((await read('/api/admin/offline-refusals')).body.items.filter((item) => item['email'] === CONSULTATION_EMAIL)).toEqual([]);

      // The admin's page of refused requests: the row of this run's booking, found by its own email (never by a count: other runs and the
      // tests of other files may have refusals too).
      await page.goto(pageUrl('admin.localhost', '/refused-requests'));
      await hydrated(page);
      await expect(page.getByRole('heading', { level: 1 })).toHaveText('Refused requests');
      const row = page.locator('tbody tr', { hasText: BOOKING_EMAIL });
      await expect(row).toHaveCount(1);
      await expect(row).toContainText('Booking request');
      expect(await axeViolations(page)).toEqual([]);

      // Its page: who, why (the API's own words for the refusal) and what was asked for, with the quote number in words.
      await row.getByRole('link', { name: BOOKING_EMAIL }).click();
      await expect(page.getByRole('heading', { level: 1 })).toHaveText(BOOKING_EMAIL);
      await expect(page.locator('[aria-labelledby="why-title"]')).toContainText(String(refusals[0]['title']));
      const asked = page.locator('[aria-labelledby="asked-title"]');
      await expect(asked.locator('dt', { hasText: 'Quote number' })).toHaveCount(1);
      await expect(asked.locator('dd', { hasText: NO_SUCH_QUOTE })).toHaveCount(1);
      await expect(asked.getByRole('link', { name: `Find quote ${NO_SUCH_QUOTE}` })).toHaveAttribute('href', `/quotes?site=lan&q=${NO_SUCH_QUOTE}`);
      await page.getByText('The request as it was sent').click();
      await expect(page.locator('details pre')).toContainText(BOOKING_EMAIL);
      expect(await axeViolations(page)).toEqual([]);

      // Marking it as answered asks twice, removes it, and goes back to the list, where this run's row is gone.
      await page.getByRole('button', { name: 'Mark as answered' }).click();
      await page.getByRole('button', { name: 'Yes, remove it' }).click();
      await expect(page).toHaveURL(pageUrl('admin.localhost', '/refused-requests'));
      await expect(page.getByRole('heading', { level: 1 })).toHaveText('Refused requests');
      await expect(page.getByText('Loading refused requests…')).toHaveCount(0);
      await expect(page.locator('tbody tr', { hasText: BOOKING_EMAIL })).toHaveCount(0);
      expect((await read('/api/admin/offline-refusals')).body.items.filter((item) => item['email'] === BOOKING_EMAIL)).toEqual([]);
    } finally {
      await browser.close();
    }
  });
});
