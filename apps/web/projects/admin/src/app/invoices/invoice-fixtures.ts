// Answers of the invoice API, for the specs of this folder and the pages.
import { type InvoiceDetail, type InvoiceLine, type InvoiceListItem, type Payment } from './invoice-models';

// The updatedAt of the fixtures' detail: the version a change is made against.
export const UPDATED = '2026-11-20T21:30:00+00:00';

export function listItem(overrides: Partial<InvoiceListItem> = {}): InvoiceListItem {
  return {
    site: 'lan',
    invoiceNumber: 'INV-2026-0001',
    quoteNumber: '12345678',
    status: 'Sent',
    customerName: 'Jane Smith',
    total: 700,
    paid: 200,
    balance: 500,
    issuedOn: '2026-11-20',
    dueOn: '2026-12-04',
    pastDue: false,
    createdAt: '2026-11-20T21:30:00+00:00',
    ...overrides,
  };
}

export function line(overrides: Partial<InvoiceLine> = {}): InvoiceLine {
  return {
    id: '0198f3a0-0000-7000-8000-000000000001',
    description: 'Camera install',
    quantity: 2,
    unitPrice: 50,
    lineTotal: 100,
    isLabor: false,
    laborHours: null,
    ...overrides,
  };
}

export function payment(overrides: Partial<Payment> = {}): Payment {
  return {
    id: '0198f3a0-0000-7000-8000-0000000000b1',
    amount: 40,
    paidOn: '2026-11-21',
    method: 'Check',
    reference: 'CHK 1042',
    note: null,
    createdAt: '2026-11-21T15:00:00+00:00',
    ...overrides,
  };
}

// A sent invoice with one payment. The balance is the API's: nothing here adds it up (a spec that needs a balance that is not
// total less paid passes one, to show the page keeps no arithmetic of its own).
export function detail(overrides: Partial<InvoiceDetail> = {}): InvoiceDetail {
  return {
    site: 'lan',
    invoiceNumber: 'INV-2026-0001',
    quoteNumber: '12345678',
    status: 'Sent',
    customer: { name: 'Jane Smith', email: 'jane@example.test', phone: '(555) 123-4567' },
    lines: [line()],
    subtotal: 100,
    discountPercent: 0,
    total: 100,
    paid: 40,
    balance: 60,
    issuedOn: '2026-11-20',
    dueOn: '2026-12-04',
    notes: null,
    payments: [payment()],
    allowedStatuses: ['Cancelled'],
    canRecordPayment: true,
    canEditDueDate: true,
    pastDue: false,
    createdAt: '2026-11-20T21:30:00+00:00',
    updatedAt: UPDATED,
    ...overrides,
  };
}

// A draft: no issue date, no due date, no payments.
export function draft(overrides: Partial<InvoiceDetail> = {}): InvoiceDetail {
  return detail({
    status: 'Draft',
    issuedOn: null,
    dueOn: null,
    paid: 0,
    balance: 100,
    payments: [],
    allowedStatuses: ['Sent', 'Cancelled'],
    canRecordPayment: false,
    ...overrides,
  });
}

export const problem = (status: number, extra: object = {}) => ({ type: 'about:blank', title: 'Problem', status, ...extra });
