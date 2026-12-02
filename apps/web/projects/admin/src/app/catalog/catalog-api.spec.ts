import { withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { provideSite } from '@aj/shared';
import { adminUnauthorizedInterceptor } from '../session/unauthorized.interceptor';
import { CatalogApi } from './catalog-api';
import { ITEM_ID, OTHER_ID, VERSION, catalogList, detail, listItem, problem } from './catalog-fixtures';
import { NO_CATALOG_FILTERS } from './catalog-models';

function setup() {
  TestBed.configureTestingModule({
    providers: [provideSite('admin', withInterceptors([adminUnauthorizedInterceptor])), provideHttpClientTesting(), provideRouter([])],
  });
  return { api: TestBed.inject(CatalogApi), http: TestBed.inject(HttpTestingController) };
}

const URL = (site: string, rest = '') => `/api/admin/${site}/catalog${rest}`;

describe('CatalogApi', () => {
  afterEach(() => TestBed.inject(HttpTestingController, null)?.verify());

  describe('list', () => {
    it('asks a site for its catalog with no parameters for no filters', async () => {
      const { api, http } = setup();
      const result = api.list(NO_CATALOG_FILTERS);
      const request = http.expectOne((r) => r.url === URL('lan'));
      expect(request.request.method).toBe('GET');
      expect(request.request.params.keys()).toEqual([]);
      request.flush(catalogList([listItem()]));

      expect(await result).toMatchObject({ kind: 'ok', value: { site: 'lan', items: [{ code: 'CAMERA-INSTALL' }] } });
    });

    it('sends the filters as query parameters, trimmed, and the site in the path', async () => {
      const { api, http } = setup();
      const result = api.list({ site: 'car', active: 'off', q: ' cam ', category: ' Services ' });
      const request = http.expectOne((r) => r.url === URL('car'));
      expect(request.request.params.get('active')).toBe('off');
      expect(request.request.params.get('q')).toBe('cam');
      expect(request.request.params.get('category')).toBe('Services');
      request.flush(catalogList([], { site: 'car' }));
      await result;
    });

    it('is a failure, not a list, for an answer it cannot read', async () => {
      const { api, http } = setup();
      const result = api.list(NO_CATALOG_FILTERS);
      http.expectOne((r) => r.url === URL('lan')).flush({ items: 'nope' });

      expect(await result).toMatchObject({ kind: 'failed' });
    });

    it('says a 400 about a filter in the API words', async () => {
      const { api, http } = setup();
      const result = api.list(NO_CATALOG_FILTERS);
      http.expectOne((r) => r.url === URL('lan')).flush(problem(400, { errors: { active: ['Choose all, on or off.'] } }), { status: 400, statusText: 'Bad' });

      expect(await result).toMatchObject({ kind: 'invalid' });
    });
  });

  describe('get', () => {
    it('asks for the item by site and id', async () => {
      const { api, http } = setup();
      const result = api.get('lan', ITEM_ID);
      http.expectOne(URL('lan', `/${ITEM_ID}`)).flush(detail());

      expect(await result).toMatchObject({ kind: 'ok', value: { code: 'CAMERA-INSTALL', updatedAt: VERSION } });
    });

    it.each([
      ['main', ITEM_ID],
      ['lan', 'new'],
      ['lan', '../quotes'],
      ['lan', '00000000-0000-0000-0000-000000000000'],
    ])('is not found without a call for %s / %s', async (site, id) => {
      const { api } = setup();

      expect(await api.get(site, id)).toEqual({ kind: 'not-found' });
    });

    it('says not found for a 404 and offline for a 503', async () => {
      const { api, http } = setup();
      const gone = api.get('lan', ITEM_ID);
      http.expectOne(URL('lan', `/${ITEM_ID}`)).flush(problem(404), { status: 404, statusText: 'Not Found' });
      const down = api.get('lan', OTHER_ID);
      http.expectOne(URL('lan', `/${OTHER_ID}`)).flush(problem(503), { status: 503, statusText: 'Unavailable' });

      expect(await gone).toEqual({ kind: 'not-found' });
      expect(await down).toEqual({ kind: 'offline' });
    });
  });

  describe('writes', () => {
    it('makes an item with a POST to the site', async () => {
      const { api, http } = setup();
      const result = api.create('car', { code: 'NEW-1', name: 'N' });
      const request = http.expectOne(URL('car'));
      expect(request.request.method).toBe('POST');
      expect(request.request.body).toEqual({ code: 'NEW-1', name: 'N' });
      request.flush(detail({ site: 'car' }), { status: 201, statusText: 'Created' });

      expect(await result).toMatchObject({ kind: 'ok', value: { site: 'car' } });
    });

    it('saves an item with a PUT of the body as it is', async () => {
      const { api, http } = setup();
      const result = api.save('lan', ITEM_ID, { price: 51, expectedUpdatedAt: VERSION });
      const request = http.expectOne(URL('lan', `/${ITEM_ID}`));
      expect(request.request.method).toBe('PUT');
      expect(request.request.body).toEqual({ price: 51, expectedUpdatedAt: VERSION });
      request.flush(detail({ price: 51 }));

      expect(await result).toMatchObject({ kind: 'ok', value: { price: 51 } });
    });

    it('puts the 400 of a field under the field and a 409 in the API words', async () => {
      const { api, http } = setup();
      const invalid = api.save('lan', ITEM_ID, {});
      http.expectOne(URL('lan', `/${ITEM_ID}`)).flush(problem(400, { errors: { price: ['The price must be from 0 to 1000000.00, with at most 2 decimals.'], other: ['x'] } }), {
        status: 400,
        statusText: 'Bad',
      });
      const conflict = api.save('lan', ITEM_ID, {});
      http.expectOne(URL('lan', `/${ITEM_ID}`)).flush(problem(409, { detail: 'This item changed since you opened it; reload it.' }), { status: 409, statusText: 'Conflict' });

      const failure = await invalid;
      expect(failure).toMatchObject({ kind: 'invalid', byField: { price: ['The price must be from 0 to 1000000.00, with at most 2 decimals.'] } });
      expect(await conflict).toEqual({ kind: 'conflict', detail: 'This item changed since you opened it; reload it.' });
    });

    it('turns an item on or off with a PATCH that carries the version', async () => {
      const { api, http } = setup();
      const result = api.setActive('lan', ITEM_ID, false, VERSION);
      const request = http.expectOne(URL('lan', `/${ITEM_ID}/active`));
      expect(request.request.method).toBe('PATCH');
      expect(request.request.body).toEqual({ isActive: false, expectedUpdatedAt: VERSION });
      request.flush(detail({ isActive: false }));

      expect(await result).toMatchObject({ kind: 'ok', value: { isActive: false } });
    });

    it('says the protected refusal of a 409 as it came', async () => {
      const { api, http } = setup();
      const result = api.setActive('lan', ITEM_ID, false, VERSION);
      http.expectOne(URL('lan', `/${ITEM_ID}/active`)).flush(problem(409, { detail: 'The public quote needs this item. Change its price instead of turning it off.' }), {
        status: 409,
        statusText: 'Conflict',
      });

      expect(await result).toEqual({ kind: 'conflict', detail: 'The public quote needs this item. Change its price instead of turning it off.' });
    });

    it('saves the parts with a PUT and says a 400 of a line under the part code', async () => {
      const { api, http } = setup();
      const ok = api.saveParts('lan', ITEM_ID, { components: [], expectedUpdatedAt: VERSION }, []);
      const request = http.expectOne(URL('lan', `/${ITEM_ID}/components`));
      expect(request.request.method).toBe('PUT');
      request.flush(detail());
      expect(await ok).toMatchObject({ kind: 'ok' });

      const bad = api.saveParts('lan', ITEM_ID, {}, ['A-1', 'B-2']);
      http.expectOne(URL('lan', `/${ITEM_ID}/components`)).flush(
        problem(400, {
          errors: {
            'components[1].componentId': ['That item already needs this one, directly or through other items, so it can\'t be one of its parts.'],
            'components[0].quantity': ['The quantity must be over 0 and at most 9999.99, with at most 2 decimals.'],
            components: ['An item has at most 50 parts.'],
          },
        }),
        { status: 400, statusText: 'Bad' },
      );

      const failure = await bad;
      expect(failure.kind).toBe('invalid');
      if (failure.kind === 'invalid') {
        expect(failure.other).toEqual([
          'B-2: That item already needs this one, directly or through other items, so it can\'t be one of its parts.',
          'A-1: The quantity must be over 0 and at most 9999.99, with at most 2 decimals.',
          'An item has at most 50 parts.',
        ]);
      }
    });

    it('deletes with a DELETE that carries the version', async () => {
      const { api, http } = setup();
      const result = api.remove('lan', ITEM_ID, VERSION);
      const request = http.expectOne(URL('lan', `/${ITEM_ID}`));
      expect(request.request.method).toBe('DELETE');
      expect(request.request.body).toEqual({ expectedUpdatedAt: VERSION });
      request.flush(null, { status: 204, statusText: 'No Content' });

      expect(await result).toEqual({ kind: 'ok', value: true });
    });

    it('says a 403 of a delete as a failure', async () => {
      const { api, http } = setup();
      const result = api.remove('lan', ITEM_ID, VERSION);
      http.expectOne(URL('lan', `/${ITEM_ID}`)).flush(problem(403), { status: 403, statusText: 'Forbidden' });

      expect(await result).toMatchObject({ kind: 'failed' });
    });

    it('never calls for a write whose id cannot name an item', async () => {
      const { api } = setup();

      expect(await api.save('lan', 'new', {})).toEqual({ kind: 'not-found' });
      expect(await api.setActive('lan', 'x', true, VERSION)).toEqual({ kind: 'not-found' });
      expect(await api.saveParts('lan', 'x', {}, [])).toEqual({ kind: 'not-found' });
      expect(await api.remove('lan', 'x', VERSION)).toEqual({ kind: 'not-found' });
    });
  });
});
