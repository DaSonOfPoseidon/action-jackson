import { convertToParamMap } from '@angular/router';
import { SEARCH_MAX, filtersFromParams, paramsFromFilters } from './quote-filters';

describe('quote filters', () => {
  it('reads site, status and q from the address', () => {
    expect(filtersFromParams(convertToParamMap({ site: 'car', status: 'Reviewed', q: '  smith ' }))).toEqual({ site: 'car', status: 'Reviewed', q: 'smith' });
  });

  it('drops what it does not recognise: a site that is not lan or car, a status of another case, a search that is too long', () => {
    expect(filtersFromParams(convertToParamMap({ site: 'main', status: 'pending', q: 'x'.repeat(SEARCH_MAX + 20) }))).toEqual({
      site: null,
      status: null,
      q: 'x'.repeat(SEARCH_MAX),
    });
    expect(filtersFromParams(convertToParamMap({ status: 'New' })).status).toBeNull();
  });

  it('writes only the filters that are set, trimmed', () => {
    expect(paramsFromFilters({ site: null, status: null, q: '  ' })).toEqual({});
    expect(paramsFromFilters({ site: 'lan', status: 'Pending', q: ' ann ' })).toEqual({ site: 'lan', status: 'Pending', q: 'ann' });
  });
});
