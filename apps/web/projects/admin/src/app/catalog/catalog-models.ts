// The catalog as the admin API sends it. The page keeps no rules of its own about which item the public quote needs, which one came
// with the site or who may delete: every item carries `protected`, `seeded` and `canDelete` (and the reason when it cannot be
// deleted), and the page shows exactly those. It keeps no arithmetic either: a price is only formatted here. The names below are
// the API's enum names; the labels are only how the page says them.

import { type Site, isSite } from '../consultations/consultation-models';

export { formatCount, formatMoney } from '../quotes/quote-models';

// The limits of the API's fields, so a field can stop at them. The API says the rest.
export const CODE_MAX = 40;
export const NAME_MAX = 200;
export const CATEGORY_MAX = 100;
export const UNIT_LABEL_MAX = 50;
export const DESCRIPTION_MAX = 2000;
export const URL_MAX = 2000;
export const SEARCH_MAX = 100;
export const MAX_PARTS = 50;

export const UNIT_TYPE_LABELS: Readonly<Record<string, string>> = {
  PerFoot: 'Per foot',
  PerRun: 'Per run',
  PerUnit: 'Per unit',
  FlatFee: 'Flat fee',
  Threshold: 'Threshold (deposit)',
};

// The label of a unit type the API sent: an unknown one is shown as it came, never dropped.
export function unitTypeLabel(unitType: string): string {
  return UNIT_TYPE_LABELS[unitType] ?? unitType;
}

export const ACTIVE_FILTERS = ['all', 'on', 'off'] as const;
export type ActiveFilter = (typeof ACTIVE_FILTERS)[number];

export const ACTIVE_FILTER_LABELS: Readonly<Record<ActiveFilter, string>> = { all: 'On or off', on: 'On', off: 'Off' };

export function isActiveFilter(value: unknown): value is ActiveFilter {
  return typeof value === 'string' && (ACTIVE_FILTERS as readonly string[]).includes(value);
}

export interface CatalogFilters {
  readonly site: Site;
  readonly active: ActiveFilter;
  readonly q: string;
  readonly category: string;
}

export const NO_CATALOG_FILTERS: CatalogFilters = { site: 'lan', active: 'all', q: '', category: '' };

export interface CatalogListItem {
  readonly id: string;
  readonly code: string;
  readonly name: string;
  readonly category: string;
  readonly unitType: string;
  readonly unitLabel: string;
  readonly price: number;
  readonly isActive: boolean;
  readonly sortOrder: number;
  // The public quote cannot do without it.
  readonly protected: boolean;
  // It came with the site: the next start would put it back, so it can only be turned off.
  readonly seeded: boolean;
  readonly canDelete: boolean;
  readonly componentCount: number;
  readonly updatedAt: string;
}

export interface CatalogList {
  readonly site: Site;
  readonly items: readonly CatalogListItem[];
  readonly categories: readonly string[];
  readonly unitTypes: readonly string[];
}

// A part of an item, or an item that has this one as a part. The quantity is of the part in the parent.
export interface CatalogPart {
  readonly itemId: string;
  readonly code: string;
  readonly name: string;
  readonly quantity: number;
  readonly isActive: boolean;
}

export interface CatalogDetail {
  readonly site: Site;
  readonly id: string;
  readonly code: string;
  readonly name: string;
  readonly description: string;
  readonly category: string;
  readonly unitType: string;
  readonly unitLabel: string;
  readonly price: number;
  readonly thresholdAmount: number | null;
  readonly materialCost: number | null;
  readonly costUnitType: string | null;
  readonly laborHours: number | null;
  readonly purchaseUrl: string | null;
  readonly isActive: boolean;
  readonly sortOrder: number;
  readonly protected: boolean;
  readonly protectedReason: string | null;
  readonly seeded: boolean;
  readonly canDelete: boolean;
  // Why this user cannot delete the item (null when they can).
  readonly deleteBlockedReason: string | null;
  readonly components: readonly CatalogPart[];
  readonly usedBy: readonly CatalogPart[];
  readonly unitTypes: readonly string[];
  readonly createdAt: string;
  // The item's version: sent back with every change, which is refused (409) when the item has changed since.
  readonly updatedAt: string;
}

const ITEM_ID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
const NIL_ID = '00000000-0000-0000-0000-000000000000';

// True for the route values that can name an item at all. Anything else is "not found" without a call: the site and the id come
// from the address bar, which anyone can type into.
export function isItemRoute(site: string, id: string): site is Site {
  return isSite(site) && ITEM_ID.test(id) && id !== NIL_ID;
}

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

function isAmount(value: unknown): value is number {
  return typeof value === 'number' && Number.isFinite(value);
}

function orNull<T>(value: unknown, is: (candidate: unknown) => candidate is T): T | null | undefined {
  return value === null ? null : is(value) ? value : undefined;
}

const isText = (value: unknown): value is string => typeof value === 'string';

function textList(value: unknown): readonly string[] | null {
  return Array.isArray(value) && value.every(isText) ? (value as string[]) : null;
}

