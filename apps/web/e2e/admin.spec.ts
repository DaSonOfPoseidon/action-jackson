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
//               about 25 admin calls (of 100): the home counts, the list and its search, the request, two saves, reloads, axe
// Wrong passwords of the real account are 1 in the whole run: five in a row would lock it for 30 minutes, and any sign-in
// resets the count. The 429 test uses an unknown email so it can never lock the account everyone else signs in with.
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
    await expect(page.locator('.queues li')).toHaveCount(2);
    await page.locator('.queues a', { hasText: 'Networking' }).click();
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
