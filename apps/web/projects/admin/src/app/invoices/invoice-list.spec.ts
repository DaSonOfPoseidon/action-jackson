import { withInterceptors } from '@angular/common/http';
import { HttpTestingController, type TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, type Params, Router, convertToParamMap, provideRouter } from '@angular/router';
import { provideSite } from '@aj/shared';
import { BehaviorSubject } from 'rxjs';
import { adminUnauthorizedInterceptor } from '../session/unauthorized.interceptor';
import { InvoiceListMemory } from './invoice-filters';
import { listItem, problem } from './invoice-fixtures';
import { InvoiceList } from './invoice-list';

const turn = () => new Promise((resolve) => setTimeout(resolve, 0));
const LIST = (r: { url: string }) => r.url === '/api/admin/invoices';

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
  const fixture = TestBed.createComponent(InvoiceList);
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

describe('InvoiceList', () => {
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  it('asks for the first page with the filters of the address and shows the rows', async () => {
    const { http, answer, rows, root } = await setup({ site: 'car', status: 'Overdue', q: 'smith' });
    const request = http.expectOne(LIST);
    expect(request.request.params.get('site')).toBe('car');
    expect(request.request.params.get('status')).toBe('Overdue');
    expect(request.request.params.get('q')).toBe('smith');
    expect(request.request.params.has('before')).toBe(false);
    expect(root.textContent).toContain('Loading invoices…');
    await answer(request, { items: [listItem({ invoiceNumber: 'INV-2026-0002', site: 'car' }), listItem({ invoiceNumber: 'INV-2026-0001', status: 'Paid' })], next: null });

    expect(rows()).toEqual(['INV-2026-0002', 'INV-2026-0001']);
    expect(root.textContent).not.toContain('Loading invoices…');
    expect(root.querySelector('.count')!.textContent).toBe('2 invoices shown');
  });

  it('shows each row with its site, status, total, balance and due day, and a link to the invoice', async () => {
    const { http, answer, root } = await setup();
    await answer(http.expectOne(LIST), {
      items: [listItem({ site: 'car', status: 'Sent', invoiceNumber: 'INV-2026-0042', quoteNumber: '87654321', total: 1234.5, paid: 34.5, balance: 1200, customerName: 'Keisha Whitfield', dueOn: '2026-12-04' })],
      next: null,
    });

    const row = root.querySelector('tbody tr')!;
    expect(row.textContent).toContain('Car audio');
    expect(row.textContent).toContain('Sent');
    expect(row.textContent).toContain('$1,234.50');
    expect(row.textContent).toContain('$1,200.00');
    expect(row.textContent).toContain('Dec 4, 2026');
    expect(row.textContent).toContain('Keisha Whitfield');
    expect(row.textContent).toContain('Quote 87654321');
    expect(row.querySelector('a')!.getAttribute('href')).toBe('/invoices/car/INV-2026-0042');
  });

  it('shows the API\'s balance as it came, never total less paid', async () => {
    const { http, answer, root } = await setup();
    await answer(http.expectOne(LIST), { items: [listItem({ total: 700, paid: 200, balance: 123.45 })], next: null });

    const cells = [...root.querySelectorAll('tbody td')].map((td) => td.textContent!.trim());
    expect(cells).toContain('$123.45');
    expect(cells).not.toContain('$500.00');
  });

  it('says Past due in words for a row the API says is past due, and for no other', async () => {
    const { http, answer, root } = await setup();
    await answer(http.expectOne(LIST), {
      items: [
        listItem({ invoiceNumber: 'INV-2026-0001', pastDue: true, status: 'Overdue', dueOn: '2026-11-01' }),
        listItem({ invoiceNumber: 'INV-2026-0002', pastDue: false, dueOn: '2026-12-31' }),
        listItem({ invoiceNumber: 'INV-2026-0003', pastDue: false, status: 'Draft', dueOn: null, issuedOn: null }),
      ],
      next: null,
    });

    const [late, fine, draft] = [...root.querySelectorAll('tbody tr')];
    expect(late.textContent).toContain('Past due');
    expect(fine.textContent).not.toContain('Past due');
    expect(draft.textContent).not.toContain('Past due');
    expect(draft.textContent).toContain('Not set');
  });

  it('puts the filters in the form from the address, and a select applies when it is changed', async () => {
    const { http, answer, navigate, root, settle } = await setup({ site: 'lan', q: 'ann' });
    await answer(http.expectOne(LIST), { items: [], next: null });

    expect(root.querySelector<HTMLInputElement>('#filter-q')!.value).toBe('ann');
    expect(root.querySelector<HTMLSelectElement>('#filter-site')!.value).toBe('lan');
    const status = root.querySelector<HTMLSelectElement>('#filter-status')!;
    expect([...status.options].map((o) => o.value)).toEqual(['', 'Draft', 'Sent', 'Paid', 'Overdue', 'Cancelled']);
    status.value = 'Overdue';
    status.dispatchEvent(new Event('change'));
    await settle();

    expect(navigate).toHaveBeenCalledWith([], expect.objectContaining({ queryParams: { site: 'lan', status: 'Overdue', q: 'ann' } }));
    expect(http.expectOne(LIST).request.params.get('status')).toBe('Overdue');
  });

  it('applies the search only when it is submitted', async () => {
    const { http, answer, navigate, root, settle } = await setup();
    await answer(http.expectOne(LIST), { items: [], next: null });
    const input = root.querySelector<HTMLInputElement>('#filter-q')!;
    input.value = '  INV-2026-0007 ';
    input.dispatchEvent(new Event('input'));
    await settle();
    expect(navigate).not.toHaveBeenCalled();

    root.querySelector<HTMLButtonElement>('button[type="submit"]')!.click();
    await settle();

    expect(navigate).toHaveBeenCalledWith([], expect.objectContaining({ queryParams: { q: 'INV-2026-0007' } }));
    expect(http.expectOne(LIST).request.params.get('q')).toBe('INV-2026-0007');
  });

  it('drops filters it does not recognise from the address', async () => {
    const { http, answer } = await setup({ site: 'main', status: 'overdue' });
    const request = http.expectOne(LIST);

    expect(request.request.params.has('site')).toBe(false);
    expect(request.request.params.has('status')).toBe(false);
    await answer(request, { items: [], next: null });
  });

  it('shows an empty state that explains itself, with Clear filters when a filter is set', async () => {
    const { http, answer, root, navigate, settle } = await setup({ status: 'Cancelled' });
    await answer(http.expectOne(LIST), { items: [], next: null });

    expect(root.querySelector('.empty-title')!.textContent).toBe('No invoices match these filters.');
    expect(root.querySelector('table')).toBeNull();
    root.querySelector<HTMLButtonElement>('.empty button')!.click();
    await settle();
    expect(navigate).toHaveBeenCalledWith([], expect.objectContaining({ queryParams: {} }));
    http.expectOne(LIST).flush({ items: [], next: null });
  });

  it('says there are none yet, and where an invoice comes from, when nothing is filtered', async () => {
    const { http, answer, root } = await setup();
    await answer(http.expectOne(LIST), { items: [], next: null });

    expect(root.querySelector('.empty-title')!.textContent).toBe('No invoices yet.');
    expect(root.querySelector('.empty')!.textContent).toContain('approved quote');
    expect(root.querySelector('.empty button')).toBeNull();
  });

  describe('Load more', () => {
    it('is there only while the API gave a cursor, asks for the next page with it and adds the rows', async () => {
      const { http, answer, root, rows, settle } = await setup();
      await answer(http.expectOne(LIST), { items: [listItem({ invoiceNumber: 'INV-2026-0002' })], next: 'CURSOR-1' });
      expect(root.querySelector('.count')!.textContent).toBe('1 invoice shown, more to load');

      root.querySelector<HTMLButtonElement>('.more button')!.click();
      await settle();
      const request = http.expectOne(LIST);
      expect(request.request.params.get('before')).toBe('CURSOR-1');
      expect(root.querySelector<HTMLButtonElement>('.more button')!.disabled).toBe(true);
      await answer(request, { items: [listItem({ invoiceNumber: 'INV-2026-0001' })], next: null });

      expect(rows()).toEqual(['INV-2026-0002', 'INV-2026-0001']);
      expect(root.querySelector('.more')).toBeNull();
    });

    it('keeps the rows it has and says so when the next page fails', async () => {
      const { http, answer, root, rows, settle } = await setup();
      await answer(http.expectOne(LIST), { items: [listItem({ invoiceNumber: 'INV-2026-0002' })], next: 'C' });
      root.querySelector<HTMLButtonElement>('.more button')!.click();
      await settle();
      http.expectOne(LIST).flush(problem(503), { status: 503, statusText: 'Unavailable' });
      await settle();

      expect(rows()).toEqual(['INV-2026-0002']);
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

    first.flush({ items: [listItem({ invoiceNumber: 'INV-2026-0001' })], next: null });
    await settle();
    expect(rows()).toEqual([]);
    await answer(second, { items: [listItem({ invoiceNumber: 'INV-2026-0002', site: 'car' })], next: null });

    expect(rows()).toEqual(['INV-2026-0002']);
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

  it('remembers the filters, for the back link of an invoice', async () => {
    const { http, answer } = await setup({ site: 'lan', status: 'Overdue' });
    await answer(http.expectOne(LIST), { items: [], next: null });

    expect(TestBed.inject(InvoiceListMemory).params()).toEqual({ site: 'lan', status: 'Overdue' });
  });
});
