// The quotes as the admin API sends them. The page keeps no rules of its own about which status may follow which, or when the lines
// may be changed: every detail carries `allowedStatuses` and `editable`, computed by the API's workflow, and the page offers exactly
// those. And it keeps no arithmetic: every amount shown (a line, the subtotal, the total, the deposit) comes from an API answer and
// is only formatted here. The names below are the API's enum names (the same spelling the database stores); the labels are only how
// the page says them.

import { type Site, isSite } from '../consultations/consultation-models';
import { type CarQuoteRequest, parseCarQuote } from '../ui/car-request';

export const QUOTE_STATUSES = ['Pending', 'Reviewed', 'Approved', 'Rejected', 'Completed'] as const;
export type QuoteStatus = (typeof QUOTE_STATUSES)[number];

export const QUOTE_STATUS_LABELS: Readonly<Record<QuoteStatus, string>> = {
  Pending: 'Pending',
  Reviewed: 'Reviewed',
  Approved: 'Approved',
  Rejected: 'Rejected',
  Completed: 'Completed',
};

// The most lines a quote may have, and how long a labor line's description may be (the API's limits, so the page can stop at them).
export const MAX_LINES = 100;
export const DESCRIPTION_MAX = 200;

export function isQuoteStatus(value: unknown): value is QuoteStatus {
  return typeof value === 'string' && (QUOTE_STATUSES as readonly string[]).includes(value);
}

// The label of a status the API sent: an unknown one is shown as it came, never dropped.
export function quoteStatusLabel(status: string): string {
  return isQuoteStatus(status) ? QUOTE_STATUS_LABELS[status] : status;
}

const KIND_LABELS: Readonly<Record<string, string>> = { 'drops-only': 'Drops only', 'whole-home': 'Whole home', 'car-install': 'Car install' };

export function kindLabel(kind: string): string {
  return KIND_LABELS[kind] ?? kind;
}

export interface QuoteListItem {
  readonly site: Site;
  readonly quoteNumber: string;
  readonly status: QuoteStatus;
  readonly kind: string;
  readonly customerName: string;
  readonly total: number;
  readonly deposit: number;
  // False for a quote with no lines (a whole-home quote waiting for its survey): its total of 0 is not a price.
  readonly priced: boolean;
  readonly createdAt: string;
  readonly updatedAt: string;
}

export interface QuotePage {
  readonly items: readonly QuoteListItem[];
  // The cursor of the next page, or null on the last one.
  readonly next: string | null;
}

export interface QuoteLine {
  readonly id: string;
  readonly catalogItemId: string | null;
  readonly description: string;
  readonly quantity: number;
  readonly unitPrice: number;
  readonly lineTotal: number;
  readonly isLabor: boolean;
  readonly laborHours: number | null;
  // A media panel the customer already has, listed at no charge: the API says so (the rule is Core's), and the builder keeps it at
  // no charge when it saves the line again.
  readonly existingPanel: boolean;
  // Purchased equipment only: what we paid for one, and the fee that is inside the line's price (the API's, never worked out here).
  // Both are null on every other line.
  readonly unitCost: number | null;
  readonly fee: number | null;
}

export interface QuoteAppointment {
  readonly id: string;
  readonly startsAt: string;
  readonly status: string;
}

// What the customer sent with the quote, as the form's labels. Every member may be missing (a quote of another shape shows less).
export interface QuoteRequest {
  readonly address: { readonly street: string | null; readonly city: string | null; readonly state: string | null; readonly zip: string | null } | null;
  readonly homeInfo: {
    readonly homeAge: string | null;
    readonly stories: number | null;
    readonly atticAccess: string | null;
    readonly hasMediaPanel: boolean | null;
    readonly mediaPanelLocation: string | null;
    readonly hasCrawlspaceOrBasement: boolean | null;
  } | null;
  readonly centralization: string | null;
  readonly wholeHome: {
    readonly scope: { readonly networking: boolean; readonly security: boolean; readonly voip: boolean } | null;
    readonly internetSpeed: string | null;
    readonly hasOwnEquipment: boolean | null;
    readonly equipmentDescription: string | null;
    readonly networkingBrand: string | null;
    readonly securityBrand: string | null;
    readonly surveyPreference: string | null;
    readonly networkingDetails: string | null;
    readonly securityDetails: string | null;
    readonly voipDetails: string | null;
    readonly notes: string | null;
  } | null;
  // A car customer's request (the lan parts above are then none); null for a lan quote.
  readonly car: CarQuoteRequest | null;
}

