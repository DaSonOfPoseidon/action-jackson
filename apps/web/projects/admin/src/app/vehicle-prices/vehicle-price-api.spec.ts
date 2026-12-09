import { withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { provideSite } from '@aj/shared';
import { adminUnauthorizedInterceptor } from '../session/unauthorized.interceptor';
import { VehiclePriceApi } from './vehicle-price-api';
import { LATER, OTHER_PART_ID, PART_ID, PRICE_ID, VERSION, builderAnswer, listRow, priceDetail, priceList, problem } from './vehicle-price-fixtures';
import { NO_VEHICLE_FILTERS } from './vehicle-price-models';

function setup() {
  TestBed.configureTestingModule({
    providers: [provideSite('admin', withInterceptors([adminUnauthorizedInterceptor])), provideHttpClientTesting(), provideRouter([])],
  });
  return { api: TestBed.inject(VehiclePriceApi), http: TestBed.inject(HttpTestingController) };
}

const URL = (rest = '') => `/api/admin/car/vehicle-prices${rest}`;

describe('VehiclePriceApi', () => {
  afterEach(() => TestBed.inject(HttpTestingController, null)?.verify());

  describe('list', () => {
    it('asks for the car list with no parameters for no filters', async () => {
      const { api, http } = setup();
      const result = api.list(NO_VEHICLE_FILTERS);
      const request = http.expectOne((r) => r.url === URL());
      expect(request.request.method).toBe('GET');
      expect(request.request.params.keys()).toEqual([]);
      request.flush(priceList([listRow()]));

      expect(await result).toMatchObject({ kind: 'ok', value: { items: [{ model: 'Civic' }], truncated: false } });
    });

    it('sends the filters as query parameters, trimmed', async () => {
      const { api, http } = setup();
      const result = api.list({ service: 'car-audio', active: 'off', q: ' civ ' });
      const request = http.expectOne((r) => r.url === URL());
      expect(request.request.params.get('service')).toBe('car-audio');
      expect(request.request.params.get('active')).toBe('off');
      expect(request.request.params.get('q')).toBe('civ');
      request.flush(priceList([]));
      await result;
    });

    it('is a failure, not a list, for an answer it cannot read', async () => {
      const { api, http } = setup();
      const result = api.list(NO_VEHICLE_FILTERS);
      http.expectOne((r) => r.url === URL()).flush({ items: 'nope' });

      expect(await result).toMatchObject({ kind: 'failed', detail: 'The admin got an answer it could not read.' });
    });

    it('says a 400 about a filter in the API words', async () => {
      const { api, http } = setup();
      const result = api.list(NO_VEHICLE_FILTERS);
      http.expectOne((r) => r.url === URL()).flush(problem(400, { errors: { active: ['Choose all, on or off.'] } }), { status: 400, statusText: 'Bad' });

      expect(await result).toMatchObject({ kind: 'invalid' });
    });

    it('says the server cannot be reached for an offline answer', async () => {
      const { api, http } = setup();
      const result = api.list(NO_VEHICLE_FILTERS);
      http.expectOne((r) => r.url === URL()).error(new ProgressEvent('error'));

      expect(await result).toEqual({ kind: 'offline' });
    });
  });

  describe('get', () => {
    it('reads one entry', async () => {
      const { api, http } = setup();
      const result = api.get(PRICE_ID);
      const request = http.expectOne(URL(`/${PRICE_ID}`));
      expect(request.request.method).toBe('GET');
      request.flush(priceDetail());

      expect(await result).toMatchObject({ kind: 'ok', value: { id: PRICE_ID, priceable: true } });
    });

    it.each([['not-a-guid'], ['00000000-0000-0000-0000-000000000000'], ['new'], ['']])('is not found, with no request, for %s', async (id) => {
      const { api } = setup();

      expect(await api.get(id)).toEqual({ kind: 'not-found' });
    });

    it('is not found when the API says so', async () => {
      const { api, http } = setup();
      const result = api.get(PRICE_ID);
      http.expectOne(URL(`/${PRICE_ID}`)).flush(problem(404), { status: 404, statusText: 'Not Found' });

      expect(await result).toEqual({ kind: 'not-found' });
    });

    it('is a failure for an answer it cannot read', async () => {
      const { api, http } = setup();
      const result = api.get(PRICE_ID);
      http.expectOne(URL(`/${PRICE_ID}`)).flush(priceDetail({ priceable: 'yes' }));

      expect(await result).toMatchObject({ kind: 'failed' });
    });
  });

  describe('create', () => {
    it('posts the body to the car list and reads the detail', async () => {
      const { api, http } = setup();
      const body = { make: 'Honda', model: 'Civic', yearFrom: 2018, yearTo: 2022, service: 'car-audio', laborHours: 2.5, parts: [] };
      const result = api.create(body, []);
      const request = http.expectOne(URL());
      expect(request.request.method).toBe('POST');
      expect(request.request.body).toEqual(body);
      request.flush(priceDetail(), { status: 201, statusText: 'Created' });

      expect(await result).toMatchObject({ kind: 'ok', value: { id: PRICE_ID } });
    });
  });

  describe('save', () => {
    it('puts the whole body, with the version, to the entry', async () => {
      const { api, http } = setup();
      const body = { make: 'Honda', model: 'Civic', yearFrom: 2018, yearTo: 2022, service: 'car-audio', laborHours: 2.5, parts: [{ catalogItemId: PART_ID, quantity: 2 }], expectedUpdatedAt: VERSION };
      const result = api.save(PRICE_ID, body, [PART_ID]);
      const request = http.expectOne(URL(`/${PRICE_ID}`));
      expect(request.request.method).toBe('PUT');
      expect(request.request.body).toEqual(body);
      request.flush(priceDetail({ updatedAt: LATER }));

      expect(await result).toMatchObject({ kind: 'ok', value: { updatedAt: LATER } });
    });

    it('says a 400 by field, and a 400 about a part under that part', async () => {
      const { api, http } = setup();
      const result = api.save(PRICE_ID, {}, [PART_ID, OTHER_PART_ID]);
      http.expectOne(URL(`/${PRICE_ID}`)).flush(
        problem(400, {
          errors: {
            make: ['Make is required.'],
            yearFrom: ['2018–2022 Honda Civic (Car audio) already has a price.'],
            'parts[1].quantity': ['The quantity must be over 0.'],
            'parts[1].catalogItemId': ['That item can not be put on a quote.'],
            parts: ['A price has at most 20 parts.'],
          },
        }),
        { status: 400, statusText: 'Bad' },
      );

      expect(await result).toEqual({
        kind: 'invalid',
        byField: {
          make: ['Make is required.'],
          yearFrom: ['2018–2022 Honda Civic (Car audio) already has a price.'],
          [`part:${OTHER_PART_ID}`]: ['The quantity must be over 0.', 'That item can not be put on a quote.'],
          parts: ['A price has at most 20 parts.'],
        },
        other: [],
      });
    });

    it('says a part it cannot place, and a key it has no place for, in general words', async () => {
      const { api, http } = setup();
      const result = api.save(PRICE_ID, {}, [PART_ID]);
      http.expectOne(URL(`/${PRICE_ID}`)).flush(problem(400, { errors: { 'parts[5].quantity': ['Too much.'], surprise: ['Odd.'] } }), { status: 400, statusText: 'Bad' });

      const failed = await result;
      expect(failed).toMatchObject({ kind: 'invalid', byField: {} });
      expect(failed.kind === 'invalid' && failed.other).toEqual(['parts[5].quantity: Too much.', 'The change could not be read. Reload the price and try again.']);
    });

    it('says a 400 with no messages in general words', async () => {
      const { api, http } = setup();
      const result = api.save(PRICE_ID, {}, []);
      http.expectOne(URL(`/${PRICE_ID}`)).flush(problem(400), { status: 400, statusText: 'Bad' });

      expect(await result).toEqual({ kind: 'invalid', byField: {}, other: ['The change could not be read. Reload the price and try again.'] });
    });

    it('gives the API sentence of a 409, or its own when the API sent none', async () => {
      const { api, http } = setup();
      const first = api.save(PRICE_ID, {}, []);
      http.expectOne(URL(`/${PRICE_ID}`)).flush(problem(409, { detail: 'This price changed since you opened it; reload it.' }), { status: 409, statusText: 'Conflict' });
      expect(await first).toEqual({ kind: 'conflict', detail: 'This price changed since you opened it; reload it.' });

      const second = api.save(PRICE_ID, {}, []);
      http.expectOne(URL(`/${PRICE_ID}`)).flush(problem(409), { status: 409, statusText: 'Conflict' });
      expect(await second).toEqual({ kind: 'conflict', detail: 'This price changed since you opened it; reload it.' });
    });

    it('is not found, with no request, for an id that cannot name an entry', async () => {
      const { api } = setup();

      expect(await api.save('nope', {}, [])).toEqual({ kind: 'not-found' });
    });
  });

  describe('setActive', () => {
    it('patches the flag with the version the admin saw', async () => {
      const { api, http } = setup();
      const result = api.setActive(PRICE_ID, false, VERSION);
      const request = http.expectOne(URL(`/${PRICE_ID}/active`));
      expect(request.request.method).toBe('PATCH');
      expect(request.request.body).toEqual({ isActive: false, expectedUpdatedAt: VERSION });
      request.flush(priceDetail({ isActive: false, updatedAt: LATER }));

      expect(await result).toMatchObject({ kind: 'ok', value: { isActive: false } });
    });

    it('is not found for a bad id without a request', async () => {
      const { api } = setup();

      expect(await api.setActive('nope', true, VERSION)).toEqual({ kind: 'not-found' });
    });
  });

  describe('remove', () => {
    it('deletes with the version in the body', async () => {
      const { api, http } = setup();
      const result = api.remove(PRICE_ID, VERSION);
      const request = http.expectOne(URL(`/${PRICE_ID}`));
      expect(request.request.method).toBe('DELETE');
      expect(request.request.body).toEqual({ expectedUpdatedAt: VERSION });
      request.flush(null, { status: 204, statusText: 'No Content' });

      expect(await result).toEqual({ kind: 'ok', value: true });
    });

    it('says a 409 with the API sentence', async () => {
      const { api, http } = setup();
      const result = api.remove(PRICE_ID, VERSION);
      http.expectOne(URL(`/${PRICE_ID}`)).flush(problem(409, { detail: 'Reload it.' }), { status: 409, statusText: 'Conflict' });

      expect(await result).toEqual({ kind: 'conflict', detail: 'Reload it.' });
    });
  });

  describe('builderItems', () => {
    it('reads the car quote builder for the items a part can be picked from', async () => {
      const { api, http } = setup();
      const result = api.builderItems();
      const request = http.expectOne('/api/admin/car/quotes/builder');
      expect(request.request.method).toBe('GET');
      request.flush(builderAnswer());

      const read = await result;
      expect(read.kind === 'ok' && read.value.map((item) => item.code)).toEqual(['CAR-SPEAKER', 'CAR-AMP']);
    });

    it('is a failure when the builder cannot be read', async () => {
      const { api, http } = setup();
      const result = api.builderItems();
      http.expectOne('/api/admin/car/quotes/builder').flush(problem(503), { status: 503, statusText: 'Unavailable' });

      expect((await result).kind).toBe('offline');
    });
  });
});
