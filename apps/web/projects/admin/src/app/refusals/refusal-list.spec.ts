import { withInterceptors } from '@angular/common/http';
import { HttpTestingController, type TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, type Params, Router, convertToParamMap, provideRouter } from '@angular/router';
import { provideSite } from '@aj/shared';
import { BehaviorSubject } from 'rxjs';
import { adminUnauthorizedInterceptor } from '../session/unauthorized.interceptor';
import { RefusalListMemory } from './refusal-filters';
import { ID, OTHER_ID, item, problem } from './refusal-fixtures';
import { RefusalList } from './refusal-list';

const turn = () => new Promise((resolve) => setTimeout(resolve, 0));
const LIST = (r: { url: string }) => r.url === '/api/admin/offline-refusals';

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
  const fixture = TestBed.createComponent(RefusalList);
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
  const rows = () => [...root.querySelectorAll('tbody tr')].map((tr) => tr.querySelector('a')!.textContent!.trim());
  return { fixture, root, http, navigate, query$, settle, answer, rows };
}

describe('RefusalList', () => {
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  it('says what these requests are and why each needs an answer by hand', async () => {
    const { http, answer, root } = await setup();
    await answer(http.expectOne(LIST), { items: [], next: null });

    expect(root.querySelector('h1')!.textContent).toBe('Refused requests');
    const sub = root.querySelector('.page-sub')!.textContent!;
    expect(sub).toContain('told we have their request while the booking system was down');
    expect(sub).toContain('refused it');
    expect(sub).toContain('answer by hand');
  });

  it('asks for the first page with the site of the address and shows the rows', async () => {
    const { http, answer, rows, root } = await setup({ site: 'car' });
    const request = http.expectOne(LIST);
    expect(request.request.params.get('site')).toBe('car');
    expect(request.request.params.has('before')).toBe(false);
    expect(root.textContent).toContain('Loading refused requests…');
    await answer(request, { items: [item({ site: 'car', name: 'Ann' }), item({ id: OTHER_ID, name: 'Bo' })], next: null });

    expect(rows()).toEqual(['Ann', 'Bo']);
    expect(root.textContent).not.toContain('Loading refused requests…');
    expect(root.querySelector('.count')!.textContent).toBe('2 requests shown');
  });

  it('shows each row with its site and kind in words, the day it was sent, why it was refused and a link to it', async () => {
    const { http, answer, root } = await setup();
    await answer(http.expectOne(LIST), {
      items: [item({ site: 'car', kind: 'consultation', detail: 'Pick another day.', title: 'Title' }), item({ id: OTHER_ID, detail: null, title: 'The time is taken.' })],
      next: null,
    });

    const [first, second] = [...root.querySelectorAll('tbody tr')];
    expect(first.textContent).toContain('Car audio');
    expect(first.textContent).toContain('Consultation request');
    expect(first.textContent).toContain('Nov 20, 2026, 3:30 PM');
    expect(first.textContent).toContain('jane@example.test');
    expect(first.textContent).toContain('Pick another day.');
    expect(first.querySelector('a')!.getAttribute('href')).toBe(`/refused-requests/car/${ID}`);
    expect(second.textContent).toContain('Booking request');
    expect(second.textContent).toContain('The time is taken.');
    expect(second.querySelector('a')!.getAttribute('href')).toBe(`/refused-requests/lan/${OTHER_ID}`);
    expect([...first.querySelectorAll('td')].every((td, index) => index === 0 || td.hasAttribute('data-label'))).toBe(true);
  });

  it('gives a row with no name its email, and one with neither a link with words in it', async () => {
    const { http, answer, rows } = await setup();
    await answer(http.expectOne(LIST), {
      items: [item({ name: null }), item({ id: OTHER_ID, name: null, email: null, phone: null }), item({ id: '11111111-1111-4111-8111-111111111111', name: '  ' })],
      next: null,
    });

    expect(rows()).toEqual(['jane@example.test', 'No name given', 'jane@example.test']);
  });

  it('shows a name, an email and a reason that hold markup as text', async () => {
    const { http, answer, root } = await setup();
    await answer(http.expectOne(LIST), { items: [item({ name: '<img src=x onerror=alert(1)>', email: '<b>e</b>', title: '<script>x</script>', detail: null })], next: null });

    expect(root.querySelector('tbody img')).toBeNull();
    expect(root.querySelector('tbody b')).toBeNull();
    expect(root.querySelector('tbody script')).toBeNull();
    expect(root.querySelector('tbody')!.textContent).toContain('<img src=x onerror=alert(1)>');
    expect(root.querySelector('tbody')!.textContent).toContain('<script>x</script>');
  });

  it('puts the site in the select from the address, and the select applies when it is changed', async () => {
    const { http, answer, navigate, root, settle } = await setup({ site: 'lan' });
    await answer(http.expectOne(LIST), { items: [], next: null });

    const select = root.querySelector<HTMLSelectElement>('#filter-site')!;
    expect(select.value).toBe('lan');
    select.value = 'car';
    select.dispatchEvent(new Event('change'));
    await settle();

    expect(navigate).toHaveBeenCalledWith([], expect.objectContaining({ queryParams: { site: 'car' } }));
    expect(http.expectOne(LIST).request.params.get('site')).toBe('car');
  });

  it('asks again when Search is pressed, since that is how the admin looks for new ones', async () => {
    const { http, answer, navigate, root, settle } = await setup({ site: 'lan' });
    await answer(http.expectOne(LIST), { items: [], next: null });

    root.querySelector<HTMLButtonElement>('button[type="submit"]')!.click();
    await settle();

    expect(navigate).not.toHaveBeenCalled();
    http.expectOne(LIST).flush({ items: [], next: null });
  });

  it('drops a site it does not recognise from the address', async () => {
    const { http, answer } = await setup({ site: 'main' });
    const request = http.expectOne(LIST);

    expect(request.request.params.has('site')).toBe(false);
    await answer(request, { items: [], next: null });
  });

  it('says there are none, and what makes one appear, when nothing is filtered', async () => {
    const { http, answer, root } = await setup();
    await answer(http.expectOne(LIST), { items: [], next: null });

    expect(root.querySelector('.empty-title')!.textContent).toBe('No refused requests.');
    expect(root.querySelector('.empty')!.textContent).toContain('booking system was down');
    expect(root.querySelector('table')).toBeNull();
    expect(root.querySelector('.empty button')).toBeNull();
  });

  it('says there are none for the site, with Clear filters, when a site is picked', async () => {
    const { http, answer, root, navigate, settle } = await setup({ site: 'car' });
    await answer(http.expectOne(LIST), { items: [], next: null });

    expect(root.querySelector('.empty-title')!.textContent).toBe('No refused requests for this site.');
    root.querySelector<HTMLButtonElement>('.empty button')!.click();
    await settle();
    expect(navigate).toHaveBeenCalledWith([], expect.objectContaining({ queryParams: {} }));
    http.expectOne(LIST).flush({ items: [], next: null });
  });

  describe('Load more', () => {
    it('is there only while the API gave a cursor, asks for the next page with it and adds the rows', async () => {
      const { http, answer, root, rows, settle } = await setup();
      await answer(http.expectOne(LIST), { items: [item({ name: 'One' })], next: 'CURSOR-1' });
      expect(root.querySelector('.count')!.textContent).toBe('1 request shown, more to load');

      root.querySelector<HTMLButtonElement>('.more button')!.click();
      await settle();
      const request = http.expectOne(LIST);
      expect(request.request.params.get('before')).toBe('CURSOR-1');
      expect(root.querySelector<HTMLButtonElement>('.more button')!.disabled).toBe(true);
      await answer(request, { items: [item({ id: OTHER_ID, name: 'Two' })], next: null });

      expect(rows()).toEqual(['One', 'Two']);
      expect(root.querySelector('.more')).toBeNull();
    });

    it('is not asked twice by a second click while the first is out', async () => {
      const { http, answer, root, settle } = await setup();
      await answer(http.expectOne(LIST), { items: [item()], next: 'C' });
      const button = root.querySelector<HTMLButtonElement>('.more button')!;
      button.click();
      button.click();
      await settle();

      await answer(http.expectOne(LIST), { items: [], next: null });
    });

    it('keeps the rows it has and says so when the next page fails', async () => {
      const { http, answer, root, rows, settle } = await setup();
      await answer(http.expectOne(LIST), { items: [item({ name: 'One' })], next: 'C' });
      root.querySelector<HTMLButtonElement>('.more button')!.click();
      await settle();
      http.expectOne(LIST).flush(problem(503), { status: 503, statusText: 'Unavailable' });
      await settle();

      expect(rows()).toEqual(['One']);
      expect(root.querySelector('[role="alert"]')!.textContent).toContain("can't reach its server");
      expect(root.querySelector<HTMLButtonElement>('.more button')!.disabled).toBe(false);
    });

    it('drops a next page that comes back after the site was changed', async () => {
      const { http, answer, query$, root, rows, settle } = await setup();
      await answer(http.expectOne(LIST), { items: [item({ name: 'One' })], next: 'C' });
      root.querySelector<HTMLButtonElement>('.more button')!.click();
      await settle();
      const late = http.expectOne(LIST);
      query$.next(convertToParamMap({ site: 'car' }));
      await settle();
      const fresh = http.expectOne(LIST);

      late.flush({ items: [item({ id: OTHER_ID, name: 'Late' })], next: null });
      await settle();
      expect(rows()).toEqual([]);
      await answer(fresh, { items: [item({ site: 'car', name: 'Fresh' })], next: null });
      expect(rows()).toEqual(['Fresh']);
    });
  });

  it('drops the answer for a site the admin has since changed', async () => {
    const { http, answer, query$, settle, rows } = await setup();
    const first = http.expectOne(LIST);
    query$.next(convertToParamMap({ site: 'car' }));
    await settle();
    const second = http.expectOne(LIST);
    expect(second.request.params.get('site')).toBe('car');

    first.flush({ items: [item({ name: 'Old' })], next: null });
    await settle();
    expect(rows()).toEqual([]);
    await answer(second, { items: [item({ site: 'car', name: 'New' })], next: null });

    expect(rows()).toEqual(['New']);
  });

  it('says it could not load, and Try again asks again, when the API is down', async () => {
    const { http, root, settle } = await setup();
    http.expectOne(LIST).flush(problem(503), { status: 503, statusText: 'Unavailable' });
    await settle();

    expect(root.querySelector('[role="alert"]')!.textContent).toContain("can't reach its server");
    expect(root.querySelector('table')).toBeNull();
    root.querySelector<HTMLButtonElement>('[role="alert"] button')!.click();
    await settle();
    http.expectOne(LIST).flush({ items: [item()], next: null });
    await settle();

    expect(root.querySelector('tbody tr')).not.toBeNull();
  });

  it('remembers the site, for the back link of a request', async () => {
    const { http, answer } = await setup({ site: 'lan' });
    await answer(http.expectOne(LIST), { items: [], next: null });

    expect(TestBed.inject(RefusalListMemory).params()).toEqual({ site: 'lan' });
  });
});
