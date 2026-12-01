import { withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { provideSite } from '@aj/shared';
import { adminUnauthorizedInterceptor } from '../session/unauthorized.interceptor';
import { InvoiceApi } from './invoice-api';
import { UPDATED, detail, listItem, problem } from './invoice-fixtures';
import { NO_INVOICE_FILTERS } from './invoice-models';

function setup() {
  TestBed.configureTestingModule({
    providers: [provideSite('admin', withInterceptors([adminUnauthorizedInterceptor])), provideHttpClientTesting(), provideRouter([])],
  });
  return { api: TestBed.inject(InvoiceApi), http: TestBed.inject(HttpTestingController) };
}

const NUMBER = 'INV-2026-0001';
const PAYMENT = '0198f3a0-0000-7000-8000-0000000000b1';

describe('InvoiceApi', () => {
  afterEach(() => TestBed.inject(HttpTestingController, null)?.verify());

  describe('list', () => {
    it('asks for /api/admin/invoices with no parameters for no filters', async () => {
      const { api, http } = setup();
      const result = api.list(NO_INVOICE_FILTERS, null);
      const request = http.expectOne((r) => r.url === '/api/admin/invoices');
      expect(request.request.method).toBe('GET');
      expect(request.request.params.keys()).toEqual([]);
      request.flush({ items: [listItem()], next: null });

      expect(await result).toEqual({ kind: 'ok', value: { items: [listItem()], next: null } });
    });

    it('sends the filters, the cursor and the limit as query parameters, and trims the search', async () => {
      const { api, http } = setup();
      const result = api.list({ site: 'car', status: 'Overdue', q: ' a b ' }, 'CURSOR', 100);
      const request = http.expectOne((r) => r.url === '/api/admin/invoices');
      expect(request.request.params.get('site')).toBe('car');
      expect(request.request.params.get('status')).toBe('Overdue');
      expect(request.request.params.get('q')).toBe('a b');
      expect(request.request.params.get('before')).toBe('CURSOR');
      expect(request.request.params.get('limit')).toBe('100');
      request.flush({ items: [], next: null });
      await result;
    });

    it('is a failure, not a page, for an answer it cannot read', async () => {
      const { api, http } = setup();
      const result = api.list(NO_INVOICE_FILTERS, null);
      http.expectOne((r) => r.url === '/api/admin/invoices').flush({ items: 'nope' });

      expect(await result).toMatchObject({ kind: 'failed' });
    });
  });

  describe('the route values', () => {
    it('are not found, with no call, when the site is not lan or car or the number is not an invoice number', async () => {
      const { api, http } = setup();
      const change = { expectedStatus: 'Draft', expectedUpdatedAt: UPDATED, notes: 'x' } as const;
      const payment = { expectedUpdatedAt: UPDATED, amount: 1, paidOn: '2026-11-23', method: 'Cash' } as const;

      for (const [site, number] of [['main', NUMBER], ['LAN', NUMBER], ['lan', 'INV-2026-001'], ['lan', '12345678'], ['lan', '../x'], ['lan', 'inv-2026-0001']]) {
        expect(await api.get(site, number)).toEqual({ kind: 'not-found' });
        expect(await api.save(site as 'lan', number, change)).toEqual({ kind: 'not-found' });
        expect(await api.addPayment(site as 'lan', number, payment)).toEqual({ kind: 'not-found' });
        expect(await api.removePayment(site as 'lan', number, PAYMENT, UPDATED)).toEqual({ kind: 'not-found' });
      }
      expect(await api.removePayment('lan', NUMBER, 'not-a-guid', UPDATED)).toEqual({ kind: 'not-found' });
      expect(await api.createFromQuote('lan', '1234567', 'Approved', UPDATED)).toEqual({ kind: 'not-found' });
      http.expectNone(() => true);
    });
  });

  describe('get', () => {
    it('asks for /api/admin/{site}/invoices/{number} and parses the detail', async () => {
      const { api, http } = setup();
      const result = api.get('lan', NUMBER);
      http.expectOne(`/api/admin/lan/invoices/${NUMBER}`).flush(detail());

      expect(await result).toEqual({ kind: 'ok', value: detail() });
    });

    it('says not found for a 404, offline for a 503, and failed for an answer it cannot read', async () => {
      const { api, http } = setup();
      const missing = api.get('lan', NUMBER);
      http.expectOne(`/api/admin/lan/invoices/${NUMBER}`).flush(problem(404), { status: 404, statusText: 'Not Found' });
      expect(await missing).toEqual({ kind: 'not-found' });

      const offline = api.get('lan', NUMBER);
      http.expectOne(`/api/admin/lan/invoices/${NUMBER}`).flush(problem(503), { status: 503, statusText: 'Unavailable' });
      expect(await offline).toEqual({ kind: 'offline' });

      const odd = api.get('lan', NUMBER);
      http.expectOne(`/api/admin/lan/invoices/${NUMBER}`).flush({ status: 'Draft' });
      expect(await odd).toMatchObject({ kind: 'failed' });
    });
  });

  describe('createFromQuote', () => {
    it('posts the quote status and version to the quote, and nothing else', async () => {
      const { api, http } = setup();
      const result = api.createFromQuote('car', '12345678', 'Approved', UPDATED);
      const request = http.expectOne('/api/admin/car/quotes/12345678/invoice');
      expect(request.request.method).toBe('POST');
      expect(request.request.body).toEqual({ expectedStatus: 'Approved', expectedUpdatedAt: UPDATED });
      request.flush(detail({ site: 'car' }), { status: 201, statusText: 'Created' });

      expect(await result).toEqual({ kind: 'ok', value: detail({ site: 'car' }) });
    });

    it('says the API\'s own sentence for a 409', async () => {
      const { api, http } = setup();
      const result = api.createFromQuote('lan', '12345678', 'Approved', UPDATED);
      http.expectOne('/api/admin/lan/quotes/12345678/invoice').flush(problem(409, { detail: 'This quote already has invoice INV-2026-0003.' }), { status: 409, statusText: 'Conflict' });

      expect(await result).toEqual({ kind: 'conflict', detail: 'This quote already has invoice INV-2026-0003.' });
    });
  });

  describe('save', () => {
    it('patches the invoice with the version and what changed', async () => {
      const { api, http } = setup();
      const change = { expectedStatus: 'Draft', expectedUpdatedAt: UPDATED, status: 'Sent', dueOn: '2026-12-15' } as const;
      const result = api.save('lan', NUMBER, change);
      const request = http.expectOne(`/api/admin/lan/invoices/${NUMBER}`);
      expect(request.request.method).toBe('PATCH');
      expect(request.request.body).toEqual(change);
      request.flush(detail({ status: 'Sent' }));

      expect(await result).toEqual({ kind: 'ok', value: detail({ status: 'Sent' }) });
    });

    it('puts a 400\'s messages on the fields the page has, and anything else in one generic message', async () => {
      const { api, http } = setup();
      const result = api.save('lan', NUMBER, { expectedStatus: 'Draft', expectedUpdatedAt: UPDATED, status: 'Sent' });
      http
        .expectOne(`/api/admin/lan/invoices/${NUMBER}`)
        .flush(problem(400, { errors: { dueOn: ['Choose a due date.'], body: ['secret detail'] } }), { status: 400, statusText: 'Bad Request' });

      expect(await result).toEqual({
        kind: 'invalid',
        byField: { dueOn: ['Choose a due date.'] },
        other: ['The change could not be read. Reload the invoice and try again.'],
      });
    });

    it('is the generic message alone for a 400 with no known field', async () => {
      const { api, http } = setup();
      const result = api.save('lan', NUMBER, { expectedStatus: 'Draft', expectedUpdatedAt: UPDATED, status: 'Sent' });
      http.expectOne(`/api/admin/lan/invoices/${NUMBER}`).flush(problem(400), { status: 400, statusText: 'Bad Request' });

      expect(await result).toEqual({ kind: 'invalid', byField: {}, other: ['The change could not be read. Reload the invoice and try again.'] });
    });

    it('says the API\'s sentence for a 409 and keeps the 429\'s detail', async () => {
      const { api, http } = setup();
      const conflict = api.save('lan', NUMBER, { expectedStatus: 'Draft', expectedUpdatedAt: UPDATED, status: 'Sent' });
      http.expectOne(`/api/admin/lan/invoices/${NUMBER}`).flush(problem(409, { detail: 'This invoice changed since you opened it; reload it.' }), { status: 409, statusText: 'Conflict' });
      expect(await conflict).toEqual({ kind: 'conflict', detail: 'This invoice changed since you opened it; reload it.' });

      const limited = api.save('lan', NUMBER, { expectedStatus: 'Draft', expectedUpdatedAt: UPDATED, status: 'Sent' });
      http.expectOne(`/api/admin/lan/invoices/${NUMBER}`).flush(problem(429, { detail: 'Slow down.' }), { status: 429, statusText: 'Too Many Requests' });
      expect(await limited).toMatchObject({ kind: 'rate-limited', detail: 'Slow down.' });
    });
  });

  describe('payments', () => {
    it('posts a payment with the version, the amount as a number and the method name', async () => {
      const { api, http } = setup();
      const payment = { expectedUpdatedAt: UPDATED, amount: 25.5, paidOn: '2026-11-23', method: 'BankTransfer', reference: 'TRN 1' } as const;
      const result = api.addPayment('lan', NUMBER, payment);
      const request = http.expectOne(`/api/admin/lan/invoices/${NUMBER}/payments`);
      expect(request.request.method).toBe('POST');
      expect(request.request.body).toEqual(payment);
      request.flush(detail(), { status: 201, statusText: 'Created' });

      expect(await result).toEqual({ kind: 'ok', value: detail() });
    });

    it('puts the API\'s sentence about the amount on the amount field', async () => {
      const { api, http } = setup();
      const result = api.addPayment('lan', NUMBER, { expectedUpdatedAt: UPDATED, amount: 500, paidOn: '2026-11-23', method: 'Cash' });
      http
        .expectOne(`/api/admin/lan/invoices/${NUMBER}/payments`)
        .flush(problem(400, { errors: { amount: ['The payment is more than the balance of $60.00.'] } }), { status: 400, statusText: 'Bad Request' });

      expect(await result).toEqual({ kind: 'invalid', byField: { amount: ['The payment is more than the balance of $60.00.'] }, other: [] });
    });

    it('deletes a payment with the invoice\'s version in the body', async () => {
      const { api, http } = setup();
      const result = api.removePayment('lan', NUMBER, PAYMENT, UPDATED);
      const request = http.expectOne(`/api/admin/lan/invoices/${NUMBER}/payments/${PAYMENT}`);
      expect(request.request.method).toBe('DELETE');
      expect(request.request.body).toEqual({ expectedUpdatedAt: UPDATED });
      request.flush(detail({ payments: [] }));

      expect(await result).toEqual({ kind: 'ok', value: detail({ payments: [] }) });
    });
  });
});