export interface QuoteDetail {
  readonly site: Site;
  readonly quoteNumber: string;
  readonly status: QuoteStatus;
  readonly kind: string;
  readonly kindLabel: string;
  readonly customer: { readonly name: string; readonly email: string; readonly phone: string | null };
  readonly request: QuoteRequest;
  readonly lines: readonly QuoteLine[];
  readonly subtotal: number;
  readonly discountPercent: number;
  readonly total: number;
  readonly deposit: number;
  readonly priced: boolean;
  readonly appointments: readonly QuoteAppointment[];
  readonly allowedStatuses: readonly QuoteStatus[];
  // Whether the lines, the discount and the amounts may be changed (the API's workflow says; the page has no rule of its own).
  readonly editable: boolean;
  // The quote's live invoice (any but a cancelled one), or null. The status is the invoice's own word, kept as it came.
  readonly invoice: { readonly invoiceNumber: string; readonly status: string } | null;
  // Whether an invoice may be made from this quote now: the API says (it asks the workflow, the price and the live invoice).
  readonly canInvoice: boolean;
  readonly createdAt: string;
  // The quote's version: sent back with every save.
  readonly updatedAt: string;
}

// An item of the catalog that may be put on a quote, and the site's labor rate (null when it has none).
export interface BuilderItem {
  readonly id: string;
  readonly code: string;
  readonly name: string;
  readonly category: string;
  readonly unitLabel: string;
  readonly price: number;
  // Whether a line of this item may be marked as one the customer already has (the API's rule, not the page's).
  readonly canBeExistingPanel: boolean;
}

export interface BuilderInfo {
  readonly laborRate: number | null;
  readonly items: readonly BuilderItem[];
  // The percent of the fee inside a purchased equipment line's price, or null when the site takes no such line (the API says;
  // the page never writes the number).
  readonly equipmentFeePercent: number | null;
}

// A line the API priced: what a save would store.
export interface CalculatedLine {
  readonly catalogItemId: string | null;
  readonly description: string;
  readonly quantity: number;
  readonly unitPrice: number;
  readonly lineTotal: number;
  readonly isLabor: boolean;
  readonly laborHours: number | null;
  readonly unitCost: number | null;
  readonly fee: number | null;
}

export interface Calculation {
  readonly lines: readonly CalculatedLine[];
  readonly discountPercent: number;
  readonly subtotal: number;
  readonly total: number;
  readonly deposit: number;
  readonly priced: boolean;
}

// The filters of the list, as the URL carries them (the query parameters site, status and q).
export interface QuoteFilters {
  readonly site: Site | null;
  readonly status: QuoteStatus | null;
  readonly q: string;
}

export const NO_QUOTE_FILTERS: QuoteFilters = { site: null, status: null, q: '' };

const QUOTE_NUMBER = /^[0-9]{8}$/;

// True for the route values that can name a quote at all. Anything else is "not found" without a call: the site and the number
// come from the address bar, which anyone can type into.
export function isQuoteRoute(site: string, quoteNumber: string): site is Site {
  return isSite(site) && QUOTE_NUMBER.test(quoteNumber);
}

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

function text(value: unknown): string | null {
  return typeof value === 'string' ? value : null;
}

function flag(value: unknown): boolean | null {
  return typeof value === 'boolean' ? value : null;
}

function whole(value: unknown): number | null {
  return typeof value === 'number' && Number.isFinite(value) ? value : null;
}

function isAmount(value: unknown): value is number {
  return typeof value === 'number' && Number.isFinite(value);
}

function parseItem(value: unknown): QuoteListItem | null {
  if (!isRecord(value)) {
    return null;
  }
  const { site, quoteNumber, status, kind, customerName, total, deposit, priced, createdAt, updatedAt } = value;
  if (
    !isSite(site) ||
    !isQuoteStatus(status) ||
    typeof quoteNumber !== 'string' ||
    typeof kind !== 'string' ||
    typeof customerName !== 'string' ||
    !isAmount(total) ||
    !isAmount(deposit) ||
    typeof priced !== 'boolean' ||
    typeof createdAt !== 'string' ||
    typeof updatedAt !== 'string'
  ) {
    return null;
  }
  return { site, quoteNumber, status, kind, customerName, total, deposit, priced, createdAt, updatedAt };
}

