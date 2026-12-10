// The car site's vehicle price list as the admin API sends it. The page keeps no rules of its own about whether an entry gives an
// instant price: the detail carries `priceable` and the API's `reason`, and the page shows exactly those. It keeps no arithmetic
// either: an amount is only formatted here. The services, and the limits of the make, the model and the years, come from
// contracts/car-options.json (the file the API embeds), never from a copy.

import carOptions from '@contracts/car-options.json';
import { type ActiveFilter, ACTIVE_FILTERS, ACTIVE_FILTER_LABELS, isActiveFilter } from '../catalog/catalog-models';

export { formatCount, formatMoney } from '../quotes/quote-models';
export { ACTIVE_FILTERS, ACTIVE_FILTER_LABELS, isActiveFilter };
export type { ActiveFilter };

export interface ServiceOption {
  readonly value: string;
  readonly label: string;
}

export const SERVICE_OPTIONS: readonly ServiceOption[] = carOptions.quote.services;
export const MAKE_MAX: number = carOptions.limits.make.max;
export const MODEL_MAX: number = carOptions.limits.model.max;
// A hint for the year inputs only: the API checks the range (it also knows next year by its clock).
export const YEAR_MIN: number = carOptions.limits.vehicleYearMin;
// The install time adjustment of an entry, in minutes: a hint on the field only (the API checks the range and the steps).
export const ADJUST_LIMITS = carOptions.limits.booking.installAdjustMinutes;

// The limits of the API that the page only states. The API says the rest.
export const SEARCH_MAX = 100;
export const MAX_PARTS = 20;

export function isServiceValue(value: unknown): value is string {
  return typeof value === 'string' && SERVICE_OPTIONS.some((option) => option.value === value);
}

// The label of a service the API sent: one the contract no longer lists is shown as it came, never dropped.
export function serviceLabel(value: string): string {
  return SERVICE_OPTIONS.find((option) => option.value === value)?.label ?? value;
}

export interface VehiclePriceFilters {
  // Empty is every service.
  readonly service: string;
  readonly active: ActiveFilter;
  readonly q: string;
}

export const NO_VEHICLE_FILTERS: VehiclePriceFilters = { service: '', active: 'all', q: '' };

export interface VehiclePriceRow {
  readonly id: string;
  readonly make: string;
  readonly model: string;
  readonly yearFrom: number;
  readonly yearTo: number;
  readonly service: string;
  readonly serviceLabel: string;
  readonly laborHours: number;
  // Minutes added to (or, negative, taken from) the install time of the entry's service for these vehicles; 0 for none.
  readonly installMinutesAdjust: number;
  readonly partCount: number;
  readonly isActive: boolean;
  readonly updatedAt: string;
}

export interface VehiclePriceList {
  readonly items: readonly VehiclePriceRow[];
  // The API cut the list (at 1000): there are more entries than shown.
  readonly truncated: boolean;
}

// A part as the editor shows it: the catalog item with its price now. `isLineable` is false for an item that is turned off (or a
// deposit), which stops the entry from pricing.
export interface VehiclePart {
  readonly catalogItemId: string;
  readonly code: string;
  readonly name: string;
  readonly unitPrice: number;
  readonly quantity: number;
  readonly isActive: boolean;
  readonly isLineable: boolean;
}

export interface VehiclePriceDetail {
  readonly id: string;
  readonly make: string;
  readonly model: string;
  readonly yearFrom: number;
  readonly yearTo: number;
  readonly service: string;
  readonly serviceLabel: string;
  readonly laborHours: number;
  readonly installMinutesAdjust: number;
  readonly isActive: boolean;
  readonly parts: readonly VehiclePart[];
  // The car site's labor rate now; null when it has none.
  readonly laborRate: number | null;
  // Whether the entry would price a customer's quote now, and the API's sentence for why not (null when it would).
  readonly priceable: boolean;
  readonly reason: string | null;
  readonly createdAt: string;
  // The entry's version: sent back with every change, which is refused (409) when the entry has changed since.
  readonly updatedAt: string;
}

const PRICE_ID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
const NIL_ID = '00000000-0000-0000-0000-000000000000';

// True for an id that can name an entry at all. Anything else is "not found" without a call: the id comes from the address bar,
// which anyone can type into.
export function isVehiclePriceId(id: string | null): id is string {
  return id !== null && PRICE_ID.test(id) && id !== NIL_ID;
}

