// The invoices as the admin API sends them. The page keeps no rules of its own about which status may follow which, whether a
// payment may be recorded, or when an invoice is past due: every detail carries `allowedStatuses`, `canRecordPayment` and
// `pastDue`, computed by the API, and the page offers exactly those. And it keeps no arithmetic: every amount shown (a line, the
// subtotal, the total, what has been paid, the balance) comes from an API answer and is only formatted here. The names below are the
// API's enum names (the same spelling the database stores); the labels are only how the page says them.

import { type Site, isSite } from '../consultations/consultation-models';
import { formatCount, formatMoney, formatPercent } from '../quotes/quote-models';

export { formatCount, formatMoney, formatPercent };

export const INVOICE_STATUSES = ['Draft', 'Sent', 'Paid', 'Overdue', 'Cancelled'] as const;
export type InvoiceStatus = (typeof INVOICE_STATUSES)[number];

export const INVOICE_STATUS_LABELS: Readonly<Record<InvoiceStatus, string>> = {
  Draft: 'Draft',
  Sent: 'Sent',
  Paid: 'Paid',
  Overdue: 'Overdue',
  Cancelled: 'Cancelled',
};

export const PAYMENT_METHODS = ['Cash', 'Check', 'Card', 'BankTransfer', 'Other'] as const;
export type PaymentMethod = (typeof PAYMENT_METHODS)[number];

export const PAYMENT_METHOD_LABELS: Readonly<Record<PaymentMethod, string>> = {
  Cash: 'Cash',
  Check: 'Check',
  Card: 'Card',
  BankTransfer: 'Bank transfer',
  Other: 'Other',
};

// The API's limits, so the page can stop at them (the API still checks every one).
export const NOTES_MAX = 4000;
export const REFERENCE_MAX = 100;
export const PAYMENT_NOTE_MAX = 500;

// The days after today that a due date is offered when an invoice is sent without one. The API takes any date from the day it is
// issued to 365 days after; this is only the suggestion, and the page says so.
export const DEFAULT_DUE_DAYS = 14;

export function isInvoiceStatus(value: unknown): value is InvoiceStatus {
  return typeof value === 'string' && (INVOICE_STATUSES as readonly string[]).includes(value);
}

export function isPaymentMethod(value: unknown): value is PaymentMethod {
  return typeof value === 'string' && (PAYMENT_METHODS as readonly string[]).includes(value);
}

// The label of a status the API sent: an unknown one is shown as it came, never dropped.
export function invoiceStatusLabel(status: string): string {
  return isInvoiceStatus(status) ? INVOICE_STATUS_LABELS[status] : status;
}

export function paymentMethodLabel(method: string): string {
  return isPaymentMethod(method) ? PAYMENT_METHOD_LABELS[method] : method;
}

export interface InvoiceListItem {
  readonly site: Site;
  readonly invoiceNumber: string;
  readonly quoteNumber: string;
  readonly status: InvoiceStatus;
  readonly customerName: string;
  readonly total: number;
  readonly paid: number;
  readonly balance: number;
  // Chicago calendar days, YYYY-MM-DD, or null.
  readonly issuedOn: string | null;
  readonly dueOn: string | null;
  // The API's word: sent or overdue, something owed, and the due date behind Chicago's today.
  readonly pastDue: boolean;
  readonly createdAt: string;
}

export interface InvoicePage {
  readonly items: readonly InvoiceListItem[];
  // The cursor of the next page, or null on the last one.
  readonly next: string | null;
}

export interface InvoiceLine {
  readonly id: string;
  readonly description: string;
  readonly quantity: number;
  readonly unitPrice: number;
  readonly lineTotal: number;
  readonly isLabor: boolean;
  readonly laborHours: number | null;
}

export interface Payment {
  readonly id: string;
  readonly amount: number;
  readonly paidOn: string;
  readonly method: PaymentMethod;
  readonly reference: string | null;
  readonly note: string | null;
  readonly createdAt: string;
}

