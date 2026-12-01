import { withInterceptors } from '@angular/common/http';
import { HttpTestingController, type TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, type Params, Router, convertToParamMap, provideRouter } from '@angular/router';
import { provideSite } from '@aj/shared';
import { BehaviorSubject } from 'rxjs';
import { adminUnauthorizedInterceptor } from '../session/unauthorized.interceptor';
import { ListMemory } from './consultation-filters';
import { listItem, problem } from './consultation-fixtures';
import { ConsultationList } from './consultation-list';

const turn = () => new Promise((resolve) => setTimeout(resolve, 0));
const LIST = (r: { url: string }) => r.url === '/api/admin/consultations';

// The page with an address the test controls: navigating puts the new parameters into the address, as the router would.
async function setup(initial: Params = {}) {
  const query$ = new BehaviorSubject(convertToParamMap(initial));
  TestBed.configureTestingModule({
    providers: [
      provideSite('admin', withInterceptors([adminUnauthorizedInterceptor])),
      provideHttpClientTesting(),
      provideRouter([]),
      { provide: ActivatedRoute, useValue: { snapshot: { queryParamMap: query$.value }, queryParamMap: query$ } },
    ],
  });
  const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockImplementation(async (_commands, extras) => {
    query$.next(convertToParamMap(extras?.queryParams ?? {}));
    return true;
  });
  const http = TestBed.inject(HttpTestingController);
  const fixture = TestBed.createComponent(ConsultationList);
  document.body.appendChild(fixture.nativeElement);
  await fixture.whenStable();
  const root = fixture.nativeElement as HTMLElement;
  const settle = async () => {
    await turn();
    await fixture.whenStable();
  };
  const answer = async (request: TestRequest, body: object) => {
    request.flush(body);
    await settle();
  };
  const rows = () => [...root.querySelectorAll('tbody tr')].map((tr) => tr.querySelector('a')!.textContent);
  return { fixture, root, http, navigate, query$, settle, answer, rows };
}

