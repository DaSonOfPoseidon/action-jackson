// Answers of the vehicle price endpoints as the API sends them (camelCase, the C# records VehiclePriceListItem, VehiclePriceListView,
// VehiclePricePartView and VehiclePriceDetail), for the specs. Each takes overrides.

export const PRICE_ID = '0198a1b2-1111-7000-8000-000000000001';
export const OTHER_PRICE_ID = '0198a1b2-1111-7000-8000-000000000002';
export const PART_ID = '0198a1b2-2222-7000-8000-000000000001';
export const OTHER_PART_ID = '0198a1b2-2222-7000-8000-000000000002';
export const VERSION = '2026-11-20T12:00:00+00:00';
export const LATER = '2026-11-20T12:05:00+00:00';

export function listRow(overrides: object = {}) {
  return {
    id: PRICE_ID,
    make: 'Honda',
    model: 'Civic',
    yearFrom: 2018,
    yearTo: 2022,
    service: 'car-audio',
    serviceLabel: 'Car audio',
    laborHours: 2.5,
    installMinutesAdjust: 0,
    partCount: 1,
    isActive: true,
    updatedAt: VERSION,
    ...overrides,
  };
}

export function priceList(items: object[] = [listRow()], overrides: object = {}) {
  return { items, truncated: false, ...overrides };
}

export function partView(overrides: object = {}) {
  return {
    catalogItemId: PART_ID,
    code: 'CAR-SPEAKER',
    name: 'Door speaker pair',
    unitPrice: 120,
    quantity: 2,
    isActive: true,
    isLineable: true,
    ...overrides,
  };
}

export function priceDetail(overrides: object = {}) {
  return {
    id: PRICE_ID,
    make: 'Honda',
    model: 'Civic',
    yearFrom: 2018,
    yearTo: 2022,
    service: 'car-audio',
    serviceLabel: 'Car audio',
    laborHours: 2.5,
    installMinutesAdjust: 0,
    isActive: true,
    parts: [partView()],
    laborRate: 75,
    priceable: true,
    reason: null,
    createdAt: VERSION,
    updatedAt: VERSION,
    ...overrides,
  };
}

export function builderItem(overrides: object = {}) {
  return { id: PART_ID, code: 'CAR-SPEAKER', name: 'Door speaker pair', category: 'Audio', unitLabel: 'pair', price: 120, canBeExistingPanel: false, ...overrides };
}

// The builder's answer for the car site (GET car/quotes/builder): only items that may be lines.
export function builderAnswer(items: object[] = [builderItem(), builderItem({ id: OTHER_PART_ID, code: 'CAR-AMP', name: 'Amplifier', price: 300 })], overrides: object = {}) {
  return { laborRate: 75, items, ...overrides };
}

export function problem(status: number, extra: object = {}) {
  return { type: 'about:blank', title: 'Problem', status, ...extra };
}