// The answers are the API's own, but they are parsed rather than cast: an answer of another shape is "unreadable", never a page
// that renders undefined.
export function parseQuotePage(body: unknown): QuotePage | null {
  if (!isRecord(body) || !Array.isArray(body['items'])) {
    return null;
  }
  const items: QuoteListItem[] = [];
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

function parseLine(value: unknown): QuoteLine | null {
  if (!isRecord(value)) {
    return null;
  }
  const { id, description, quantity, unitPrice, lineTotal, isLabor } = value;
  if (typeof id !== 'string' || typeof description !== 'string' || !isAmount(quantity) || !isAmount(unitPrice) || !isAmount(lineTotal) || typeof isLabor !== 'boolean') {
    return null;
  }
  return {
    id,
    catalogItemId: text(value['catalogItemId']),
    description,
    quantity,
    unitPrice,
    lineTotal,
    isLabor,
    laborHours: whole(value['laborHours']),
    existingPanel: value['existingPanel'] === true,
    unitCost: whole(value['unitCost']),
    fee: whole(value['fee']),
  };
}

function parseAppointment(value: unknown): QuoteAppointment | null {
  if (!isRecord(value)) {
    return null;
  }
  const { id, startsAt, status } = value;
  return typeof id === 'string' && typeof startsAt === 'string' && typeof status === 'string' ? { id, startsAt, status } : null;
}

function parseRequest(value: unknown): QuoteRequest {
  const body = isRecord(value) ? value : {};
  const address = isRecord(body['address']) ? body['address'] : null;
  const home = isRecord(body['homeInfo']) ? body['homeInfo'] : null;
  const wholeHome = isRecord(body['wholeHome']) ? body['wholeHome'] : null;
  const scope = wholeHome && isRecord(wholeHome['scope']) ? wholeHome['scope'] : null;
  return {
    address: address ? { street: text(address['street']), city: text(address['city']), state: text(address['state']), zip: text(address['zip']) } : null,
    homeInfo: home
      ? {
          homeAge: text(home['homeAge']),
          stories: whole(home['stories']),
          atticAccess: text(home['atticAccess']),
          hasMediaPanel: flag(home['hasMediaPanel']),
          mediaPanelLocation: text(home['mediaPanelLocation']),
          hasCrawlspaceOrBasement: flag(home['hasCrawlspaceOrBasement']),
        }
      : null,
    centralization: text(body['centralization']),
    wholeHome: wholeHome
      ? {
          scope: scope ? { networking: scope['networking'] === true, security: scope['security'] === true, voip: scope['voip'] === true } : null,
          internetSpeed: text(wholeHome['internetSpeed']),
          hasOwnEquipment: flag(wholeHome['hasOwnEquipment']),
          equipmentDescription: text(wholeHome['equipmentDescription']),
          networkingBrand: text(wholeHome['networkingBrand']),
          securityBrand: text(wholeHome['securityBrand']),
          surveyPreference: text(wholeHome['surveyPreference']),
          networkingDetails: text(wholeHome['networkingDetails']),
          securityDetails: text(wholeHome['securityDetails']),
          voipDetails: text(wholeHome['voipDetails']),
          notes: text(wholeHome['notes']),
        }
      : null,
    car: parseCarQuote(body['car']),
  };
}

function isInvoiceRef(value: unknown): value is { invoiceNumber: string; status: string } {
  return isRecord(value) && typeof value['invoiceNumber'] === 'string' && typeof value['status'] === 'string';
}

export function parseQuoteDetail(body: unknown): QuoteDetail | null {
  if (!isRecord(body)) {
    return null;
  }
  const { site, quoteNumber, status, kind, customer, lines, appointments, allowedStatuses } = body;
  if (
    !isSite(site) ||
    !isQuoteStatus(status) ||
    typeof quoteNumber !== 'string' ||
    typeof kind !== 'string' ||
    typeof body['kindLabel'] !== 'string' ||
    !isRecord(customer) ||
    typeof customer['name'] !== 'string' ||
    typeof customer['email'] !== 'string' ||
    !Array.isArray(lines) ||
    !Array.isArray(appointments) ||
    !Array.isArray(allowedStatuses) ||
    !allowedStatuses.every(isQuoteStatus) ||
    !isAmount(body['subtotal']) ||
    !isAmount(body['discountPercent']) ||
    !isAmount(body['total']) ||
    !isAmount(body['deposit']) ||
    typeof body['priced'] !== 'boolean' ||
    typeof body['editable'] !== 'boolean' ||
    typeof body['canInvoice'] !== 'boolean' ||
    (body['invoice'] !== null && body['invoice'] !== undefined && !isInvoiceRef(body['invoice'])) ||
    typeof body['createdAt'] !== 'string' ||
    typeof body['updatedAt'] !== 'string'
  ) {
    return null;
  }
  const parsedLines = lines.map(parseLine);
  const parsedAppointments = appointments.map(parseAppointment);
  if (parsedLines.includes(null) || parsedAppointments.includes(null)) {
    return null;
  }
  return {
    site,
    quoteNumber,
    status,
    kind,
    kindLabel: body['kindLabel'],
    customer: { name: customer['name'], email: customer['email'], phone: text(customer['phone']) },
    request: parseRequest(body['request']),
    lines: parsedLines as QuoteLine[],
    subtotal: body['subtotal'],
    discountPercent: body['discountPercent'],
    total: body['total'],
    deposit: body['deposit'],
    priced: body['priced'],
    appointments: parsedAppointments as QuoteAppointment[],
    allowedStatuses: allowedStatuses as QuoteStatus[],
    editable: body['editable'],
    invoice: isInvoiceRef(body['invoice']) ? { invoiceNumber: body['invoice']['invoiceNumber'], status: body['invoice']['status'] } : null,
    canInvoice: body['canInvoice'],
    createdAt: body['createdAt'],
    updatedAt: body['updatedAt'],
  };
}

function parseBuilderItem(value: unknown): BuilderItem | null {
  if (!isRecord(value)) {
    return null;
  }
  const { id, code, name, category, unitLabel, price } = value;
  if (typeof id !== 'string' || typeof code !== 'string' || typeof name !== 'string' || typeof category !== 'string' || typeof unitLabel !== 'string' || !isAmount(price)) {
    return null;
  }
  return { id, code, name, category, unitLabel, price, canBeExistingPanel: value['canBeExistingPanel'] === true };
}

export function parseBuilder(body: unknown): BuilderInfo | null {
  if (!isRecord(body) || !Array.isArray(body['items'])) {
    return null;
  }
  const rate = body['laborRate'];
  if (rate !== null && !isAmount(rate)) {
    return null;
  }
  const percent = body['equipmentFeePercent'] ?? null;
  if (percent !== null && !isAmount(percent)) {
    return null;
  }
  const items = body['items'].map(parseBuilderItem);
  return items.includes(null) ? null : { laborRate: rate, items: items as BuilderItem[], equipmentFeePercent: percent };
}

function parseCalculatedLine(value: unknown): CalculatedLine | null {
  if (!isRecord(value)) {
    return null;
  }
  const { description, quantity, unitPrice, lineTotal, isLabor } = value;
  if (typeof description !== 'string' || !isAmount(quantity) || !isAmount(unitPrice) || !isAmount(lineTotal) || typeof isLabor !== 'boolean') {
    return null;
  }
  return {
    catalogItemId: text(value['catalogItemId']),
    description,
    quantity,
    unitPrice,
    lineTotal,
    isLabor,
    laborHours: whole(value['laborHours']),
    unitCost: whole(value['unitCost']),
    fee: whole(value['fee']),
  };
}

export function parseCalculation(body: unknown): Calculation | null {
  if (!isRecord(body) || !Array.isArray(body['lines'])) {
    return null;
  }
  const lines = body['lines'].map(parseCalculatedLine);
  const { discountPercent, subtotal, total, deposit, priced } = body;
  if (lines.includes(null) || !isAmount(discountPercent) || !isAmount(subtotal) || !isAmount(total) || !isAmount(deposit) || typeof priced !== 'boolean') {
    return null;
  }
  return { lines: lines as CalculatedLine[], discountPercent, subtotal, total, deposit, priced };
}

// ---- how amounts are said (no arithmetic, only formatting) ----

const MONEY = new Intl.NumberFormat('en-US', { style: 'currency', currency: 'USD' });
const COUNT = new Intl.NumberFormat('en-US', { maximumFractionDigits: 2 });
const PERCENT = new Intl.NumberFormat('en-US', { maximumFractionDigits: 2 });

// "$1,234.50". The amount is the API's, to the cent: it is never added, multiplied or rounded here.
export function formatMoney(amount: number): string {
  return MONEY.format(amount);
}

// "2.5", "1,000". Quantities and hours, as the API sent them.
export function formatCount(amount: number): string {
  return COUNT.format(amount);
}

// "12.5%".
export function formatPercent(amount: number): string {
  return `${PERCENT.format(amount)}%`;
}
