import { withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { provideSite } from '@aj/shared';
import { adminUnauthorizedInterceptor } from '../session/unauthorized.interceptor';
import { item, problem } from './appointment-fixtures';
import { addDays, todayInChicago } from './appointment-models';
import { AppointmentQueues } from './appointment-queues';

const turn = () => new Promise((resolve) => setTimeout(resolve, 0));
const LIST = (r: { url: string }) => r.url === '/api/admin/appointments';

async function setup() {
  TestBed.configureTestingModule({
    providers: [provideSite('admin', withInterceptors([adminUnauthorizedInterceptor])), provideHttpClientTesting(), provideRouter([])],
  });
  const http = TestBed.inject(HttpTestingController);
  const fixture = TestBed.createComponent(AppointmentQueues);
  document.body.appendChild(fixture.nativeElement);
  await fixture.whenStable();
  const root = fixture.nativeElement as HTMLElement;
  const settle = async () => {
    await turn();
    await fixture.whenStable();
  };
  const todays = () => http.expectOne((r) => LIST(r) && !r.params.has('status'));
  // Needs review looks ahead from today; the past ones look back from yesterday.
  const reviews = () => http.expectOne((r) => LIST(r) && r.params.get('status') === 'NeedsReview' && r.params.get('from') === todayInChicago());
  const past = () => http.expectOne((r) => LIST(r) && r.params.get('status') === 'NeedsReview' && r.params.get('to') === addDays(todayInChicago(), -1));
  const lines = () => [...root.querySelectorAll('.queues li')].map((li) => li.textContent!.replace(/\s+/g, ' ').trim());
  return { root, http, settle, todays, reviews, past, lines };
}

describe('AppointmentQueues', () => {
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  it('asks the list endpoint for today in Chicago, for what needs review from today as far as it can look, and for the past days it can look back', async () => {
    const { todays, reviews, past, settle } = await setup();
    const today = todayInChicago();

    const first = todays();
    expect(first.request.params.get('from')).toBe(today);
    expect(first.request.params.get('to')).toBe(today);
    const second = reviews();
    expect(second.request.params.get('from')).toBe(today);
    expect(second.request.params.get('to')).toBe(addDays(today, 62));
    const third = past();
    expect(third.request.params.get('from')).toBe(addDays(today, -62));
    expect(third.request.params.get('to')).toBe(addDays(today, -1));
    first.flush({ items: [], truncated: false });
    second.flush({ items: [], truncated: false });
    third.flush({ items: [], truncated: false });
    await settle();
  });

  it('counts each site\'s appointments today and the ones to review, one line each', async () => {
    const { todays, reviews, past, settle, lines } = await setup();
    todays().flush({
      items: [item({ id: 'a' }), item({ id: 'b' }), item({ id: 'c', site: 'car' })],
      truncated: false,
    });
    reviews().flush({ items: [item({ id: 'd', site: 'car', status: 'NeedsReview' })], truncated: false });
    past().flush({ items: [], truncated: false });
    await settle();

    expect(lines()).toEqual([
      '2 appointments today Networking',
      '0 appointments needing review Networking',
      '1 appointment today Car audio',
      '1 appointment needing review Car audio',
    ]);
  });

  it('links each count to the list for that site, those days and that status', async () => {
    const { todays, reviews, past, settle, root } = await setup();
    const today = todayInChicago();
    todays().flush({ items: [], truncated: false });
    reviews().flush({ items: [], truncated: false });
    past().flush({ items: [], truncated: false });
    await settle();

    const hrefs = [...root.querySelectorAll('.queues a')].map((a) => a.getAttribute('href'));
    expect(hrefs).toEqual([
      `/appointments?view=list&site=lan&from=${today}&to=${today}`,
      `/appointments?view=list&site=lan&status=NeedsReview&from=${today}&to=${addDays(today, 62)}`,
      `/appointments?view=list&site=car&from=${today}&to=${today}`,
      `/appointments?view=list&site=car&status=NeedsReview&from=${today}&to=${addDays(today, 62)}`,
    ]);
    expect(root.querySelector('.all a')!.getAttribute('href')).toBe('/appointments?view=week');
  });

  it('shows a plus when the list was cut off', async () => {
    const { todays, reviews, past, settle, lines } = await setup();
    todays().flush({ items: [item()], truncated: true });
    reviews().flush({ items: [], truncated: false });
    past().flush({ items: [], truncated: false });
    await settle();

    expect(lines()[0]).toBe('1+ appointment today Networking');
    expect(lines()[1]).toBe('0 appointments needing review Networking');
  });

  it('says it could not count, and Try again counts again, when the API fails', async () => {
    const { todays, reviews, past, settle, root, lines } = await setup();
    todays().flush(problem(503), { status: 503, statusText: 'Unavailable' });
    reviews().flush({ items: [], truncated: false });
    past().flush({ items: [], truncated: false });
    await settle();

    expect(root.querySelector('.queues')).toBeNull();
    expect(root.querySelector('[role="alert"]')!.textContent).toContain("can't reach its server");
    root.querySelector<HTMLButtonElement>('[role="alert"] button')!.click();
    await settle();
    todays().flush({ items: [item()], truncated: false });
    reviews().flush({ items: [], truncated: false });
    past().flush({ items: [], truncated: false });
    await settle();

    expect(lines()).toHaveLength(4);
  });

  describe('past appointments that still need review', () => {
    it('adds a line for a site that has some, in the singular for one, linking to those days and that status', async () => {
      const { todays, reviews, past, settle, lines, root } = await setup();
      const today = todayInChicago();
      todays().flush({ items: [], truncated: false });
      reviews().flush({ items: [], truncated: false });
      past().flush({ items: [item({ id: 'p1', site: 'car', status: 'NeedsReview' })], truncated: false });
      await settle();

      expect(lines()).toEqual([
        '0 appointments today Networking',
        '0 appointments needing review Networking',
        '0 appointments today Car audio',
        '0 appointments needing review Car audio',
        '1 past appointment needing review Car audio',
      ]);
      const hrefs = [...root.querySelectorAll('.queues a')].map((a) => a.getAttribute('href'));
      expect(hrefs[4]).toBe(`/appointments?view=list&site=car&status=NeedsReview&from=${addDays(today, -62)}&to=${addDays(today, -1)}`);
    });

    it('says the plural for more than one, and gives no line to a site that has none', async () => {
      const { todays, reviews, past, settle, lines } = await setup();
      todays().flush({ items: [], truncated: false });
      reviews().flush({ items: [], truncated: false });
      past().flush({ items: [item({ id: 'p1' }), item({ id: 'p2' })], truncated: false });
      await settle();

      expect(lines().filter((line) => line.includes('past'))).toEqual(['2 past appointments needing review Networking']);
    });

    it('keeps the line of a site with none shown when the list was cut off, since it may have some beyond the cut', async () => {
      const { todays, reviews, past, settle, lines } = await setup();
      todays().flush({ items: [], truncated: false });
      reviews().flush({ items: [], truncated: false });
      past().flush({ items: [item({ id: 'p1' })], truncated: true });
      await settle();

      expect(lines().filter((line) => line.includes('past'))).toEqual(['1+ past appointment needing review Networking', '0+ past appointments needing review Car audio']);
    });

    it('says it could not count when the past call fails', async () => {
      const { todays, reviews, past, settle, root } = await setup();
      todays().flush({ items: [], truncated: false });
      reviews().flush({ items: [], truncated: false });
      past().flush(problem(503), { status: 503, statusText: 'Unavailable' });
      await settle();

      expect(root.querySelector('.queues')).toBeNull();
      expect(root.querySelector('[role="alert"]')!.textContent).toContain("can't reach its server");
    });

    describe('around midnight in Chicago', () => {
      afterEach(() => vi.useRealTimers());

      it.each([
        ['11:30 PM on Nov 20', '2026-11-21T05:30:00Z', '2026-11-20', '2026-11-19'],
        ['12:30 AM on Nov 21', '2026-11-21T06:30:00Z', '2026-11-21', '2026-11-20'],
      ])('ends the past days the day before today at %s, so today\'s appointments are never counted as past', async (_label, now, today, yesterday) => {
        vi.useFakeTimers({ toFake: ['Date'] });
        vi.setSystemTime(new Date(now));
        const { http, settle } = await setup();
        const calls = http.match((r) => LIST(r));
        const reviewing = calls.filter((r) => r.request.params.get('status') === 'NeedsReview');
        const pastCall = reviewing.find((r) => r.request.params.get('to') === yesterday);

        expect(calls).toHaveLength(3);
        expect(pastCall!.request.params.get('from')).toBe(addDays(today, -62));
        expect(reviewing.find((r) => r.request.params.get('from') === today)).toBeDefined();
        for (const call of calls) {
          call.flush({ items: [], truncated: false });
        }
        await settle();
      });
    });
  });
});