export interface InvoiceDetail {
  readonly site: Site;
  readonly invoiceNumber: string;
  readonly quoteNumber: string;
  readonly status: InvoiceStatus;
  readonly customer: { readonly name: string; readonly email: string; readonly phone: string | null };
  readonly lines: readonly InvoiceLine[];
  readonly subtotal: number;
  readonly discountPercent: number;
  readonly total: number;
  readonly paid: number;
  readonly balance: number;
  readonly issuedOn: string | null;
  readonly dueOn: string | null;
  readonly notes: string | null;
  readonly payments: readonly Payment[];
  readonly allowedStatuses: readonly InvoiceStatus[];
  // Whether a payment may be recorded now (the API's workflow says; the page has no rule of its own).
  readonly canRecordPayment: boolean;
  // Whether the due date may be set now (a draft, sent or overdue invoice): the API's rule, not the page's.
  readonly canEditDueDate: boolean;
  readonly pastDue: boolean;
  readonly createdAt: string;
  // The invoice's version: sent back with every change.
  readonly updatedAt: string;
}

// The filters of the list, as the URL carries them (the query parameters site, status and q).
export interface InvoiceFilters {
  readonly site: Site | null;
  readonly status: InvoiceStatus | null;
  readonly q: string;
}

export const NO_INVOICE_FILTERS: InvoiceFilters = { site: null, status: null, q: '' };

const INVOICE_NUMBER = /^INV-[0-9]{4}-[0-9]{4,6}$/;

export function isInvoiceNumber(value: unknown): value is string {
  return typeof value === 'string' && INVOICE_NUMBER.test(value);
}

// True for the route values that can name an invoice at all. Anything else is "not found" without a call: the site and the
// number come from the address bar, which anyone can type into.
export function isInvoiceRoute(site: string, invoiceNumber: string): site is Site {
  return isSite(site) && isInvoiceNumber(invoiceNumber);
}

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

function text(value: unknown): string | null {
  return typeof value === 'string' ? value : null;
}

function whole(value: unknown): number | null {
  return typeof value === 'number' && Number.isFinite(value) ? value : null;
}

function isAmount(value: unknown): value is number {
  return typeof value === 'number' && Number.isFinite(value);
}

const DAY = /^\d{4}-\d{2}-\d{2}$/;

// A date of the API: a day written YYYY-MM-DD, or null.
function day(value: unknown): string | null | undefined {
  if (value === null) {
    return null;
  }
  return typeof value === 'string' && DAY.test(value) ? value : undefined;
}

function parseItem(value: unknown): InvoiceListItem | null {
  if (!isRecord(value)) {
    return null;
  }
  const { site, invoiceNumber, quoteNumber, status, customerName, total, paid, balance, pastDue, createdAt } = value;
  const issuedOn = day(value['issuedOn']);
  const dueOn = day(value['dueOn']);
  if (
    !isSite(site) ||
    !isInvoiceStatus(status) ||
    !isInvoiceNumber(invoiceNumber) ||
    typeof quoteNumber !== 'string' ||
    typeof customerName !== 'string' ||
    !isAmount(total) ||
    !isAmount(paid) ||
    !isAmount(balance) ||
    issuedOn === undefined ||
    dueOn === undefined ||
    typeof pastDue !== 'boolean' ||
    typeof createdAt !== 'string'
  ) {
    return null;
  }
  return { site, invoiceNumber, quoteNumber, status, customerName, total, paid, balance, issuedOn, dueOn, pastDue, createdAt };
}

// The answers are the API's own, but they are parsed rather than cast: an answer of another shape is "unreadable", never a page
// that renders undefined.
export function parseInvoicePage(body: unknown): InvoicePage | null {
  if (!isRecord(body) || !Array.isArray(body['items'])) {
    return null;
  }
  const items: InvoiceListItem[] = [];
  for (const raw of body['items']) {
    const item = parseItem(raw);
    if (!item) {
      return null;
    }
    items.push(item);
  }
  const next = body['next'];
  if (next !== null && typeof next !== 'string') {
    return null;
  }
  return { items, next };
}

