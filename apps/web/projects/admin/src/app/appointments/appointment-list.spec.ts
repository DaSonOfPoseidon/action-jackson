import { withInterceptors } from '@angular/common/http';
import { HttpTestingController, type TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, type Params, Router, convertToParamMap, provideRouter } from '@angular/router';
import { provideSite } from '@aj/shared';
import { BehaviorSubject } from 'rxjs';
import { adminUnauthorizedInterceptor } from '../session/unauthorized.interceptor';
import { ID, item, problem } from './appointment-fixtures';
import { AppointmentList } from './appointment-list';
import { AppointmentMemory } from './appointment-filters';
import { addDays, mondayOf, todayInChicago } from './appointment-models';

const turn = () => new Promise((resolve) => setTimeout(resolve, 0));
const LIST = (r: { url: string }) => r.url === '/api/admin/appointments';

// Late on Monday the 30th and early on Tuesday the 1st in Chicago, and Wednesday morning (CST, UTC-6).
const LATE_MONDAY = item({ id: 'a', customerName: 'Late Monday', startsAt: '2026-12-01T05:30:00+00:00', endsAt: '2026-12-01T06:00:00+00:00' });
const EARLY_TUESDAY = item({ id: 'b', customerName: 'Early Tuesday', site: 'car', status: 'NeedsReview', startsAt: '2026-12-01T06:30:00+00:00', endsAt: '2026-12-01T07:30:00+00:00', quoteNumber: null });
const WEDNESDAY = item({ id: 'c', customerName: 'Wednesday', startsAt: '2026-12-02T15:00:00+00:00', endsAt: '2026-12-02T17:00:00+00:00' });

// The page with an address the test controls: navigating puts the new parameters into the address, as the router would.
async function setup(initial: Params = { from: '2026-11-30' }) {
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
  const fixture = TestBed.createComponent(AppointmentList);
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
  const click = async (selector: string) => {
    root.querySelector<HTMLButtonElement>(selector)!.click();
    await settle();
  };
  const buttonNamed = (name: string) => [...root.querySelectorAll<HTMLButtonElement>('button')].find((b) => b.textContent!.trim() === name)!;
  return { fixture, root, http, navigate, query$, settle, answer, click, buttonNamed };
}

