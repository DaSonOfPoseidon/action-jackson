import { convertToParamMap } from '@angular/router';
import { SEARCH_MAX, filtersFromParams, paramsFromFilters } from './invoice-filters';

describe('filtersFromParams', () => {
  it('reads the site, the status and the search of the address', () => {
    expect(filtersFromParams(convertToParamMap({ site: 'car', status: 'Overdue', q: ' smith ' }))).toEqual({ site: 'car', status: 'Overdue', q: 'smith' });
  });

  it('drops what it does not recognise, so a hand-edited address shows the unfiltered list', () => {
    expect(filtersFromParams(convertToParamMap({ site: 'main', status: 'overdue' }))).toEqual({ site: null, status: null, q: '' });
    expect(filtersFromParams(convertToParamMap({ status: 'Pending' }))).toEqual({ site: null, status: null, q: '' });
  });

  it('keeps at most 100 characters of the search', () => {
    expect(filtersFromParams(convertToParamMap({ q: 'x'.repeat(300) })).q).toHaveLength(SEARCH_MAX);
  });
});

describe('paramsFromFilters', () => {
  it('writes only the filters that are set, with the search trimmed', () => {
    expect(paramsFromFilters({ site: null, status: null, q: '' })).toEqual({});
    expect(paramsFromFilters({ site: 'lan', status: 'Draft', q: ' a b ' })).toEqual({ site: 'lan', status: 'Draft', q: 'a b' });
  });
});
