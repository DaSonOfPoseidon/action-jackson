import { convertToParamMap } from '@angular/router';
import { errorDetail, errorItem, visits } from './telemetry-fixtures';
import {
  countryName,
  deviceLabel,
  errorSourceLabel,
  formatCount,
  isErrorRoute,
  isErrorSource,
  isTelemetrySite,
  parseErrorDetail,
  parseErrorPage,
  parseVisits,
  routeOfSource,
  sourceOfRoute,
  telemetrySiteLabel,
} from './telemetry-models';
import {
  defaultWindow,
  errorFiltersFromParams,
  errorParamsFromFilters,
  rangeProblem,
  visitsFiltersFromParams,
  visitsParamsFromFilters,
} from './telemetry-filters';

describe('telemetry models', () => {
  it('knows the four public sites and the two sources by their exact names', () => {
    expect(['main', 'lan', 'car', 'dev'].every(isTelemetrySite)).toBe(true);
    expect(['admin', 'Lan', '', null, 4].some(isTelemetrySite)).toBe(false);
    expect(isErrorSource('Api')).toBe(true);
    expect(isErrorSource('Browser')).toBe(true);
    expect(['api', 'Edge', 'BROWSER', '', null].some(isErrorSource)).toBe(false);
  });

  it('labels a site or a source in words, and shows one it does not know as it came', () => {
    expect(telemetrySiteLabel('main')).toBe('Main site');
    expect(telemetrySiteLabel('dev')).toBe('Portfolio');
    expect(telemetrySiteLabel('admin')).toBe('admin');
    expect(errorSourceLabel('Api')).toBe('API');
    expect(errorSourceLabel('Edge')).toBe('Edge');
    expect(deviceLabel('mobile')).toBe('Mobile');
    expect(deviceLabel('smart-fridge')).toBe('smart-fridge');
  });

  it('formats a count with separators and writes a country by name', () => {
    expect(formatCount(1234567)).toBe('1,234,567');
    expect(formatCount(0)).toBe('0');
    expect(countryName('US')).toBe('United States (US)');
    expect(countryName('unknown')).toBe('Unknown');
  });

  it('accepts only the route values that can name an error', () => {
    expect(isErrorRoute('api', '1')).toBe(true);
    expect(isErrorRoute('browser', '123456789012345678')).toBe(true);
    for (const [source, id] of [
      ['API', '1'],
      ['edge', '1'],
      ['api', '0'],
      ['api', '-1'],
      ['api', '01'],
      ['api', '1e3'],
      ['api', '1.5'],
      ['api', '1234567890123456789'],
      ['api', ''],
      ['', '1'],
    ] as const) {
      expect(isErrorRoute(source, id), `${source}/${id}`).toBe(false);
    }
    expect(sourceOfRoute('api')).toBe('Api');
    expect(routeOfSource('Browser')).toBe('browser');
  });

  describe('parseVisits', () => {
    it('reads an answer', () => {
      expect(parseVisits(visits())).toEqual(visits());
    });

    it.each([
      ['not an object', null],
      ['a missing total', { ...visits(), total: undefined }],
      ['a negative count', { ...visits(), total: -1 }],
      ['a fractional count', { ...visits(), direct: 1.5 }],
      ['days that are not a list', { ...visits(), days: {} }],
      ['a day without views', { ...visits(), days: [{ date: '2026-11-30' }] }],
      ['a page without a path', { ...visits(), pages: [{ site: 'lan', views: 1 }] }],
      ['a country with a text count', { ...visits(), countries: [{ country: 'US', views: '3' }] }],
    ])('refuses %s', (_name, body) => {
      expect(parseVisits(body)).toBeNull();
    });
  });

  describe('parseErrorPage and parseErrorDetail', () => {
    it('read an answer, and a site may be null', () => {
      const page = { items: [errorItem(), errorItem({ source: 'Api', id: 3, site: null })], next: 'C' };
      expect(parseErrorPage(page)).toEqual(page);
      expect(parseErrorDetail(errorDetail({ userAgent: null }))).toEqual(errorDetail({ userAgent: null }));
    });

    it.each([
      ['an unknown source', { items: [{ ...errorItem(), source: 'Edge' }], next: null }],
      ['an id of 0', { items: [errorItem({ id: 0 })], next: null }],
      ['a count that is text', { items: [{ ...errorItem(), count: '2' }], next: null }],
      ['a next that is a number', { items: [], next: 4 }],
      ['no items', { next: null }],
    ])('refuse %s', (_name, body) => {
      expect(parseErrorPage(body)).toBeNull();
    });

    it('refuses a detail without a stack', () => {
      expect(parseErrorDetail({ ...errorDetail(), stack: undefined })).toBeNull();
    });
  });
});

