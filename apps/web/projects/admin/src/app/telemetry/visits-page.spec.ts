import { withInterceptors } from '@angular/common/http';
import { HttpTestingController, type TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, type Params, Router, convertToParamMap, provideRouter } from '@angular/router';
import { provideSite } from '@aj/shared';
import { BehaviorSubject } from 'rxjs';
import { todayInChicago } from '../appointments/appointment-models';
import { adminUnauthorizedInterceptor } from '../session/unauthorized.interceptor';
import { defaultWindow } from './telemetry-filters';
import { emptyVisits, problem, visits } from './telemetry-fixtures';
import { VisitsPage } from './visits-page';

const turn = () => new Promise((resolve) => setTimeout(resolve, 0));
const VISITS = (r: { url: string }) => r.url === '/api/admin/telemetry/visits';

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
  const fixture = TestBed.createComponent(VisitsPage);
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
  const typeDay = async (selector: string, value: string) => {
    const field = root.querySelector<HTMLInputElement>(selector)!;
    field.value = value;
    field.dispatchEvent(new Event('input', { bubbles: true }));
    await settle();
  };
  const table = (heading: string) => {
    const panel = [...root.querySelectorAll('aj-detail-panel')].find((p) => p.querySelector('h2')!.textContent === heading)!;
    return [...panel.querySelectorAll('tbody tr')].map((tr) => [...tr.querySelectorAll('td')].filter((td) => !td.classList.contains('bar-col')).map((td) => td.textContent!.trim()));
  };
  return { fixture, root, http, navigate, query$, settle, answer, typeDay, table };
}

