import { convertToParamMap } from '@angular/router';
import { ITEM_ID, catalogList, detail, listItem, part } from './catalog-fixtures';
import { filtersFromParams, paramsFromFilters } from './catalog-filters';
import { NO_CATALOG_FILTERS, isActiveFilter, isItemRoute, parseCatalogDetail, parseCatalogList, unitTypeLabel } from './catalog-models';

describe('isItemRoute', () => {
  it('accepts a site and a hyphenated id', () => {
    expect(isItemRoute('lan', ITEM_ID)).toBe(true);
    expect(isItemRoute('car', ITEM_ID.toUpperCase())).toBe(true);
  });

  it.each([
    ['main', ITEM_ID],
    ['LAN', ITEM_ID],
    ['lan', 'new'],
    ['lan', ''],
    ['lan', '00000000-0000-0000-0000-000000000000'],
    ['lan', `{${ITEM_ID}}`],
    ['lan', ITEM_ID.replaceAll('-', '')],
    ['lan', `${ITEM_ID}/x`],
    ['lan', '../x'],
  ])('refuses %s / %s without a call', (site, id) => {
    expect(isItemRoute(site, id)).toBe(false);
  });
});

describe('parseCatalogList', () => {
  it('reads an answer', () => {
    const list = parseCatalogList(catalogList([listItem(), listItem({ id: 'b', code: 'X', protected: true })]));

    expect(list?.items.map((item) => item.code)).toEqual(['CAMERA-INSTALL', 'X']);
    expect(list?.items[1]?.protected).toBe(true);
    expect(list?.categories).toEqual(['Cable Runs', 'Services']);
    expect(list?.unitTypes).toEqual(['PerFoot', 'PerRun', 'PerUnit', 'FlatFee']);
  });

  it.each([
    ['null', null],
    ['an array', []],
    ['no items', { site: 'lan', categories: [], unitTypes: [] }],
    ['a wrong site', catalogList([], { site: 'main' })],
    ['items that are not a list', catalogList([], { items: 'x' })],
    ['a row with a text price', catalogList([listItem({ price: '50' })])],
    ['a row that lost a flag', catalogList([listItem({ canDelete: undefined })])],
    ['categories of numbers', catalogList([], { categories: [1] })],
    ['no unit types', catalogList([], { unitTypes: undefined })],
  ])('refuses %s', (_name, body) => {
    expect(parseCatalogList(body)).toBeNull();
  });
});

describe('parseCatalogDetail', () => {
  it('reads an answer with its parts and its users', () => {
    const read = parseCatalogDetail(detail({ components: [part()], usedBy: [part({ itemId: 'c', code: 'C' })], thresholdAmount: 100, costUnitType: 'PerFoot' }));

    expect(read?.components[0]?.code).toBe('CAT6-KEYSTONE');
    expect(read?.usedBy[0]?.itemId).toBe('c');
    expect(read?.thresholdAmount).toBe(100);
    expect(read?.costUnitType).toBe('PerFoot');
    expect(read?.updatedAt).toBe('2026-11-20T12:00:00+00:00');
  });

  it('keeps null for what an item may not have', () => {
    const read = parseCatalogDetail(detail());

    expect(read?.purchaseUrl).toBeNull();
    expect(read?.materialCost).toBeNull();
    expect(read?.protectedReason).toBeNull();
  });

  it.each([
    ['null', null],
    ['a wrong site', detail({ site: 'dev' })],
    ['a text price', detail({ price: '5' })],
    ['an undefined optional', detail({ purchaseUrl: undefined })],
    ['parts that are not a list', detail({ components: {} })],
    ['a part with a text quantity', detail({ components: [part({ quantity: '2' })] })],
    ['no version', detail({ updatedAt: undefined })],
    ['no unit types', detail({ unitTypes: undefined })],
  ])('refuses %s', (_name, body) => {
    expect(parseCatalogDetail(body)).toBeNull();
  });
});

describe('labels and filters', () => {
  it('says a unit type and shows an unknown one as it came', () => {
    expect(unitTypeLabel('FlatFee')).toBe('Flat fee');
    expect(unitTypeLabel('Mystery')).toBe('Mystery');
  });

  it('knows the active filters', () => {
    expect(['all', 'on', 'off'].every(isActiveFilter)).toBe(true);
    expect(isActiveFilter('ON')).toBe(false);
    expect(isActiveFilter(null)).toBe(false);
  });

  it('reads the filters out of the address and drops what it does not know', () => {
    const filters = filtersFromParams(convertToParamMap({ site: 'car', active: 'off', q: ' cam ', category: ' Services ' }));

    expect(filters).toEqual({ site: 'car', active: 'off', q: 'cam', category: 'Services' });
    expect(filtersFromParams(convertToParamMap({ site: 'main', active: 'nope', q: 'x'.repeat(300) }))).toEqual({
      site: 'lan',
      active: 'all',
      q: 'x'.repeat(100),
      category: '',
    });
    expect(filtersFromParams(convertToParamMap({}))).toEqual(NO_CATALOG_FILTERS);
  });

  it('writes only what differs from the defaults, so the plain list has a plain address', () => {
    expect(paramsFromFilters(NO_CATALOG_FILTERS)).toEqual({});
    expect(paramsFromFilters({ site: 'car', active: 'on', q: ' a ', category: 'Cat' })).toEqual({ site: 'car', active: 'on', q: 'a', category: 'Cat' });
  });
});
