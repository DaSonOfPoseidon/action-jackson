import { withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { provideSite } from '@aj/shared';
import { adminUnauthorizedInterceptor } from '../session/unauthorized.interceptor';
import { RefusalApi } from './refusal-api';
import { ID, detail, detailJson, item, problem } from './refusal-fixtures';

function setup() {
  TestBed.configureTestingModule({
    providers: [provideSite('admin', withInterceptors([adminUnauthorizedInterceptor])), provideHttpClientTesting(), provideRouter([])],
  });
  return { api: TestBed.inject(RefusalApi), http: TestBed.inject(HttpTestingController) };
}

const LIST = (r: { url: string }) => r.url === '/api/admin/offline-refusals';

describe('RefusalApi', () => {
  afterEach(() => TestBed.inject(HttpTestingController, null)?.verify());

  describe('list', () => {
    it('asks for /api/admin/offline-refusals with no parameters for no site, cursor or limit', async () => {
      const { api, http } = setup();
      const result = api.list(null, null);
      const request = http.expectOne(LIST);
      expect(request.request.method).toBe('GET');
      expect(request.request.params.keys()).toEqual([]);
      request.flush({ items: [item()], next: null });

      expect(await result).toEqual({ kind: 'ok', value: { items: [item()], next: null } });
    });

    it('sends the site, the cursor and the limit as query parameters', async () => {
      const { api, http } = setup();
      const result = api.list('car', 'CURSOR', 100);
      const request = http.expectOne(LIST);
      expect(request.request.params.get('site')).toBe('car');
      expect(request.request.params.get('before')).toBe('CURSOR');
      expect(request.request.params.get('limit')).toBe('100');
      request.flush({ items: [], next: null });
      await result;
    });

    it('is a failure, not a page, for an answer it cannot read', async () => {
      const { api, http } = setup();
      const result = api.list(null, null);
      http.expectOne(LIST).flush({ items: 'nope' });

      expect(await result).toMatchObject({ kind: 'failed' });
    });

    it('says offline for a 503, and carries a 429\'s wait', async () => {
      const { api, http } = setup();
      const offline = api.list(null, null);
      http.expectOne(LIST).flush(problem(503), { status: 503, statusText: 'Unavailable' });
      expect(await offline).toEqual({ kind: 'offline' });

      const limited = api.list(null, null);
      http.expectOne(LIST).flush(problem(429, { detail: 'Slow down.' }), { status: 429, statusText: 'Too Many Requests' });
      expect(await limited).toMatchObject({ kind: 'rate-limited', detail: 'Slow down.' });
    });
  });

  describe('get', () => {
    it('reads one refusal from /api/admin/<site>/offline-refusals/<id>', async () => {
      const { api, http } = setup();
      const result = api.get('car', ID);
      http.expectOne(`/api/admin/car/offline-refusals/${ID}`).flush(detailJson({ site: 'car' }));

      expect(await result).toMatchObject({ kind: 'ok', value: { site: 'car', errors: detail().errors } });
    });

    it.each([
      ['main', ID],
      ['LAN', ID],
      ['lan', '12345678'],
      ['lan', ID.replace(/-/g, '')],
      ['lan', '../auth/me'],
      ['lan', `${ID}/../../x`],
    ])('does not call for %s / %s', async (site, id) => {
      const { api, http } = setup();

      expect(await api.get(site, id)).toEqual({ kind: 'not-found' });
      http.expectNone(() => true);
    });

    it('says not found for a 404 and failed for an answer it cannot read', async () => {
      const { api, http } = setup();
      const missing = api.get('lan', ID);
      http.expectOne(`/api/admin/lan/offline-refusals/${ID}`).flush(problem(404), { status: 404, statusText: 'Not Found' });
      expect(await missing).toEqual({ kind: 'not-found' });

      const odd = api.get('lan', ID);
      http.expectOne(`/api/admin/lan/offline-refusals/${ID}`).flush({ ...detailJson(), errors: null });
      expect(await odd).toMatchObject({ kind: 'failed' });
    });
  });

  describe('resolve', () => {
    it('deletes /api/admin/<site>/offline-refusals/<id> with no body, and says ok for a 204', async () => {
      const { api, http } = setup();
      const result = api.resolve('lan', ID);
      const request = http.expectOne(`/api/admin/lan/offline-refusals/${ID}`);
      expect(request.request.method).toBe('DELETE');
      expect(request.request.body).toBeNull();
      request.flush(null, { status: 204, statusText: 'No Content' });

      expect(await result).toEqual({ kind: 'ok', value: true });
    });

    it('says not found for a 404, offline for a 503 and failed for a 500', async () => {
      const { api, http } = setup();
      for (const [status, expected] of [
        [404, { kind: 'not-found' }],
        [503, { kind: 'offline' }],
        [500, { kind: 'failed' }],
      ] as const) {
        const result = api.resolve('car', ID);
        http.expectOne(`/api/admin/car/offline-refusals/${ID}`).flush(problem(status), { status, statusText: 'x' });
        expect(await result).toMatchObject(expected);
      }
    });

    it('does not call for a site or id that cannot name a refusal', async () => {
      const { api, http } = setup();

      expect(await api.resolve('lan', 'x')).toEqual({ kind: 'not-found' });
      expect(await api.resolve('main', ID)).toEqual({ kind: 'not-found' });
      http.expectNone(() => true);
    });
  });
});
