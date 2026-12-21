import { withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { provideSite } from '@aj/shared';
import { adminUnauthorizedInterceptor } from '../session/unauthorized.interceptor';
import { QuoteApi } from './quote-api';
import { CAMERA, UPDATED, builder, calculation, detail, listItem, problem } from './quote-fixtures';
import { NO_QUOTE_FILTERS } from './quote-models';

function setup() {
  TestBed.configureTestingModule({
    providers: [provideSite('admin', withInterceptors([adminUnauthorizedInterceptor])), provideHttpClientTesting(), provideRouter([])],
  });
  return { api: TestBed.inject(QuoteApi), http: TestBed.inject(HttpTestingController) };
}

describe('QuoteApi', () => {
  afterEach(() => TestBed.inject(HttpTestingController, null)?.verify());

  describe('list', () => {
    it('asks for /api/admin/quotes with no parameters for no filters', async () => {
      const { api, http } = setup();
      const result = api.list(NO_QUOTE_FILTERS, null);
      const request = http.expectOne((r) => r.url === '/api/admin/quotes');
      expect(request.request.method).toBe('GET');
      expect(request.request.params.keys()).toEqual([]);
      request.flush({ items: [listItem()], next: null });

      expect(await result).toEqual({ kind: 'ok', value: { items: [listItem()], next: null } });
    });

    it('sends the filters, the cursor and the limit as query parameters, and trims the search', async () => {
      const { api, http } = setup();
      const result = api.list({ site: 'car', status: 'Approved', q: ' a b ' }, 'CURSOR', 100);
      const request = http.expectOne((r) => r.url === '/api/admin/quotes');
      expect(request.request.params.get('site')).toBe('car');
      expect(request.request.params.get('status')).toBe('Approved');
      expect(request.request.params.get('q')).toBe('a b');
      expect(request.request.params.get('before')).toBe('CURSOR');
      expect(request.request.params.get('limit')).toBe('100');
      request.flush({ items: [], next: null });
      await result;
    });

    it('is a failure, not a page, for an answer it cannot read', async () => {
      const { api, http } = setup();
      const result = api.list(NO_QUOTE_FILTERS, null);
      http.expectOne((r) => r.url === '/api/admin/quotes').flush({ items: 'nope' });

      expect(await result).toMatchObject({ kind: 'failed' });
    });
  });

  describe('the route values', () => {
    it('are not found, with no call, when the site is not lan or car or the number is not 8 digits', async () => {
      const { api } = setup();
      const change = { expectedStatus: 'Pending', expectedUpdatedAt: UPDATED } as const;

      for (const [site, number] of [['main', '12345678'], ['LAN', '12345678'], ['lan', '1234567'], ['lan', 'builder'], ['lan', '../x']]) {
        expect(await api.get(site, number)).toEqual({ kind: 'not-found' });
        expect(await api.calculate(site as 'lan', number, { discountPercent: 0, lines: [] })).toEqual({ kind: 'not-found' });
        expect(await api.saveLines(site as 'lan', number, { ...change, discountPercent: 0, lines: [] })).toEqual({ kind: 'not-found' });
        expect(await api.move(site as 'lan', number, { ...change, status: 'Reviewed' })).toEqual({ kind: 'not-found' });
      }
      expect(await api.builder('main')).toEqual({ kind: 'not-found' });
    });
  });

  describe('the calls', () => {
    it('reads a quote from /api/admin/<site>/quotes/<number>', async () => {
      const { api, http } = setup();
      const result = api.get('car', '12345678');
      http.expectOne('/api/admin/car/quotes/12345678').flush(detail({ site: 'car' }));

      expect(await result).toEqual({ kind: 'ok', value: detail({ site: 'car' }) });
    });

    it('reads the builder from /api/admin/<site>/quotes/builder', async () => {
      const { api, http } = setup();
      const result = api.builder('lan');
      http.expectOne('/api/admin/lan/quotes/builder').flush(builder());

      expect(await result).toEqual({ kind: 'ok', value: builder() });
    });

    it('posts the lines to calculate without a version and reads the prices', async () => {
      const { api, http } = setup();
      const body = { discountPercent: 10, lines: [{ catalogItemId: CAMERA, quantity: 2 }, { labor: { description: 'Survey', hours: 1.5 } }] };
      const result = api.calculate('lan', '12345678', body);
      const request = http.expectOne('/api/admin/lan/quotes/12345678/calculate');
      expect(request.request.method).toBe('POST');
      expect(request.request.body).toEqual(body);
      request.flush(calculation());

      expect(await result).toEqual({ kind: 'ok', value: calculation() });
    });

    it('posts an equipment line as a description, a quantity and a cost', async () => {
      const { api, http } = setup();
      const body = { discountPercent: 0, lines: [{ equipment: { description: 'Camera kit', quantity: 1, unitCost: 400 } }] };
      const result = api.calculate('lan', '12345678', body);
      const request = http.expectOne('/api/admin/lan/quotes/12345678/calculate');
      expect(request.request.body).toEqual(body);
      request.flush(calculation());

      expect((await result).kind).toBe('ok');
    });

    it('puts the whole set of lines with the status and version the admin saw', async () => {
      const { api, http } = setup();
      const change = { expectedStatus: 'Pending', expectedUpdatedAt: UPDATED, discountPercent: 0, lines: [{ catalogItemId: CAMERA, quantity: 1 }] } as const;
      const result = api.saveLines('lan', '12345678', change);
      const request = http.expectOne('/api/admin/lan/quotes/12345678/lines');
      expect(request.request.method).toBe('PUT');
      expect(request.request.body).toEqual(change);
      request.flush(detail());

      expect(await result).toEqual({ kind: 'ok', value: detail() });
    });

    it('patches a move with the status and version the admin saw', async () => {
      const { api, http } = setup();
      const change = { expectedStatus: 'Pending', expectedUpdatedAt: UPDATED, status: 'Reviewed' } as const;
      const result = api.move('lan', '12345678', change);
      const request = http.expectOne('/api/admin/lan/quotes/12345678');
      expect(request.request.method).toBe('PATCH');
      expect(request.request.body).toEqual(change);
      request.flush(detail({ status: 'Reviewed' }));

      expect((await result).kind).toBe('ok');
    });
  });

  describe('the failures', () => {
    it('says offline for a 503, not found for a 404 and rate limited for a 429', async () => {
      const { api, http } = setup();
      const first = api.get('lan', '12345678');
      http.expectOne('/api/admin/lan/quotes/12345678').flush(problem(503), { status: 503, statusText: 'Unavailable' });
      const second = api.get('lan', '12345678');
      http.expectOne('/api/admin/lan/quotes/12345678').flush(problem(404), { status: 404, statusText: 'Not Found' });
      const third = api.get('lan', '12345678');
      http.expectOne('/api/admin/lan/quotes/12345678').flush(problem(429, { detail: 'Slow down.' }), { status: 429, statusText: 'Too Many' });

      expect(await first).toEqual({ kind: 'offline' });
      expect(await second).toEqual({ kind: 'not-found' });
      expect(await third).toMatchObject({ kind: 'rate-limited', detail: 'Slow down.' });
    });

    it('keeps the API\'s sentence for a 409', async () => {
      const { api, http } = setup();
      const result = api.move('lan', '12345678', { expectedStatus: 'Approved', expectedUpdatedAt: UPDATED, status: 'Rejected' });
      http.expectOne('/api/admin/lan/quotes/12345678').flush(problem(409, { detail: 'This quote has a booked appointment. Cancel the appointment first.' }), {
        status: 409,
        statusText: 'Conflict',
      });

      expect(await result).toEqual({ kind: 'conflict', detail: 'This quote has a booked appointment. Cancel the appointment first.' });
    });

    it('keeps the messages of a 400 by their exact path, the line and the field included', async () => {
      const { api, http } = setup();
      const result = api.saveLines('lan', '12345678', { expectedStatus: 'Pending', expectedUpdatedAt: UPDATED, discountPercent: 0, lines: [] });
      http.expectOne('/api/admin/lan/quotes/12345678/lines').flush(
        problem(400, {
          errors: {
            'lines[1].quantity': ['Quantity must be over 0.'],
            'lines[2].labor.hours': ['Hours is required.'],
            discountPercent: ['Bad discount.'],
            lines: ['Too many lines.'],
          },
        }),
        { status: 400, statusText: 'Bad Request' },
      );

      expect(await result).toEqual({
        kind: 'invalid',
        byField: {
          'lines[1].quantity': ['Quantity must be over 0.'],
          'lines[2].labor.hours': ['Hours is required.'],
          discountPercent: ['Bad discount.'],
          lines: ['Too many lines.'],
        },
        other: [],
      });
    });

    it('keeps the messages of a 400 about the fields of an equipment line by their exact path', async () => {
      const { api, http } = setup();
      const result = api.saveLines('lan', '12345678', { expectedStatus: 'Pending', expectedUpdatedAt: UPDATED, discountPercent: 0, lines: [] });
      const errors = {
        'lines[0].equipment': ['Purchased equipment is only for lan quotes.'],
        'lines[0].equipment.description': ['The description is required.'],
        'lines[0].equipment.quantity': ['The quantity must be a whole number from 1 to 9999.'],
        'lines[0].equipment.unitCost': ['The cost for one is required.'],
      };
      http.expectOne('/api/admin/lan/quotes/12345678/lines').flush(problem(400, { errors }), { status: 400, statusText: 'Bad Request' });

      expect(await result).toEqual({ kind: 'invalid', byField: errors, other: [] });
    });

    it('sends a 400 about a path the pages have no place for to one generic message, never the raw path', async () => {
      const { api, http } = setup();
      const result = api.move('lan', '12345678', { expectedStatus: 'Pending', expectedUpdatedAt: UPDATED, status: 'Reviewed' });
      http.expectOne('/api/admin/lan/quotes/12345678').flush(problem(400, { errors: { body: ['The request body is not valid JSON.'], 'lines[1].secret': ['x'] } }), {
        status: 400,
        statusText: 'Bad Request',
      });

      const outcome = await result;
      expect(outcome).toMatchObject({ kind: 'invalid', byField: {} });
      expect(JSON.stringify(outcome)).not.toContain('secret');
    });
  });
});