describe('VisitsPage', () => {
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  it('opens on the last 30 Chicago days when the address has none, and says it is loading', async () => {
    const { http, answer, root } = await setup();
    const request = http.expectOne(VISITS);
    const window = defaultWindow(todayInChicago());

    expect(request.request.params.get('from')).toBe(window.from);
    expect(request.request.params.get('to')).toBe(window.to);
    expect(request.request.params.has('site')).toBe(false);
    expect(root.textContent).toContain('Loading visits…');
    await answer(request, visits());
    expect(root.textContent).not.toContain('Loading visits…');
  });

  it('asks for the site and the days of the address and puts them in the form', async () => {
    const { http, answer, root } = await setup({ site: 'car', from: '2026-11-01', to: '2026-11-30' });
    const request = http.expectOne(VISITS);

    expect(request.request.params.get('site')).toBe('car');
    expect(request.request.params.get('from')).toBe('2026-11-01');
    expect(request.request.params.get('to')).toBe('2026-11-30');
    await answer(request, visits());
    expect(root.querySelector<HTMLSelectElement>('#filter-site')!.value).toBe('car');
    expect(root.querySelector<HTMLInputElement>('#filter-from')!.value).toBe('2026-11-01');
    expect(root.querySelector<HTMLInputElement>('#filter-to')!.value).toBe('2026-11-30');
    expect(root.querySelector('.count')!.textContent).toBe('Nov 1 – Nov 30, 2026');
  });

  it('shows the totals and every table as numbers first, formatted and in the API\'s order', async () => {
    const { http, answer, root, table } = await setup({ from: '2026-11-29', to: '2026-11-30' });
    await answer(http.expectOne(VISITS), visits({ total: 12345, direct: 2 }));

    expect(root.querySelector('.totals')!.textContent).toContain('12,345');
    expect(table('Views per day')).toEqual([
      ['Nov 29, 2026', '1'],
      ['Nov 30, 2026', '5'],
    ]);
    expect(table('Top pages')).toEqual([
      ['/', 'Networking', '3'],
      ['/services', 'Car audio', '1'],
    ]);
    expect(table('Referrers')).toEqual([['search.example', '3']]);
    expect(table('Countries')).toEqual([
      ['United States (US)', '3'],
      ['Unknown', '2'],
    ]);
    expect(table('Devices')).toEqual([
      ['Desktop', '4'],
      ['Mobile', '2'],
    ]);
    expect(root.textContent).toContain('2 views had no referrer');
  });

  it('draws a bar beside a number as decoration only, hidden from assistive technology', async () => {
    const { http, answer, root } = await setup({ from: '2026-11-29', to: '2026-11-30' });
    await answer(http.expectOne(VISITS), visits());

    const bars = [...root.querySelectorAll('.bar')];
    expect(bars.length).toBeGreaterThan(0);
    expect(bars.every((bar) => bar.getAttribute('aria-hidden') === 'true' && bar.textContent === '')).toBe(true);
    const widths = [...root.querySelectorAll<HTMLElement>('aj-detail-panel:nth-of-type(2) .fill')].map((fill) => fill.style.width);
    expect(widths).toEqual(['20%', '100%']);
  });

  it('says there are no visits, with no tables, when the answer is all zeros', async () => {
    const { http, answer, root } = await setup({ from: '2026-11-30', to: '2026-11-30' });
    await answer(http.expectOne(VISITS), emptyVisits());

    expect(root.querySelector('.empty-title')!.textContent).toBe('No visits in these days.');
    expect(root.querySelector('table')).toBeNull();
    expect(root.querySelector('.totals')!.textContent).toContain('0');
  });

  it('applies the site when it is changed, keeping the days of the address', async () => {
    const { http, answer, navigate, root, settle } = await setup({ from: '2026-11-01', to: '2026-11-30' });
    await answer(http.expectOne(VISITS), visits());

    const select = root.querySelector<HTMLSelectElement>('#filter-site')!;
    select.value = 'dev';
    select.dispatchEvent(new Event('change'));
    await settle();

    expect(navigate).toHaveBeenCalledWith([], expect.objectContaining({ queryParams: { site: 'dev', from: '2026-11-01', to: '2026-11-30' } }));
    expect(http.expectOne(VISITS).request.params.get('site')).toBe('dev');
  });

  it('applies new days only when Search is pressed', async () => {
    const { http, answer, navigate, root, settle, typeDay } = await setup({ from: '2026-11-01', to: '2026-11-30' });
    await answer(http.expectOne(VISITS), visits());

    await typeDay('#filter-from', '2026-10-01');
    expect(navigate).not.toHaveBeenCalled();
    root.querySelector<HTMLButtonElement>('button[type="submit"]')!.click();
    await settle();

    expect(navigate).toHaveBeenCalledWith([], expect.objectContaining({ queryParams: { from: '2026-10-01', to: '2026-11-30' } }));
    expect(http.expectOne(VISITS).request.params.get('from')).toBe('2026-10-01');
  });

  it('refuses days the API would refuse, in words, and asks for nothing', async () => {
    const { http, answer, navigate, root, settle, typeDay } = await setup({ from: '2026-11-01', to: '2026-11-30' });
    await answer(http.expectOne(VISITS), visits());

    await typeDay('#filter-to', '2026-10-01');
    expect(root.querySelector('#range-error')!.textContent).toBe('The last day must not be before the first.');
    expect(root.querySelector('#filter-to')!.getAttribute('aria-invalid')).toBe('true');
    root.querySelector<HTMLButtonElement>('button[type="submit"]')!.click();
    await settle();
    expect(navigate).not.toHaveBeenCalled();

    await typeDay('#filter-to', '2027-06-30');
    expect(root.querySelector('#range-error')!.textContent).toBe('Ask for at most 183 days after the first day.');
    await typeDay('#filter-to', '2026-11-30');
    expect(root.querySelector('#range-error')).toBeNull();
  });

  it('asks again when Search is pressed with the filters it already has', async () => {
    const { http, answer, navigate, root, settle } = await setup({ from: '2026-11-01', to: '2026-11-30' });
    await answer(http.expectOne(VISITS), visits());

    root.querySelector<HTMLButtonElement>('button[type="submit"]')!.click();
    await settle();

    expect(navigate).not.toHaveBeenCalled();
    http.expectOne(VISITS).flush(visits());
  });

  it('shows the default window for an address it does not understand, and asks for nothing the API would refuse', async () => {
    const { http, answer } = await setup({ site: 'admin', from: '2026-11-30', to: '2026-11-01' });
    const request = http.expectOne(VISITS);
    const window = defaultWindow(todayInChicago());

    expect(request.request.params.has('site')).toBe(false);
    expect(request.request.params.get('from')).toBe(window.from);
    await answer(request, visits());
  });

  it('clears the filters to the default window', async () => {
    const { http, answer, navigate, root, settle } = await setup({ site: 'lan', from: '2026-11-01', to: '2026-11-30' });
    await answer(http.expectOne(VISITS), visits());

    root.querySelector<HTMLButtonElement>('.actions .btn-quiet')!.click();
    await settle();

    expect(navigate).toHaveBeenCalledWith([], expect.objectContaining({ queryParams: {} }));
    http.expectOne(VISITS).flush(visits());
  });

  it('drops the answer for filters the admin has since changed', async () => {
    const { http, answer, query$, settle, root } = await setup({ from: '2026-11-01', to: '2026-11-30' });
    const first = http.expectOne(VISITS);
    query$.next(convertToParamMap({ site: 'car', from: '2026-11-01', to: '2026-11-30' }));
    await settle();
    const second = http.expectOne(VISITS);
    expect(second.request.params.get('site')).toBe('car');

    first.flush(visits({ total: 111 }));
    await settle();
    expect(root.querySelector('.totals')).toBeNull();
    await answer(second, visits({ total: 222 }));

    expect(root.querySelector('.totals')!.textContent).toContain('222');
  });

  it('says it cannot reach the server, and Try again asks again', async () => {
    const { http, root, settle } = await setup({ from: '2026-11-01', to: '2026-11-30' });
    http.expectOne(VISITS).flush(problem(503), { status: 503, statusText: 'Unavailable' });
    await settle();

    expect(root.querySelector('[role="alert"]')!.textContent).toContain("can't reach its server");
    expect(root.querySelector('table')).toBeNull();
    root.querySelector<HTMLButtonElement>('[role="alert"] button')!.click();
    await settle();
    http.expectOne(VISITS).flush(visits());
    await settle();

    expect(root.querySelector('table')).not.toBeNull();
  });

  it('says it could not read an answer of another shape, never a page of undefined', async () => {
    const { http, root, settle } = await setup({ from: '2026-11-01', to: '2026-11-30' });
    http.expectOne(VISITS).flush({ total: 'lots' });
    await settle();

    expect(root.querySelector('[role="alert"]')!.textContent).toContain('could not read');
    expect(root.textContent).not.toContain('undefined');
  });
});
