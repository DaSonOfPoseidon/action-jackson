import { withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { provideSite } from '@aj/shared';
import { addDays, todayInChicago } from '../appointments/appointment-models';
import { listItem, problem } from '../consultations/consultation-fixtures';
import { item } from '../refusals/refusal-fixtures';
import { AdminSession } from '../session/admin-session';
import { hostStatus } from '../status/host-status-fixtures';
import { adminUnauthorizedInterceptor } from '../session/unauthorized.interceptor';
import { Home } from './home';

const turn = () => new Promise((resolve) => setTimeout(resolve, 0));
const LIST = (r: { url: string }) => r.url === '/api/admin/consultations';
const APPOINTMENTS = (r: { url: string }) => r.url === '/api/admin/appointments';
const QUOTES = (r: { url: string }) => r.url === '/api/admin/quotes';
const INVOICES = (r: { url: string }) => r.url === '/api/admin/invoices';
const REFUSALS = (r: { url: string }) => r.url === '/api/admin/offline-refusals';
const STATUS = (r: { url: string }) => r.url === '/api/admin/status';
const HEALTHZ = (r: { url: string }) => r.url === '/healthz';
const refusal = () => item();
const ME = { email: 'admin@example.test', roles: ['superadmin'] };

// The page as the router opens it: the guard has already asked who is signed in, so `signedIn` makes the session know the
// admin before the page is created.
async function setup(signedIn = false) {
  TestBed.configureTestingModule({
    providers: [provideSite('admin', withInterceptors([adminUnauthorizedInterceptor])), provideHttpClientTesting(), provideRouter([])],
  });
  const http = TestBed.inject(HttpTestingController);
  const navigateSpy = vi.spyOn(TestBed.inject(Router), 'navigateByUrl').mockResolvedValue(true);
  const session = TestBed.inject(AdminSession);
  if (signedIn) {
    const check = session.check();
    http.expectOne('/api/admin/auth/me').flush(ME);
    await check;
  }
  const fixture = TestBed.createComponent(Home);
  document.body.appendChild(fixture.nativeElement);
  await fixture.whenStable();
  const root = fixture.nativeElement as HTMLElement;
  const settle = async () => {
    await turn();
    await fixture.whenStable();
  };
  // The host status is its own component too, with two calls: the API's status and the edge's health.
  // The refused-request, quote, invoice and appointment counts are their own components, loaded when the page is shown: each makes its
  // list calls, answered with nothing (the appointments' three: today, needing review from today, and needing review in the past days).
  const queues = async () => {
    await settle();
    http.expectOne((r) => REFUSALS(r) && r.params.get('site') === 'lan').flush({ items: [], next: null });
    http.expectOne((r) => REFUSALS(r) && r.params.get('site') === 'car').flush({ items: [], next: null });
    http.expectOne((r) => QUOTES(r) && r.params.get('site') === 'lan').flush({ items: [], next: null });
    http.expectOne((r) => QUOTES(r) && r.params.get('site') === 'car').flush({ items: [], next: null });
    for (const site of ['lan', 'car']) {
      for (const status of ['Draft', 'Overdue']) {
        http.expectOne((r) => INVOICES(r) && r.params.get('site') === site && r.params.get('status') === status).flush({ items: [], next: null });
      }
    }
    http.expectOne((r) => APPOINTMENTS(r) && !r.params.has('status')).flush({ items: [], truncated: false });
    http.expectOne((r) => APPOINTMENTS(r) && r.params.get('status') === 'NeedsReview' && r.params.get('from') === todayInChicago()).flush({ items: [], truncated: false });
    http.expectOne((r) => APPOINTMENTS(r) && r.params.get('status') === 'NeedsReview' && r.params.get('to') === addDays(todayInChicago(), -1)).flush({ items: [], truncated: false });
    http.expectOne(STATUS).flush(hostStatus());
    http.expectOne(HEALTHZ).flush({ status: 'ok' });
    await settle();
  };
  return { root, http, navigateSpy, session, settle, queues };
}

describe('Home', () => {
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  it('says who is signed in and counts the new consultation requests of each site, from the list endpoint', async () => {
    const { root, http, settle, queues } = await setup(true);
    const lan = http.expectOne((r) => LIST(r) && r.params.get('site') === 'lan');
    const car = http.expectOne((r) => LIST(r) && r.params.get('site') === 'car');
    for (const request of [lan, car]) {
      expect(request.request.params.get('status')).toBe('New');
      expect(request.request.params.get('limit')).toBe('100');
    }
    lan.flush({ items: [listItem(), listItem({ requestNumber: '22222222' }), listItem({ requestNumber: '33333333' })], next: null });
    car.flush({ items: [listItem({ site: 'car' })], next: null });
    await settle();
    await queues();

    expect(root.querySelector('h1')!.textContent).toBe('Home');
    expect(root.textContent).toContain('Signed in as admin@example.test.');
    const lines = [...root.querySelectorAll('section[aria-labelledby="waiting-title"] .queues li')].map((li) => li.textContent!.replace(/\s+/g, ' ').trim());
    expect(lines).toEqual(['3 new consultation requests Networking', '1 new consultation request Car audio']);
  });

  it('shows the refused requests right after the new consultation requests, each count linking to its site', async () => {
    const { root, http, settle } = await setup(true);
    http.expectOne((r) => LIST(r) && r.params.get('site') === 'lan').flush({ items: [], next: null });
    http.expectOne((r) => LIST(r) && r.params.get('site') === 'car').flush({ items: [], next: null });
    await settle();
    await settle();
    http.expectOne((r) => REFUSALS(r) && r.params.get('site') === 'lan').flush({ items: [refusal(), refusal()], next: null });
    http.expectOne((r) => REFUSALS(r) && r.params.get('site') === 'car').flush({ items: Array.from({ length: 100 }, () => refusal()), next: 'MORE' });
    http.expectOne((r) => QUOTES(r) && r.params.get('site') === 'lan').flush({ items: [], next: null });
    http.expectOne((r) => QUOTES(r) && r.params.get('site') === 'car').flush({ items: [], next: null });
    for (const site of ['lan', 'car']) {
      for (const status of ['Draft', 'Overdue']) {
        http.expectOne((r) => INVOICES(r) && r.params.get('site') === site && r.params.get('status') === status).flush({ items: [], next: null });
      }
    }
    for (const request of http.match(APPOINTMENTS)) {
      request.flush({ items: [], truncated: false });
    }
    http.expectOne(STATUS).flush(hostStatus());
    http.expectOne(HEALTHZ).flush({ status: 'ok' });
    await settle();

    const panels = [...root.querySelectorAll('section.panel > h2')].map((h2) => h2.textContent);
    expect(panels.slice(0, 3)).toEqual(['Waiting for an answer', 'Refused after an outage', 'Quotes']);
    const lines = [...root.querySelectorAll('section[aria-labelledby="refusals-title"] .queues li')].map((li) => li.textContent!.replace(/\s+/g, ' ').trim());
    expect(lines).toEqual(['2 refused requests Networking', '100+ refused requests Car audio']);
  });

  it('shows the host status below the counts, asked once the page is shown', async () => {
    const { root, http, settle, queues } = await setup(true);
    http.expectOne((r) => LIST(r) && r.params.get('site') === 'lan').flush({ items: [], next: null });
    http.expectOne((r) => LIST(r) && r.params.get('site') === 'car').flush({ items: [], next: null });
    await settle();
    await queues();

    expect(root.querySelector('aj-host-status h2')!.textContent).toBe('Host status');
    expect(root.querySelector('[data-check="pc"]')!.textContent).toContain('Up');
    expect(root.querySelector('[data-check="edge"]')!.textContent).toContain('Up');
  });

  it('links each count to the list filtered to that site and New, and the last link to the whole list', async () => {
    const { root, http, settle, queues } = await setup(true);
    http.expectOne((r) => LIST(r) && r.params.get('site') === 'lan').flush({ items: [], next: null });
    http.expectOne((r) => LIST(r) && r.params.get('site') === 'car').flush({ items: [], next: null });
    await settle();
    await queues();

    const hrefs = [...root.querySelectorAll('section[aria-labelledby="waiting-title"] .queues a')].map((a) => a.getAttribute('href'));
    expect(hrefs).toEqual(['/consultations?site=lan&status=New', '/consultations?site=car&status=New']);
    expect(root.querySelector('section[aria-labelledby="waiting-title"] .all a')!.getAttribute('href')).toBe('/consultations');
    expect(root.querySelector('section[aria-labelledby="waiting-title"] .count')!.textContent).toBe('0');
  });

  it('shows 100+ when a site has more new requests than a page holds', async () => {
    const { root, http, settle, queues } = await setup(true);
    http.expectOne((r) => LIST(r) && r.params.get('site') === 'lan').flush({ items: Array.from({ length: 100 }, () => listItem()), next: 'MORE' });
    http.expectOne((r) => LIST(r) && r.params.get('site') === 'car').flush({ items: [], next: null });
    await settle();
    await queues();

    expect(root.querySelector('section[aria-labelledby="waiting-title"] .count')!.textContent).toBe('100+');
  });

  it('says it could not count, and Try again counts again, when the API fails', async () => {
    const { root, http, settle, queues } = await setup(true);
    http.expectOne((r) => LIST(r) && r.params.get('site') === 'lan').flush(problem(503), { status: 503, statusText: 'Unavailable' });
    http.expectOne((r) => LIST(r) && r.params.get('site') === 'car').flush({ items: [], next: null });
    await settle();
    await queues();

    const waiting = 'section[aria-labelledby="waiting-title"]';
    expect(root.querySelector(`${waiting} .queues`)).toBeNull();
    expect(root.querySelector(`${waiting} [role="alert"]`)!.textContent).toContain("can't reach its server");
    root.querySelector<HTMLButtonElement>(`${waiting} [role="alert"] button`)!.click();
    await settle();
    http.expectOne((r) => LIST(r) && r.params.get('site') === 'lan').flush({ items: [listItem()], next: null });
    http.expectOne((r) => LIST(r) && r.params.get('site') === 'car').flush({ items: [], next: null });
    await settle();

    expect(root.querySelectorAll(`${waiting} .queues li`)).toHaveLength(2);
  });

  it('says it cannot tell, and offers another try, when the API did not answer about the session', async () => {
    const { root, http, session, settle, queues } = await setup();
    const check = session.check();
    http.expectOne('/api/admin/auth/me').flush({ title: 'Service Unavailable', status: 503 }, { status: 503, statusText: 'Unavailable' });
    await check;
    await settle();

    expect(root.textContent).toContain('Your session could not be checked right now');
    expect(root.textContent).not.toContain('Signed in as');
    expect(root.querySelector('.queues')).toBeNull();
    expect(root.querySelector('aj-appointment-queues')).toBeNull();
    expect(root.querySelector('aj-refusal-queues')).toBeNull();
    expect(root.querySelector('aj-quote-queues')).toBeNull();
    expect(root.querySelector('aj-invoice-queues')).toBeNull();
    expect(root.querySelector('aj-host-status')).toBeNull();

    root.querySelector<HTMLButtonElement>('.retry')!.click();
    await settle();
    http.expectOne('/api/admin/auth/me').flush(ME);
    await settle();

    expect(root.textContent).toContain('Signed in as admin@example.test.');
    expect(root.querySelector('.retry')).toBeNull();
    http.expectOne((r) => LIST(r) && r.params.get('site') === 'lan').flush({ items: [], next: null });
    http.expectOne((r) => LIST(r) && r.params.get('site') === 'car').flush({ items: [], next: null });
    await settle();
    await queues();
    expect(root.querySelectorAll('section[aria-labelledby="waiting-title"] .queues li')).toHaveLength(2);
  });

  it('goes to the sign-in page when the other try finds the session ended', async () => {
    const { root, http, navigateSpy, session, settle } = await setup();
    const check = session.check();
    http.expectOne('/api/admin/auth/me').flush({ title: 'Service Unavailable', status: 503 }, { status: 503, statusText: 'Unavailable' });
    await check;
    await settle();

    root.querySelector<HTMLButtonElement>('.retry')!.click();
    await settle();
    http.expectOne('/api/admin/auth/me').flush({ title: 'Unauthorized', status: 401 }, { status: 401, statusText: 'Unauthorized' });
    await settle();

    expect(navigateSpy).toHaveBeenCalledWith('/login?next=%2F');
  });
});
