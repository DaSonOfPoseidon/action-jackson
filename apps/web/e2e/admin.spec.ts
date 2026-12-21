// The admin app's sign-in and shell, against the real API.
//
// @up tests run in the `admin-api-up` project, whose browser reaches the edge's TUNNEL listener (EDGE_API_TUNNEL_ORIGIN,
// port 8081 of the edge with the API behind it). Only that listener tells the API the request came over https, and only
// then can the API issue its Secure cookies (`__Host-aj-admin`, the antiforgery cookie): on the LAN listener a sign-in
// cannot keep a session, by design. There is no test-only https switch: the page is opened as http://admin.localhost,
// which Chromium treats as a secure context, exactly as a visitor's browser sees the edge behind the tunnel. @down tests
// run in `admin-api-down`, on the API-down edge's LAN listener.
//
// Two accounts are made by scripts/web-e2e.sh (and the CI web job) before Playwright starts, each with a per-run random
// password: the shared one (E2E_ADMIN_PASSWORD) that every test signs in as, and one for the sign-out test alone
// (E2E_ADMIN_SIGNOUT_PASSWORD). Signing out updates the account's security stamp, which ends every session of that account,
// so a test that signs out must not share its account with a test that is signed in at the same time (the tests run in
// parallel). No password is ever printed; it is sent only by the sign-in form.
//
// The API's limits are per client IP, and the tunnel listener takes one bare CF-Connecting-IP as the client IP. Each test
// sets an address of its own (TEST-NET-1, 192.0.2.0/24, which no other spec uses), so these tests share nothing with each
// other or with the lan @up blocks, and may run in parallel. The budget of each address (failed sign-ins: 3 per 15
// minutes, a fourth is a 429; admin calls: 100 per 15 minutes):
//   192.0.2.11  guard redirect: 1 session check
//   192.0.2.12  1 wrong password of the real account, and a submit that sends nothing
//   192.0.2.13  3 failed sign-ins (an email nobody has), then the 4th, which is refused before the password is read
//   192.0.2.14  1 sign-in and 1 sign-out of its own account (SIGNOUT_EMAIL), a handful of session checks
//   192.0.2.15  3 sign-ins (the three unsafe `next` values)
//   192.0.2.16  2 sign-ins (axe, at two widths)
//   192.0.2.17  1 sign-in of the shared account, then the consultation test: 1 public consultation (1 of the 3 per 15 minutes),
//               about 28 admin calls (of 100): the home counts, the list and its search, the request, two saves, reloads, axe
//   192.0.2.18  1 sign-in of the shared account, then the appointment test: 1 public lan quote (1 of the 3 per 15 minutes), 1 public
//               booking (1 of the 5), 1 availability read (of 30 a minute), about 45 admin calls (of 100): the list, the week, the
//               detail with its open starts, three saves, the availability page, one blackout date added and removed, axe. It
//               never saves the opening rules: the lan booking specs run in parallel against the same rules.
//   192.0.2.19  1 sign-in of the shared account, then the quote test: 1 public whole-home quote (1 of the 3 per 15 minutes), a
//               handful of calculate calls (of 30 a minute: one per settled change of the builder, about 6), about 38 admin calls (of
//               100): the home counts, the list and its search, the quote, its catalog, the prices, one save of its lines, one
//               move, a reload, axe. It makes no booking, and posts no other public form.
//   192.0.2.20  1 sign-in of the shared account, then the invoice test: 1 public whole-home quote (1 of the 3 per 15 minutes), a handful
//               of calculate calls (of 30 a minute: about 3), about 48 admin calls (of 100): the quote, its catalog, the price, one save of
//               its lines, one move, the invoice made from it, one move of the invoice, two payments, the lists, the home counts, axe.
//               It makes no booking, and posts no other public form.
//   192.0.2.21  1 sign-in of the shared account (a superadmin: --create-admin makes one unless told otherwise), then the catalog test:
//               no public form posted, about 55 admin calls (of 100): the settings page (read, never saved: the quote and invoice
//               tests read the $50.00 labor rate), the catalog list and its filters, two items made with a code of their own, a parts
//               list saved and edited, one price change, one turn off, two deletes, the page of an item the public quote needs, axe.
//               It never changes CAMERA-INSTALL, which the quote and invoice tests read, nor any item the public quote needs.
//   192.0.2.22  1 sign-in of the shared account, then the files test: 1 public whole-home quote (1 of the 3 per 15 minutes), 3 uploads
//               (of the 20 per 15 minutes: two files stored and one refused for its bytes), 1 download, about 30 admin calls (of 100):
//               the quote, its files read again after each change, one removal, axe at two widths. It needs the API's Garage
//               (scripts/web-e2e.sh and the CI web job start one), and posts no other public form.
//   192.0.2.23  1 sign-in of the shared account, then the telemetry test: 1 beacon post of the dev site (1 of the 60 a minute), about 30
//               admin calls (of 100): the visits page, asked again every 3 seconds until the view is in it (at most about 12 reads),
//               the site filter, the error list and its search, one error, axe at two widths. It posts no public form.
//   192.0.2.24  1 sign-in of the shared account, then the performance test: 1 beacon post of the dev site (1 of the 60 a minute), about 30
//               admin calls (of 100): the performance page, asked again every 3 seconds until the five samples and a request of the
//               API are in it (at most about 12 reads), the host status (1 read), axe at two widths. It posts no public form.
//   192.0.2.25  1 sign-in of the shared account, then the vehicle price test: no public form posted, about 53 admin calls (of 100): the
//               home page's counts, the vehicle price list and its filters (about 8 reads), two entries made and one refused, one save, one
//               turn off, two deletes, the pages read again, axe at two widths. It makes labor-only entries of a make of its own and no car
//               catalog item (the catalog test asserts that the car site has none, and the tests run in parallel), and never sets the car
//               labor rate (the entries then say the API's reason for not pricing, which the test reads from the API's own answer).
// The home page makes 3 more admin calls than it once did (a refused-request count of each site, and the past appointments that still
// need review), which the figures above include.
// Wrong passwords of the real account are 1 in the whole run: five in a row would lock it for 30 minutes, and any sign-in
// resets the count. The 429 test uses an unknown email so it can never lock the account everyone else signs in with.
import { readFileSync } from 'node:fs';
import type { Page } from '@playwright/test';
import { expect, test } from './fixtures';
import { axeViolations, hydrated } from './lan-helpers';
import { pageUrl } from './sites';

const HOST = 'admin.localhost';
const EMAIL = 'e2e-admin@example.test';
// The account only the sign-out test uses: ending its sessions touches nobody else.
const SIGNOUT_EMAIL = 'e2e-admin-signout@example.test';
const WRONG_CREDENTIALS = 'Email or password is incorrect.';
const TOO_MANY = 'Too many failed sign-in attempts from this IP, please try again in 15 minutes.';

const url = (path = '/') => pageUrl(HOST, path);
const api = (name: string) => url(`/api/admin/auth/${name}`);
// The answers a signed-out page is meant to get: the browser logs a console error for each 401 or 429.
const EXPECTED_FAILURES = [api('me'), api('login')];

function password(variable = 'E2E_ADMIN_PASSWORD'): string {
  const value = process.env[variable];
  if (!value) {
    throw new Error(`${variable} is not set: scripts/web-e2e.sh and the CI web job make the e2e admins and set it`);
  }
  return value;
}

// Everything this page sends carries this client address (the edge's tunnel listener passes it on to the API).
async function asClient(page: Page, address: string): Promise<void> {
  await page.context().setExtraHTTPHeaders({ 'CF-Connecting-IP': address });
}

async function fillAndSubmit(page: Page, email: string, secret: string): Promise<void> {
  await page.getByLabel('Email').fill(email);
  await page.getByLabel('Password').fill(secret);
  await page.getByRole('button', { name: 'Sign in', exact: true }).click();
}

// Signs in and waits for the API's answer to the POST, so the next attempt never starts while this one is still out (the
// page ignores a second submit then, and the budget below would not be spent as written). Returns the answer's status.
async function signInAndWait(page: Page, email: string, secret: string): Promise<number> {
  const answered = page.waitForResponse((response) => response.url() === api('login') && response.request().method() === 'POST');
  await fillAndSubmit(page, email, secret);
  return (await answered).status();
}

async function openSignIn(page: Page, path = '/login'): Promise<void> {
  await page.goto(url(path));
  await hydrated(page);
  await expect(page.getByRole('heading', { level: 1 })).toHaveText('Sign in');
}

function alertRegion(page: Page) {
  return page.locator('aj-login [role="alert"]');
}

// A consultation request of the lan site, sent the way the website's form sends it: by the browser, same-origin, so it takes the
// edge's tunnel listener like every other call of the page (the Playwright request context does not use the browser's host
// mapping). Its name carries a token, so the admin's search finds this one among whatever else the run's database holds. The page
// must already be open on the admin's host.
async function createConsultation(page: Page, name: string, email: string): Promise<string> {
  const body = {
    customer: { name, email, phone: '(555) 123-4567' },
    property: { squareFootage: '1,500-2,500', isp: 'Cox', currentIssues: ['Weak WiFi', 'Dead zones'] },
    interestedServices: ['networking', 'cameras'],
    interestedPackage: 'foundation',
  };
  const answer = await page.evaluate(async (data) => {
    const response = await fetch('/api/lan/consultations', {
      method: 'POST',
      headers: { 'content-type': 'application/json' },
      body: JSON.stringify(data),
    });
    return { status: response.status, body: (await response.json()) as { requestNumber?: string } };
  }, body);
  expect(answer.status).toBe(201);
  return answer.body.requestNumber ?? '';
}

// A whole-home quote of the lan site, sent the way the website's form sends it (by the browser, same-origin, as above). It has no
// lines and a total of 0 on purpose: the admin prices it by hand after the survey. Returns its number.
async function createWholeHomeQuote(page: Page, name: string, email: string): Promise<string> {
  const body = {
    customer: { name, email, phone: '(555) 123-4567' },
    kind: 'whole-home',
    homeInfo: {
      liabilityAcknowledged: true,
      homeAge: '1980-2000',
      stories: 2,
      atticAccess: 'Walk-in attic',
      hasMediaPanel: false,
      mediaPanelLocation: 'Garage',
      hasCrawlspaceOrBasement: true,
      address: { street: '12 Main St', city: 'Springfield', state: 'il', zip: '62704' },
    },
    wholeHome: {
      scope: { networking: true, security: true, voip: false },
      internetSpeed: '1 Gbps',
      hasOwnEquipment: false,
      networkingBrand: 'UniFi',
      securityBrand: 'Reolink',
      surveyPreference: 'day-of',
      networkingDetails: 'Three floors',
      securityDetails: 'Four cameras',
      notes: 'Call first',
    },
  };
  const answer = await page.evaluate(async (data) => {
    const response = await fetch('/api/lan/quotes', {
      method: 'POST',
      headers: { 'content-type': 'application/json' },
      body: JSON.stringify(data),
    });
    return { status: response.status, body: (await response.json()) as { quoteNumber?: string } };
  }, body);
  expect(answer.status).toBe(201);
  return answer.body.quoteNumber ?? '';
}

