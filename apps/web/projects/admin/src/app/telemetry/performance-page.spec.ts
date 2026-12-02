import { withInterceptors } from '@angular/common/http';
import { HttpTestingController, type TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, type Params, Router, convertToParamMap, provideRouter } from '@angular/router';
import { provideSite } from '@aj/shared';
import { BehaviorSubject } from 'rxjs';
import { todayInChicago } from '../appointments/appointment-models';
import { adminUnauthorizedInterceptor } from '../session/unauthorized.interceptor';
import { hostStatus } from '../status/host-status-fixtures';
import { PerformancePage } from './performance-page';
import { defaultWindow } from './telemetry-filters';
import { performance, problem } from './telemetry-fixtures';

const turn = () => new Promise((resolve) => setTimeout(resolve, 0));
const PERFORMANCE = (r: { url: string }) => r.url === '/api/admin/telemetry/performance';
const STATUS = (r: { url: string }) => r.url === '/api/admin/status';
const HEALTHZ = (r: { url: string }) => r.url === '/healthz';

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
  const fixture = TestBed.createComponent(PerformancePage);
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
  // The host's status panel sits on the page and asks for its two answers once, when the page opens.
  const hostAnswered = async () => {
    http.expectOne(STATUS).flush(hostStatus());
    http.expectOne(HEALTHZ).flush({ status: 'ok' });
    await settle();
  };
  const typeDay = async (selector: string, value: string) => {
    const field = root.querySelector<HTMLInputElement>(selector)!;
    field.value = value;
    field.dispatchEvent(new Event('input', { bubbles: true }));
    await settle();
  };
  const table = (heading: string) => {
    const panel = [...root.querySelectorAll('aj-detail-panel')].find((p) => p.querySelector('h2')!.textContent === heading)!;
    return [...panel.querySelectorAll('tbody tr')].map((tr) => [...tr.querySelectorAll('td')].map((td) => td.textContent!.replace(/\s+/g, ' ').trim()));
  };
  return { fixture, root, http, navigate, query$, settle, answer, hostAnswered, typeDay, table };
}