// "+30 min" or "−15 min" (a real minus sign), and nothing for 0: an entry with no adjustment says nothing.
export function adjustText(minutes: number): string {
  return minutes === 0 ? '' : `${minutes > 0 ? '+' : '−'}${Math.abs(minutes)} min`;
}

// "2018–2022", or "2019" for one year.
export function yearsText(yearFrom: number, yearTo: number): string {
  return yearFrom === yearTo ? String(yearFrom) : `${yearFrom}–${yearTo}`;
}

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

function isAmount(value: unknown): value is number {
  return typeof value === 'number' && Number.isFinite(value);
}

function parseRow(value: unknown): VehiclePriceRow | null {
  if (!isRecord(value)) {
    return null;
  }
  const { id, make, model, yearFrom, yearTo, service, serviceLabel: label, laborHours, installMinutesAdjust, partCount, isActive, updatedAt } = value;
  if (
    typeof id !== 'string' ||
    typeof make !== 'string' ||
    typeof model !== 'string' ||
    !isAmount(yearFrom) ||
    !isAmount(yearTo) ||
    typeof service !== 'string' ||
    typeof label !== 'string' ||
    !isAmount(laborHours) ||
    !Number.isInteger(installMinutesAdjust) ||
    !isAmount(partCount) ||
    typeof isActive !== 'boolean' ||
    typeof updatedAt !== 'string'
  ) {
    return null;
  }
  return { id, make, model, yearFrom, yearTo, service, serviceLabel: label, laborHours, installMinutesAdjust: installMinutesAdjust as number, partCount, isActive, updatedAt };
}

// The answers are the API's own, but they are parsed rather than cast: an answer of another shape is "unreadable", never a page
// that renders undefined.
export function parseVehiclePriceList(body: unknown): VehiclePriceList | null {
  if (!isRecord(body) || !Array.isArray(body['items']) || typeof body['truncated'] !== 'boolean') {
    return null;
  }
  const items: VehiclePriceRow[] = [];
  for (const raw of body['items']) {
    const row = parseRow(raw);
    if (!row) {
      return null;
    }
    items.push(row);
  }
  return { items, truncated: body['truncated'] };
}

function parsePart(value: unknown): VehiclePart | null {
  if (!isRecord(value)) {
    return null;
  }
  const { catalogItemId, code, name, unitPrice, quantity, isActive, isLineable } = value;
  if (
    typeof catalogItemId !== 'string' ||
    typeof code !== 'string' ||
    typeof name !== 'string' ||
    !isAmount(unitPrice) ||
    !isAmount(quantity) ||
    typeof isActive !== 'boolean' ||
    typeof isLineable !== 'boolean'
  ) {
    return null;
  }
  return { catalogItemId, code, name, unitPrice, quantity, isActive, isLineable };
}

export function parseVehiclePriceDetail(body: unknown): VehiclePriceDetail | null {
  if (!isRecord(body) || !Array.isArray(body['parts'])) {
    return null;
  }
  const { id, make, model, yearFrom, yearTo, service, laborHours, installMinutesAdjust, isActive, laborRate, priceable, reason, createdAt, updatedAt } = body;
  const label = body['serviceLabel'];
  if (
    typeof id !== 'string' ||
    typeof make !== 'string' ||
    typeof model !== 'string' ||
    !isAmount(yearFrom) ||
    !isAmount(yearTo) ||
    typeof service !== 'string' ||
    typeof label !== 'string' ||
    !isAmount(laborHours) ||
    !Number.isInteger(installMinutesAdjust) ||
    typeof isActive !== 'boolean' ||
    (laborRate !== null && !isAmount(laborRate)) ||
    typeof priceable !== 'boolean' ||
    (reason !== null && typeof reason !== 'string') ||
    typeof createdAt !== 'string' ||
    typeof updatedAt !== 'string'
  ) {
    return null;
  }
  const parts: VehiclePart[] = [];
  for (const raw of body['parts']) {
    const part = parsePart(raw);
    if (!part) {
      return null;
    }
    parts.push(part);
  }
  return { id, make, model, yearFrom, yearTo, service, serviceLabel: label, laborHours, installMinutesAdjust: installMinutesAdjust as number, isActive, parts, laborRate, priceable, reason, createdAt, updatedAt };
}
