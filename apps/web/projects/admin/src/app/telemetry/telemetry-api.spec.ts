import { withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { provideSite } from '@aj/shared';
import { adminUnauthorizedInterceptor } from '../session/unauthorized.interceptor';
import { TelemetryApi } from './telemetry-api';
import { errorDetail, errorItem, performance, problem, visits } from './telemetry-fixtures';
import { NO_ERROR_FILTERS } from './telemetry-models';

function setup() {
  TestBed.configureTestingModule({
    providers: [provideSite('admin', withInterceptors([adminUnauthorizedInterceptor])), provideHttpClientTesting(), provideRouter([])],
  });
  return { api: TestBed.inject(TelemetryApi), http: TestBed.inject(HttpTestingController) };
}

describe('TelemetryApi', () => {
  afterEach(() => TestBed.inject(HttpTestingController, null)?.verify());

  describe('visits', () => {
    it('asks for the days, and for a site only when there is one', async () => {
      const { api, http } = setup();
      const all = api.visits({ site: null, from: '2026-11-01', to: '2026-11-30' });
      const request = http.expectOne((r) => r.url === '/api/admin/telemetry/visits');
      expect(request.request.method).toBe('GET');
      expect(request.request.params.get('from')).toBe('2026-11-01');
      expect(request.request.params.get('to')).toBe('2026-11-30');
      expect(request.request.params.has('site')).toBe(false);
      request.flush(visits());
      expect(await all).toEqual({ kind: 'ok', value: visits() });

      const one = api.visits({ site: 'dev', from: '2026-11-01', to: '2026-11-30' });
      const second = http.expectOne((r) => r.url === '/api/admin/telemetry/visits');
      expect(second.request.params.get('site')).toBe('dev');
      second.flush(visits());
      await one;
    });

    it('is a failure, not an answer, for a body it cannot read', async () => {
      const { api, http } = setup();
      const result = api.visits({ site: null, from: '2026-11-01', to: '2026-11-30' });
      http.expectOne((r) => r.url === '/api/admin/telemetry/visits').flush({ total: 'many' });

      expect(await result).toMatchObject({ kind: 'failed' });
    });

    it('says a 400 as a failed question, a 429 as rate-limited and an unreachable API as offline', async () => {
      const { api, http } = setup();
      const filters = { site: null, from: '2026-11-01', to: '2026-11-30' } as const;
      const bad = api.visits(filters);
      http.expectOne((r) => r.url === '/api/admin/telemetry/visits').flush(problem(400, { errors: { to: ['No.'] } }), { status: 400, statusText: 'Bad' });
      expect(await bad).toMatchObject({ kind: 'invalid' });

      const limited = api.visits(filters);
      http.expectOne((r) => r.url === '/api/admin/telemetry/visits').flush(problem(429), { status: 429, statusText: 'Too Many' });
      expect(await limited).toMatchObject({ kind: 'rate-limited' });

      const down = api.visits(filters);
      http.expectOne((r) => r.url === '/api/admin/telemetry/visits').flush(problem(503), { status: 503, statusText: 'Unavailable' });
      expect(await down).toEqual({ kind: 'offline' });
    });
  });

  describe('performance', () => {
    it('asks for the days, and for a site only when there is one', async () => {
      const { api, http } = setup();
      const all = api.performance({ site: null, from: '2026-11-01', to: '2026-11-30' });
      const request = http.expectOne((r) => r.url === '/api/admin/telemetry/performance');
      expect(request.request.method).toBe('GET');
      expect(request.request.params.get('from')).toBe('2026-11-01');
      expect(request.request.params.get('to')).toBe('2026-11-30');
      expect(request.request.params.has('site')).toBe(false);
      request.flush(performance());
      expect(await all).toEqual({ kind: 'ok', value: performance() });

      const one = api.performance({ site: 'car', from: '2026-11-01', to: '2026-11-30' });
      const second = http.expectOne((r) => r.url === '/api/admin/telemetry/performance');
      expect(second.request.params.get('site')).toBe('car');
      second.flush(performance());
      await one;
    });

    it('is a failure for a body it cannot read, and offline for an unreachable API', async () => {
      const { api, http } = setup();
      const filters = { site: null, from: '2026-11-01', to: '2026-11-30' } as const;
      const unreadable = api.performance(filters);
      http.expectOne((r) => r.url === '/api/admin/telemetry/performance').flush({ vitals: [] });
      expect(await unreadable).toMatchObject({ kind: 'failed' });

      const down = api.performance(filters);
      http.expectOne((r) => r.url === '/api/admin/telemetry/performance').flush(problem(503), { status: 503, statusText: 'Unavailable' });
      expect(await down).toEqual({ kind: 'offline' });
    });
  });

  describe('errors', () => {
    it('asks with no parameters for no filters, and sends the filters and the cursor otherwise', async () => {
      const { api, http } = setup();
      const first = api.errors(NO_ERROR_FILTERS, null);
      const request = http.expectOne((r) => r.url === '/api/admin/telemetry/errors');
      expect(request.request.params.keys()).toEqual([]);
      request.flush({ items: [errorItem()], next: null });
      expect(await first).toEqual({ kind: 'ok', value: { items: [errorItem()], next: null } });

      const second = api.errors({ source: 'Browser', site: 'car', q: ' boom ' }, 'CURSOR');
      const filtered = http.expectOne((r) => r.url === '/api/admin/telemetry/errors');
      expect(filtered.request.params.get('source')).toBe('Browser');
      expect(filtered.request.params.get('site')).toBe('car');
      expect(filtered.request.params.get('q')).toBe('boom');
      expect(filtered.request.params.get('before')).toBe('CURSOR');
      filtered.flush({ items: [], next: null });
      await second;
    });
  });

  describe('error', () => {
    it('asks for the error of its own source and id', async () => {
      const { api, http } = setup();
      const result = api.error('browser', '12');
      http.expectOne('/api/admin/telemetry/errors/browser/12').flush(errorDetail());

      expect(await result).toEqual({ kind: 'ok', value: errorDetail() });
    });

    it('is not found, with no call, for a route value that cannot name an error', async () => {
      const { api } = setup();

      for (const [source, id] of [['Api', '1'], ['api', '0'], ['api', 'x'], ['edge', '1'], ['api', '1/../2']]) {
        expect(await api.error(source, id), `${source}/${id}`).toEqual({ kind: 'not-found' });
      }
    });

    it('is not found for the API\'s 404', async () => {
      const { api, http } = setup();
      const result = api.error('api', '99');
      http.expectOne('/api/admin/telemetry/errors/api/99').flush(problem(404), { status: 404, statusText: 'Not Found' });

      expect(await result).toEqual({ kind: 'not-found' });
    });
  });
});
