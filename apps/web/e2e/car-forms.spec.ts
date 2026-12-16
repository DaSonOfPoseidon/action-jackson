// The car consultation form (/get-started), quote form (/quote) and booking form (/book) against the real API.
//
// Every test here is tagged @up and runs in the `car-forms-up` project, whose browser reaches the edge's TUNNEL listener
// (EDGE_API_TUNNEL_ORIGIN, port 8081 in scripts/web-e2e.sh, 8091 in CI) of the edge with the API behind it, as e2e/admin.spec.ts
// does. The API's limits are per client IP, and the lan @up blocks (lan-forms, lan-quote, lan-book, lan-beacon) use up the budget of
// the one address every other request of the run comes from, so the car forms must not share it: the tunnel listener takes one bare
// CF-Connecting-IP as the client IP, and each test here sets an address of its own (TEST-NET-2, 198.51.100.0/24; admin.spec.ts
// uses TEST-NET-1, 192.0.2.0/24, and no other spec uses either). The tests share nothing and may run in parallel. The budget of
// each address (a consultation and a quote create: 3 per 15 minutes; calculate: 30 a minute; the beacon: 60 a minute):
//   198.51.100.11  consultation: 2 posts (a 400 for a phone number the API refuses, then a 201): 2 of the 3 per 15 minutes. Its
//                  email is its own, so the 10 minute cooldown per email never meets another test.
//   198.51.100.12  quote: 3 calculate calls (of 30 a minute: one per settled change), 2 creates (a 400 for the same phone, then a
//                  201): 2 of the 3 per 15 minutes. The fresh database has no vehicle price, so every quote is a request, not priced:
//                  the priced path is covered by the unit specs (the API's own tests cover its matching).
//   198.51.100.13  booking: a quote form create (1 of the 3 per 15 minutes) with its calculate calls (about 2 of the 30 a minute), then
//                  the booking page twice: 3 length calls (one on each visit, and one again after the refused booking) and 3 availability reads
//                  (the first visit's, the second visit's, and one again after the refused booking), 6 of the 30 a minute that the two
//                  share, and 2 booking posts (a 201, then the same quote again, a 409): 2 of the 5 per 15 minutes. The fresh database has no vehicle price and no car install time of its own,
//                  so the length is the contract's default for the one service.
//   198.51.100.14  queued: a consultation and a booking answered by the test itself (page.route, a 202 with X-Queued, as the edge will while the PC is
//                  down), so no POST reaches the API: 0 of the 3 and 0 of the 5. The booking's open times are routed too: no availability read.
// Each page also sends a few beacons (1 to 3 of the 60 a minute). No vehicle price is made here: the admin vehicle price test
// makes entries of a make of its own, and the car catalog is empty, so this spec neither seeds nor depends on either.
import type { Page } from '@playwright/test';
import { contrastFailures, settled } from './contrast-audit';
import { expect, test } from './fixtures';
import { axeViolations } from './lan-helpers';
import { isBeacon, pageUrl } from './sites';

const HOST = 'car.localhost';
// One email for each test: the API asks for 10 minutes between two requests of one email.
const unique = () => `e2e-car-${Date.now().toString(36)}${Math.random().toString(36).slice(2, 8)}@example.com`;

// The calls the page makes to the API, as "METHOD /path" with the JSON body of a POST.
function trackApi(page: Page): { call: string; body: unknown }[] {
  const calls: { call: string; body: unknown }[] = [];
  page.on('request', (request) => {
    const url = new URL(request.url());
    if (url.pathname.startsWith('/api/') && !isBeacon(url.pathname)) {
      calls.push({ call: `${request.method()} ${url.pathname}`, body: request.method() === 'POST' ? request.postDataJSON() : null });
    }
  });
  return calls;
}

async function open(page: Page, path: string, submit: string): Promise<void> {
  await page.goto(pageUrl(HOST, path));
  await expect(page.getByRole('button', { name: submit })).toBeEnabled({ timeout: 15_000 });
}

async function fillContact(page: Page, prefix: string, email: string, phone: string): Promise<void> {
  await page.locator(`#${prefix}-name`).fill('Ada Lovelace');
  await page.locator(`#${prefix}-email`).fill(email);
  await page.locator(`#${prefix}-phone`).fill(phone);
}