describe('PerformancePage', () => {
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  it('opens on the last 30 Chicago days when the address has none, and says it is loading', async () => {
    const { http, answer, hostAnswered, root } = await setup();
    const request = http.expectOne(PERFORMANCE);
    const window = defaultWindow(todayInChicago());

    expect(request.request.params.get('from')).toBe(window.from);
    expect(request.request.params.get('to')).toBe(window.to);
    expect(request.request.params.has('site')).toBe(false);
    expect(root.textContent).toContain('Loading performance…');
    await hostAnswered();
    await answer(request, performance());
    expect(root.textContent).not.toContain('Loading performance…');
  });

  it('asks for the site and the days of the address and puts them in the form', async () => {
    const { http, answer, hostAnswered, root } = await setup({ site: 'car', from: '2026-11-01', to: '2026-11-30' });
    const request = http.expectOne(PERFORMANCE);

    expect(request.request.params.get('site')).toBe('car');
    expect(request.request.params.get('from')).toBe('2026-11-01');
    expect(request.request.params.get('to')).toBe('2026-11-30');
    await hostAnswered();
    await answer(request, performance());
    expect(root.querySelector<HTMLSelectElement>('#filter-site')!.value).toBe('car');
    expect(root.querySelector('.count')!.textContent).toBe('Nov 1 – Nov 30, 2026');
  });

  it('has the host status panel on it', async () => {
    const { http, answer, hostAnswered, root } = await setup({ from: '2026-11-01', to: '2026-11-30' });
    await answer(http.expectOne(PERFORMANCE), performance());
    await hostAnswered();

    expect(root.querySelector('aj-host-status h2')!.textContent).toBe('Host status');
    expect(root.querySelector('[data-check="pc"]')!.textContent).toContain('Up');
  });

  it('shows the page timings as numbers with their rating in words, formatted by the metric', async () => {
    const { http, answer, hostAnswered, table } = await setup({ from: '2026-11-01', to: '2026-11-30' });
    await hostAnswered();
    await answer(http.expectOne(PERFORMANCE), performance());

    expect(table('Page timings')).toEqual([
      ['/', 'Networking', 'LCP', '2,100 ms', '✓GoodGood: up to 2,500 ms. Needs work: up to 4,000 ms. Poor: over 4,000 ms.', '40'],
      ['/', 'Networking', 'CLS', '0.18', 'Needs workGood: up to 0.1. Needs work: up to 0.25. Poor: over 0.25.', '40'],
      ['/services', 'Car audio', 'INP', '651 ms', 'PoorGood: up to 200 ms. Needs work: up to 500 ms. Poor: over 500 ms.', '12'],
    ]);
  });

  it('says every rating with a word, so colour is never the only sign', async () => {
    const { http, answer, hostAnswered, root } = await setup({ from: '2026-11-01', to: '2026-11-30' });
    await hostAnswered();
    await answer(http.expectOne(PERFORMANCE), performance());

    const badges = [...root.querySelectorAll('aj-detail-panel:first-of-type .badge')].filter((b) => !b.closest('aj-telemetry-site'));
    expect(badges.map((b) => b.textContent!.trim())).toEqual(['✓Good', 'Needs work', 'Poor']);
  });

  it('says what the ratings mean for every metric, from the thresholds', async () => {
    const { http, answer, hostAnswered, table } = await setup({ from: '2026-11-01', to: '2026-11-30' });
    await hostAnswered();
    await answer(http.expectOne(PERFORMANCE), performance());

    expect(table('How to read the ratings').map((row) => row[0])).toEqual([
      'Largest Contentful Paint (LCP)',
      'Interaction to Next Paint (INP)',
      'Cumulative Layout Shift (CLS)',
      'First Contentful Paint (FCP)',
      'Time to First Byte (TTFB)',
    ]);
  });

  it('has no rating, and says so, for a metric it has no thresholds for', async () => {
    const { http, answer, hostAnswered, table } = await setup({ from: '2026-11-01', to: '2026-11-30' });
    await hostAnswered();
    await answer(http.expectOne(PERFORMANCE), performance({ vitals: [{ site: 'dev', path: '/', metric: 'XYZ', p75: 5, samples: 9 }] }));

    expect(table('Page timings')).toEqual([['/', 'Portfolio', 'XYZ', '5 ms', 'No threshold for this metric.', '9']]);
  });

  it('shows the API latency per route, formatted and in the API\'s order', async () => {
    const { http, answer, hostAnswered, table } = await setup({ from: '2026-11-01', to: '2026-11-30' });
    await hostAnswered();
    await answer(http.expectOne(PERFORMANCE), performance());

    expect(table('API latency')).toEqual([
      ['/api/lan/quotes/pricing', 'GET', '12.34 ms', '48 ms', '1,200', '0'],
      ['/api/lan/quotes', 'POST', '80 ms', '410.5 ms', '30', '2'],
    ]);
  });

  it('shows one route, and no timing, without trouble', async () => {
    const { http, answer, hostAnswered, root, table } = await setup({ from: '2026-11-01', to: '2026-11-30' });
    await hostAnswered();
    await answer(
      http.expectOne(PERFORMANCE),
      performance({ vitals: [], sparse: 0, api: [{ method: 'GET', route: '/api/admin/status', p50: 3, p95: 3, count: 1, errors5xx: 0 }] }),
    );

    expect(root.querySelector('.empty-title')!.textContent).toBe('No page has enough samples in these days.');
    expect(table('API latency')).toEqual([['/api/admin/status', 'GET', '3 ms', '3 ms', '1', '0']]);
    expect(root.querySelector('[data-note="sparse"]')).toBeNull();
  });

  it('says there is nothing at all, in each table, when there are no samples and no requests', async () => {
    const { http, answer, hostAnswered, root } = await setup({ from: '2026-11-01', to: '2026-11-30' });
    await hostAnswered();
    await answer(http.expectOne(PERFORMANCE), performance({ vitals: [], api: [], sparse: 0 }));

    expect([...root.querySelectorAll('.empty-title')].map((t) => t.textContent)).toEqual([
      'No page has enough samples in these days.',
      'No API requests in these days.',
    ]);
  });

  it('says how many pages and metrics are left out for having too few samples, in the singular too', async () => {
    const { http, answer, hostAnswered, root } = await setup({ from: '2026-11-01', to: '2026-11-30' });
    await hostAnswered();
    await answer(http.expectOne(PERFORMANCE), performance({ sparse: 3 }));
    expect(root.querySelector('[data-note="sparse"]')!.textContent!.replace(/\s+/g, ' ').trim()).toBe(
      '3 pages and metrics have fewer than 5 samples and are not listed.',
    );

    root.querySelector<HTMLButtonElement>('button[type="submit"]')!.click();
    await answer(http.expectOne(PERFORMANCE), performance({ sparse: 1 }));
    expect(root.querySelector('[data-note="sparse"]')!.textContent!.replace(/\s+/g, ' ').trim()).toBe(
      '1 page and metric has fewer than 5 samples and is not listed.',
    );
  });

  it('says a table is cut at 200 when the API says it is', async () => {
    const { http, answer, hostAnswered, root } = await setup({ from: '2026-11-01', to: '2026-11-30' });
    await hostAnswered();
    await answer(http.expectOne(PERFORMANCE), performance({ vitalsTruncated: true, apiTruncated: true }));

    expect(root.querySelector('[data-note="vitals-cut"]')!.textContent).toBe('Only the 200 with the most samples are listed.');
    expect(root.querySelector('[data-note="api-cut"]')!.textContent).toBe('Only the 200 routes with the most requests are listed.');
  });

  it('says the site narrows the page timings only', async () => {
    const { http, answer, hostAnswered, root } = await setup({ from: '2026-11-01', to: '2026-11-30' });
    await hostAnswered();
    await answer(http.expectOne(PERFORMANCE), performance());

    expect(root.querySelector('#site-note')!.textContent).toContain('narrows the page timings only');
    expect(root.querySelector('#filter-site')!.getAttribute('aria-describedby')).toBe('site-note');
  });

  it('applies the site when it is changed, keeping the days of the address', async () => {
    const { http, answer, hostAnswered, navigate, root, settle } = await setup({ from: '2026-11-01', to: '2026-11-30' });
    await hostAnswered();
    await answer(http.expectOne(PERFORMANCE), performance());

    const select = root.querySelector<HTMLSelectElement>('#filter-site')!;
    select.value = 'dev';
    select.dispatchEvent(new Event('change'));
    await settle();

    expect(navigate).toHaveBeenCalledWith([], expect.objectContaining({ queryParams: { site: 'dev', from: '2026-11-01', to: '2026-11-30' } }));
    expect(http.expectOne(PERFORMANCE).request.params.get('site')).toBe('dev');
  });

  it('applies new days only when Search is pressed, and refuses days the API would refuse', async () => {
    const { http, answer, hostAnswered, navigate, root, settle, typeDay } = await setup({ from: '2026-11-01', to: '2026-11-30' });
    await hostAnswered();
    await answer(http.expectOne(PERFORMANCE), performance());

    await typeDay('#filter-to', '2026-10-01');
    expect(root.querySelector('#range-error')!.textContent).toBe('The last day must not be before the first.');
    root.querySelector<HTMLButtonElement>('button[type="submit"]')!.click();
    await settle();
    expect(navigate).not.toHaveBeenCalled();

    await typeDay('#filter-from', '2026-10-01');
    await typeDay('#filter-to', '2026-11-30');
    expect(root.querySelector('#range-error')).toBeNull();
    root.querySelector<HTMLButtonElement>('button[type="submit"]')!.click();
    await settle();

    expect(navigate).toHaveBeenCalledWith([], expect.objectContaining({ queryParams: { from: '2026-10-01', to: '2026-11-30' } }));
    expect(http.expectOne(PERFORMANCE).request.params.get('from')).toBe('2026-10-01');
  });

  it('shows the default window for an address it does not understand', async () => {
    const { http, answer, hostAnswered } = await setup({ site: 'admin', from: '2026-11-30', to: '2026-11-01' });
    const request = http.expectOne(PERFORMANCE);
    const window = defaultWindow(todayInChicago());

    expect(request.request.params.has('site')).toBe(false);
    expect(request.request.params.get('from')).toBe(window.from);
    await hostAnswered();
    await answer(request, performance());
  });

  it('ignores an answer for filters the admin has since changed', async () => {
    const { http, answer, hostAnswered, root, settle, navigate } = await setup({ from: '2026-11-01', to: '2026-11-30' });
    await hostAnswered();
    const first = http.expectOne(PERFORMANCE);
    const select = root.querySelector<HTMLSelectElement>('#filter-site')!;
    select.value = 'lan';
    select.dispatchEvent(new Event('change'));
    await settle();
    expect(navigate).toHaveBeenCalled();
    const second = http.expectOne(PERFORMANCE);

    await answer(second, performance({ api: [] }));
    await answer(first, performance({ vitals: [] }));

    expect(root.querySelectorAll('.empty-title')).toHaveLength(1);
    expect(root.querySelector('.empty-title')!.textContent).toBe('No API requests in these days.');
  });

  it('says it could not read an answer it does not understand, never a table of undefined', async () => {
    const { http, answer, hostAnswered, root } = await setup({ from: '2026-11-01', to: '2026-11-30' });
    await hostAnswered();
    await answer(http.expectOne(PERFORMANCE), { vitals: 'many' });

    expect(root.textContent).toContain('The admin got an answer it could not read.');
    expect(root.querySelector('table')).toBeNull();
  });

  it('says the API is not answering and offers another try', async () => {
    const { http, hostAnswered, root, settle } = await setup({ from: '2026-11-01', to: '2026-11-30' });
    await hostAnswered();
    http.expectOne(PERFORMANCE).flush(problem(503), { status: 503, statusText: 'Unavailable' });
    await settle();

    expect(root.querySelector('table')).toBeNull();
    const retry = [...root.querySelectorAll('aj-admin-status button')].find((b) => b.textContent!.trim() === 'Try again') as HTMLButtonElement;
    retry.click();
    await settle();
    http.expectOne(PERFORMANCE).flush(performance());
  });

  it('shows the PC as not answering and the edge as up when the API is down, with the page timings failing too', async () => {
    const { http, root, settle } = await setup({ from: '2026-11-01', to: '2026-11-30' });
    http.expectOne(STATUS).flush(problem(503), { status: 503, statusText: 'Unavailable' });
    http.expectOne(HEALTHZ).flush({ status: 'ok' });
    http.expectOne(PERFORMANCE).flush(problem(503), { status: 503, statusText: 'Unavailable' });
    await settle();

    expect(root.querySelector('[data-check="pc"]')!.textContent).toBe('Not answering');
    expect(root.querySelector('[data-check="edge"]')!.textContent).toContain('Up');
  });
});