function parseListItem(value: unknown): CatalogListItem | null {
  if (!isRecord(value)) {
    return null;
  }
  const { id, code, name, category, unitType, unitLabel, price, isActive, sortOrder, componentCount, updatedAt } = value;
  if (
    typeof id !== 'string' ||
    typeof code !== 'string' ||
    typeof name !== 'string' ||
    typeof category !== 'string' ||
    typeof unitType !== 'string' ||
    typeof unitLabel !== 'string' ||
    !isAmount(price) ||
    typeof isActive !== 'boolean' ||
    !isAmount(sortOrder) ||
    typeof value['protected'] !== 'boolean' ||
    typeof value['seeded'] !== 'boolean' ||
    typeof value['canDelete'] !== 'boolean' ||
    !isAmount(componentCount) ||
    typeof updatedAt !== 'string'
  ) {
    return null;
  }
  return {
    id,
    code,
    name,
    category,
    unitType,
    unitLabel,
    price,
    isActive,
    sortOrder,
    protected: value['protected'],
    seeded: value['seeded'],
    canDelete: value['canDelete'],
    componentCount,
    updatedAt,
  };
}

// The answers are the API's own, but they are parsed rather than cast: an answer of another shape is "unreadable", never a page
// that renders undefined.
export function parseCatalogList(body: unknown): CatalogList | null {
  if (!isRecord(body) || !isSite(body['site']) || !Array.isArray(body['items'])) {
    return null;
  }
  const categories = textList(body['categories']);
  const unitTypes = textList(body['unitTypes']);
  if (!categories || !unitTypes) {
    return null;
  }
  const items: CatalogListItem[] = [];
  for (const raw of body['items']) {
    const item = parseListItem(raw);
    if (!item) {
      return null;
    }
    items.push(item);
  }
  return { site: body['site'], items, categories, unitTypes };
}

function parsePart(value: unknown): CatalogPart | null {
  if (!isRecord(value)) {
    return null;
  }
  const { itemId, code, name, quantity, isActive } = value;
  if (typeof itemId !== 'string' || typeof code !== 'string' || typeof name !== 'string' || !isAmount(quantity) || typeof isActive !== 'boolean') {
    return null;
  }
  return { itemId, code, name, quantity, isActive };
}

function parseParts(value: unknown): readonly CatalogPart[] | null {
  if (!Array.isArray(value)) {
    return null;
  }
  const parts: CatalogPart[] = [];
  for (const raw of value) {
    const part = parsePart(raw);
    if (!part) {
      return null;
    }
    parts.push(part);
  }
  return parts;
}

export function parseCatalogDetail(body: unknown): CatalogDetail | null {
  if (!isRecord(body)) {
    return null;
  }
  const { site, id, code, name, description, category, unitType, unitLabel, price, isActive, sortOrder, createdAt, updatedAt } = body;
  const thresholdAmount = orNull(body['thresholdAmount'], isAmount);
  const materialCost = orNull(body['materialCost'], isAmount);
  const costUnitType = orNull(body['costUnitType'], isText);
  const laborHours = orNull(body['laborHours'], isAmount);
  const purchaseUrl = orNull(body['purchaseUrl'], isText);
  const protectedReason = orNull(body['protectedReason'], isText);
  const deleteBlockedReason = orNull(body['deleteBlockedReason'], isText);
  const components = parseParts(body['components']);
  const usedBy = parseParts(body['usedBy']);
  const unitTypes = textList(body['unitTypes']);
  if (
    !isSite(site) ||
    typeof id !== 'string' ||
    typeof code !== 'string' ||
    typeof name !== 'string' ||
    typeof description !== 'string' ||
    typeof category !== 'string' ||
    typeof unitType !== 'string' ||
    typeof unitLabel !== 'string' ||
    !isAmount(price) ||
    typeof isActive !== 'boolean' ||
    !isAmount(sortOrder) ||
    typeof body['protected'] !== 'boolean' ||
    typeof body['seeded'] !== 'boolean' ||
    typeof body['canDelete'] !== 'boolean' ||
    typeof createdAt !== 'string' ||
    typeof updatedAt !== 'string' ||
    thresholdAmount === undefined ||
    materialCost === undefined ||
    costUnitType === undefined ||
    laborHours === undefined ||
    purchaseUrl === undefined ||
    protectedReason === undefined ||
    deleteBlockedReason === undefined ||
    !components ||
    !usedBy ||
    !unitTypes
  ) {
    return null;
  }
  return {
    site,
    id,
    code,
    name,
    description,
    category,
    unitType,
    unitLabel,
    price,
    thresholdAmount,
    materialCost,
    costUnitType,
    laborHours,
    purchaseUrl,
    isActive,
    sortOrder,
    protected: body['protected'],
    protectedReason,
    seeded: body['seeded'],
    canDelete: body['canDelete'],
    deleteBlockedReason,
    components,
    usedBy,
    unitTypes,
    createdAt,
    updatedAt,
  };
}
