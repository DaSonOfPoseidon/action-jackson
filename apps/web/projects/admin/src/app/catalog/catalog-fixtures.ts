// Answers of the catalog endpoints as the API sends them, for the specs. Each takes overrides.

export const ITEM_ID = '0198a1b2-0000-7000-8000-000000000001';
export const OTHER_ID = '0198a1b2-0000-7000-8000-000000000002';
export const THIRD_ID = '0198a1b2-0000-7000-8000-000000000003';
export const VERSION = '2026-11-20T12:00:00+00:00';

export function listItem(overrides: object = {}) {
  return {
    id: ITEM_ID,
    code: 'CAMERA-INSTALL',
    name: 'PoE Camera Install',
    category: 'Services',
    unitType: 'PerUnit',
    unitLabel: 'camera',
    price: 50,
    isActive: true,
    sortOrder: 0,
    protected: false,
    seeded: true,
    canDelete: false,
    componentCount: 0,
    updatedAt: VERSION,
    ...overrides,
  };
}

export function catalogList(items: object[] = [listItem()], overrides: object = {}) {
  return {
    site: 'lan',
    items,
    categories: ['Cable Runs', 'Services'],
    unitTypes: ['PerFoot', 'PerRun', 'PerUnit', 'FlatFee'],
    ...overrides,
  };
}

export function part(overrides: object = {}) {
  return { itemId: OTHER_ID, code: 'CAT6-KEYSTONE', name: 'Cat6 keystone', quantity: 2, isActive: true, ...overrides };
}

export function detail(overrides: object = {}) {
  return {
    site: 'lan',
    id: ITEM_ID,
    code: 'CAMERA-INSTALL',
    name: 'PoE Camera Install',
    description: 'Mounts and aims a camera.',
    category: 'Services',
    unitType: 'PerUnit',
    unitLabel: 'camera',
    price: 50,
    thresholdAmount: null,
    materialCost: null,
    costUnitType: null,
    laborHours: 0.5,
    purchaseUrl: null,
    isActive: true,
    sortOrder: 0,
    protected: false,
    protectedReason: null,
    seeded: true,
    canDelete: false,
    deleteBlockedReason: 'This item came with the site. Turn it off instead.',
    components: [],
    usedBy: [],
    unitTypes: ['PerFoot', 'PerRun', 'PerUnit', 'FlatFee'],
    createdAt: VERSION,
    updatedAt: VERSION,
    ...overrides,
  };
}

export const PROTECTED_REASON =
  'The public quote needs this item. You can change its price, but not turn it off, delete it or change its code or unit type.';

export function problem(status: number, extra: object = {}) {
  return { type: 'about:blank', title: 'Problem', status, ...extra };
}
