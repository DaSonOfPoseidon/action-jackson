// Answers of the quote API, for the specs of this folder and the pages.
import { type BuilderInfo, type Calculation, type QuoteDetail, type QuoteLine, type QuoteListItem } from './quote-models';

// The updatedAt of the fixtures' detail: the version a save is made against.
export const UPDATED = '2026-11-20T21:30:00+00:00';

export function listItem(overrides: Partial<QuoteListItem> = {}): QuoteListItem {
  return {
    site: 'lan',
    quoteNumber: '12345678',
    status: 'Pending',
    kind: 'drops-only',
    customerName: 'Jane Smith',
    total: 700,
    deposit: 20,
    priced: true,
    createdAt: '2026-11-20T21:30:00+00:00',
    updatedAt: '2026-11-20T21:30:00+00:00',
    ...overrides,
  };
}

export function line(overrides: Partial<QuoteLine> = {}): QuoteLine {
  return {
    id: '0198f3a0-0000-7000-8000-000000000001',
    catalogItemId: '0198f3a0-0000-7000-8000-0000000000a1',
    description: 'Camera install',
    quantity: 2,
    unitPrice: 50,
    lineTotal: 100,
    isLabor: false,
    laborHours: null,
    existingPanel: false,
    unitCost: null,
    fee: null,
    ...overrides,
  };
}

export function detail(overrides: Partial<QuoteDetail> = {}): QuoteDetail {
  return {
    site: 'lan',
    quoteNumber: '12345678',
    status: 'Pending',
    kind: 'drops-only',
    kindLabel: 'Drops only',
    customer: { name: 'Jane Smith', email: 'jane@example.test', phone: '(555) 123-4567' },
    request: {
      address: { street: '12 Main St', city: 'Springfield', state: 'IL', zip: '62704' },
      homeInfo: { homeAge: '1980-2000', stories: 2, atticAccess: 'Walk-in attic', hasMediaPanel: false, mediaPanelLocation: null, hasCrawlspaceOrBasement: true },
      centralization: 'Media Panel',
      wholeHome: null,
      car: null,
    },
    lines: [line()],
    subtotal: 100,
    discountPercent: 0,
    total: 100,
    deposit: 0,
    priced: true,
    appointments: [],
    allowedStatuses: ['Reviewed', 'Approved', 'Rejected', 'Completed'],
    editable: true,
    invoice: null,
    canInvoice: false,
    createdAt: '2026-11-20T21:30:00+00:00',
    updatedAt: UPDATED,
    ...overrides,
  };
}

// A whole-home quote that has no lines yet: the total of 0 is not a price.
export function unpriced(overrides: Partial<QuoteDetail> = {}): QuoteDetail {
  return detail({ kind: 'whole-home', kindLabel: 'Whole home', lines: [], subtotal: 0, total: 0, deposit: 200, priced: false, ...overrides });
}

// A car quote request waiting to be priced: the request has the vehicle, the services, the equipment and the description, and
// no lines (a total of 0 is not a price).
export function carRequest(overrides: Partial<QuoteDetail> = {}): QuoteDetail {
  return detail({
    site: 'car',
    kind: 'car-install',
    kindLabel: 'Car install',
    request: {
      address: null,
      homeInfo: null,
      centralization: null,
      wholeHome: null,
      car: {
        vehicle: { year: 2019, make: 'Ford', model: 'F-150', trim: 'XLT' },
        services: ['Car audio', 'Lighting and accessories'],
        equipment: 'We supply the parts',
        description: 'Head unit and a <i>backup</i> camera',
      },
    },
    lines: [],
    subtotal: 0,
    total: 0,
    deposit: 0,
    priced: false,
    ...overrides,
  });
}

export const CAMERA = '0198f3a0-0000-7000-8000-0000000000a1';
export const DOORBELL = '0198f3a0-0000-7000-8000-0000000000a2';
export const PANEL = '0198f3a0-0000-7000-8000-0000000000a3';

export function builder(overrides: Partial<BuilderInfo> = {}): BuilderInfo {
  return {
    laborRate: 50,
    items: [
      { id: CAMERA, code: 'CAMERA-INSTALL', name: 'Camera install', category: 'Services', unitLabel: 'per camera', price: 50, canBeExistingPanel: false },
      { id: DOORBELL, code: 'DOORBELL-INSTALL', name: 'Doorbell install', category: 'Services', unitLabel: 'per doorbell', price: 50, canBeExistingPanel: false },
      { id: PANEL, code: 'INSTALL-MPANEL', name: 'Media panel install', category: 'Services', unitLabel: 'per panel', price: 100, canBeExistingPanel: true },
    ],
    equipmentFeePercent: 10,
    ...overrides,
  };
}

export function calculation(overrides: Partial<Calculation> = {}): Calculation {
  return {
    lines: [{ catalogItemId: CAMERA, description: 'Camera install', quantity: 2, unitPrice: 50, lineTotal: 100, isLabor: false, laborHours: null, unitCost: null, fee: null }],
    discountPercent: 0,
    subtotal: 100,
    total: 100,
    deposit: 0,
    priced: true,
    ...overrides,
  };
}

export const problem = (status: number, extra: object = {}) => ({ type: 'about:blank', title: 'Problem', status, ...extra });
