import { withInterceptors } from '@angular/common/http';
import { HttpTestingController, type TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, type Params, Router, convertToParamMap, provideRouter } from '@angular/router';
import { provideSite } from '@aj/shared';
import { BehaviorSubject } from 'rxjs';
import { adminUnauthorizedInterceptor } from '../session/unauthorized.interceptor';
import { ErrorList } from './error-list';
import { errorItem, problem } from './telemetry-fixtures';
import { ErrorListMemory } from './telemetry-filters';

const turn = () => new Promise((resolve) => setTimeout(resolve, 0));
const LIST = (r: { url: string }) => r.url === '/api/admin/telemetry/errors';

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
  const fixture = TestBed.createComponent(ErrorList);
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
  const rows = () => [...root.querySelectorAll('tbody tr')].map((tr) => tr.querySelector('a')!.getAttribute('href'));
  return { fixture, root, http, navigate, query$, settle, answer, rows };
}

describe('ErrorList', () => {
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  it('asks for the first page with the filters of the address and shows the rows', async () => {
    const { http, answer, rows, root } = await setup({ source: 'Browser', site: 'lan', q: 'boom' });
    const request = http.expectOne(LIST);
    expect(request.request.params.get('source')).toBe('Browser');
    expect(request.request.params.get('site')).toBe('lan');
    expect(request.request.params.get('q')).toBe('boom');
    expect(request.request.params.has('before')).toBe(false);
    expect(root.textContent).toContain('Loading errors…');
    await answer(request, { items: [errorItem({ id: 12 }), errorItem({ source: 'Api', id: 3, site: null })], next: null });

    expect(rows()).toEqual(['/errors/browser/12', '/errors/api/3']);
    expect(root.textContent).not.toContain('Loading errors…');
    expect(root.querySelector('.count')!.textContent).toBe('2 errors shown');
  });

  it('shows each row with the type, the message as text, the source and site in words, the count and Chicago times', async () => {
    const { http, answer, root } = await setup();
    await answer(http.expectOne(LIST), {
      items: [errorItem({ type: 'RangeError', message: 'Invalid array length', count: 1234, pathOrUrl: '/book' })],
      next: null,
    });

    const row = root.querySelector('tbody tr')!;
    expect(row.querySelector('a')!.textContent).toBe('RangeError');
    expect(row.textContent).toContain('Invalid array length');
    expect(row.textContent).toContain('/book');
    expect(row.textContent).toContain('Browser');
    expect(row.textContent).toContain('Networking');
    expect(row.textContent).toContain('1,234');
    expect(row.textContent).toContain('Nov 20, 2026');
    expect(row.textContent).toContain('Nov 30, 2026');
  });

  it('says None for an error with no site, and shows a message with HTML in it as text', async () => {
    const { http, answer, root } = await setup();
    await answer(http.expectOne(LIST), {
      items: [errorItem({ site: null, message: '<img src=x onerror=alert(1)>' })],
      next: null,
    });

    const row = root.querySelector('tbody tr')!;
    expect(row.textContent).toContain('None');
    expect(row.textContent).toContain('<img src=x onerror=alert(1)>');
    expect(root.querySelector('tbody img')).toBeNull();
  });

  it('puts the filters in the form from the address, and a select applies when it is changed', async () => {
    const { http, answer, navigate, root, settle } = await setup({ site: 'lan', q: 'ann' });
    await answer(http.expectOne(LIST), { items: [], next: null });

    expect(root.querySelector<HTMLInputElement>('#filter-q')!.value).toBe('ann');
    expect(root.querySelector<HTMLSelectElement>('#filter-site')!.value).toBe('lan');
    const source = root.querySelector<HTMLSelectElement>('#filter-source')!;
    source.value = 'Api';
    source.dispatchEvent(new Event('change'));
    await settle();

    expect(navigate).toHaveBeenCalledWith([], expect.objectContaining({ queryParams: { source: 'Api', site: 'lan', q: 'ann' } }));
    expect(http.expectOne(LIST).request.params.get('source')).toBe('Api');
  });

  it('applies the search only when it is submitted', async () => {
    const { http, answer, navigate, root, settle } = await setup();
    await answer(http.expectOne(LIST), { items: [], next: null });
    const input = root.querySelector<HTMLInputElement>('#filter-q')!;
    input.value = '  boom ';
    input.dispatchEvent(new Event('input'));
    await settle();
    expect(navigate).not.toHaveBeenCalled();

    root.querySelector<HTMLButtonElement>('button[type="submit"]')!.click();
    await settle();

    expect(navigate).toHaveBeenCalledWith([], expect.objectContaining({ queryParams: { q: 'boom' } }));
    expect(http.expectOne(LIST).request.params.get('q')).toBe('boom');
  });

  it('drops filters it does not recognise from the address', async () => {
    const { http, answer } = await setup({ source: 'Edge', site: 'admin' });
    const request = http.expectOne(LIST);

    expect(request.request.params.has('source')).toBe(false);
    expect(request.request.params.has('site')).toBe(false);
    await answer(request, { items: [], next: null });
  });

  it('shows an empty state that explains itself, with Clear filters when a filter is set', async () => {
    const { http, answer, root, navigate, settle } = await setup({ source: 'Api' });
    await answer(http.expectOne(LIST), { items: [], next: null });

    expect(root.querySelector('.empty-title')!.textContent).toBe('No errors match these filters.');
    expect(root.querySelector('table')).toBeNull();
    root.querySelector<HTMLButtonElement>('.empty button')!.click();
    await settle();
    expect(navigate).toHaveBeenCalledWith([], expect.objectContaining({ queryParams: {} }));
    http.expectOne(LIST).flush({ items: [], next: null });
  });

  it('says none were reported, and what makes one appear, when nothing is filtered', async () => {
    const { http, answer, root } = await setup();
    await answer(http.expectOne(LIST), { items: [], next: null });

    expect(root.querySelector('.empty-title')!.textContent).toBe('No errors reported.');
    expect(root.querySelector('.empty button')).toBeNull();
  });

  describe('Load more', () => {
    it('is there only while the API gave a cursor, asks for the next page with it and adds the rows', async () => {
      const { http, answer, root, rows, settle } = await setup();
      await answer(http.expectOne(LIST), { items: [errorItem({ id: 5 })], next: 'CURSOR-1' });
      expect(root.querySelector('.count')!.textContent).toBe('1 error shown, more to load');

      root.querySelector<HTMLButtonElement>('.more button')!.click();
      await settle();
      const request = http.expectOne(LIST);
      expect(request.request.params.get('before')).toBe('CURSOR-1');
      expect(root.querySelector<HTMLButtonElement>('.more button')!.disabled).toBe(true);
      await answer(request, { items: [errorItem({ source: 'Api', id: 4 })], next: null });

      expect(rows()).toEqual(['/errors/browser/5', '/errors/api/4']);
      expect(root.querySelector('.more')).toBeNull();
    });

    it('keeps the rows it has and says so when the next page fails', async () => {
      const { http, answer, root, rows, settle } = await setup();
      await answer(http.expectOne(LIST), { items: [errorItem({ id: 5 })], next: 'C' });
      root.querySelector<HTMLButtonElement>('.more button')!.click();
      await settle();
      http.expectOne(LIST).flush(problem(503), { status: 503, statusText: 'Unavailable' });
      await settle();

      expect(rows()).toEqual(['/errors/browser/5']);
      expect(root.querySelector('[role="alert"]')!.textContent).toContain("can't reach its server");
      expect(root.querySelector<HTMLButtonElement>('.more button')!.disabled).toBe(false);
    });

    it('drops a next page that comes back after the filters changed', async () => {
      const { http, answer, root, query$, rows, settle } = await setup();
      await answer(http.expectOne(LIST), { items: [errorItem({ id: 5 })], next: 'C' });
      root.querySelector<HTMLButtonElement>('.more button')!.click();
      await settle();
      const stale = http.expectOne(LIST);

      query$.next(convertToParamMap({ source: 'Api' }));
      await settle();
      const fresh = http.expectOne(LIST);
      stale.flush({ items: [errorItem({ id: 99 })], next: null });
      await settle();
      expect(rows()).toEqual([]);
      await answer(fresh, { items: [errorItem({ source: 'Api', id: 7 })], next: null });

      expect(rows()).toEqual(['/errors/api/7']);
    });
  });

  it('drops the answer for filters the admin has since changed', async () => {
    const { http, answer, query$, settle, rows } = await setup();
    const first = http.expectOne(LIST);
    query$.next(convertToParamMap({ site: 'car' }));
    await settle();
    const second = http.expectOne(LIST);
    expect(second.request.params.get('site')).toBe('car');

    first.flush({ items: [errorItem({ id: 1 })], next: null });
    await settle();
    expect(rows()).toEqual([]);
    await answer(second, { items: [errorItem({ id: 2, site: 'car' })], next: null });

    expect(rows()).toEqual(['/errors/browser/2']);
  });

  it('says it could not load, and Try again asks again, when the API is down', async () => {
    const { http, root, settle } = await setup();
    http.expectOne(LIST).flush(problem(503), { status: 503, statusText: 'Unavailable' });
    await settle();

    expect(root.querySelector('[role="alert"]')!.textContent).toContain("can't reach its server");
    expect(root.querySelector('table')).toBeNull();
    root.querySelector<HTMLButtonElement>('[role="alert"] button')!.click();
    await settle();
    http.expectOne(LIST).flush({ items: [errorItem()], next: null });
    await settle();

    expect(root.querySelector('tbody tr')).not.toBeNull();
  });

  it('remembers the filters, for the back link of an error', async () => {
    const { http, answer } = await setup({ source: 'Browser', site: 'lan' });
    await answer(http.expectOne(LIST), { items: [], next: null });

    expect(TestBed.inject(ErrorListMemory).params()).toEqual({ source: 'Browser', site: 'lan' });
  });
});