function parseLine(value: unknown): InvoiceLine | null {
  if (!isRecord(value)) {
    return null;
  }
  const { id, description, quantity, unitPrice, lineTotal, isLabor } = value;
  if (typeof id !== 'string' || typeof description !== 'string' || !isAmount(quantity) || !isAmount(unitPrice) || !isAmount(lineTotal) || typeof isLabor !== 'boolean') {
    return null;
  }
  return { id, description, quantity, unitPrice, lineTotal, isLabor, laborHours: whole(value['laborHours']) };
}

function parsePayment(value: unknown): Payment | null {
  if (!isRecord(value)) {
    return null;
  }
  const { id, amount, paidOn, method, createdAt } = value;
  if (typeof id !== 'string' || !isAmount(amount) || typeof paidOn !== 'string' || !DAY.test(paidOn) || !isPaymentMethod(method) || typeof createdAt !== 'string') {
    return null;
  }
  return { id, amount, paidOn, method, reference: text(value['reference']), note: text(value['note']), createdAt };
}

export function parseInvoiceDetail(body: unknown): InvoiceDetail | null {
  if (!isRecord(body)) {
    return null;
  }
  const { site, invoiceNumber, quoteNumber, status, customer, lines, payments, allowedStatuses } = body;
  const issuedOn = day(body['issuedOn']);
  const dueOn = day(body['dueOn']);
  if (
    !isSite(site) ||
    !isInvoiceStatus(status) ||
    !isInvoiceNumber(invoiceNumber) ||
    typeof quoteNumber !== 'string' ||
    !isRecord(customer) ||
    typeof customer['name'] !== 'string' ||
    typeof customer['email'] !== 'string' ||
    !Array.isArray(lines) ||
    !Array.isArray(payments) ||
    !Array.isArray(allowedStatuses) ||
    !allowedStatuses.every(isInvoiceStatus) ||
    !isAmount(body['subtotal']) ||
    !isAmount(body['discountPercent']) ||
    !isAmount(body['total']) ||
    !isAmount(body['paid']) ||
    !isAmount(body['balance']) ||
    issuedOn === undefined ||
    dueOn === undefined ||
    (body['notes'] !== null && typeof body['notes'] !== 'string') ||
    typeof body['canRecordPayment'] !== 'boolean' ||
    typeof body['canEditDueDate'] !== 'boolean' ||
    typeof body['pastDue'] !== 'boolean' ||
    typeof body['createdAt'] !== 'string' ||
    typeof body['updatedAt'] !== 'string'
  ) {
    return null;
  }
  const parsedLines = lines.map(parseLine);
  const parsedPayments = payments.map(parsePayment);
  if (parsedLines.includes(null) || parsedPayments.includes(null)) {
    return null;
  }
  return {
    site,
    invoiceNumber,
    quoteNumber,
    status,
    customer: { name: customer['name'], email: customer['email'], phone: text(customer['phone']) },
    lines: parsedLines as InvoiceLine[],
    subtotal: body['subtotal'],
    discountPercent: body['discountPercent'],
    total: body['total'],
    paid: body['paid'],
    balance: body['balance'],
    issuedOn,
    dueOn,
    notes: text(body['notes']),
    payments: parsedPayments as Payment[],
    allowedStatuses: allowedStatuses as InvoiceStatus[],
    canRecordPayment: body['canRecordPayment'],
    canEditDueDate: body['canEditDueDate'],
    pastDue: body['pastDue'],
    createdAt: body['createdAt'],
    updatedAt: body['updatedAt'],
  };
}

// ---- how amounts and dates are said (no arithmetic on amounts, only formatting) ----

const DECIMAL = new Intl.NumberFormat('en-US', { minimumFractionDigits: 2, maximumFractionDigits: 2, useGrouping: false });

// "59.75": an amount of the API as the text of an amount field ("Pay the balance"). The API's number is already to the cent, so
// nothing is rounded: the two decimals are only written out.
export function amountText(amount: number): string {
  return DECIMAL.format(amount);
}

// An amount typed in a field: dollars, then at most two decimals ("25", "25.5", "1234.56"). Only the shape is checked: whether it
// is over the balance is the API's to say.
const AMOUNT_SHAPE = /^[0-9]{1,10}(\.[0-9]{1,2})?$/;

export function isAmountText(value: string): boolean {
  return AMOUNT_SHAPE.test(value);
}