describe('AppointmentList', () => {
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  it('asks for the seven days from the first day of the address, with its filters, and groups the rows by Chicago day', async () => {
    const { http, answer, root } = await setup({ from: '2026-11-30', site: 'lan', status: 'Scheduled', q: 'smith' });
    const request = http.expectOne(LIST);
    expect(request.request.params.get('from')).toBe('2026-11-30');
    expect(request.request.params.get('to')).toBe('2026-12-06');
    expect(request.request.params.get('site')).toBe('lan');
    expect(request.request.params.get('status')).toBe('Scheduled');
    expect(request.request.params.get('q')).toBe('smith');
    expect(root.textContent).toContain('Loading appointments…');
    await answer(request, { items: [LATE_MONDAY, EARLY_TUESDAY, WEDNESDAY], truncated: false });

    const titles = [...root.querySelectorAll('.day-title')].map((h) => h.textContent!.trim());
    expect(titles).toEqual(['Mon, Nov 30', 'Tue, Dec 1', 'Wed, Dec 2']);
    // 11:30 PM on Monday is Monday in Chicago though it is Tuesday in UTC.
    const first = root.querySelector('section.day-group')!;
    expect(first.querySelector('tbody tr')!.textContent).toContain('Late Monday');
    expect(first.querySelector('tbody a')!.textContent!.trim()).toBe('11:30 PM – 12:00 AM');
    expect(root.querySelector('.range')!.textContent).toBe('Nov 30 – Dec 6, 2026');
    expect(root.querySelector('.count')!.textContent).toBe('3 appointments shown');
  });

  it('shows each row with its site, status word, quote and a link to the appointment', async () => {
    const { http, answer, root } = await setup();
    await answer(http.expectOne(LIST), { items: [EARLY_TUESDAY], truncated: false });

    const row = root.querySelector('tbody tr')!;
    expect(row.querySelector('a')!.getAttribute('href')).toBe('/appointments/car/b');
    expect(row.textContent).toContain('Car audio');
    expect(row.textContent).toContain('Needs review');
    expect(row.textContent).toContain('Early Tuesday');
    expect(row.textContent).toContain('None');
    expect(root.querySelector('.count')!.textContent).toBe('1 appointment shown');
  });

  it('opens on the list of seven days from today when the address has no date', async () => {
    const { http, answer } = await setup({});
    const request = http.expectOne(LIST);
    const today = todayInChicago();
    expect(request.request.params.get('from')).toBe(today);
    expect(request.request.params.get('to')).toBe(addDays(today, 6));
    await answer(request, { items: [], truncated: false });
  });

  it('asks for the end the address names, as the home page links to it', async () => {
    const { http, answer } = await setup({ from: '2026-12-02', to: '2026-12-02', site: 'car', status: 'NeedsReview' });
    const request = http.expectOne(LIST);
    expect(request.request.params.get('from')).toBe('2026-12-02');
    expect(request.request.params.get('to')).toBe('2026-12-02');
    await answer(request, { items: [], truncated: false });
  });

  it('says there are no appointments in the days, and offers nothing to clear when there is no filter', async () => {
    const { http, answer, root } = await setup();
    await answer(http.expectOne(LIST), { items: [], truncated: false });

    expect(root.querySelector('.empty-title')!.textContent).toBe('No appointments in these days.');
    expect(root.querySelector('.empty button')).toBeNull();
    expect(root.querySelector('table')).toBeNull();
  });

  it('says no appointment matches when a filter is set, and Clear filters clears them but keeps the days', async () => {
    const { http, answer, root, navigate, click, settle } = await setup({ from: '2026-11-30', q: 'zzz', view: 'week' });
    await answer(http.expectOne(LIST), { items: [], truncated: false });

    expect(root.querySelector('.empty-title')!.textContent).toBe('No appointments match these filters.');
    await click('.empty button');
    expect(navigate).toHaveBeenCalledWith([], expect.objectContaining({ queryParams: { view: 'week', from: '2026-11-30' } }));
    http.expectOne(LIST).flush({ items: [], truncated: false });
    await settle();
  });

  it('says only the first 1000 are shown when the API cut the list', async () => {
    const { http, answer, root } = await setup();
    await answer(http.expectOne(LIST), { items: [WEDNESDAY], truncated: true });

    expect(root.querySelector('.notice')!.textContent).toContain('first 1000');
  });

  describe('the week', () => {
    it('is the Monday-to-Sunday week that holds the first day, seven columns with the time, customer, site and status of each block', async () => {
      const { http, answer, root } = await setup({ view: 'week', from: '2026-12-03' });
      const request = http.expectOne(LIST);
      expect(request.request.params.get('from')).toBe('2026-11-30');
      expect(request.request.params.get('to')).toBe('2026-12-06');
      await answer(request, { items: [LATE_MONDAY, EARLY_TUESDAY, WEDNESDAY], truncated: false });

      const columns = [...root.querySelectorAll('.week .column')];
      expect(columns).toHaveLength(7);
      expect(columns.map((c) => c.querySelector('.day-title')!.textContent!.trim().replace(/\s+/g, ' ').replace(/ Today$/, ''))).toEqual([
        'Mon, Nov 30',
        'Tue, Dec 1',
        'Wed, Dec 2',
        'Thu, Dec 3',
        'Fri, Dec 4',
        'Sat, Dec 5',
        'Sun, Dec 6',
      ]);
      expect(columns.map((c) => c.querySelectorAll('.block').length)).toEqual([1, 1, 1, 0, 0, 0, 0]);
      const block = columns[1].querySelector('.block')!;
      expect(block.getAttribute('href')).toBe('/appointments/car/b');
      expect(block.querySelector('.time')!.textContent).toBe('12:30 AM – 1:30 AM');
      expect(block.textContent).toContain('Early Tuesday');
      expect(block.textContent).toContain('Car audio');
      expect(block.textContent).toContain('Needs review');
      expect(columns[3].textContent).toContain('Nothing booked');
      expect(root.querySelector('table')).toBeNull();
    });

    it('puts the Today mark on the column of today in Chicago', async () => {
      const today = todayInChicago();
      const { http, answer, root } = await setup({ view: 'week' });
      const here = item({ id: 'now', startsAt: `${today}T18:00:00+00:00`, endsAt: `${today}T19:00:00+00:00` });
      await answer(http.expectOne(LIST), { items: [here], truncated: false });

      const marked = root.querySelectorAll('.column.today');
      expect(marked).toHaveLength(1);
      expect(marked[0].querySelector('.today-mark')!.textContent).toBe('Today');
      expect(marked[0].querySelector('.day-title')!.id).toBe(`col-${today}`);
      expect(mondayOf(today)).toBe(root.querySelector('.column .day-title')!.id.replace('col-', ''));
    });
  });

  describe('the controls', () => {
    it('keeps the view, site, status, search and first day in the address, and asks again when it changes', async () => {
      const { http, answer, navigate, query$, settle, root, click, buttonNamed } = await setup({ from: '2026-11-30' });
      await answer(http.expectOne(LIST), { items: [WEDNESDAY], truncated: false });

      await click('.views .btn:nth-child(2)');
      expect(navigate).toHaveBeenLastCalledWith([], expect.objectContaining({ queryParams: { view: 'week', from: '2026-11-30' } }));
      expect(query$.value.get('view')).toBe('week');
      http.expectOne(LIST).flush({ items: [], truncated: false });
      await settle();

      const site = root.querySelector<HTMLSelectElement>('#filter-site')!;
      site.value = 'car';
      site.dispatchEvent(new Event('change'));
      await settle();
      expect(navigate).toHaveBeenLastCalledWith([], expect.objectContaining({ queryParams: { view: 'week', site: 'car', from: '2026-11-30' } }));
      http.expectOne((r) => LIST(r) && r.params.get('site') === 'car').flush({ items: [], truncated: false });
      await settle();

      const status = root.querySelector<HTMLSelectElement>('#filter-status')!;
      status.value = 'NeedsReview';
      status.dispatchEvent(new Event('change'));
      await settle();
      http.expectOne((r) => LIST(r) && r.params.get('status') === 'NeedsReview').flush({ items: [], truncated: false });
      await settle();

      const q = root.querySelector<HTMLInputElement>('#filter-q')!;
      q.value = 'smith';
      q.dispatchEvent(new Event('input'));
      await click('.actions button[type="submit"]');
      expect(navigate).toHaveBeenLastCalledWith(
        [],
        expect.objectContaining({ queryParams: { view: 'week', site: 'car', status: 'NeedsReview', q: 'smith', from: '2026-11-30' } }),
      );
      http.expectOne((r) => LIST(r) && r.params.get('q') === 'smith').flush({ items: [], truncated: false });
      await settle();
      expect(buttonNamed('Clear filters')).toBeTruthy();
    });

    it('steps a week on and back, and back to today', async () => {
      const { http, answer, navigate, click, buttonNamed, settle } = await setup({ view: 'week', from: '2026-11-30' });
      await answer(http.expectOne(LIST), { items: [], truncated: false });

      await click('.steps .btn:nth-child(3)');
      expect(navigate).toHaveBeenLastCalledWith([], expect.objectContaining({ queryParams: { view: 'week', from: '2026-12-07' } }));
      expect(http.expectOne(LIST).request.params.get('from')).toBe('2026-12-07');
      await settle();

      buttonNamed('Previous week').click();
      await settle();
      expect(navigate).toHaveBeenLastCalledWith([], expect.objectContaining({ queryParams: { view: 'week', from: '2026-11-30' } }));
      http.expectOne(LIST).flush({ items: [], truncated: false });
      await settle();

      buttonNamed('Today').click();
      await settle();
      expect(navigate).toHaveBeenLastCalledWith([], expect.objectContaining({ queryParams: { view: 'week' } }));
      expect(http.expectOne(LIST).request.params.get('from')).toBe(mondayOf(todayInChicago()));
      await settle();
    });

    it('asks again when the same filters are searched again, which is how the admin looks for new bookings', async () => {
      const { http, answer, click, navigate } = await setup({ from: '2026-11-30' });
      await answer(http.expectOne(LIST), { items: [], truncated: false });

      await click('.actions button[type="submit"]');

      expect(navigate).not.toHaveBeenCalled();
      http.expectOne(LIST).flush({ items: [], truncated: false });
    });

    it('takes a typed first day, and starts the list there with no end', async () => {
      const { http, answer, click, navigate, root, settle } = await setup({ from: '2026-11-30', to: '2026-12-02' });
      await answer(http.expectOne(LIST), { items: [], truncated: false });
      const from = root.querySelector<HTMLInputElement>('#filter-from')!;
      expect(from.value).toBe('2026-11-30');
      from.value = '2026-12-14';
      from.dispatchEvent(new Event('input'));
      await click('.actions button[type="submit"]');

      expect(navigate).toHaveBeenLastCalledWith([], expect.objectContaining({ queryParams: { from: '2026-12-14' } }));
      expect(http.expectOne(LIST).request.params.get('to')).toBe('2026-12-20');
      await settle();
    });

    it('remembers the filters for the detail page\'s back link', async () => {
      const { http, answer } = await setup({ view: 'week', site: 'lan', from: '2026-11-30' });
      await answer(http.expectOne(LIST), { items: [], truncated: false });

      expect(TestBed.inject(AppointmentMemory).params()).toEqual({ view: 'week', site: 'lan', from: '2026-11-30' });
    });
  });

  describe('when the call does not work', () => {
    it('says it could not load, with Try again, for a 503, and shows the rows after the retry', async () => {
      const { http, root, settle, click } = await setup();
      http.expectOne(LIST).flush(problem(503), { status: 503, statusText: 'Unavailable' });
      await settle();

      expect(root.querySelector('[role="alert"]')!.textContent).toContain("can't reach its server");
      expect(root.querySelector('table')).toBeNull();
      await click('[role="alert"] button');
      http.expectOne(LIST).flush({ items: [WEDNESDAY], truncated: false });
      await settle();

      expect(root.querySelectorAll('tbody tr')).toHaveLength(1);
    });

    it('says a 400 could not be asked for, naming the list', async () => {
      const { http, root, settle } = await setup();
      http.expectOne(LIST).flush(problem(400, { errors: { to: ['x'] } }), { status: 400, statusText: 'Bad Request' });
      await settle();

      expect(root.querySelector('[role="alert"]')!.textContent).toContain('appointment list could not be asked for');
    });
  });

  it('ignores an answer for days the admin has since left', async () => {
    const { http, root, settle, click } = await setup({ view: 'week', from: '2026-11-30' });
    const old = http.expectOne(LIST);
    await click('.steps .btn:nth-child(3)');
    const current = http.expectOne(LIST);
    current.flush({ items: [item({ id: 'next', customerName: 'Next week', startsAt: '2026-12-09T15:00:00+00:00', endsAt: '2026-12-09T17:00:00+00:00' })], truncated: false });
    await settle();
    old.flush({ items: [LATE_MONDAY, EARLY_TUESDAY], truncated: false });
    await settle();

    expect(root.querySelectorAll('.block')).toHaveLength(1);
    expect(root.querySelector('.block')!.textContent).toContain('Next week');
  });

  it('links a row to its appointment page by site and id', async () => {
    const { http, answer, root } = await setup();
    await answer(http.expectOne(LIST), { items: [item()], truncated: false });

    expect(root.querySelector('tbody a')!.getAttribute('href')).toBe(`/appointments/lan/${ID}`);
  });
});
