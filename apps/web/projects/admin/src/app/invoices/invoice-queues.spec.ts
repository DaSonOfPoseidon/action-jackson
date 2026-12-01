import { withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { provideSite } from '@aj/shared';
import { adminUnauthorizedInterceptor } from '../session/unauthorized.interceptor';
import { listItem, problem } from './invoice-fixtures';
import { InvoiceQueues } from './invoice-queues';

const turn = () => new Promise((resolve) => setTimeout(resolve, 0));
const LIST = (r: { url: string }) => r.url === '/api/admin/invoices';
const ASK = (site: string, status: string) => (r: { url: string; params: { get(name: string): string | null } }) =>
  LIST(r) && r.params.get('site') === site && r.params.get('status') === status;

async function setup() {
  TestBed.configureTestingModule({
    providers: [provideSite('admin', withInterceptors([adminUnauthorizedInterceptor])), provideHttpClientTesting(), provideRouter([])],
  });
  const http = TestBed.inject(HttpTestingController);
  const fixture = TestBed.createComponent(InvoiceQueues);
  document.body.appendChild(fixture.nativeElement);
  await fixture.whenStable();
  const root = fixture.nativeElement as HTMLElement;
  const settle = async () => {
    await turn();
    await fixture.whenStable();
  };
  const lines = () => [...root.querySelectorAll('.queues li')].map((li) => li.textContent!.replace(/\s+/g, ' ').trim());
  // Answers the four counts: the Draft and the Overdue invoices of each site.
  const answerAll = (counts: Partial<Record<string, { items: object[]; next: string | null }>> = {}) => {
    for (const site of ['lan', 'car']) {
      for (const status of ['Draft', 'Overdue']) {
        http.expectOne(ASK(site, status)).flush(counts[`${site}/${status}`] ?? { items: [], next: null });
      }
    }
  };
  return { root, http, settle, lines, answerAll };
}

describe('InvoiceQueues', () => {
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  it('counts the draft and the overdue invoices of each site from the list endpoint', async () => {
    const { http, settle, lines } = await setup();
    for (const request of http.match(LIST)) {
      expect(request.request.params.get('limit')).toBe('100');
      const site = request.request.params.get('site')!;
      const status = request.request.params.get('status')!;
      const count = site === 'lan' ? (status === 'Draft' ? 2 : 1) : status === 'Draft' ? 0 : 3;
      request.flush({ items: Array.from({ length: count }, () => listItem()), next: null });
    }
    await settle();

    expect(lines()).toEqual([
      '2 draft invoices to send Networking',
      '1 overdue invoice Networking',
      '0 draft invoices to send Car audio',
      '3 overdue invoices Car audio',
    ]);
  });

  it('links each count to the list filtered to that site and status, and the last link to the whole list', async () => {
    const { root, settle, answerAll } = await setup();
    answerAll();
    await settle();

    expect([...root.querySelectorAll('.queues a')].map((a) => a.getAttribute('href'))).toEqual([
      '/invoices?site=lan&status=Draft',
      '/invoices?site=lan&status=Overdue',
      '/invoices?site=car&status=Draft',
      '/invoices?site=car&status=Overdue',
    ]);
    expect(root.querySelector('.all a')!.getAttribute('href')).toBe('/invoices');
  });

  it('shows 100+ when a site has more than a page of them', async () => {
    const { root, settle, answerAll } = await setup();
    answerAll({ 'lan/Overdue': { items: Array.from({ length: 100 }, () => listItem()), next: 'MORE' } });
    await settle();

    expect(root.querySelectorAll('.count')[1].textContent).toBe('100+');
  });

  it('says it could not count, and Try again counts again, when the API fails', async () => {
    const { root, http, settle, lines, answerAll } = await setup();
    http.expectOne(ASK('lan', 'Draft')).flush(problem(503), { status: 503, statusText: 'Unavailable' });
    http.expectOne(ASK('lan', 'Overdue')).flush({ items: [], next: null });
    http.expectOne(ASK('car', 'Draft')).flush({ items: [], next: null });
    http.expectOne(ASK('car', 'Overdue')).flush({ items: [], next: null });
    await settle();

    expect(root.querySelector('.queues')).toBeNull();
    expect(root.querySelector('[role="alert"]')!.textContent).toContain("can't reach its server");
    root.querySelector<HTMLButtonElement>('[role="alert"] button')!.click();
    await settle();
    answerAll();
    await settle();

    expect(lines()).toHaveLength(4);
  });
});
