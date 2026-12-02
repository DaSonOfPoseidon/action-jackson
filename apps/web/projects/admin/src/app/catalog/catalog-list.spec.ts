import { withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, type Params, Router, convertToParamMap, provideRouter } from '@angular/router';
import { provideSite } from '@aj/shared';
import { BehaviorSubject } from 'rxjs';
import { adminUnauthorizedInterceptor } from '../session/unauthorized.interceptor';
import { CatalogList } from './catalog-list';
import { CatalogListMemory } from './catalog-filters';
import { OTHER_ID, catalogList, listItem, problem } from './catalog-fixtures';

const turn = () => new Promise((resolve) => setTimeout(resolve, 0));
const URL = (site = 'lan') => `/api/admin/${site}/catalog`;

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
  const fixture = TestBed.createComponent(CatalogList);
  document.body.appendChild(fixture.nativeElement);
  await fixture.whenStable();
  const root = fixture.nativeElement as HTMLElement;
  const settle = async () => {
    await turn();
    await fixture.whenStable();
  };
  const open = async (body: object = catalogList(), site = 'lan') => {
    http.expectOne((r) => r.url === URL(site)).flush(body);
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

describe('CatalogList', () => {
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  it('loads the site named by the address (lan when it names none) with no parameters and lists the items', async () => {
    const { root, http, settle } = await setup();
    expect(root.textContent).toContain('Loading the catalog…');
    const request = http.expectOne((r) => r.url === URL());
    expect(request.request.params.keys()).toEqual([]);
    request.flush(
      catalogList([
        listItem(),
        listItem({ id: OTHER_ID, code: 'CAT6-RUN', name: 'Cat6 run', category: 'Cable Runs', unitType: 'PerRun', unitLabel: 'per run', price: 100, protected: true }),
        listItem({ id: 'c', code: 'OLD', name: 'Old thing', isActive: false, price: 1234.5 }),
      ]),
    );
    await settle();

    const rows = [...root.querySelectorAll('tbody tr')];
    expect(rows).toHaveLength(3);
    expect(rows[0]!.textContent).toContain('PoE Camera Install');
    expect(rows[0]!.textContent).toContain('CAMERA-INSTALL');
    expect(rows[0]!.textContent).toContain('Per unit (camera)');
    expect(rows[0]!.textContent).toContain('$50.00');
    expect(rows[0]!.textContent).toContain('On');
    expect(rows[1]!.textContent).toContain('Needed by the public quote');
    expect(rows[1]!.textContent).toContain('Per run');
    expect(rows[1]!.querySelector('td[data-label="Unit"]')!.textContent!.trim()).toBe('Per run');
    expect(rows[2]!.textContent).toContain('Off');
    expect(rows[2]!.textContent).toContain('$1,234.50');
    expect(root.querySelector('.count')!.textContent).toContain('3 items shown');
  });

  it('says the state in words on every row, never only with colour', async () => {
    const { root, open } = await setup();
    await open(catalogList([listItem(), listItem({ id: 'b', code: 'B', isActive: false })]));

    const states = [...root.querySelectorAll('tbody td[data-label="State"]')].map((cell) => cell.textContent!.replace(/[✓\s]+/g, ' ').trim());
    expect(states).toEqual(['On', 'Off']);
  });

  it('links each item to its page and has a New item link for the site', async () => {
    const { root, open } = await setup({ site: 'car' });
    await open(catalogList([listItem()], { site: 'car' }), 'car');

    expect(root.querySelector('tbody a')!.getAttribute('href')).toBe('/catalog/car/0198a1b2-0000-7000-8000-000000000001');
    expect(root.querySelector('a.btn-primary')!.getAttribute('href')).toBe('/catalog/car/new');
  });

  it('reads the filters out of the address, sends them, and offers the categories of the site', async () => {
    const { root, http, settle } = await setup({ site: 'car', active: 'off', q: 'cam', category: 'Services' });
    const request = http.expectOne((r) => r.url === URL('car'));
    expect(request.request.params.get('active')).toBe('off');
    expect(request.request.params.get('q')).toBe('cam');
    expect(request.request.params.get('category')).toBe('Services');
    request.flush(catalogList([], { site: 'car' }));
    await settle();

    expect((root.querySelector('#filter-site') as HTMLSelectElement).value).toBe('car');
    expect((root.querySelector('#filter-active') as HTMLSelectElement).value).toBe('off');
    expect((root.querySelector('#filter-q') as HTMLInputElement).value).toBe('cam');
    expect([...root.querySelectorAll('#filter-category option')].map((o) => o.textContent)).toEqual(['Any category', 'Cable Runs', 'Services']);
    expect(root.textContent).toContain('No items match these filters.');
  });

  it('keeps a category from the address in the select even when the site has no such category', async () => {
    const { root, open } = await setup({ category: 'Gone' });
    await open();

    expect([...root.querySelectorAll('#filter-category option')].map((o) => o.textContent)).toContain('Gone');
  });

  it('puts a changed select in the address, and a changed site drops the category', async () => {
    const { http, navigate, open, choose } = await setup({ category: 'Services' });
    await open();

    await choose('#filter-active', 'on');
    expect(navigate).toHaveBeenLastCalledWith([], expect.objectContaining({ queryParams: { active: 'on', category: 'Services' } }));
    http.expectOne((r) => r.url === URL());
    await choose('#filter-site', 'car');
    expect(navigate).toHaveBeenLastCalledWith([], expect.objectContaining({ queryParams: { site: 'car', active: 'on' } }));
    http.expectOne((r) => r.url === URL('car'));
  });

  it('searches when the form is submitted, with the text typed', async () => {
    const { root, http, navigate, open, settle, $ } = await setup();
    await open();

    const q = $<HTMLInputElement>('#filter-q');
    q.value = ' keystone ';
    q.dispatchEvent(new Event('input', { bubbles: true }));
    await settle();
    root.querySelector<HTMLButtonElement>('aj-filter-bar button[type="submit"]')!.click();
    await settle();

    expect(navigate).toHaveBeenLastCalledWith([], expect.objectContaining({ queryParams: { q: 'keystone' } }));
    http.expectOne((r) => r.url === URL() && r.params.get('q') === 'keystone');
  });

  it('keeps the filters for the item page to go back to', async () => {
    const { open } = await setup({ site: 'car', active: 'on' });
    await open(catalogList([], { site: 'car' }), 'car');

    expect(TestBed.inject(CatalogListMemory).params()).toEqual({ site: 'car', active: 'on' });
  });

  it('says there are no items when the site has none and offers the first one', async () => {
    const { root, open } = await setup();
    await open(catalogList([]));

    expect(root.textContent).toContain('This site has no catalog items yet.');
    expect(root.querySelector('table')).toBeNull();
  });

  it('says it cannot reach the server for a 503 and tries again', async () => {
    const { root, http, settle } = await setup();
    http.expectOne((r) => r.url === URL()).flush(problem(503), { status: 503, statusText: 'Unavailable' });
    await settle();
    expect(root.textContent).toContain("can't reach its server");

    root.querySelector<HTMLButtonElement>('aj-admin-status button')!.click();
    await settle();
    http.expectOne((r) => r.url === URL()).flush(catalogList());
    await settle();

    expect(root.querySelectorAll('tbody tr')).toHaveLength(1);
  });

  it('drops an answer for filters the admin has since left', async () => {
    const { root, http, navigate, settle, choose } = await setup();
    const first = http.expectOne((r) => r.url === URL());

    await choose('#filter-site', 'car');
    expect(navigate).toHaveBeenCalled();
    const second = http.expectOne((r) => r.url === URL('car'));
    second.flush(catalogList([listItem({ code: 'CAR-ONLY', name: 'Car only' })], { site: 'car' }));
    first.flush(catalogList([listItem({ code: 'LAN-ONLY', name: 'Lan only' })]));
    await settle();

    expect(root.textContent).toContain('CAR-ONLY');
    expect(root.textContent).not.toContain('LAN-ONLY');
  });
});