describe('ConsultationList', () => {
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  it('asks for the first page with the filters of the address and shows the rows', async () => {
    const { http, answer, rows, root } = await setup({ site: 'car', status: 'Contacted', q: 'smith' });
    const request = http.expectOne(LIST);
    expect(request.request.params.get('site')).toBe('car');
    expect(request.request.params.get('status')).toBe('Contacted');
    expect(request.request.params.get('q')).toBe('smith');
    expect(request.request.params.has('before')).toBe(false);
    expect(root.textContent).toContain('Loading consultations…');
    await answer(request, { items: [listItem({ requestNumber: '11111111', site: 'car' }), listItem({ requestNumber: '22222222', status: 'Closed' })], next: null });

    expect(rows()).toEqual(['11111111', '22222222']);
    expect(root.textContent).not.toContain('Loading consultations…');
    expect(root.querySelector('.count')!.textContent).toBe('2 requests shown');
  });

  it('shows each row with its site and status in words, its received day and a link to the request', async () => {
    const { http, answer, root } = await setup();
    await answer(http.expectOne(LIST), { items: [listItem({ site: 'car', status: 'ConsultationScheduled', requestNumber: '87654321' })], next: null });

    const row = root.querySelector('tbody tr')!;
    expect(row.textContent).toContain('Car audio');
    expect(row.textContent).toContain('Consultation scheduled');
    expect(row.textContent).toContain('Nov 20, 2026');
    expect(row.textContent).toContain('jane@example.test');
    expect(row.querySelector('a')!.getAttribute('href')).toBe('/consultations/car/87654321');
  });

  it('puts the filters in the form from the address, and a select applies when it is changed', async () => {
    const { http, answer, navigate, root, settle } = await setup({ site: 'lan', q: 'ann' });
    await answer(http.expectOne(LIST), { items: [], next: null });

    expect(root.querySelector<HTMLInputElement>('#filter-q')!.value).toBe('ann');
    expect(root.querySelector<HTMLSelectElement>('#filter-site')!.value).toBe('lan');
    const status = root.querySelector<HTMLSelectElement>('#filter-status')!;
    status.value = 'Quoted';
    status.dispatchEvent(new Event('change'));
    await settle();

    expect(navigate).toHaveBeenCalledWith([], expect.objectContaining({ queryParams: { site: 'lan', status: 'Quoted', q: 'ann' } }));
    // The address changed, so the list is asked for again with the new filters.
    expect(http.expectOne(LIST).request.params.get('status')).toBe('Quoted');
  });

  it('applies the search only when it is submitted', async () => {
    const { http, answer, navigate, root, settle } = await setup();
    await answer(http.expectOne(LIST), { items: [], next: null });
    const input = root.querySelector<HTMLInputElement>('#filter-q')!;
    input.value = '  maribel ';
    input.dispatchEvent(new Event('input'));
    await settle();
    expect(navigate).not.toHaveBeenCalled();

    root.querySelector<HTMLButtonElement>('button[type="submit"]')!.click();
    await settle();

    expect(navigate).toHaveBeenCalledWith([], expect.objectContaining({ queryParams: { q: 'maribel' } }));
    expect(http.expectOne(LIST).request.params.get('q')).toBe('maribel');
  });

  it('asks again when Search is pressed with the filters it already has', async () => {
    const { http, answer, navigate, root, settle } = await setup({ q: 'ann' });
    await answer(http.expectOne(LIST), { items: [], next: null });

    root.querySelector<HTMLButtonElement>('button[type="submit"]')!.click();
    await settle();

    expect(navigate).not.toHaveBeenCalled();
    http.expectOne(LIST).flush({ items: [], next: null });
  });

  it('drops filters it does not recognise from the address', async () => {
    const { http, answer } = await setup({ site: 'main', status: 'new' });
    const request = http.expectOne(LIST);

    expect(request.request.params.has('site')).toBe(false);
    expect(request.request.params.has('status')).toBe(false);
    await answer(request, { items: [], next: null });
  });

  it('shows an empty state that explains itself, with Clear filters when a filter is set', async () => {
    const { http, answer, root, navigate, settle } = await setup({ status: 'Booked' });
    await answer(http.expectOne(LIST), { items: [], next: null });

    expect(root.querySelector('.empty-title')!.textContent).toBe('No requests match these filters.');
    expect(root.querySelector('table')).toBeNull();
    root.querySelector<HTMLButtonElement>('.empty button')!.click();
    await settle();
    expect(navigate).toHaveBeenCalledWith([], expect.objectContaining({ queryParams: {} }));
    http.expectOne(LIST).flush({ items: [], next: null });
  });

  it('says there are none yet, and what makes one appear, when nothing is filtered', async () => {
    const { http, answer, root } = await setup();
    await answer(http.expectOne(LIST), { items: [], next: null });

    expect(root.querySelector('.empty-title')!.textContent).toBe('No consultation requests yet.');
    expect(root.querySelector('.empty')!.textContent).toContain('consultation form');
    expect(root.querySelector('.empty button')).toBeNull();
  });

  describe('Load more', () => {
    it('is there only while the API gave a cursor, asks for the next page with it and adds the rows', async () => {
      const { http, answer, root, rows, settle } = await setup();
      await answer(http.expectOne(LIST), { items: [listItem({ requestNumber: '11111111' })], next: 'CURSOR-1' });
      expect(root.querySelector('.count')!.textContent).toBe('1 request shown, more to load');

      root.querySelector<HTMLButtonElement>('.more button')!.click();
      await settle();
      const request = http.expectOne(LIST);
      expect(request.request.params.get('before')).toBe('CURSOR-1');
      expect(root.querySelector<HTMLButtonElement>('.more button')!.disabled).toBe(true);
      await answer(request, { items: [listItem({ requestNumber: '22222222' })], next: null });

      expect(rows()).toEqual(['11111111', '22222222']);
      expect(root.querySelector('.more')).toBeNull();
    });

    it('is not asked twice by a second click while the first is out', async () => {
      const { http, answer, root, settle } = await setup();
      await answer(http.expectOne(LIST), { items: [listItem()], next: 'C' });
      const button = root.querySelector<HTMLButtonElement>('.more button')!;
      button.click();
      button.click();
      await settle();

      await answer(http.expectOne(LIST), { items: [], next: null });
    });

    it('keeps the rows it has and says so when the next page fails', async () => {
      const { http, answer, root, rows, settle } = await setup();
      await answer(http.expectOne(LIST), { items: [listItem({ requestNumber: '11111111' })], next: 'C' });
      root.querySelector<HTMLButtonElement>('.more button')!.click();
      await settle();
      http.expectOne(LIST).flush(problem(503), { status: 503, statusText: 'Unavailable' });
      await settle();

      expect(rows()).toEqual(['11111111']);
      expect(root.querySelector('[role="alert"]')!.textContent).toContain("can't reach its server");
      expect(root.querySelector<HTMLButtonElement>('.more button')!.disabled).toBe(false);
    });
  });

  it('drops the answer for filters the admin has since changed', async () => {
    const { http, answer, query$, settle, rows } = await setup();
    const first = http.expectOne(LIST);
    query$.next(convertToParamMap({ site: 'car' }));
    await settle();
    const second = http.expectOne(LIST);
    expect(second.request.params.get('site')).toBe('car');

    first.flush({ items: [listItem({ requestNumber: '11111111' })], next: null });
    await settle();
    expect(rows()).toEqual([]);
    await answer(second, { items: [listItem({ requestNumber: '22222222', site: 'car' })], next: null });

    expect(rows()).toEqual(['22222222']);
  });

  it('says it could not load, and Try again asks again, when the API is down', async () => {
    const { http, root, settle } = await setup();
    http.expectOne(LIST).flush(problem(503), { status: 503, statusText: 'Unavailable' });
    await settle();

    expect(root.querySelector('[role="alert"]')!.textContent).toContain("can't reach its server");
    expect(root.querySelector('table')).toBeNull();
    root.querySelector<HTMLButtonElement>('[role="alert"] button')!.click();
    await settle();
    http.expectOne(LIST).flush({ items: [listItem()], next: null });
    await settle();

    expect(root.querySelector('tbody tr')).not.toBeNull();
  });

  it('remembers the filters, for the back link of a request', async () => {
    const { http, answer } = await setup({ site: 'lan', status: 'New' });
    await answer(http.expectOne(LIST), { items: [], next: null });

    expect(TestBed.inject(ListMemory).params()).toEqual({ site: 'lan', status: 'New' });
  });
});
