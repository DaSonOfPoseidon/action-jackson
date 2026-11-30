import { convertToParamMap } from '@angular/router';
import { SEARCH_MAX, filtersFromParams, paramsFromFilters } from './consultation-filters';

describe('consultation filters in the address', () => {
  it('reads site, status and q', () => {
    expect(filtersFromParams(convertToParamMap({ site: 'car', status: 'Contacted', q: '  smith ' }))).toEqual({ site: 'car', status: 'Contacted', q: 'smith' });
  });

  it('drops what it does not recognise', () => {
    expect(filtersFromParams(convertToParamMap({ site: 'main', status: 'new' }))).toEqual({ site: null, status: null, q: '' });
    expect(filtersFromParams(convertToParamMap({}))).toEqual({ site: null, status: null, q: '' });
  });

  it('cuts a search that is longer than the API takes', () => {
    expect(filtersFromParams(convertToParamMap({ q: 'a'.repeat(SEARCH_MAX + 20) })).q).toHaveLength(SEARCH_MAX);
  });

  it('writes only the filters that are set', () => {
    expect(paramsFromFilters({ site: null, status: null, q: '' })).toEqual({});
    expect(paramsFromFilters({ site: 'lan', status: 'New', q: ' x ' })).toEqual({ site: 'lan', status: 'New', q: 'x' });
  });
});
