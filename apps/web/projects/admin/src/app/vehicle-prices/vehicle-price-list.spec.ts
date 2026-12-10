import { withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, type Params, Router, convertToParamMap, provideRouter } from '@angular/router';
import { provideSite } from '@aj/shared';
import { BehaviorSubject } from 'rxjs';
import { adminUnauthorizedInterceptor } from '../session/unauthorized.interceptor';
import { OTHER_PRICE_ID, PRICE_ID, listRow, priceList, problem } from './vehicle-price-fixtures';
import { VehiclePriceListMemory } from './vehicle-price-filters';
import { VehiclePriceListPage } from './vehicle-price-list';

const turn = () => new Promise((resolve) => setTimeout(resolve, 0));
const URL = '/api/admin/car/vehicle-prices';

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
  const fixture = TestBed.createComponent(VehiclePriceListPage);
  document.body.appendChild(fixture.nativeElement);
  await fixture.whenStable();
  const root = fixture.nativeElement as HTMLElement;
  const settle = async () => {
    await turn();
    await fixture.whenStable();
  };
  const open = async (body: object = priceList()) => {
    http.expectOne((r) => r.url === URL).flush(body);
    await settle();
  };
  const $ = <T extends HTMLElement>(selector: string) => root.querySelector<T>(selector)!;
  const choose = async (selector: string, value: string) => {
    const select = $<HTMLSelectElement>(selector);
    select.value = value;
    select.dispatchEvent(new Event('change', { bubbles: true }));
    await settle();
  };
  return { fixture, root, http, navigate, settle, open, $, choose };
}