// Chicago's calendar day, and a day moved by whole days: the page suggests a due date this way, so the test asks the same question
// the same way (the browser and the runner may be in other zones).
function chicagoToday(): string {
  const parts = new Intl.DateTimeFormat('en-CA', { timeZone: 'America/Chicago', year: 'numeric', month: '2-digit', day: '2-digit' }).format(new Date());
  return parts;
}

function plusDays(day: string, days: number): string {
  const [year, month, date] = day.split('-').map(Number);
  return new Date(Date.UTC(year, month - 1, date + days)).toISOString().slice(0, 10);
}

test.describe('the admin sign-in against the real API', () => {
  test('a visitor with no session is sent to the sign-in page, which names the page to come back to @up', async ({ page, watched }) => {
    await asClient(page, '192.0.2.11');
    await page.goto(url('/'));

    await expect(page).toHaveURL(url('/login?next=%2F'));
    await expect(page.getByRole('heading', { level: 1 })).toHaveText('Sign in');
    await expect(page).toHaveTitle('Sign in · Action Jackson Admin');
    // An unknown path is no different: the visitor learns nothing about the admin's pages before signing in.
    await page.goto(url('/quotes/7?tab=a'));
    await expect(page).toHaveURL(url('/login?next=%2Fquotes%2F7%3Ftab%3Da'));
    expect(await watched.problems(EXPECTED_FAILURES)).toEqual([]);
  });

  test('a wrong password says the one sentence, clears the password, keeps the email and focuses the password @up', async ({ page, watched }) => {
    await asClient(page, '192.0.2.12');
    await openSignIn(page);
    await fillAndSubmit(page, EMAIL, 'not the password at all');

    await expect(alertRegion(page)).toHaveText(WRONG_CREDENTIALS);
    await expect(page.getByLabel('Password')).toHaveValue('');
    await expect(page.getByLabel('Password')).toBeFocused();
    await expect(page.getByLabel('Email')).toHaveValue(EMAIL);
    await expect(page.getByRole('button', { name: 'Sign in', exact: true })).toBeEnabled();
    await expect(page).toHaveURL(url('/login'));
    expect(await watched.problems(EXPECTED_FAILURES)).toEqual([]);
  });

  test('an empty form sends nothing and names both fields @up', async ({ page, watched }) => {
    await asClient(page, '192.0.2.12');
    const calls: string[] = [];
    page.on('request', (request) => calls.push(request.url()));
    await openSignIn(page);
    calls.length = 0;
    await page.getByRole('button', { name: 'Sign in', exact: true }).click();

    await expect(page.locator('#login-email-error')).toHaveText('Error: Enter your email address.');
    await expect(page.locator('#login-password-error')).toHaveText('Error: Enter your password.');
    await expect(page.getByLabel('Email')).toBeFocused();
    expect(calls.filter((call) => call.includes('/api/'))).toEqual([]);
    expect(await watched.problems(EXPECTED_FAILURES)).toEqual([]);
  });

  test('the fourth failed sign-in from one address is the 429 sentence, even with the right password @up', async ({ page, watched }) => {
    await asClient(page, '192.0.2.13');
    await openSignIn(page);
    for (let attempt = 1; attempt <= 3; attempt++) {
      expect(await signInAndWait(page, 'nobody@example.test', `a wrong password ${attempt}`)).toBe(401);
      await expect(alertRegion(page)).toHaveText(WRONG_CREDENTIALS);
    }

    expect(await signInAndWait(page, EMAIL, password())).toBe(429);
    await expect(alertRegion(page)).toHaveText(TOO_MANY);
    await expect(page).toHaveURL(url('/login'));
    // Compared without showing it: a failed assertion prints the values it compares.
    expect((await page.getByLabel('Password').inputValue()) === password()).toBe(true);
    expect(await watched.problems(EXPECTED_FAILURES)).toEqual([]);
  });

  test('signing in lands on next, keeps the session over a reload, and signing out ends it @up', async ({ page, watched }) => {
    await asClient(page, '192.0.2.14');
    await page.goto(url('/?from=e2e'));
    await expect(page).toHaveURL(url('/login?next=%2F%3Ffrom%3De2e'));
    await hydrated(page);
    await fillAndSubmit(page, SIGNOUT_EMAIL, password('E2E_ADMIN_SIGNOUT_PASSWORD'));

    await expect(page).toHaveURL(url('/?from=e2e'));
    await expect(page.getByRole('heading', { level: 1 })).toHaveText('Home');
    await expect(page.locator('main')).toContainText(`Signed in as ${SIGNOUT_EMAIL}.`);
    await expect(page.getByRole('navigation', { name: 'Sections' })).toBeVisible();
    await expect(page.locator('header')).toContainText(SIGNOUT_EMAIL);
    await expect(page).toHaveTitle('Home · Action Jackson Admin');

    // Chromium kept the Secure, __Host- session cookie of an https-through-the-tunnel answer on this http origin.
    const session = (await page.context().cookies()).find((cookie) => cookie.name === '__Host-aj-admin');
    expect(session).toMatchObject({ httpOnly: true, secure: true, sameSite: 'Strict', path: '/' });

    await page.reload();
    await expect(page.locator('main')).toContainText(`Signed in as ${SIGNOUT_EMAIL}.`);
    await expect(page).toHaveURL(url('/?from=e2e'));

    // Someone who is signed in has no use for the sign-in page.
    await page.goto(url('/login'));
    await expect(page).toHaveURL(url('/'));
    await expect(page.locator('main')).toContainText(`Signed in as ${SIGNOUT_EMAIL}.`);

    await hydrated(page);
    await page.getByRole('button', { name: 'Sign out' }).click();
    await expect(page).toHaveURL(url('/login'));
    await expect(page.getByRole('button', { name: 'Sign out' })).toHaveCount(0);
    expect((await page.context().cookies()).some((cookie) => cookie.name === '__Host-aj-admin')).toBe(false);

    await page.goto(url('/'));
    await expect(page).toHaveURL(url('/login?next=%2F'));
    expect(await watched.problems(EXPECTED_FAILURES)).toEqual([]);
  });

  for (const next of ['//evil.example', '/\\evil.example', 'https://evil.example/x']) {
    test(`a next of ${next} is never followed: the admin lands on / @up`, async ({ page, watched }) => {
      await asClient(page, '192.0.2.15');
      await openSignIn(page, `/login?next=${encodeURIComponent(next)}`);
      await fillAndSubmit(page, EMAIL, password());

      await expect(page).toHaveURL(url('/'));
      await expect(page.locator('main')).toContainText(`Signed in as ${EMAIL}.`);
      expect(new URL(page.url()).host).toBe(HOST);
      expect(await watched.problems(EXPECTED_FAILURES)).toEqual([]);
    });
  }

  for (const [width, height] of [
    [1280, 800],
    [375, 700],
  ]) {
    test(`axe (wcag2aaa) finds no violation at ${width}px on the sign-in page, with errors showing, and on the shell @up`, async ({ page }) => {
      await asClient(page, '192.0.2.16');
      await page.setViewportSize({ width, height });
      await openSignIn(page);
      expect(await axeViolations(page)).toEqual([]);

      await page.getByRole('button', { name: 'Sign in', exact: true }).click();
      await expect(page.locator('#login-email-error')).toBeVisible();
      expect(await axeViolations(page)).toEqual([]);

      await fillAndSubmit(page, EMAIL, password());
      await expect(page.getByRole('heading', { level: 1 })).toHaveText('Home');
      expect(await axeViolations(page)).toEqual([]);
    });
  }

  test('a consultation request is found, opened, moved, noted and reloaded, and a refused move is not offered @up', async ({ page, watched }) => {
    await asClient(page, '192.0.2.17');
    // Letters only: the API takes a name of letters, spaces, apostrophes and hyphens.
    const token = `Zq${Array.from(Date.now().toString(), (digit) => 'abcdefghij'[Number(digit)]).join('')}`;
    const name = `${token} Smith`;
    await openSignIn(page);
    const number = await createConsultation(page, name, `${token.toLowerCase()}@example.test`);
    expect(number).toMatch(/^[0-9]{8}$/);

    await page.goto(url('/consultations'));
    await expect(page).toHaveURL(url('/login?next=%2Fconsultations'));
    await hydrated(page);
    await fillAndSubmit(page, EMAIL, password());
    await expect(page).toHaveURL(url('/consultations'));
    await expect(page.getByRole('heading', { level: 1 })).toHaveText('Consultations');
    await expect(page.getByRole('navigation', { name: 'Sections' }).getByRole('link', { name: 'Consultations' })).toHaveAttribute('aria-current', 'page');

    // The home page counts what is waiting, and its link opens the list filtered to that site and New.
    await page.goto(url('/'));
    await expect(page.locator('section[aria-labelledby="waiting-title"] .queues li')).toHaveCount(2);
    await page.locator('section[aria-labelledby="waiting-title"] .queues a', { hasText: 'Networking' }).click();
    await expect(page).toHaveURL(url('/consultations?site=lan&status=New'));

    // The search is in the address, so it survives a reload; the new request is in it, new, on the lan site.
    await page.getByLabel('Name, email or number').fill(token);
    await page.getByRole('button', { name: 'Search', exact: true }).click();
    await expect(page).toHaveURL(url(`/consultations?site=lan&status=New&q=${token}`));
    const row = page.locator('tbody tr', { hasText: name });
    await expect(row).toHaveCount(1);
    await expect(row).toContainText('Networking');
    await expect(row).toContainText('New');
    await page.reload();
    await expect(page.locator('tbody tr', { hasText: name })).toHaveCount(1);
    expect(await axeViolations(page)).toEqual([]);

    await page.getByRole('link', { name: number }).click();
    await expect(page).toHaveURL(url(`/consultations/lan/${number}`));
    await expect(page.getByRole('heading', { level: 1 })).toHaveText(name);
    await expect(page.locator('main')).toContainText('Dead zones');
    await expect(page.locator('main')).toContainText('1,500 - 2,500 sq ft');
    await expect(page.getByRole('button', { name: 'Save changes' })).toBeDisabled();
    expect(await axeViolations(page)).toEqual([]);

    // From New the form offers the moves the API allows: not going back, so nothing before New.
    const status = page.getByLabel('Status');
    await expect(status.locator('option')).toHaveText(['New (current)', 'Contacted', 'Consultation scheduled', 'Quoted', 'Booked', 'Completed', 'Closed']);
    await status.selectOption('Contacted');
    await page.getByLabel('Admin notes').fill('Left a voicemail. Prefers texts after 5.');
    await page.getByRole('button', { name: 'Save changes' }).click();
    await expect(page.locator('[role="status"] .confirm')).toHaveText('Saved: moved from New to Contacted and notes saved.');
    await expect(page.locator('.identity')).toContainText('Contacted');

    await page.reload();
    await expect(page.getByLabel('Admin notes')).toHaveValue('Left a voicemail. Prefers texts after 5.');
    await expect(page.locator('.identity')).toContainText('Contacted');
    await expect(page.getByLabel('Status').locator('option').first()).toHaveText('Contacted (current)');

    // Closed can only be reopened as New: no other move is offered.
    await page.getByLabel('Status').selectOption('Closed');
    await page.getByRole('button', { name: 'Save changes' }).click();
    await expect(page.locator('[role="status"] .confirm')).toContainText('moved from Contacted to Closed');
    await expect(page.getByLabel('Status').locator('option')).toHaveText(['Closed (current)', 'New']);

    // The mobile width is as clean.
    await page.setViewportSize({ width: 375, height: 700 });
    expect(await axeViolations(page)).toEqual([]);
    await page.goto(url('/consultations'));
    await expect(page.getByRole('heading', { level: 1 })).toHaveText('Consultations');
    await expect(page.locator('tbody tr').first()).toBeVisible();
    expect(await axeViolations(page)).toEqual([]);
    expect(await watched.problems(EXPECTED_FAILURES)).toEqual([]);
  });

  // A drops-only quote and a survey booked the way the website's forms send them (by the browser, same-origin, so they take the
  // edge's tunnel listener like every other call of the page). The survey is booked on an open day far enough ahead not to meet
  // the lan specs' bookings, which take the first open days; a second open day is returned for the reschedule. Dates are Chicago
  // dates and starts are the API's own answer. The page must already be open on the admin's host.
  async function bookSurvey(
    page: Page,
    name: string,
    email: string,
  ): Promise<{ number: string; first: { date: string; time: string }; second: { date: string; time: string } }> {
    return page.evaluate(
      async ({ customerName, customerEmail }) => {
        const day = (offset: number): string => {
          const today = new Intl.DateTimeFormat('en-CA', { timeZone: 'America/Chicago', year: 'numeric', month: '2-digit', day: '2-digit' }).format(new Date());
          const [year, month, date] = today.split('-').map(Number);
          return new Date(Date.UTC(year, month - 1, date + offset)).toISOString().slice(0, 10);
        };
        const post = async (path: string, data: unknown) => {
          const response = await fetch(path, { method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify(data) });
          return { status: response.status, body: (await response.json()) as Record<string, string> };
        };
        const quote = await post('/api/lan/quotes', {
          customer: { name: customerName, email: customerEmail, phone: '(555) 123-4567' },
          kind: 'drops-only',
          runs: { cat6: 2, coax: 1, fiber: 1 },
          services: { apMounts: 1, ethernetRelocations: 2 },
          centralization: 'media-panel',
          homeInfo: {
            liabilityAcknowledged: true,
            homeAge: '1980-2000',
            stories: 2,
            atticAccess: 'Walk-in attic',
            hasMediaPanel: false,
            mediaPanelLocation: 'Garage',
            hasCrawlspaceOrBasement: true,
            address: { street: '12 Main St', city: 'Springfield', state: 'il', zip: '62704' },
          },
        });
        if (quote.status !== 201) {
          throw new Error(`the quote was answered ${quote.status}`);
        }
        const response = await fetch(`/api/lan/availability?from=${day(14)}&to=${day(44)}&kind=survey`);
        const open = ((await response.json()) as { days: { date: string; starts: string[] }[] }).days.filter((entry) => entry.starts.length > 0);
        const first = { date: open[3].date, time: open[3].starts[0] };
        const second = { date: open[4].date, time: open[4].starts[0] };
        const booked = await post('/api/lan/appointments', { quoteNumber: quote.body['quoteNumber'], email: customerEmail, kind: 'survey', date: first.date, time: first.time });
        if (booked.status !== 201) {
          throw new Error(`the booking was answered ${booked.status}`);
        }
        return { number: quote.body['quoteNumber'], first, second };
      },
      { customerName: name, customerEmail: email },
    );
  }

  test('an appointment is found in the list and the week, opened, confirmed, moved to another open start and cancelled, with the history of each step @up', async ({ page, watched }) => {
    test.setTimeout(120_000);
    await asClient(page, '192.0.2.18');
    const token = `Zr${Array.from(Date.now().toString(), (digit) => 'abcdefghij'[Number(digit)]).join('')}`;
    const name = `${token} Jones`;
    await openSignIn(page);
    const { first, second } = await bookSurvey(page, name, `${token.toLowerCase()}@example.test`);

    await page.goto(url('/appointments'));
    await expect(page).toHaveURL(url('/login?next=%2Fappointments'));
    await hydrated(page);
    await fillAndSubmit(page, EMAIL, password());
    await expect(page).toHaveURL(url('/appointments'));
    await expect(page.getByRole('heading', { level: 1 })).toHaveText('Appointments');
    await expect(page.getByRole('navigation', { name: 'Sections' }).getByRole('link', { name: 'Appointments' })).toHaveAttribute('aria-current', 'page');

    // The list of the days from the booked day: the new appointment is in it, scheduled, on the lan site.
    await page.goto(url(`/appointments?from=${first.date}&q=${token}`));
    const row = page.locator('tbody tr', { hasText: name });
    await expect(row).toHaveCount(1);
    await expect(row).toContainText('Networking');
    await expect(row).toContainText('Scheduled');
    expect(await axeViolations(page)).toEqual([]);

    // The week of that day shows it as a block with the customer's name, in the column of its day.
    await page.getByRole('button', { name: 'Week', exact: true }).click();
    await expect(page).toHaveURL(/view=week/);
    const block = page.locator('.week .block', { hasText: name });
    await expect(block).toHaveCount(1);
    await expect(block).toContainText('Networking');
    await expect(block).toContainText('Scheduled');
    expect(await axeViolations(page)).toEqual([]);

    await block.click();
    await expect(page).toHaveURL(/\/appointments\/lan\/[0-9a-f-]{36}$/);
    await expect(page.getByRole('heading', { level: 1 })).toHaveText(name);
    await expect(page.locator('.history li')).toHaveCount(1);
    await expect(page.locator('.history li')).toContainText('Booked as Scheduled');
    await expect(page.getByRole('button', { name: 'Save changes' })).toBeDisabled();
    expect(await axeViolations(page)).toEqual([]);

    // Confirm it: the select offers the moves the API allows.
    await page.getByLabel('Status').selectOption('Confirmed');
    await page.getByRole('button', { name: 'Save changes' }).click();
    await expect(page.locator('.save-status .confirm')).toHaveText('Saved: moved from Scheduled to Confirmed.');
    await expect(page.locator('.identity')).toContainText('Confirmed');
    await expect(page.locator('.history li')).toHaveCount(2);

    // Give it another open start: the date asks the API which starts are open, and the saved time is the one chosen.
    await page.getByLabel('New date').fill(second.date);
    const times = page.getByLabel('New start time (Central Time)');
    await expect(times.locator('option')).not.toHaveCount(1);
    await times.selectOption({ index: 1 });
    expect(await axeViolations(page)).toEqual([]);
    await page.getByRole('button', { name: 'Save changes' }).click();
    await expect(page.locator('.save-status .confirm')).toHaveText(/^Saved: rescheduled to \w{3}, \w{3} \d{1,2}, 20\d\d, \d{1,2}:\d{2}\s[AP]M\.$/);
    await expect(page.locator('.history li')).toHaveCount(3);
    await expect(page.locator('.history li').first()).toContainText('moved from');

    // Cancel it; a cancelled appointment can only be reopened.
    await page.getByLabel('Status').selectOption('Cancelled');
    await page.getByRole('button', { name: 'Save changes' }).click();
    await expect(page.locator('.save-status .confirm')).toHaveText('Saved: moved from Confirmed to Cancelled.');
    await expect(page.getByLabel('Status').locator('option')).toHaveText(['Cancelled (current)', 'Scheduled']);
    await expect(page.locator('.history li')).toHaveCount(4);
    await expect(page.locator('.history li').first()).toContainText('status Confirmed to Cancelled');

    // A reload shows the same history, and the mobile width is as clean.
    await page.reload();
    await expect(page.locator('.history li')).toHaveCount(4);
    await page.setViewportSize({ width: 375, height: 700 });
    expect(await axeViolations(page)).toEqual([]);
    expect(await watched.problems(EXPECTED_FAILURES)).toEqual([]);
  });

  test('the availability page lists the hours and blackout dates, and a blackout date is added and removed, without the rules being saved @up', async ({ page, watched }) => {
    await asClient(page, '192.0.2.18');
    await page.goto(url('/availability'));
    await expect(page).toHaveURL(url('/login?next=%2Favailability'));
    await hydrated(page);
    await fillAndSubmit(page, EMAIL, password());
    await expect(page).toHaveURL(url('/availability'));
    await expect(page.getByRole('heading', { level: 1 })).toHaveText('Availability');
    await expect(page.getByRole('navigation', { name: 'Sections' }).getByRole('link', { name: 'Availability' })).toHaveAttribute('aria-current', 'page');

    // Seven rows, one for each day, with the seeded hours. Saving them is not done here: the lan booking specs read these rules.
    await expect(page.locator('fieldset.day')).toHaveCount(7);
    await expect(page.getByLabel('Open on Monday')).toBeChecked();
    await expect(page.locator('#opens-1')).toHaveValue('08:00');
    await expect(page.locator('#closes-1')).toHaveValue('18:00');
    await expect(page.getByRole('button', { name: 'Save opening hours' })).toBeDisabled();
    expect(await axeViolations(page)).toEqual([]);

    // A blackout date more than 60 days ahead, added with a reason and removed again.
    const date = await page.evaluate(() => {
      const today = new Intl.DateTimeFormat('en-CA', { timeZone: 'America/Chicago', year: 'numeric', month: '2-digit', day: '2-digit' }).format(new Date());
      const [year, month, day] = today.split('-').map(Number);
      return new Date(Date.UTC(year, month - 1, day + 75)).toISOString().slice(0, 10);
    });
    await page.getByLabel('Date', { exact: true }).fill(date);
    await page.getByLabel('Reason (optional)').fill('Company retreat');
    await page.getByRole('button', { name: 'Add blackout date' }).click();
    const item = page.locator('.blackouts li', { hasText: 'Company retreat' });
    await expect(item).toHaveCount(1);
    await expect(page.locator('.confirm')).toContainText('is a blackout date.');
    await page.reload();
    await expect(item).toHaveCount(1);
    expect(await axeViolations(page)).toEqual([]);

    await item.getByRole('button', { name: /^Remove the blackout on/ }).click();
    await expect(page.locator('.blackouts li', { hasText: 'Company retreat' })).toHaveCount(0);
    await page.reload();
    await expect(page.locator('.blackouts li', { hasText: 'Company retreat' })).toHaveCount(0);

    // The car site has the same seeded hours as lan, in its own schema: seven open days, and no empty-table notice.
    await page.getByLabel('Site', { exact: true }).selectOption('car');
    await expect(page).toHaveURL(url('/availability?site=car'));
    await expect(page.locator('fieldset.day')).toHaveCount(7);
    await expect(page.getByLabel('Open on Monday')).toBeChecked();
    await expect(page.locator('#opens-1')).toHaveValue('08:00');
    await expect(page.locator('#closes-1')).toHaveValue('18:00');
    await expect(page.locator('main')).not.toContainText('No opening hours yet.');
    await expect(page.locator('fieldset.day.closed')).toHaveCount(0);
    expect(await axeViolations(page)).toEqual([]);
    await page.setViewportSize({ width: 375, height: 700 });
    expect(await axeViolations(page)).toEqual([]);
    expect(await watched.problems(EXPECTED_FAILURES)).toEqual([]);
  });

  test('a whole-home quote is found, opened, priced in the builder with the API\'s total, saved and approved, and its builder is gone @up', async ({ page, watched }) => {
    test.setTimeout(120_000);
    await asClient(page, '192.0.2.19');
    const token = `Zs${Array.from(Date.now().toString(), (digit) => 'abcdefghij'[Number(digit)]).join('')}`;
    const name = `${token} Brown`;
    await openSignIn(page);
    const number = await createWholeHomeQuote(page, name, `${token.toLowerCase()}@example.test`);
    expect(number).toMatch(/^[0-9]{8}$/);

    await page.goto(url('/quotes'));
    await expect(page).toHaveURL(url('/login?next=%2Fquotes'));
    await hydrated(page);
    await fillAndSubmit(page, EMAIL, password());
    await expect(page).toHaveURL(url('/quotes'));
    await expect(page.getByRole('heading', { level: 1 })).toHaveText('Quotes');
    await expect(page.getByRole('navigation', { name: 'Sections' }).getByRole('link', { name: 'Quotes' })).toHaveAttribute('aria-current', 'page');

    // The home page counts the pending quotes of each site, and its link opens the list filtered to that site and Pending.
    await page.goto(url('/'));
    const queue = page.locator('section[aria-labelledby="quotes-title"] .queues a', { hasText: 'Networking' });
    await expect(queue).toHaveAttribute('href', '/quotes?site=lan&status=Pending');
    await queue.click();
    await expect(page).toHaveURL(url('/quotes?site=lan&status=Pending'));

    // The new quote is in the list, pending, on the lan site, and "Not priced": its total of 0 is not a price.
    await page.getByLabel('Name, email or quote number').fill(token);
    await page.getByRole('button', { name: 'Search', exact: true }).click();
    await expect(page).toHaveURL(url(`/quotes?site=lan&status=Pending&q=${token}`));
    const row = page.locator('tbody tr', { hasText: name });
    await expect(row).toHaveCount(1);
    await expect(row).toContainText('Networking');
    await expect(row).toContainText('Pending');
    await expect(row).toContainText('Not priced');
    await expect(row).not.toContainText('$0.00');
    expect(await axeViolations(page)).toEqual([]);

    await page.getByRole('link', { name: number }).click();
    await expect(page).toHaveURL(url(`/quotes/lan/${number}`));
    await expect(page.getByRole('heading', { level: 1 })).toHaveText(name);
    await expect(page.locator('main')).toContainText('Call first');
    await expect(page.locator('main')).toContainText('This quote has no lines yet, so it has no price.');
    await expect(page.getByRole('button', { name: 'Save lines and price' })).toBeDisabled();

    // A catalog line and a labor line. The page adds nothing up: every amount waits for the API's answer.
    await page.getByRole('button', { name: 'Add a catalog line' }).click();
    const first = page.locator('li.line').nth(0);
    await first.getByLabel('Item').selectOption({ label: 'PoE Camera Install ($150.00 per camera)' });
    await first.getByLabel('Quantity').fill('1');
    await page.getByRole('button', { name: 'Add a labor line' }).click();
    const second = page.locator('li.line').nth(1);
    await expect(second).toContainText('Labor is charged at $50.00 an hour.');
    await second.getByLabel('Hours').fill('2');
    await second.getByLabel('What the labor is for').fill('Site survey');
    // 1 x $150 and 2 hours x $50: $250, and the whole-home deposit.
    const totals = page.locator('.totals');
    await expect(totals).toContainText('Total$250.00');
    await expect(totals).toContainText('Deposit$200.00');
    await expect(first.locator('.amount')).toHaveText('1 at $150.00 = $150.00');
    await expect(second.locator('.amount')).toHaveText('2 at $50.00 = $100.00');
    expect(await axeViolations(page)).toEqual([]);

    await page.getByRole('button', { name: 'Save lines and price' }).click();
    await expect(page.locator('aj-quote-builder .save-status .confirm')).toHaveText('Saved: the lines and the price.');
    await expect(totals).toContainText('These are the saved amounts.');
    await page.reload();
    await expect(page.locator('li.line')).toHaveCount(2);
    await expect(page.locator('.totals')).toContainText('Total$250.00');
    await expect(page.locator('li.line').nth(1).getByLabel('What the labor is for')).toHaveValue('Site survey');

    // Purchased equipment: one $400 camera kit is a $440 line (the 10% fee is inside the price), and the admin sees what we paid and
    // the fee. The percent in the hint is the API's.
    await page.getByRole('button', { name: 'Add purchased equipment' }).click();
    const third = page.locator('li.line').nth(2);
    await expect(third).toContainText("The customer's price includes our 10% acquisition and stocking fee.");
    await third.getByLabel('What we are buying').fill('Camera kit');
    await third.getByLabel('Quantity').fill('1');
    await third.getByLabel('Our cost for one').fill('400');
    // 250 + 440 = 690.
    await expect(page.locator('.totals')).toContainText('Total$690.00');
    await expect(third.locator('.amount')).toHaveText('1 at $440.00 = $440.00');
    await expect(third).toContainText('Our cost $400.00 for one, fee $40.00');
    expect(await axeViolations(page)).toEqual([]);
    await page.getByRole('button', { name: 'Save lines and price' }).click();
    await expect(page.locator('aj-quote-builder .save-status .confirm')).toHaveText('Saved: the lines and the price.');
    await page.reload();
    await expect(page.locator('li.line')).toHaveCount(3);
    await expect(page.locator('.totals')).toContainText('Total$690.00');
    const reloaded = page.locator('li.line').nth(2);
    await expect(reloaded).toContainText('Line 3: Purchased equipment');
    await expect(reloaded.getByLabel('Our cost for one')).toHaveValue('400');
    await expect(reloaded.locator('.amount')).toHaveText('1 at $440.00 = $440.00');
    await expect(reloaded).toContainText('Our cost $400.00 for one, fee $40.00');

    // Approving it: the API's allowed moves are offered, and an approved quote's builder is gone, the lines fixed.
    await expect(page.getByLabel('Status').locator('option')).toHaveText(['Pending (current)', 'Reviewed', 'Approved', 'Rejected', 'Completed']);
    await page.getByLabel('Status').selectOption('Approved');
    await page.getByRole('button', { name: 'Save status' }).click();
    await expect(page.locator('aj-detail-panel.manage .confirm')).toHaveText('Saved: moved from Pending to Approved.');
    await expect(page.locator('.identity')).toContainText('Approved');
    await expect(page.locator('aj-quote-builder')).toHaveCount(0);
    await expect(page.locator('.fixed-note')).toHaveText("This quote is approved, so its lines and price can't be changed.");
    await expect(page.locator('tbody tr')).toHaveCount(3);
    await expect(page.locator('tbody tr').nth(2)).toContainText('Camera kit (equipment)');
    await expect(page.locator('tbody tr').nth(2)).toContainText('Our cost $400.00 for one, fee $40.00');
    await expect(page.locator('.amounts')).toContainText('Total$690.00');
    expect(await axeViolations(page)).toEqual([]);

    // The mobile width is as clean, and the list now shows the price.
    await page.setViewportSize({ width: 375, height: 700 });
    expect(await axeViolations(page)).toEqual([]);
    await page.goto(url(`/quotes?q=${token}`));
    await expect(page.locator('tbody tr', { hasText: name })).toContainText('$690.00');
    expect(await axeViolations(page)).toEqual([]);
    expect(await watched.problems(EXPECTED_FAILURES)).toEqual([]);
  });

  test('an approved quote is invoiced, sent with a suggested due date, part paid and then paid in full, with the API\'s balances @up', async ({ page, watched }) => {
    test.setTimeout(150_000);
    await asClient(page, '192.0.2.20');
    const token = `Zt${Array.from(Date.now().toString(), (digit) => 'abcdefghij'[Number(digit)]).join('')}`;
    const name = `${token} Green`;
    await openSignIn(page);
    const quote = await createWholeHomeQuote(page, name, `${token.toLowerCase()}@example.test`);
    expect(quote).toMatch(/^[0-9]{8}$/);

    await page.goto(url(`/quotes/lan/${quote}`));
    await expect(page).toHaveURL(url(`/login?next=%2Fquotes%2Flan%2F${quote}`));
    await hydrated(page);
    await fillAndSubmit(page, EMAIL, password());
    await expect(page).toHaveURL(url(`/quotes/lan/${quote}`));
    await expect(page.getByRole('heading', { level: 1 })).toHaveText(name);

    // Before there is a price and an approval there is no invoice to make, and the page says so.
    const panel = page.locator('section[aria-labelledby="invoice-title"]');
    await expect(panel).toContainText('An invoice can be made once the customer has approved the quote.');
    await expect(panel.getByRole('button')).toHaveCount(0);

    // One catalog line, priced by the API, saved, and approved.
    await page.getByRole('button', { name: 'Add a catalog line' }).click();
    const line = page.locator('li.line').nth(0);
    await line.getByLabel('Item').selectOption({ label: 'PoE Camera Install ($150.00 per camera)' });
    await line.getByLabel('Quantity').fill('1');
    await expect(page.locator('.totals')).toContainText('Total$150.00');
    await page.getByRole('button', { name: 'Save lines and price' }).click();
    await expect(page.locator('aj-quote-builder .save-status .confirm')).toHaveText('Saved: the lines and the price.');
    await page.getByLabel('Status').selectOption('Approved');
    await page.getByRole('button', { name: 'Save status' }).click();
    await expect(page.locator('aj-detail-panel.manage .confirm')).toHaveText('Saved: moved from Pending to Approved.');

    // The invoice is made from the quote as it stands, and the page goes to it: a draft with no dates and the quote's total.
    await expect(panel).toContainText('Makes a draft invoice from this quote');
    await panel.getByRole('button', { name: 'Create invoice' }).click();
    await expect(page).toHaveURL(/\/invoices\/lan\/INV-\d{4}-\d{4,6}$/);
    const number = new URL(page.url()).pathname.split('/').pop() ?? '';
    await expect(page.getByRole('heading', { level: 1 })).toHaveText(name);
    await expect(page.locator('.identity')).toContainText(`Invoice ${number}`);
    await expect(page.locator('.identity')).toContainText('Draft');
    await expect(page.locator('.amounts')).toContainText('Total$150.00');
    await expect(page.locator('.amounts')).toContainText('Balance$150.00');
    await expect(page.locator('aj-invoice-payments')).toContainText('Send the invoice before recording a payment.');
    await expect(page.getByLabel('Status').locator('option')).toHaveText(['Draft (current)', 'Sent', 'Cancelled']);
    expect(await axeViolations(page)).toEqual([]);

    // Sending it: the due date is suggested (a fortnight from Chicago's today), and the page says it is a suggestion.
    await page.getByLabel('Status').selectOption('Sent');
    await expect(page.getByLabel('Due date', { exact: true })).toHaveValue(plusDays(chicagoToday(), 14));
    await expect(page.locator('.notice-soft')).toContainText('This date is a suggestion: 14 days from today');
    await page.getByRole('button', { name: 'Save changes' }).click();
    await expect(page.locator('aj-detail-panel.manage .confirm')).toHaveText('Saved: moved from draft to sent.');
    await expect(page.locator('.identity')).toContainText('Sent');
    await expect(page.locator('form.record')).toBeVisible();

    // A part payment. The balance on the page is the API's: nothing is added up here.
    await page.getByLabel('Amount', { exact: true }).fill('50');
    await page.getByLabel('Method', { exact: true }).selectOption('Check');
    await page.getByLabel('Reference (optional)').fill('CHK 1042');
    await page.getByRole('button', { name: 'Record payment' }).click();
    await expect(page.locator('aj-invoice-payments .form-status .confirm')).toHaveText('Payment recorded.');
    await expect(page.locator('.amounts')).toContainText('Paid$50.00');
    await expect(page.locator('.amounts')).toContainText('Balance$100.00');
    await expect(page.locator('aj-invoice-payments tbody tr')).toHaveCount(1);
    await expect(page.locator('aj-invoice-payments tbody tr')).toContainText('CHK 1042');
    expect(await axeViolations(page)).toEqual([]);

    // More than is owed is the API's refusal, said on the field, and nothing is recorded.
    await page.getByLabel('Amount', { exact: true }).fill('100.01');
    await page.getByRole('button', { name: 'Record payment' }).click();
    await expect(page.locator('#pay-amount-error')).toContainText('The payment is more than the balance of $100.00.');
    await expect(page.getByLabel('Amount', { exact: true })).toHaveValue('100.01');
    await expect(page.locator('aj-invoice-payments tbody tr')).toHaveCount(1);

    // "Pay the balance" writes the API's balance into the field, and recording it settles the invoice.
    await page.getByRole('button', { name: /Pay the balance/ }).click();
    await expect(page.getByLabel('Amount', { exact: true })).toHaveValue('100.00');
    await page.getByRole('button', { name: 'Record payment' }).click();
    await expect(page.locator('aj-invoice-payments .form-status .confirm')).toHaveText('Payment recorded. The invoice is paid in full.');
    await expect(page.locator('.identity')).toContainText('Paid');
    await expect(page.locator('.amounts')).toContainText('Balance$0.00');
    await expect(page.locator('form.record')).toHaveCount(0);
    await expect(page.locator('aj-invoice-payments')).toContainText('This invoice is paid in full.');
    await expect(page.getByLabel('Status')).toBeDisabled();
    expect(await axeViolations(page)).toEqual([]);

    // The quote page links to its invoice, and the quote may only be completed now; the list shows the invoice paid, owing nothing.
    await page.getByRole('link', { name: quote }).click();
    await expect(page).toHaveURL(url(`/quotes/lan/${quote}`));
    await expect(panel.getByRole('link', { name: number })).toHaveAttribute('href', `/invoices/lan/${number}`);
    await expect(panel.getByRole('button')).toHaveCount(0);
    await expect(page.getByLabel('Status').locator('option')).toHaveText(['Approved (current)', 'Completed']);
    await page.goto(url(`/invoices?q=${token}`));
    await expect(page.getByRole('heading', { level: 1 })).toHaveText('Invoices');
    await expect(page.getByRole('navigation', { name: 'Sections' }).getByRole('link', { name: 'Invoices' })).toHaveAttribute('aria-current', 'page');
    const row = page.locator('tbody tr', { hasText: name });
    await expect(row).toHaveCount(1);
    await expect(row).toContainText(number);
    await expect(row).toContainText('Paid');
    await expect(row).toContainText('$150.00');
    await expect(row).toContainText('$0.00');
    await expect(row).not.toContainText('Past due');
    expect(await axeViolations(page)).toEqual([]);

    // The home page counts the invoices waiting (drafts and overdue ones), each count linking to the list filtered to it.
    await page.goto(url('/'));
    await expect(page.locator('section[aria-labelledby="invoices-title"] .queues a').first()).toHaveAttribute('href', '/invoices?site=lan&status=Draft');

    // The mobile width is as clean, on the list and on the invoice.
    await page.setViewportSize({ width: 375, height: 700 });
    await page.goto(url(`/invoices?q=${token}`));
    await expect(row).toHaveCount(1);
    expect(await axeViolations(page)).toEqual([]);
    await page.goto(url(`/invoices/lan/${number}`));
    await expect(page.getByRole('heading', { level: 1 })).toHaveText(name);
    expect(await axeViolations(page)).toEqual([]);
    // The one answer the browser logs is the 400 this test asked for: a payment of more than is owed.
    expect(await watched.problems([...EXPECTED_FAILURES, url(`/api/admin/lan/invoices/${number}/payments`)])).toEqual([]);
  });

  test('the settings are read, and catalog items are made, given parts, repriced, turned off and deleted, while the public quote items cannot be @up', async ({ page, watched }) => {
    await asClient(page, '192.0.2.21');
    await page.goto(url('/settings'));
    await expect(page).toHaveURL(url('/login?next=%2Fsettings'));
    await hydrated(page);
    await fillAndSubmit(page, EMAIL, password());
    await expect(page).toHaveURL(url('/settings'));
    await expect(page.getByRole('heading', { level: 1 })).toHaveText('Settings');
    await expect(page.getByRole('navigation', { name: 'Sections' }).getByRole('link', { name: 'Settings' })).toHaveAttribute('aria-current', 'page');

    // The labor rate is read and never saved: the quote and invoice tests of this file price labor at $50.00.
    await expect(page.locator('.current-rate')).toContainText('$50.00 an hour');
    await expect(page.getByLabel('Hourly labor rate (US dollars)')).toHaveValue('50');
    await expect(page.getByRole('button', { name: 'Save labor rate' })).toBeDisabled();
    expect(await axeViolations(page)).toEqual([]);

    // The catalog: the seeded items are there, the ones the public quote needs say so, and the filters narrow the list.
    await page.getByRole('navigation', { name: 'Sections' }).getByRole('link', { name: 'Catalog' }).click();
    await expect(page).toHaveURL(url('/catalog'));
    await expect(page.getByRole('heading', { level: 1 })).toHaveText('Catalog');
    const camera = page.locator('tbody tr', { hasText: 'CAMERA-INSTALL' });
    await expect(camera).toContainText('PoE Camera Install');
    await expect(camera).toContainText('$150.00');
    await expect(camera).toContainText('On');
    await expect(camera).not.toContainText('Needed by the public quote');
    await expect(page.locator('tbody tr', { hasText: 'CAT6-RUN' })).toContainText('Needed by the public quote');
    expect(await axeViolations(page)).toEqual([]);

    // Two items, each with a code of its own.
    const token = Math.random().toString(36).slice(2, 8).toUpperCase().padEnd(6, 'X');
    const partCode = `E2E-${token}-PART`;
    const kitCode = `E2E-${token}-KIT`;
    async function makeItem(code: string, name: string, price: string): Promise<string> {
      await page.getByRole('link', { name: 'New item' }).click();
      await expect(page.getByRole('heading', { level: 1 })).toHaveText('New item');
      await page.getByLabel('Code', { exact: true }).fill(code);
      await page.getByLabel('Name', { exact: true }).fill(name);
      await page.getByLabel('Category', { exact: true }).fill('Zz E2E');
      await page.getByLabel('Price (US dollars)').fill(price);
      await page.getByRole('button', { name: 'Make this item' }).click();
      await expect(page).toHaveURL(/\/catalog\/lan\/[0-9a-f-]{36}$/);
      await expect(page.getByRole('heading', { level: 1 })).toHaveText(name);
      return page.url();
    }
    const partUrl = await makeItem(partCode, `E2E part ${token}`, '3.25');
    const partId = partUrl.split('/').pop() ?? '';
    await expect(page.locator('.identity')).toContainText(partCode);
    await expect(page.locator('.price')).toHaveText('$3.25');
    await page.goto(url('/catalog'));
    const kitUrl = await makeItem(kitCode, `E2E kit ${token}`, '12.5');

    // The kit gets the part, twice over: the list is saved whole, and the page says so.
    await page.locator('#part-pick').selectOption({ label: `E2E part ${token} (${partCode})` });
    await page.locator('#part-new-qty').fill('2');
    await page.getByRole('button', { name: 'Add part' }).click();
    await expect(page.locator('aj-catalog-parts .parts li')).toHaveCount(1);
    await page.getByRole('button', { name: 'Save parts' }).click();
    await expect(page.locator('aj-catalog-parts')).toContainText('Saved: the parts are updated.');
    await page.reload();
    await expect(page.locator('aj-catalog-parts .parts li')).toHaveCount(1);
    await expect(page.locator('#part-qty-0')).toHaveValue('2');
    expect(await axeViolations(page)).toEqual([]);

    // The part is used by the kit, and so cannot be deleted while it is.
    await page.goto(partUrl);
    await expect(page.getByRole('heading', { level: 1 })).toHaveText(`E2E part ${token}`);
    await expect(page.locator('.used')).toContainText(kitCode);
    await expect(page.getByRole('button', { name: 'Delete this item' })).toHaveCount(0);
    await expect(page.locator('main')).toContainText(`can't be deleted: ${kitCode} has this item as a part`);

    // A price change, saved with the version the page saw.
    await page.goto(kitUrl);
    await page.getByLabel('Price (US dollars)').fill('15');
    await page.getByRole('button', { name: 'Save changes' }).click();
    await expect(page.locator('main')).toContainText('Saved: the item is updated.');
    await expect(page.locator('.price')).toHaveText('$15.00');
    await page.reload();
    await expect(page.locator('.price')).toHaveText('$15.00');

    // Turned off, with the word on the page and in the list's off filter.
    await page.getByLabel('Active', { exact: true }).uncheck();
    await expect(page.locator('main')).toContainText('Turned off.');
    await expect(page.locator('.identity')).toContainText('Off');
    await page.goto(url(`/catalog?active=off&q=${token}`));
    await expect(page.locator('tbody tr')).toHaveCount(1);
    await expect(page.locator('tbody tr')).toContainText(kitCode);
    await expect(page.locator('tbody tr')).toContainText('Off');
    await page.goto(url(`/catalog?active=on&q=${token}`));
    await expect(page.locator('tbody tr')).toHaveCount(1);
    await expect(page.locator('tbody tr')).toContainText(partCode);
    expect(await axeViolations(page)).toEqual([]);

    // An item the public quote needs: its price can change, but it cannot be turned off, deleted or given another unit type.
    await page.goto(url('/catalog?q=CAT6-RUN'));
    await page.locator('tbody tr', { hasText: 'CAT6-RUN' }).getByRole('link').first().click();
    await expect(page.getByRole('heading', { level: 1 })).toHaveText('Cat6 Cable Run');
    await expect(page.locator('.identity')).toContainText('Needed by the public quote');
    await expect(page.getByLabel('Active', { exact: true })).toBeDisabled();
    await expect(page.getByLabel('Active', { exact: true })).toBeChecked();
    await expect(page.getByLabel('Unit type', { exact: true })).toBeDisabled();
    await expect(page.getByLabel('Price (US dollars)')).toBeEnabled();
    await expect(page.getByRole('button', { name: 'Delete this item' })).toHaveCount(0);
    await expect(page.locator('main')).toContainText('The public quote needs this item');
    expect(await axeViolations(page)).toEqual([]);

    // Taking the part out of the kit frees it to be deleted, in the page and never with a browser dialog; then the kit goes too.
    await page.goto(kitUrl);
    await page.getByRole('button', { name: /^Remove E2E-.*-PART from the parts$/ }).click();
    await page.getByRole('button', { name: 'Save parts' }).click();
    await expect(page.locator('aj-catalog-parts')).toContainText('Saved: the parts are updated.');
    page.on('dialog', () => {
      throw new Error('a browser dialog was opened: the page asks in the page');
    });
    await page.goto(partUrl);
    await page.getByRole('button', { name: 'Delete this item' }).click();
    await expect(page.locator('.confirm-delete')).toContainText(`Delete E2E part ${token}`);
    await page.getByRole('button', { name: 'Yes, delete it' }).click();
    await expect(page).toHaveURL(/\/catalog(\?.*)?$/);
    await page.goto(url(`/catalog?q=${token}`));
    await expect(page.locator('tbody tr')).toHaveCount(1);
    await expect(page.locator('tbody tr')).toContainText(kitCode);
    await page.goto(kitUrl);
    await page.getByRole('button', { name: 'Delete this item' }).click();
    await page.getByRole('button', { name: 'Yes, delete it' }).click();
    await expect(page).toHaveURL(/\/catalog(\?.*)?$/);
    await page.goto(url(`/catalog?q=${token}`));
    await expect(page.locator('main')).toContainText('No items match these filters.');
    await page.goto(partUrl);
    await expect(page.locator('main')).toContainText('Item not found');

    // The car site has no catalog items yet, and says so; the mobile width is as clean.
    await page.goto(url('/catalog?site=car'));
    await expect(page.locator('main')).toContainText('This site has no catalog items yet.');
    await page.setViewportSize({ width: 375, height: 700 });
    expect(await axeViolations(page)).toEqual([]);
    await page.goto(url('/catalog'));
    await expect(page.locator('tbody tr').first()).toBeVisible();
    expect(await axeViolations(page)).toEqual([]);
    await page.goto(url('/settings'));
    await expect(page.locator('.current-rate')).toContainText('$50.00 an hour');
    expect(await axeViolations(page)).toEqual([]);
    // The one answer the browser logs is the 404 of the deleted item's page, which this test asked for.
    expect(await watched.problems([...EXPECTED_FAILURES, url(`/api/admin/lan/catalog/${partId}`)])).toEqual([]);
  });

  test('car vehicle prices are listed, made with labor only, edited, refused when their years overlap, turned off, filtered and deleted @up', async ({ page, watched }) => {
    await asClient(page, '192.0.2.25');
    await openSignIn(page);
    await fillAndSubmit(page, EMAIL, password());
    await expect(page).toHaveURL(url('/'));

    // The section is in the nav, and the list is empty for a make nobody has.
    const sections = page.getByRole('navigation', { name: 'Sections' });
    await sections.getByRole('link', { name: 'Vehicle prices' }).click();
    await expect(page).toHaveURL(url('/vehicle-prices'));
    await expect(page.getByRole('heading', { level: 1 })).toHaveText('Vehicle prices');
    await expect(sections.getByRole('link', { name: 'Vehicle prices' })).toHaveAttribute('aria-current', 'page');
    const token = Math.random().toString(36).slice(2, 8).toUpperCase().padEnd(6, 'X');
    const make = `Zz${token}`;
    await page.goto(url(`/vehicle-prices?q=${make}`));
    await expect(page.locator('main')).toContainText('No vehicle prices match these filters.');
    expect(await axeViolations(page)).toEqual([]);

    // The car catalog has no items, so the entry is made with labor hours alone: the page says so and links to the car catalog.
    page.on('dialog', () => {
      throw new Error('a browser dialog was opened: the page asks in the page');
    });
    async function fillEntry(model: string, yearFrom: string, yearTo: string, service: string, hours: string): Promise<void> {
      await page.getByLabel('Make', { exact: true }).fill(make);
      await page.getByLabel('Model', { exact: true }).fill(model);
      await page.getByLabel('Year from').fill(yearFrom);
      await page.getByLabel('Year to').fill(yearTo);
      await page.getByLabel('Service', { exact: true }).selectOption({ label: service });
      await page.getByLabel('Labor hours', { exact: true }).fill(hours);
    }
    await page.getByRole('link', { name: 'New vehicle price' }).click();
    await expect(page.getByRole('heading', { level: 1 })).toHaveText('New vehicle price');
    await expect(page.locator('.parts-empty')).toContainText('The car catalog has no items that can be a part yet.');
    await expect(page.locator('.parts-empty a')).toHaveAttribute('href', '/catalog?site=car');
    await expect(page.getByLabel('Active', { exact: true })).toHaveCount(0);
    await fillEntry('Alpha', '2018', '2020', 'Car audio', '1.5');
    expect(await axeViolations(page)).toEqual([]);
    const firstAnswer = page.waitForResponse((response) => /\/api\/admin\/car\/vehicle-prices\/[0-9a-f-]{36}$/.test(response.url()) && response.request().method() === 'GET');
    await page.getByRole('button', { name: 'Make this price' }).click();
    await expect(page).toHaveURL(/\/vehicle-prices\/[0-9a-f-]{36}$/);
    const firstUrl = page.url();
    await expect(page.getByRole('heading', { level: 1 })).toHaveText(`${make} Alpha`);
    await expect(page.locator('.identity')).toContainText('2018–2020');
    await expect(page.locator('.identity')).toContainText('Car audio');
    await expect(page.locator('.identity')).toContainText('On');

    // The page says what the API says about pricing: its reason when it does not price, never a rule of its own.
    const first = (await (await firstAnswer).json()) as { priceable: boolean; reason: string | null };
    if (first.priceable) {
      await expect(page.locator('.pricing')).toContainText('Gives an instant price');
    } else {
      expect(first.reason).toBeTruthy();
      await expect(page.locator('.pricing .verdict')).toContainText(`Does not price: ${first.reason}`);
    }
    expect(await axeViolations(page)).toEqual([]);

    // The years are edited and saved with the version the page saw, and read back after a reload.
    await page.getByLabel('Year to').fill('2021');
    await page.getByRole('button', { name: 'Save changes' }).click();
    await expect(page.locator('main')).toContainText('Saved: the price is updated.');
    await expect(page.locator('.identity')).toContainText('2018–2021');
    await page.reload();
    await expect(page.getByLabel('Year to')).toHaveValue('2021');

    // A second entry of the same make, model and service whose years overlap is refused, on the field the API names.
    await page.goto(url(`/vehicle-prices?q=${make}`));
    await page.getByRole('link', { name: 'New vehicle price' }).click();
    await fillEntry('Alpha', '2021', '2022', 'Car audio', '1');
    await page.getByRole('button', { name: 'Make this price' }).click();
    await expect(page.locator('#year-from-error')).toContainText('already has a price');
    await expect(page.getByLabel('Year from')).toHaveAttribute('aria-invalid', 'true');
    await expect(page.locator('aj-admin-status').first()).toContainText('1 problem to fix');
    await expect(page).toHaveURL(url('/vehicle-prices/new'));

    // Another service for the same years is its own entry.
    await page.getByLabel('Service', { exact: true }).selectOption({ label: 'Security and dash cams' });
    await expect(page.locator('#year-from-error')).toHaveCount(0);
    await page.getByRole('button', { name: 'Make this price' }).click();
    await expect(page).toHaveURL(/\/vehicle-prices\/[0-9a-f-]{36}$/);
    const secondUrl = page.url();
    expect(secondUrl).not.toBe(firstUrl);
    await expect(page.locator('.identity')).toContainText('Security and dash cams');

    // The first entry is turned off: the word is on the page and in the list, and the API's reason says it does not price.
    await page.goto(firstUrl);
    await expect(page.getByRole('heading', { level: 1 })).toHaveText(`${make} Alpha`);
    await page.getByLabel('Active', { exact: true }).uncheck();
    await expect(page.locator('main')).toContainText('Turned off.');
    await expect(page.locator('.identity')).toContainText('Off');
    await expect(page.locator('.pricing .verdict')).toContainText('Does not price');

    // The list: both entries, then the state and the service filters narrow it.
    await page.goto(url(`/vehicle-prices?q=${make}`));
    await expect(page.locator('tbody tr')).toHaveCount(2);
    const off = page.locator('tbody tr', { hasText: 'Car audio' });
    await expect(off).toContainText('2018–2021');
    await expect(off).toContainText('Off');
    const on = page.locator('tbody tr', { hasText: 'Security and dash cams' });
    await expect(on).toContainText('2021–2022');
    await expect(on).toContainText('On');
    expect(await axeViolations(page)).toEqual([]);
    await page.getByLabel('State', { exact: true }).selectOption({ label: 'Off' });
    await expect(page).toHaveURL(url(`/vehicle-prices?active=off&q=${make}`));
    await expect(page.locator('tbody tr')).toHaveCount(1);
    await expect(page.locator('tbody tr')).toContainText('Car audio');
    await page.getByLabel('State', { exact: true }).selectOption({ label: 'On or off' });
    await page.getByLabel('Service', { exact: true }).selectOption({ label: 'Security and dash cams' });
    await expect(page).toHaveURL(url(`/vehicle-prices?service=security&q=${make}`));
    await expect(page.locator('tbody tr')).toHaveCount(1);
    await expect(page.locator('tbody tr')).toContainText('Security and dash cams');

    // The mobile width is as clean, on the list and on an entry.
    await page.setViewportSize({ width: 375, height: 700 });
    expect(await axeViolations(page)).toEqual([]);
    await page.goto(secondUrl);
    await expect(page.getByRole('heading', { level: 1 })).toHaveText(`${make} Alpha`);
    expect(await axeViolations(page)).toEqual([]);
    await page.setViewportSize({ width: 1280, height: 800 });

    // Both entries are deleted, asked in the page and never with a browser dialog.
    for (const entry of [secondUrl, firstUrl]) {
      await page.goto(entry);
      await page.getByRole('button', { name: 'Delete this price' }).click();
      await expect(page.locator('.confirm-delete')).toContainText(`Delete ${make} Alpha`);
      await page.getByRole('button', { name: 'Yes, delete it' }).click();
      await expect(page).toHaveURL(/\/vehicle-prices(\?.*)?$/);
    }
    await page.goto(url(`/vehicle-prices?q=${make}`));
    await expect(page.locator('main')).toContainText('No vehicle prices match these filters.');
    await page.goto(firstUrl);
    await expect(page.locator('main')).toContainText('Vehicle price not found');
    // The two answers the browser logs are the ones this test asked for: the 400 of the overlapping entry and the 404 of the deleted one.
    expect(await watched.problems([...EXPECTED_FAILURES, url('/api/admin/car/vehicle-prices'), url(`/api/admin/car/vehicle-prices/${firstUrl.split('/').pop()}`)])).toEqual([]);
  });

  test('files are attached to a quote, listed, downloaded byte for byte, refused by their bytes and removed @up', async ({ page, watched }) => {
    test.setTimeout(120_000);
    await asClient(page, '192.0.2.22');
    const token = `Zf${Array.from(Date.now().toString(), (digit) => 'abcdefghij'[Number(digit)]).join('')}`;
    const name = `${token} Green`;
    await openSignIn(page);
    const number = await createWholeHomeQuote(page, name, `${token.toLowerCase()}@example.test`);
    expect(number).toMatch(/^[0-9]{8}$/);

    await page.goto(url(`/quotes/lan/${number}`));
    await expect(page).toHaveURL(url(`/login?next=%2Fquotes%2Flan%2F${number}`));
    await hydrated(page);
    await fillAndSubmit(page, EMAIL, password());
    await expect(page).toHaveURL(url(`/quotes/lan/${number}`));
    const files = page.locator('aj-attachments-panel');
    await expect(files.getByRole('heading', { level: 2, name: 'Files' })).toBeVisible();
    await expect(files).toContainText('No file is attached yet.');

    // Two real files, picked together: each is its own request, in turn, and each is listed afterwards.
    const png = Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==', 'base64');
    const pdf = Buffer.from('%PDF-1.4\n1 0 obj\n<< /Type /Catalog >>\nendobj\ntrailer\n<< /Root 1 0 R >>\n%%EOF\n');
    await page.getByLabel('Add files').setInputFiles([
      { name: 'wall-plate.png', mimeType: 'image/png', buffer: png },
      { name: 'scope of work.pdf', mimeType: 'application/pdf', buffer: pdf },
    ]);
    await expect(files).toContainText('wall-plate.png: Added.');
    await expect(files).toContainText('scope of work.pdf: Added.');
    const rows = files.locator('li.file');
    await expect(rows).toHaveCount(2);
    await expect(rows.nth(0)).toContainText('wall-plate.png');
    await expect(rows.nth(0)).toContainText('PNG');
    await expect(rows.nth(1)).toContainText('scope of work.pdf');
    await expect(rows.nth(1)).toContainText('PDF');
    await expect(rows.nth(1)).toContainText(`Added by ${EMAIL}`);

    // The download is a plain link, and the bytes that come back are the bytes that went in, as an attachment under its name.
    const download = page.waitForEvent('download');
    await files.getByRole('link', { name: 'scope of work.pdf' }).click();
    const received = await download;
    expect(received.suggestedFilename()).toBe('scope of work.pdf');
    expect(readFileSync(await received.path()).equals(pdf)).toBe(true);

    // The type is the bytes': a program named like a PDF is refused with the API's sentence, and nothing is added.
    const upload = url(`/api/admin/lan/quotes/${number}/attachments`);
    await page.getByLabel('Add files').setInputFiles([{ name: 'invoice.pdf', mimeType: 'application/pdf', buffer: Buffer.from('MZ\u0090\u0000\u0003\u0000\u0000\u0000', 'latin1') }]);
    await expect(files).toContainText("invoice.pdf: Not added. This type of file can't be attached. Use PDF, JPEG, PNG, GIF, text, DOC or DOCX.");
    await expect(rows).toHaveCount(2);

    // More than 5 in a pick is refused in the page, and sends nothing.
    await page.getByLabel('Add files').setInputFiles(['a', 'b', 'c', 'd', 'e', 'f'].map((letter) => ({ name: `${letter}.txt`, mimeType: 'text/plain', buffer: Buffer.from(letter) })));
    await expect(files).toContainText('Choose at most 5 files at a time. You chose 6. Nothing was sent.');
    await expect(rows).toHaveCount(2);
    expect(await axeViolations(page)).toEqual([]);

    // Removing asks first, in the page, and the list is read again.
    await files.getByRole('button', { name: 'Remove wall-plate.png' }).click();
    await expect(files).toContainText('Remove this file?');
    await files.getByRole('button', { name: 'Yes, remove it' }).click();
    await expect(files).toContainText('Removed wall-plate.png.');
    await expect(rows).toHaveCount(1);
    await expect(rows.nth(0)).toContainText('scope of work.pdf');
    await page.reload();
    await expect(files.locator('li.file')).toHaveCount(1);

    // The mobile width is as clean.
    await page.setViewportSize({ width: 375, height: 700 });
    await expect(files.locator('li.file')).toHaveCount(1);
    expect(await axeViolations(page)).toEqual([]);
    // The one answer the browser logs is the 400 of the refused file, which this test asked for.
    expect(await watched.problems([...EXPECTED_FAILURES, upload])).toEqual([]);
  });

  // The telemetry beacon writes nothing for a bot, and headless Chromium's own User-Agent says it is one ("HeadlessChrome"), so this
  // test is a visitor with an ordinary desktop Chrome User-Agent. That is the only difference: the page is the same.
  test.describe('visits and errors from a real beacon', () => {
    test.use({ userAgent: 'Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0.0.0 Safari/537.36' });

    test('a view and a browser error sent to the beacon are on the visits page and in the error list, opened and read as text @up', async ({ page, watched }) => {
      test.setTimeout(120_000);
      await asClient(page, '192.0.2.23');
      const token = `Zv${Array.from(Date.now().toString(), (digit) => 'abcdefghij'[Number(digit)]).join('')}`;
      const path = `/e2e-visit-${token}`;
      const message = `${token} cannot read <b>x</b>`;
      await openSignIn(page);

      // A page view and an error of the dev site, sent the way the shared library sends them: by the browser, same-origin.
      const sent = await page.evaluate(
        async (data) => {
          const response = await fetch('/api/dev/beacon', {
            method: 'POST',
            headers: { 'content-type': 'application/json' },
            body: JSON.stringify(data),
          });
          return response.status;
        },
        {
          events: [
            { type: 'view', path },
            { type: 'error', path, name: 'E2eTypeError', message, stack: `E2eTypeError: ${message}\n    at run (https://dev.localhost/main.js:1:1)` },
          ],
        },
      );
      expect(sent).toBe(204);

      await page.goto(url('/visits'));
      await expect(page).toHaveURL(url('/login?next=%2Fvisits'));
      await hydrated(page);
      await fillAndSubmit(page, EMAIL, password());
      await expect(page).toHaveURL(url('/visits'));
      await expect(page.getByRole('heading', { level: 1 })).toHaveText('Visits');
      await expect(page.getByRole('navigation', { name: 'Sections' }).getByRole('link', { name: 'Visits' })).toHaveAttribute('aria-current', 'page');

      // Views are written by a background writer, so the page is asked again until the view is in it (a few tries, 3 seconds apart).
      const row = page.locator('aj-detail-panel', { has: page.getByRole('heading', { level: 2, name: 'Top pages' }) }).locator('tbody tr', { hasText: path });
      await expect(async () => {
        await page.getByRole('button', { name: 'Search', exact: true }).click();
        await expect(row).toHaveCount(1, { timeout: 2_500 });
      }).toPass({ intervals: [3_000], timeout: 45_000 });
      await expect(row).toContainText('Portfolio');
      await expect(row).toContainText('1');
      // The day of the view is in the per-day table, and the numbers come from the API.
      await expect(page.locator('aj-detail-panel', { has: page.getByRole('heading', { level: 2, name: 'Views per day' }) }).locator('tbody tr').last()).toBeVisible();
      expect(await axeViolations(page)).toEqual([]);

      // The site filter is in the address and narrows the numbers.
      await page.getByLabel('Site').selectOption('lan');
      await expect(page).toHaveURL(/\/visits\?site=lan$/);
      await expect(row).toHaveCount(0);
      await page.getByLabel('Site').selectOption('dev');
      await expect(row).toHaveCount(1);

      // The error is in the list at once (an error is written when it arrives), by its type and its message as text.
      await page.getByRole('navigation', { name: 'Sections' }).getByRole('link', { name: 'Errors' }).click();
      await expect(page).toHaveURL(url('/errors'));
      await page.getByLabel('Message or type').fill(token);
      await page.getByRole('button', { name: 'Search', exact: true }).click();
      await expect(page).toHaveURL(url(`/errors?q=${token}`));
      const errorRow = page.locator('tbody tr', { hasText: token });
      await expect(errorRow).toHaveCount(1);
      await expect(errorRow).toContainText('E2eTypeError');
      await expect(errorRow).toContainText('Browser');
      await expect(errorRow).toContainText('Portfolio');
      await expect(errorRow).toContainText('cannot read <b>x</b>');
      await expect(errorRow.locator('b')).toHaveCount(0);
      expect(await axeViolations(page)).toEqual([]);

      await errorRow.getByRole('link', { name: 'E2eTypeError' }).click();
      await expect(page).toHaveURL(/\/errors\/browser\/[1-9][0-9]*$/);
      await expect(page.getByRole('heading', { level: 1 })).toHaveText('E2eTypeError');
      await expect(page.locator('pre.stack')).toContainText('at run (https://dev.localhost/main.js:1:1)');
      await expect(page.locator('.message')).toHaveText(message);
      await expect(page.locator('main b')).toHaveCount(0);
      await expect(page.getByText(path)).toBeVisible();
      expect(await axeViolations(page)).toEqual([]);

      // Back keeps the search; the mobile width is as clean.
      await page.getByRole('link', { name: 'Back to errors' }).click();
      await expect(page).toHaveURL(url(`/errors?q=${token}`));
      await page.setViewportSize({ width: 375, height: 700 });
      await expect(page.locator('tbody tr', { hasText: token })).toHaveCount(1);
      expect(await axeViolations(page)).toEqual([]);
      await page.goto(url(`/visits`));
      await expect(page.getByRole('heading', { level: 1 })).toHaveText('Visits');
      expect(await axeViolations(page)).toEqual([]);
      expect(await watched.problems([...EXPECTED_FAILURES])).toEqual([]);
    });
  });

  // As the beacon test above: an ordinary desktop Chrome User-Agent, since the beacon writes nothing for a bot.
  test.describe('performance and host status from a real beacon', () => {
    test.use({ userAgent: 'Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0.0.0 Safari/537.36' });

    test('five samples sent to the beacon are on the performance page with their rating in words, and the host status says the PC, the database and the Pi are up @up', async ({
      page,
      watched,
    }) => {
      test.setTimeout(120_000);
      await asClient(page, '192.0.2.24');
      const token = `Zp${Array.from(Date.now().toString(), (digit) => 'abcdefghij'[Number(digit)]).join('')}`;
      const path = `/e2e-perf-${token}`;
      await openSignIn(page);

      // Five interaction timings of the dev site: the 75th percentile of 100 to 500 ms is 400 ms, which is "needs work" for INP (good
      // is up to 200 ms, poor is over 500 ms). Sent the way the shared library sends them: by the browser, same-origin.
      const sent = await page.evaluate(
        async (data) => {
          const response = await fetch('/api/dev/beacon', {
            method: 'POST',
            headers: { 'content-type': 'application/json' },
            body: JSON.stringify(data),
          });
          return response.status;
        },
        { events: [100, 200, 300, 400, 500].map((value) => ({ type: 'vital', path, metric: 'INP', value })) },
      );
      expect(sent).toBe(204);

      await page.goto(url('/performance'));
      await expect(page).toHaveURL(url('/login?next=%2Fperformance'));
      await hydrated(page);
      await fillAndSubmit(page, EMAIL, password());
      await expect(page).toHaveURL(url('/performance'));
      await expect(page.getByRole('heading', { level: 1 })).toHaveText('Performance');
      await expect(page.getByRole('navigation', { name: 'Sections' }).getByRole('link', { name: 'Performance' })).toHaveAttribute('aria-current', 'page');

      // The host status: the API answered (the PC), the database answered it, and the edge that served this page answered its own health
      // check. The outbox is counted, and nothing about email is promised.
      const host = page.locator('aj-host-status');
      await expect(host.getByRole('heading', { level: 2, name: 'Host status' })).toBeVisible();
      await expect(host.locator('[data-check="pc"]')).toContainText('Up');
      await expect(host.locator('[data-check="db"]')).toContainText('Up');
      await expect(host.locator('[data-check="edge"]')).toContainText('Up');
      await expect(host.locator('[data-check="outbox"]')).toContainText('waiting');
      await expect(host.locator('[data-check="outbox"]')).toContainText('failed');
      await expect(host).not.toContainText(/being sent/i);

      // Vitals and request metrics are written by background writers, so the page is asked again until they are in it.
      const vital = page.locator('aj-detail-panel', { has: page.getByRole('heading', { level: 2, name: 'Page timings' }) }).locator('tbody tr', { hasText: path });
      const route = page.locator('aj-detail-panel', { has: page.getByRole('heading', { level: 2, name: 'API latency' }) }).locator('tbody tr', { hasText: '/api/admin/auth/me' });
      await expect(async () => {
        await page.getByRole('button', { name: 'Search', exact: true }).click();
        await expect(vital).toHaveCount(1, { timeout: 2_500 });
        await expect(route.first()).toBeVisible({ timeout: 2_500 });
      }).toPass({ intervals: [3_000], timeout: 45_000 });
      await expect(vital).toContainText('Portfolio');
      await expect(vital).toContainText('INP');
      await expect(vital).toContainText('400 ms');
      await expect(vital).toContainText('Needs work');
      await expect(vital).toContainText('Good: up to 200 ms. Needs work: up to 500 ms. Poor: over 500 ms.');
      await expect(vital.locator('td').last()).toHaveText('5');
      expect(await axeViolations(page)).toEqual([]);

      // The site filter is in the address and narrows the page timings.
      await page.getByLabel('Site').selectOption('lan');
      await expect(page).toHaveURL(/\/performance\?site=lan$/);
      await expect(vital).toHaveCount(0);
      await page.getByLabel('Site').selectOption('dev');
      await expect(vital).toHaveCount(1);

      await page.setViewportSize({ width: 375, height: 700 });
      await expect(vital).toHaveCount(1);
      expect(await axeViolations(page)).toEqual([]);

      // The home page has the same panel.
      await page.goto(url('/'));
      await expect(page.locator('aj-host-status [data-check="pc"]')).toContainText('Up');
      await expect(page.locator('aj-host-status [data-check="edge"]')).toContainText('Up');
      expect(await axeViolations(page)).toEqual([]);
      expect(await watched.problems([...EXPECTED_FAILURES])).toEqual([]);
    });
  });

  test('with the API down the performance page says the PC is not answering, still shows the Pi as up, and says what it cannot tell @down', async ({ page, watched }) => {
    // The page asks for the window of its address, so the answer's URL has a query: the browser's console line names that URL.
    const answered = page.waitForResponse((response) => response.url().startsWith(url('/api/admin/telemetry/performance')));
    await page.goto(url('/performance'));
    await hydrated(page);
    await expect(page.getByRole('heading', { level: 1 })).toHaveText('Performance');
    const asked = (await answered).url();
    expect((await answered).status()).toBe(503);

    // The edge answered this page and its own health check; the API behind it did not answer the status.
    const host = page.locator('aj-host-status');
    await expect(host.locator('[data-check="pc"]')).toHaveText('Not answering');
    await expect(host.locator('[data-check="edge"]')).toContainText('Up');
    await expect(host.locator('[data-check="db"]')).toContainText('Unknown');
    await expect(host.locator('[data-check="outbox"]')).toContainText('Unknown');
    await expect(host).toContainText('The PC is not answering, so the API, the database and the email outbox cannot be checked.');
    await expect(page.locator('main table')).toHaveCount(0);
    expect(await axeViolations(page)).toEqual([]);
    expect(await watched.problems([api('me'), api('antiforgery'), url('/api/admin/status'), asked])).toEqual([]);
  });

  test('with the API down the sign-in page says so on submit and keeps both fields, and the home page says it cannot tell @down', async ({ page, watched }) => {
    await openSignIn(page);
    await fillAndSubmit(page, EMAIL, 'a password');

    await expect(alertRegion(page)).toContainText("can't reach its server");
    await expect(page.getByLabel('Email')).toHaveValue(EMAIL);
    await expect(page.getByLabel('Password')).toHaveValue('a password');
    // The frame's own notice, with the admin's words (the shared one talks about a booking system).
    await expect(page.locator('aj-admin-frame [role="status"] .notice')).toContainText("can't reach its server");
    await expect(page.locator('aj-admin-frame')).not.toContainText('booking');
    expect(await watched.problems([api('me'), api('antiforgery')])).toEqual([]);

    // The guard has no answer to go on: it opens the page and says so, rather than send the visitor round in a loop.
    await page.goto(url('/'));
    await expect(page).toHaveURL(url('/'));
    await expect(page.getByRole('heading', { level: 1 })).toHaveText('Home');
    await expect(page.locator('main')).toContainText('Your session could not be checked right now');
    await expect(page.getByRole('button', { name: 'Try again' })).toBeVisible();
    expect(await watched.problems([api('me'), api('antiforgery')])).toEqual([]);
  });
});