async function fillVehicle(page: Page, prefix: string): Promise<void> {
  await page.locator(`#${prefix}-year`).fill('2019');
  await page.locator(`#${prefix}-make`).fill('Honda');
  await page.locator(`#${prefix}-model`).fill('Civic');
  await page.locator(`#${prefix}-service-0`).check();
}

const summary = (page: Page) => page.locator('.summary');

test.describe('the car forms against the real API', () => {
  test('the consultation form shows a server-only error on its field and keeps every value (400), then shows its eight-digit number (201) @up', async ({
    page,
    browser,
    watched,
  }) => {
    test.setTimeout(120_000);
    await page.context().setExtraHTTPHeaders({ 'CF-Connecting-IP': '198.51.100.11' });
    const calls = trackApi(page);
    const email = unique();
    await open(page, '/get-started', 'Send my request');
    await fillVehicle(page, 'cf');
    await fillContact(page, 'cf', email, 'abc1234');
    await page.getByRole('button', { name: 'Send my request' }).click();

    // The phone format is the API's rule: the client sent it, the 400 came back, and it sits on the phone field.
    await expect(page.locator('#cf-phone-error')).toContainText('Please enter a valid phone number.');
    await expect(page.locator('#cf-phone')).toHaveAttribute('aria-invalid', 'true');
    await expect(summary(page)).toBeFocused();
    await expect(summary(page).getByRole('link')).toHaveText(['Phone: Please enter a valid phone number.']);
    await expect(page.locator('#cf-name')).toHaveValue('Ada Lovelace');
    await expect(page.locator('#cf-email')).toHaveValue(email);
    await expect(page.locator('#cf-phone')).toHaveValue('abc1234');
    await expect(page.locator('#cf-year')).toHaveValue('2019');
    await expect(page.locator('#cf-service-0')).toBeChecked();
    await expect(page.getByRole('button', { name: 'Send my request' })).toBeEnabled();
    // The offline banner stays empty: the API did answer.
    await expect(page.locator('aj-offline-banner [role="status"]')).toHaveText('');

    // Editing the field clears its message, and the corrected request goes through.
    await page.locator('#cf-phone').fill('(573) 555-0100');
    await expect(page.locator('#cf-phone-error')).toHaveCount(0);
    await page.getByRole('button', { name: 'Send my request' }).click();

    const sent = page.locator('.cf-sent');
    await expect(sent).toBeVisible();
    await expect(sent.getByRole('heading', { level: 2 })).toHaveText('Request received');
    await expect(sent.getByRole('heading', { level: 2 })).toBeFocused();
    await expect(sent.locator('strong')).toHaveText(/^\d{8}$/);
    // What the API does is what the page says: no time, and no claim that an email has arrived (email is off, issue #15).
    await expect(sent).toContainText("We'll look over your request and be in touch.");
    expect(await sent.innerText()).not.toMatch(/within|hours|inbox|confirmation|check your|emailed/i);
    await expect(page.locator('form.cform')).toHaveCount(0);

    expect(calls.map((c) => c.call)).toEqual(['POST /api/car/consultations', 'POST /api/car/consultations']);
    expect(calls[1].body).toEqual({
      customer: { name: 'Ada Lovelace', email, phone: '(573) 555-0100' },
      vehicle: { year: 2019, make: 'Honda', model: 'Civic' },
      interestedServices: ['car-audio'],
      honeypot: '',
    });
    expect(await watched.problems([pageUrl(HOST, '/api/car/consultations')])).toEqual([]);

    // The confirmation is a state the audits must pass too, at both widths.
    await settled(page);
    expect(await axeViolations(page)).toEqual([]);
    expect(await contrastFailures(page, browser)).toEqual([]);
    await page.setViewportSize({ width: 390, height: 844 });
    await settled(page);
    expect(await axeViolations(page)).toEqual([]);
    expect(await contrastFailures(page, browser)).toEqual([]);
  });

  test('the quote form says a vehicle that is not on the price list is a request (never $0), refuses a phone number on its field (400), and creates the quote as a request (201) @up', async ({
    page,
    browser,
    watched,
  }) => {
    test.setTimeout(120_000);
    await page.context().setExtraHTTPHeaders({ 'CF-Connecting-IP': '198.51.100.12' });
    const calls = trackApi(page);
    const email = unique();
    await open(page, '/quote', 'Get my quote');
    const panel = page.locator('.qf-price');
    await expect(panel).toContainText('Enter your vehicle, choose a service and tell us who supplies the parts to see the price.');

    await fillVehicle(page, 'qf');
    await page.locator('#qf-equipment-0').check();
    // The fresh database has no vehicle price: this one is a request, and the panel says so with no amount.
    await expect(panel).toContainText('This one comes to us as a request, and we price it.');
    await expect(panel).not.toContainText('$');
    await expect(panel).not.toContainText('always a request');
    await expect(page.locator('.qf-sum')).toHaveCount(0);

    // Parts of the customer's own: always a request, and the panel says why, in the API's rule's words.
    await page.locator('#qf-equipment-1').check();
    await expect(panel).toContainText('A quote with your own parts, or with parts you are not sure about, is always a request.');
    await expect(panel).not.toContainText('$');

    await fillContact(page, 'qf', email, 'abc1234');
    await page.getByRole('button', { name: 'Get my quote' }).click();
    await expect(page.locator('#qf-phone-error')).toContainText('Please enter a valid phone number.');
    await expect(summary(page)).toBeFocused();
    await expect(summary(page).getByRole('link')).toHaveText(['Phone: Please enter a valid phone number.']);
    await expect(page.locator('#qf-year')).toHaveValue('2019');
    await expect(page.locator('#qf-equipment-1')).toBeChecked();
    await expect(page.locator('aj-offline-banner [role="status"]')).toHaveText('');

    await page.locator('#qf-phone').fill('(573) 555-0100');
    await expect(page.locator('#qf-phone-error')).toHaveCount(0);
    await page.getByRole('button', { name: 'Get my quote' }).click();

    const sent = page.locator('.cf-sent');
    await expect(sent).toBeVisible();
    await expect(sent.getByRole('heading', { level: 2 })).toHaveText('Quote created');
    await expect(sent.getByRole('heading', { level: 2 })).toBeFocused();
    await expect(sent.locator('strong').first()).toHaveText(/^\d{8}$/);
    await expect(sent).toContainText('Keep it: you need it to book an appointment.');
    await expect(sent).toContainText('Your quote is a request. We price it, and will follow up.');
    // A request has no price: no amount, and no claim of an email or a time.
    const text = await sent.innerText();
    expect(text).not.toContain('$');
    expect(text).not.toMatch(/within|hours|inbox|confirmation|check your|emailed/i);
    await expect(page.locator('form.cform')).toHaveCount(0);

    const posts = calls.filter((c) => c.call === 'POST /api/car/quotes');
    expect(posts.map((c) => c.call)).toEqual(['POST /api/car/quotes', 'POST /api/car/quotes']);
    expect(posts[1].body).toEqual({
      customer: { name: 'Ada Lovelace', email, phone: '(573) 555-0100' },
      kind: 'car-install',
      vehicle: { year: 2019, make: 'Honda', model: 'Civic' },
      services: ['car-audio'],
      equipment: 'customer-supplies',
      honeypot: '',
    });
    // One calculate for each settled change of the body (the first answer, then the equipment changed), and none after the send.
    const calculates = calls.filter((c) => c.call === 'POST /api/car/quotes/calculate');
    expect(calculates.length).toBeGreaterThanOrEqual(2);
    expect(calculates.length).toBeLessThanOrEqual(3);
    expect(calls.every((c) => c.call.startsWith('POST /api/car/quotes'))).toBe(true);
    expect(await watched.problems([pageUrl(HOST, '/api/car/quotes')])).toEqual([]);

    await settled(page);
    expect(await axeViolations(page)).toEqual([]);
    expect(await contrastFailures(page, browser)).toEqual([]);
  });

  test('a car install quote is booked: the quote page links to /book with its number and email, the install length is asked and shown, a day and time are chosen from the open ones, the booking is a 201 with no length of its own, and booking the same quote again is a 409 @up', async ({
    page,
    browser,
    watched,
  }) => {
    test.setTimeout(180_000);
    await page.context().setExtraHTTPHeaders({ 'CF-Connecting-IP': '198.51.100.13' });
    const calls = trackApi(page);
    const email = unique();

    // The quote: a request (nothing is on the price list), whose number is what a booking needs.
    await open(page, '/quote', 'Get my quote');
    await fillVehicle(page, 'qf');
    await page.locator('#qf-equipment-0').check();
    await fillContact(page, 'qf', email, '(573) 555-0100');
    await page.getByRole('button', { name: 'Get my quote' }).click();
    const sent = page.locator('.cf-sent');
    await expect(sent.getByRole('heading', { level: 2 })).toHaveText('Quote created');
    const number = (await sent.locator('strong').first().innerText()).trim();
    expect(number).toMatch(/^\d{8}$/);

    // The link carries the number in the address and the email in the router's state, never in the address.
    const link = sent.getByRole('link', { name: 'Book an appointment' });
    await expect(link).toHaveAttribute('href', `/book?quote=${number}`);
    await link.click();
    await expect(page).toHaveURL(pageUrl(HOST, `/book?quote=${number}`));
    expect(page.url()).not.toContain(encodeURIComponent(email));
    await expect(page.locator('#bf-quote-number')).toHaveValue(number);
    await expect(page.locator('#bf-email')).toHaveValue(email);

    // An install: its length is the API's answer for the quote, shown in words, and the open times are asked for that length.
    const length = page.waitForResponse((r) => new URL(r.url()).pathname === '/api/car/appointments/length');
    await page.locator('#bf-kind-1').check();
    expect((await length).status()).toBe(200);
    await expect(page.locator('.bf-length')).toHaveText(/^This install takes about \d+ hours?( \d+ minutes)?\.$/);
    await expect(page.locator('button.bf-day').first()).toBeVisible();
    const availability = calls.filter((c) => c.call === 'GET /api/car/availability');
    expect(availability.length).toBeGreaterThan(0);

    await settled(page);
    expect(await axeViolations(page)).toEqual([]);
    expect(await contrastFailures(page, browser)).toEqual([]);

    // A day and a time from the open ones, and the booking: a 201 shown from the answer, and no length in the body.
    await page.locator('button.bf-day').first().click();
    await page.locator('input[name="bf-time"]').first().check();
    await page.getByRole('button', { name: 'Book my appointment' }).click();
    const booked = page.locator('.cf-sent');
    await expect(booked.getByRole('heading', { level: 2 })).toHaveText('Appointment booked');
    await expect(booked.locator('strong')).toHaveText(number);
    await expect(booked).toContainText('Install');
    await expect(booked).toContainText('Central Time');
    expect(await booked.innerText()).not.toMatch(/within|inbox|e-?mail|remind|confirmation|check your/i);
    const posts = calls.filter((c) => c.call === 'POST /api/car/appointments');
    expect(posts).toHaveLength(1);
    expect(Object.keys(posts[0].body as object).sort()).toEqual(['date', 'email', 'honeypot', 'kind', 'quoteNumber', 'time']);
    expect(posts[0].body).toMatchObject({ quoteNumber: number, email, kind: 'car-install' });
    await settled(page);
    expect(await axeViolations(page)).toEqual([]);
    expect(await contrastFailures(page, browser)).toEqual([]);

    // The same quote again is refused with the API's sentence, and everything typed stays.
    await page.goto(pageUrl(HOST, `/book?quote=${number}`));
    await expect(page.getByRole('button', { name: 'Book my appointment' })).toBeEnabled({ timeout: 15_000 });
    await page.locator('#bf-email').fill(email);
    await page.locator('#bf-kind-1').check();
    await expect(page.locator('.bf-length')).toContainText('This install takes about');
    await page.locator('button.bf-day').first().click();
    await page.locator('input[name="bf-time"]').first().check();
    await page.getByRole('button', { name: 'Book my appointment' }).click();
    await expect(page.locator('aj-form-status .notice')).toContainText('This quote already has an appointment.');
    await expect(page.locator('#bf-quote-number')).toHaveValue(number);
    await expect(page.locator('#bf-email')).toHaveValue(email);
    expect(await watched.problems([pageUrl(HOST, '/api/car/quotes'), pageUrl(HOST, '/api/car/appointments')])).toEqual([]);
  });
});