describe('VehiclePriceListPage', () => {
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  it('loads the list with no parameters and shows each entry: vehicle, years, service, hours, parts and state in words', async () => {
    const { root, http, settle } = await setup();
    expect(root.textContent).toContain('Loading the vehicle prices…');
    const request = http.expectOne((r) => r.url === URL);
    expect(request.request.params.keys()).toEqual([]);
    request.flush(
      priceList([
        listRow(),
        listRow({ id: OTHER_PRICE_ID, make: 'Ford', model: 'F-150', yearFrom: 2020, yearTo: 2020, service: 'security', serviceLabel: 'Security and dash cams', laborHours: 0, partCount: 3, isActive: false }),
      ]),
    );
    await settle();

    const rows = [...root.querySelectorAll('tbody tr')];
    expect(rows).toHaveLength(2);
    expect(rows[0]!.querySelector('td[data-label="Install time"]')!.textContent!.trim()).toBe('');
    expect(rows[0]!.querySelector('td a')!.textContent).toBe('Honda Civic');
    expect(rows[0]!.querySelector('td[data-label="Years"]')!.textContent!.trim()).toBe('2018–2022');
    expect(rows[0]!.querySelector('td[data-label="Service"]')!.textContent!.trim()).toBe('Car audio');
    expect(rows[0]!.querySelector('td[data-label="Labor hours"]')!.textContent!.trim()).toBe('2.5');
    expect(rows[0]!.querySelector('td[data-label="Parts"]')!.textContent!.trim()).toBe('1');
    expect(rows[0]!.querySelector('td[data-label="State"]')!.textContent).toContain('On');
    expect(rows[1]!.querySelector('td[data-label="Years"]')!.textContent!.trim()).toBe('2020');
    expect(rows[1]!.querySelector('td[data-label="Labor hours"]')!.textContent!.trim()).toBe('0');
    expect(rows[1]!.querySelector('td[data-label="State"]')!.textContent!.replace(/[✓\s]+/g, ' ').trim()).toBe('Off');
    expect(root.querySelector('.count')!.textContent).toContain('2 prices shown');
  });

  it('says the state in words on every row, never only with colour', async () => {
    const { root, open } = await setup();
    await open(priceList([listRow(), listRow({ id: 'b', isActive: false })]));

    const states = [...root.querySelectorAll('tbody td[data-label="State"]')].map((cell) => cell.textContent!.replace(/[✓\s]+/g, ' ').trim());
    expect(states).toEqual(['On', 'Off']);
  });

  it('links each entry to its page and has a New vehicle price link', async () => {
    const { root, open } = await setup();
    await open();

    expect(root.querySelector('tbody a')!.getAttribute('href')).toBe(`/vehicle-prices/${PRICE_ID}`);
    expect(root.querySelector('a.btn-primary')!.getAttribute('href')).toBe('/vehicle-prices/new');
    expect(root.querySelector('a.btn-primary')!.textContent!.trim()).toBe('New vehicle price');
  });

  it('reads the filters out of the address and sends them', async () => {
    const { root, http, settle } = await setup({ service: 'security', active: 'off', q: 'f-150' });
    const request = http.expectOne((r) => r.url === URL);
    expect(request.request.params.get('service')).toBe('security');
    expect(request.request.params.get('active')).toBe('off');
    expect(request.request.params.get('q')).toBe('f-150');
    request.flush(priceList([]));
    await settle();

    expect((root.querySelector('#filter-service') as HTMLSelectElement).value).toBe('security');
    expect((root.querySelector('#filter-active') as HTMLSelectElement).value).toBe('off');
    expect((root.querySelector('#filter-q') as HTMLInputElement).value).toBe('f-150');
    expect(root.textContent).toContain('No vehicle prices match these filters.');
  });

  it('offers the services of the contract, by their labels', async () => {
    const { root, open } = await setup();
    await open();

    expect([...root.querySelectorAll('#filter-service option')].map((o) => o.textContent!.trim())).toEqual([
      'Any service',
      'Car audio',
      'Remote start',
      'Security and dash cams',
      'Lighting and accessories',
    ]);
  });

  it('shows every service and every state for a service or state in the address that it does not know, and sends no 400', async () => {
    const { http, settle } = await setup({ service: 'bogus', active: 'bogus' });
    const request = http.expectOne((r) => r.url === URL);
    expect(request.request.params.keys()).toEqual([]);
    request.flush(priceList());
    await settle();
  });

  it('puts a changed select in the address', async () => {
    const { http, navigate, open, choose } = await setup();
    await open();

    await choose('#filter-service', 'remote-start');
    expect(navigate).toHaveBeenLastCalledWith([], expect.objectContaining({ queryParams: { service: 'remote-start' } }));
    http.expectOne((r) => r.url === URL && r.params.get('service') === 'remote-start');
    await choose('#filter-active', 'on');
    expect(navigate).toHaveBeenLastCalledWith([], expect.objectContaining({ queryParams: { service: 'remote-start', active: 'on' } }));
    http.expectOne((r) => r.url === URL && r.params.get('active') === 'on');
  });

  it('searches when the form is submitted, with the text typed', async () => {
    const { root, http, navigate, open, settle, $ } = await setup();
    await open();

    const q = $<HTMLInputElement>('#filter-q');
    q.value = ' civic ';
    q.dispatchEvent(new Event('input', { bubbles: true }));
    await settle();
    root.querySelector<HTMLButtonElement>('aj-filter-bar button[type="submit"]')!.click();
    await settle();

    expect(navigate).toHaveBeenLastCalledWith([], expect.objectContaining({ queryParams: { q: 'civic' } }));
    http.expectOne((r) => r.url === URL && r.params.get('q') === 'civic');
  });

  it('sends the search text typed so far when a select changes', async () => {
    const { http, navigate, open, settle, choose, $ } = await setup();
    await open();

    const q = $<HTMLInputElement>('#filter-q');
    q.value = 'civic';
    q.dispatchEvent(new Event('input', { bubbles: true }));
    await settle();
    await choose('#filter-service', 'remote-start');

    expect(navigate).toHaveBeenLastCalledWith([], expect.objectContaining({ queryParams: { service: 'remote-start', q: 'civic' } }));
    http.expectOne((r) => r.url === URL && r.params.get('q') === 'civic');
  });

  it('keeps the filters for the entry page to go back to', async () => {
    const { open } = await setup({ service: 'car-audio', active: 'on' });
    await open();

    expect(TestBed.inject(VehiclePriceListMemory).params()).toEqual({ service: 'car-audio', active: 'on' });
  });

  it('says there are no prices yet, and what that means for a car quote', async () => {
    const { root, open } = await setup();
    await open(priceList([]));

    expect(root.textContent).toContain('No vehicle prices yet.');
    expect(root.textContent).toContain('A car quote for a vehicle not on this list is a request you price in the quote builder.');
    expect(root.querySelector('table')).toBeNull();
  });

  it('says in words when the API cut the list', async () => {
    const { root, open } = await setup();
    await open(priceList([listRow()], { truncated: true }));

    expect(root.querySelector('.truncated')!.textContent).toContain('Showing the first 1,000 prices.');
    expect(root.querySelector('.truncated')!.textContent).toContain('Narrow the search');
  });

  it('does not say the list was cut when it was not', async () => {
    const { root, open } = await setup();
    await open();

    expect(root.querySelector('.truncated')).toBeNull();
  });

  it('says it cannot reach the server for a 503 and tries again', async () => {
    const { root, http, settle } = await setup();
    http.expectOne((r) => r.url === URL).flush(problem(503), { status: 503, statusText: 'Unavailable' });
    await settle();
    expect(root.textContent).toContain("can't reach its server");

    root.querySelector<HTMLButtonElement>('aj-admin-status button')!.click();
    await settle();
    http.expectOne((r) => r.url === URL).flush(priceList());
    await settle();

    expect(root.querySelectorAll('tbody tr')).toHaveLength(1);
  });

  it('says it could not read an answer of another shape, never a table of undefined', async () => {
    const { root, open } = await setup();
    await open({ items: [{ id: 'x' }], truncated: false });

    expect(root.querySelector('table')).toBeNull();
    expect(root.textContent).toContain('could not read');
  });

  it('drops an answer for filters the admin has since left', async () => {
    const { root, http, navigate, settle, choose } = await setup();
    const first = http.expectOne((r) => r.url === URL);

    await choose('#filter-service', 'security');
    expect(navigate).toHaveBeenCalled();
    const second = http.expectOne((r) => r.url === URL && r.params.get('service') === 'security');
    second.flush(priceList([listRow({ make: 'Newer', model: 'Answer' })]));
    first.flush(priceList([listRow({ make: 'Stale', model: 'Answer' })]));
    await settle();

    expect(root.textContent).toContain('Newer Answer');
    expect(root.textContent).not.toContain('Stale Answer');
  });
});

describe('the install time column', () => {
  it('says "+30 min" or "−15 min" for an adjustment, and nothing for none', async () => {
    const { root, http, settle } = await setup();
    http.expectOne((r) => r.url === URL).flush(
      priceList([listRow({ installMinutesAdjust: 30 }), listRow({ id: OTHER_PRICE_ID, installMinutesAdjust: -15 }), listRow({ id: '0198a1b2-1111-7000-8000-000000000003' })]),
    );
    await settle();

    const cells = [...root.querySelectorAll('tbody td[data-label="Install time"]')].map((cell) => cell.textContent!.trim());
    expect(cells).toEqual(['+30 min', '−15 min', '']);
    expect([...root.querySelectorAll('thead th')].map((th) => th.textContent!.trim())).toContain('Install time');
  });
});
