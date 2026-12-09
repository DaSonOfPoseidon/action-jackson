import { convertToParamMap } from '@angular/router';
import { filtersFromParams, paramsFromFilters } from './vehicle-price-filters';
import { NO_VEHICLE_FILTERS } from './vehicle-price-models';

describe('the filters of the vehicle price list', () => {
  it('read a plain address as no filters', () => {
    expect(filtersFromParams(convertToParamMap({}))).toEqual(NO_VEHICLE_FILTERS);
  });

  it('read each filter, trimmed', () => {
    expect(filtersFromParams(convertToParamMap({ service: 'car-audio', active: 'off', q: ' civ ' }))).toEqual({ service: 'car-audio', active: 'off', q: 'civ' });
  });

  it('fall back to "all" for a service or a state they do not know, without an error', () => {
    expect(filtersFromParams(convertToParamMap({ service: 'bogus', active: 'bogus' }))).toEqual(NO_VEHICLE_FILTERS);
    expect(filtersFromParams(convertToParamMap({ service: 'CAR-AUDIO' }))).toEqual(NO_VEHICLE_FILTERS);
  });

  it('cut a search at the API limit', () => {
    expect(filtersFromParams(convertToParamMap({ q: 'x'.repeat(300) })).q).toHaveLength(100);
  });

  it('put only what differs from the defaults in the address', () => {
    expect(paramsFromFilters(NO_VEHICLE_FILTERS)).toEqual({});
    expect(paramsFromFilters({ service: 'security', active: 'on', q: ' f-150 ' })).toEqual({ service: 'security', active: 'on', q: 'f-150' });
  });
});