describe('telemetry filters', () => {
  const TODAY = '2026-12-02';

  it('has a default window of today and the 29 days before it', () => {
    expect(defaultWindow(TODAY)).toEqual({ from: '2026-11-03', to: '2026-12-02' });
  });

  it('says why a window is not one the API takes, in words', () => {
    expect(rangeProblem('2026-11-01', '2026-11-30')).toBeNull();
    expect(rangeProblem('2026-11-01', '2026-11-01')).toBeNull();
    expect(rangeProblem('', '2026-11-30')).toBe('Enter the first day.');
    expect(rangeProblem('2026-11-01', '2026-02-30')).toBe('Enter the last day.');
    expect(rangeProblem('1999-12-31', '2026-11-30')).toBe('Choose days from 2000 to 2099.');
    expect(rangeProblem('2026-11-01', '2100-01-01')).toBe('Choose days from 2000 to 2099.');
    expect(rangeProblem('2026-11-02', '2026-11-01')).toBe('The last day must not be before the first.');
  });

  it('allows the last day to be 183 days after the first and not 184', () => {
    expect(rangeProblem('2026-01-01', '2026-07-03')).toBeNull();
    expect(rangeProblem('2026-01-01', '2026-07-04')).toBe('Ask for at most 183 days after the first day.');
  });

  it('reads the visits address, and drops what it does not recognise', () => {
    const read = (params: Record<string, string>) => visitsFiltersFromParams(convertToParamMap(params), TODAY);
    expect(read({ site: 'dev', from: '2026-11-01', to: '2026-11-30' })).toEqual({ site: 'dev', from: '2026-11-01', to: '2026-11-30' });
    expect(read({ site: 'admin' })).toEqual({ site: null, from: '2026-11-03', to: '2026-12-02' });
    // A window the API would refuse is the default window, never a request that is a 400.
    expect(read({ from: '2026-11-30', to: '2026-11-01' })).toEqual({ site: null, from: '2026-11-03', to: '2026-12-02' });
    expect(read({ from: '2026-01-01', to: '2026-12-01' }).from).toBe('2026-11-03');
    expect(read({ from: '2026-11-01' }).to).toBe('2026-12-02');
    expect(read({ from: '9999-12-31', to: '9999-12-31' }).from).toBe('2026-11-03');
  });

  it('writes the visits address with the days only when they are not the default window', () => {
    expect(visitsParamsFromFilters({ site: null, ...defaultWindow(TODAY) }, TODAY)).toEqual({});
    expect(visitsParamsFromFilters({ site: 'lan', from: '2026-11-01', to: '2026-11-30' }, TODAY)).toEqual({
      site: 'lan',
      from: '2026-11-01',
      to: '2026-11-30',
    });
  });

  it('reads and writes the errors address, trimming and cutting the search', () => {
    const read = (params: Record<string, string>) => errorFiltersFromParams(convertToParamMap(params));
    expect(read({ source: 'Browser', site: 'car', q: '  boom ' })).toEqual({ source: 'Browser', site: 'car', q: 'boom' });
    expect(read({ source: 'browser', site: 'admin' })).toEqual({ source: null, site: null, q: '' });
    expect(read({ q: 'a'.repeat(300) }).q).toHaveLength(100);
    expect(errorParamsFromFilters({ source: 'Api', site: null, q: ' x ' })).toEqual({ source: 'Api', q: 'x' });
    expect(errorParamsFromFilters({ source: null, site: null, q: '' })).toEqual({});
  });
});
