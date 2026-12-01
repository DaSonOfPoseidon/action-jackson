import { withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { provideSite } from '@aj/shared';
import { adminUnauthorizedInterceptor } from '../session/unauthorized.interceptor';
import { ConsultationApi, isRequestRoute, statusOf } from './consultation-api';
import { UPDATED, detail, listItem, problem } from './consultation-fixtures';
import { NO_FILTERS } from './consultation-models';

function setup() {
  TestBed.configureTestingModule({
    providers: [provideSite('admin', withInterceptors([adminUnauthorizedInterceptor])), provideHttpClientTesting(), provideRouter([])],
  });
  return { api: TestBed.inject(ConsultationApi), http: TestBed.inject(HttpTestingController) };
}

const turn = () => new Promise((resolve) => setTimeout(resolve, 0));

describe('ConsultationApi', () => {
  afterEach(() => TestBed.inject(HttpTestingController, null)?.verify());

  describe('list', () => {
    it('asks for /api/admin/consultations with no parameters for no filters', async () => {
      const { api, http } = setup();
      const result = api.list(NO_FILTERS, null);
      const request = http.expectOne((r) => r.url === '/api/admin/consultations');
      expect(request.request.method).toBe('GET');
      expect(request.request.params.keys()).toEqual([]);
      request.flush({ items: [listItem()], next: null });

      expect(await result).toEqual({ kind: 'ok', value: { items: [listItem()], next: null } });
    });

    it('sends the filters, the cursor and the limit as query parameters, and trims the search', async () => {
      const { api, http } = setup();
      const result = api.list({ site: 'car', status: 'Quoted', q: ' a b ' }, 'CURSOR', 100);
      const request = http.expectOne((r) => r.url === '/api/admin/consultations');
      expect(request.request.params.get('site')).toBe('car');
      expect(request.request.params.get('status')).toBe('Quoted');
      expect(request.request.params.get('q')).toBe('a b');
      expect(request.request.params.get('before')).toBe('CURSOR');
      expect(request.request.params.get('limit')).toBe('100');
      request.flush({ items: [], next: null });
      await result;
    });

    it('is a failure, not a page, for an answer it cannot read', async () => {
      const { api, http } = setup();
      const result = api.list(NO_FILTERS, null);
      http.expectOne((r) => r.url === '/api/admin/consultations').flush({ items: 'nope' });

      expect(await result).toMatchObject({ kind: 'failed' });
    });

    it('says offline for a 503', async () => {
      const { api, http } = setup();
      const result = api.list(NO_FILTERS, null);
      http.expectOne((r) => r.url === '/api/admin/consultations').flush(problem(503), { status: 503, statusText: 'Unavailable' });

      expect(await result).toEqual({ kind: 'offline' });
    });
  });

  describe('get', () => {
    it('reads one request from /api/admin/<site>/consultations/<number>', async () => {
      const { api, http } = setup();
      const result = api.get('car', '12345678');
      http.expectOne('/api/admin/car/consultations/12345678').flush(detail({ site: 'car' }));

      expect(await result).toMatchObject({ kind: 'ok', value: { site: 'car' } });
    });

    it.each([
      ['main', '12345678'],
      ['LAN', '12345678'],
      ['lan', '1234567'],
      ['lan', '1234567a'],
      ['lan', '../auth/me'],
      ['lan', '12345678/../../x'],
    ])('makes no call at all for %s / %s: it is not found', async (site, number) => {
      const { api, http } = setup();

      expect(await api.get(site, number)).toEqual({ kind: 'not-found' });
      http.expectNone(() => true);
    });

    it('says not-found for a 404', async () => {
      const { api, http } = setup();
      const result = api.get('lan', '12345678');
      http.expectOne('/api/admin/lan/consultations/12345678').flush(problem(404), { status: 404, statusText: 'Not Found' });

      expect(await result).toEqual({ kind: 'not-found' });
    });
  });

  describe('save', () => {
    it('patches the status the admin saw and what they changed', async () => {
      const { api, http } = setup();
      const result = api.save('lan', '12345678', { expectedStatus: 'New', expectedUpdatedAt: UPDATED, status: 'Contacted', adminNotes: 'hi' });
      const request = http.expectOne('/api/admin/lan/consultations/12345678');
      expect(request.request.method).toBe('PATCH');
      expect(request.request.body).toEqual({ expectedStatus: 'New', expectedUpdatedAt: UPDATED, status: 'Contacted', adminNotes: 'hi' });
      request.flush(detail({ status: 'Contacted' }));

      expect(await result).toMatchObject({ kind: 'ok', value: { status: 'Contacted' } });
    });

    it('carries the API\'s sentence for a 409', async () => {
      const { api, http } = setup();
      const result = api.save('lan', '12345678', { expectedStatus: 'New', expectedUpdatedAt: UPDATED, status: 'Closed' });
      http.expectOne('/api/admin/lan/consultations/12345678').flush(problem(409, { detail: 'This request changed since you opened it; reload it.' }), { status: 409, statusText: 'Conflict' });

      expect(await result).toEqual({ kind: 'conflict', detail: 'This request changed since you opened it; reload it.' });
    });

    it('sorts the errors of a 400 onto status and notes, and the rest into one generic message', async () => {
      const { api, http } = setup();
      const result = api.save('lan', '12345678', { expectedStatus: 'New', expectedUpdatedAt: UPDATED, status: 'Closed' });
      http
        .expectOne('/api/admin/lan/consultations/12345678')
        .flush(problem(400, { errors: { adminNotes: ['Too long.'], body: ['Send a status.'] } }), { status: 400, statusText: 'Bad Request' });
      await turn();

      const outcome = await result;
      expect(outcome).toMatchObject({ kind: 'invalid', byField: { adminNotes: ['Too long.'] } });
      expect(outcome.kind === 'invalid' && outcome.other).toHaveLength(1);
    });

    it('does not call for a site or number that cannot name a request', async () => {
      const { api, http } = setup();

      expect(await api.save('lan', 'x', { expectedStatus: 'New', expectedUpdatedAt: UPDATED, status: 'Closed' })).toEqual({ kind: 'not-found' });
      http.expectNone(() => true);
    });
  });

  it('knows which route values can name a request', () => {
    expect(isRequestRoute('lan', '00000001')).toBe(true);
    expect(isRequestRoute('car', '12345678')).toBe(true);
    expect(isRequestRoute('dev', '12345678')).toBe(false);
    expect(isRequestRoute('lan', '123456789')).toBe(false);
  });

  it('turns a failure into the status the page says', () => {
    expect(statusOf({ kind: 'offline' }, 'x')).toEqual({ kind: 'offline' });
    expect(statusOf({ kind: 'conflict', detail: 'moved' }, 'x')).toEqual({ kind: 'conflict', detail: 'moved' });
    expect(statusOf({ kind: 'failed' }, 'thing')).toEqual({ kind: 'failed', detail: 'The thing could not be loaded.' });
    expect(statusOf({ kind: 'rate-limited', detail: 'slow down', retryAfter: 30 }, 'x')).toEqual({ kind: 'rate-limited', detail: 'slow down', retryAfter: 30 });
  });
});
