import { withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { provideSite } from '@aj/shared';
import { adminUnauthorizedInterceptor } from '../session/unauthorized.interceptor';
import { listItem, problem } from './quote-fixtures';
import { QuoteQueues } from './quote-queues';

const turn = () => new Promise((resolve) => setTimeout(resolve, 0));
const LIST = (r: { url: string }) => r.url === '/api/admin/quotes';

async function setup() {
  TestBed.configureTestingModule({
    providers: [provideSite('admin', withInterceptors([adminUnauthorizedInterceptor])), provideHttpClientTesting(), provideRouter([])],
  });
  const http = TestBed.inject(HttpTestingController);
  const fixture = TestBed.createComponent(QuoteQueues);
  document.body.appendChild(fixture.nativeElement);
  await fixture.whenStable();
  const root = fixture.nativeElement as HTMLElement;
  const settle = async () => {
    await turn();
    await fixture.whenStable();
  };
  const lines = () => [...root.querySelectorAll('.queues li')].map((li) => li.textContent!.replace(/\s+/g, ' ').trim());
  return { root, http, settle, lines };
}

describe('QuoteQueues', () => {
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  it('counts the pending quotes of each site from the list endpoint', async () => {
    const { http, settle, lines } = await setup();
    const lan = http.expectOne((r) => LIST(r) && r.params.get('site') === 'lan');
    const car = http.expectOne((r) => LIST(r) && r.params.get('site') === 'car');
    for (const request of [lan, car]) {
      expect(request.request.params.get('status')).toBe('Pending');
      expect(request.request.params.get('limit')).toBe('100');
    }
    lan.flush({ items: [listItem(), listItem({ quoteNumber: '22222222' }), listItem({ quoteNumber: '33333333' })], next: null });
    car.flush({ items: [listItem({ site: 'car' })], next: null });
    await settle();

    expect(lines()).toEqual(['3 pending quotes Networking', '1 pending quote Car audio']);
  });

  it('links each count to the list filtered to that site and Pending, and the last link to the whole list', async () => {
    const { root, http, settle } = await setup();
    http.expectOne((r) => LIST(r) && r.params.get('site') === 'lan').flush({ items: [], next: null });
    http.expectOne((r) => LIST(r) && r.params.get('site') === 'car').flush({ items: [], next: null });
    await settle();

    expect([...root.querySelectorAll('.queues a')].map((a) => a.getAttribute('href'))).toEqual(['/quotes?site=lan&status=Pending', '/quotes?site=car&status=Pending']);
    expect(root.querySelector('.all a')!.getAttribute('href')).toBe('/quotes');
    expect(root.querySelector('.count')!.textContent).toBe('0');
  });

  it('shows 100+ when a site has more pending quotes than a page holds', async () => {
    const { root, http, settle } = await setup();
    http.expectOne((r) => LIST(r) && r.params.get('site') === 'lan').flush({ items: Array.from({ length: 100 }, () => listItem()), next: 'MORE' });
    http.expectOne((r) => LIST(r) && r.params.get('site') === 'car').flush({ items: [], next: null });
    await settle();

    expect(root.querySelector('.count')!.textContent).toBe('100+');
  });

  it('says it could not count, and Try again counts again, when the API fails', async () => {
    const { root, http, settle, lines } = await setup();
    http.expectOne((r) => LIST(r) && r.params.get('site') === 'lan').flush(problem(503), { status: 503, statusText: 'Unavailable' });
    http.expectOne((r) => LIST(r) && r.params.get('site') === 'car').flush({ items: [], next: null });
    await settle();

    expect(root.querySelector('.queues')).toBeNull();
    expect(root.querySelector('[role="alert"]')!.textContent).toContain("can't reach its server");
    root.querySelector<HTMLButtonElement>('[role="alert"] button')!.click();
    await settle();
    http.expectOne((r) => LIST(r) && r.params.get('site') === 'lan').flush({ items: [listItem()], next: null });
    http.expectOne((r) => LIST(r) && r.params.get('site') === 'car').flush({ items: [], next: null });
    await settle();

    expect(lines()).toHaveLength(2);
  });
});