test.describe('the car forms when the edge queues a request (a routed 202)', () => {
  const QUEUED = { 'X-Queued': 'true', 'Cache-Control': 'no-store' };
  const BANNER_START = "We can't reach our booking system right now";

  test('the consultation form says the request is received, with no number, focuses the heading, and passes axe and contrast @up', async ({ page, browser }) => {
    test.setTimeout(120_000);
    await page.context().setExtraHTTPHeaders({ 'CF-Connecting-IP': '198.51.100.14' });
    const keys: (string | undefined)[] = [];
    await page.route('**/api/car/consultations', (route) => {
      keys.push(route.request().headers()['idempotency-key']);
      return route.fulfill({ status: 202, contentType: 'application/json', headers: QUEUED, body: '{"queued":true}' });
    });
    await open(page, '/get-started', 'Send my request');
    await fillVehicle(page, 'cf');
    await fillContact(page, 'cf', unique(), '(573) 555-0100');
    await page.getByRole('button', { name: 'Send my request' }).click();

    const sent = page.locator('.cf-sent');
    await expect(sent.getByRole('heading', { level: 2 })).toHaveText('Request received');
    await expect(sent.getByRole('heading', { level: 2 })).toBeFocused();
    await expect(sent.locator('p')).toHaveText(["We have your request. Our booking system isn't answering right now, so we'll email you once it's back."]);
    expect(await sent.innerText()).not.toMatch(/number|reference|confirmed|booked/i);
    await expect(page.locator('form.cform')).toHaveCount(0);
    expect(keys).toHaveLength(1);
    expect(keys[0]).toMatch(/^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/);
    await expect(page.locator('aj-offline-banner [role="status"]')).toContainText(BANNER_START);
    await settled(page);
    expect(await axeViolations(page)).toEqual([]);
    expect(await contrastFailures(page, browser)).toEqual([]);
  });

  test('the booking form says the request is received and the time is not confirmed, with no word of booked, and passes axe and contrast @up', async ({ page, browser }) => {
    test.setTimeout(120_000);
    await page.context().setExtraHTTPHeaders({ 'CF-Connecting-IP': '198.51.100.14' });
    // Monday 7 January 2030, from 08:00 (14:00 UTC in winter).
    await page.route('**/api/car/availability*', (route) =>
      route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify({ timeZone: 'America/Chicago', days: [{ date: '2030-01-07', starts: ['08:00', '09:00'] }] }) }),
    );
    await page.route('**/api/car/appointments', (route) =>
      route.fulfill({
        status: 202,
        contentType: 'application/json',
        headers: QUEUED,
        body: JSON.stringify({ queued: true, kind: 'car-consult', startsAt: '2030-01-07T14:00:00Z', endsAt: '2030-01-07T15:00:00Z' }),
      }),
    );
    await open(page, '/book', 'Book my appointment');
    await page.locator('#bf-quote-number').fill('12345678');
    await page.locator('#bf-email').fill(unique());
    await page.locator('#bf-kind-0').check();
    await page.locator('button.bf-day').first().click();
    await page.locator('input[name="bf-time"]').first().check();
    await page.getByRole('button', { name: 'Book my appointment' }).click();

    const sent = page.locator('.cf-sent');
    await expect(sent.getByRole('heading', { level: 2 })).toHaveText('Request received');
    await expect(sent.getByRole('heading', { level: 2 })).toBeFocused();
    await expect(sent.locator('p')).toHaveText([
      'We have your booking request for Consultation, Monday, January 7, 2030, 8:00 AM Central Time.',
      "This time isn't confirmed yet: our booking system isn't answering right now. We'll email you once it's back, to confirm it or to find another time.",
    ]);
    const text = (await sent.innerText()).replace("isn't confirmed yet", '').replace('to confirm it', '');
    expect(text).not.toMatch(/book(ed)?\b|confirm|reference|number/i);
    await expect(sent.locator('strong, dl')).toHaveCount(0);
    await expect(page.locator('form.cform')).toHaveCount(0);
    await expect(page.locator('aj-offline-banner [role="status"]')).toContainText(BANNER_START);
    await settled(page);
    expect(await axeViolations(page)).toEqual([]);
    expect(await contrastFailures(page, browser)).toEqual([]);
  });
});
