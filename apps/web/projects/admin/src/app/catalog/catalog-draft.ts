import { type CatalogDetail } from './catalog-models';

// What the item form holds while the admin types: every field as text, as an input has it. The body sent to the API is made from it
// by `itemBody`, which reads a number only to say it is not one (the API says the rest: the range, the decimals, the rules).

export interface ItemDraft {
  // Only a new item has a code; an existing item's is shown and never sent as a change.
  readonly code: string;
  readonly name: string;
  readonly description: string;
  readonly category: string;
  readonly unitType: string;
  readonly unitLabel: string;
  readonly price: string;
  readonly thresholdAmount: string;
  readonly materialCost: string;
  // An empty text is none.
  readonly costUnitType: string;
  readonly laborHours: string;
  readonly purchaseUrl: string;
  readonly sortOrder: string;
}

export const ITEM_FIELDS = [
  'code',
  'name',
  'description',
  'category',
  'unitType',
  'unitLabel',
  'price',
  'thresholdAmount',
  'materialCost',
  'costUnitType',
  'laborHours',
  'purchaseUrl',
  'sortOrder',
] as const;
export type ItemField = (typeof ITEM_FIELDS)[number];

export function emptyDraft(): ItemDraft {
  return {
    code: '',
    name: '',
    description: '',
    category: '',
    unitType: 'PerUnit',
    unitLabel: '',
    price: '',
    thresholdAmount: '',
    materialCost: '',
    costUnitType: '',
    laborHours: '',
    purchaseUrl: '',
    sortOrder: '0',
  };
}

const say = (value: number | null): string => (value === null ? '' : String(value));

export function draftFromDetail(detail: CatalogDetail): ItemDraft {
  return {
    code: detail.code,
    name: detail.name,
    description: detail.description,
    category: detail.category,
    unitType: detail.unitType,
    unitLabel: detail.unitLabel,
    price: String(detail.price),
    thresholdAmount: say(detail.thresholdAmount),
    materialCost: say(detail.materialCost),
    costUnitType: detail.costUnitType ?? '',
    laborHours: say(detail.laborHours),
    purchaseUrl: detail.purchaseUrl ?? '',
    sortOrder: String(detail.sortOrder),
  };
}

// A key that tells whether a draft is the one it was loaded as.
export function draftKey(draft: ItemDraft): string {
  return JSON.stringify(draft);
}

export type DraftBody =
  | { readonly kind: 'ok'; readonly body: Readonly<Record<string, unknown>> }
  | { readonly kind: 'invalid'; readonly errors: Readonly<Partial<Record<ItemField, string>>> };

const DECIMAL = /^-?\d+(\.\d+)?$/;
const WHOLE = /^-?\d+$/;
const NOT_A_NUMBER = 'Enter a number, like 12.50.';

// A number as typed: an empty text is none, anything that is not a plain number is said (the API would refuse it too, but a text
// is not a number it can read).
function readNumber(text: string, whole = false): { readonly value: number | null } | { readonly error: string } {
  const trimmed = text.trim();
  if (trimmed === '') {
    return { value: null };
  }
  return (whole ? WHOLE : DECIMAL).test(trimmed) ? { value: Number(trimmed) } : { error: whole ? 'Enter a whole number.' : NOT_A_NUMBER };
}

// The body of a create (`code` is sent) or of an edit (`expectedUpdatedAt` is the version the admin saw, and no code goes).
export function itemBody(draft: ItemDraft, mode: { readonly kind: 'new' } | { readonly kind: 'edit'; readonly expectedUpdatedAt: string }): DraftBody {
  const errors: Partial<Record<ItemField, string>> = {};
  const numbers: Partial<Record<ItemField, number | null>> = {};
  for (const [field, whole] of [
    ['price', false],
    ['thresholdAmount', false],
    ['materialCost', false],
    ['laborHours', false],
    ['sortOrder', true],
  ] as const) {
    // A threshold amount is read only for a threshold item: for any other it is not sent at all.
    if (field === 'thresholdAmount' && draft.unitType !== 'Threshold') {
      numbers[field] = null;
      continue;
    }
    const read = readNumber(draft[field], whole);
    if ('error' in read) {
      errors[field] = read.error;
    } else {
      numbers[field] = read.value;
    }
  }
  if (Object.keys(errors).length > 0) {
    return { kind: 'invalid', errors };
  }
  const body: Record<string, unknown> = {
    name: draft.name,
    description: draft.description,
    category: draft.category,
    unitType: draft.unitType,
    unitLabel: draft.unitLabel,
    price: numbers['price'],
    thresholdAmount: numbers['thresholdAmount'],
    materialCost: numbers['materialCost'],
    costUnitType: draft.costUnitType === '' ? null : draft.costUnitType,
    laborHours: numbers['laborHours'],
    purchaseUrl: draft.purchaseUrl.trim() === '' ? null : draft.purchaseUrl,
    sortOrder: numbers['sortOrder'],
  };
  if (mode.kind === 'new') {
    body['code'] = draft.code;
  } else {
    body['expectedUpdatedAt'] = mode.expectedUpdatedAt;
  }
  return { kind: 'ok', body };
}

// ---- the parts list ----

export interface PartDraft {
  readonly itemId: string;
  readonly code: string;
  readonly name: string;
  // As typed.
  readonly quantity: string;
}

export function partsFromDetail(detail: CatalogDetail): readonly PartDraft[] {
  return detail.components.map((part) => ({ itemId: part.itemId, code: part.code, name: part.name, quantity: String(part.quantity) }));
}

export function partsKey(parts: readonly PartDraft[]): string {
  return JSON.stringify(parts.map((part) => [part.itemId, part.quantity.trim()]));
}

export type PartsBody =
  | { readonly kind: 'ok'; readonly body: Readonly<Record<string, unknown>> }
  | { readonly kind: 'invalid'; readonly errors: readonly string[] };

// The whole list, in the order shown. A quantity that is not a number is said with its part's code.
export function partsBody(parts: readonly PartDraft[], expectedUpdatedAt: string): PartsBody {
  const errors: string[] = [];
  const components: { componentId: string; quantity: number }[] = [];
  for (const part of parts) {
    const read = readNumber(part.quantity);
    if ('error' in read || read.value === null) {
      errors.push(`${part.code}: ${'error' in read ? read.error : 'The quantity is required.'}`);
    } else {
      components.push({ componentId: part.itemId, quantity: read.value });
    }
  }
  return errors.length > 0 ? { kind: 'invalid', errors } : { kind: 'ok', body: { components, expectedUpdatedAt } };
}
