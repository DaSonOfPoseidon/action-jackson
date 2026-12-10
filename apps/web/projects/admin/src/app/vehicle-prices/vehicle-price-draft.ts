import { type VehiclePriceDetail } from './vehicle-price-models';

// What the entry form holds while the admin types: every field as text, as an input has it. The body sent to the API is made from it
// by `priceBody`, which reads a number only to say it is not one (the API says the rest: the range, the order of the years, the
// decimals, the rules).

export interface PriceDraft {
  readonly make: string;
  readonly model: string;
  readonly yearFrom: string;
  readonly yearTo: string;
  // The service's value from the contract; empty until one is chosen.
  readonly service: string;
  readonly laborHours: string;
  // Minutes, signed, as typed; empty is none.
  readonly installMinutesAdjust: string;
}

export const PRICE_DRAFT_FIELDS = ['make', 'model', 'yearFrom', 'yearTo', 'service', 'laborHours', 'installMinutesAdjust'] as const;
export type PriceField = (typeof PRICE_DRAFT_FIELDS)[number];

export function emptyDraft(): PriceDraft {
  return { make: '', model: '', yearFrom: '', yearTo: '', service: '', laborHours: '', installMinutesAdjust: '' };
}

export function draftFromDetail(detail: VehiclePriceDetail): PriceDraft {
  return {
    make: detail.make,
    model: detail.model,
    yearFrom: String(detail.yearFrom),
    yearTo: String(detail.yearTo),
    service: detail.service,
    laborHours: String(detail.laborHours),
    installMinutesAdjust: String(detail.installMinutesAdjust),
  };
}

// A key that tells whether a draft is the one it was loaded as.
export function draftKey(draft: PriceDraft): string {
  return JSON.stringify(draft);
}

// ---- the parts list ----

export interface PartDraft {
  readonly catalogItemId: string;
  readonly code: string;
  readonly name: string;
  // As typed.
  readonly quantity: string;
}

export function partsFromDetail(detail: VehiclePriceDetail): readonly PartDraft[] {
  return detail.parts.map((part) => ({ catalogItemId: part.catalogItemId, code: part.code, name: part.name, quantity: String(part.quantity) }));
}

export function partsKey(parts: readonly PartDraft[]): string {
  return JSON.stringify(parts.map((part) => [part.catalogItemId, part.quantity.trim()]));
}

// ---- the body ----

export type PriceBody =
  | { readonly kind: 'ok'; readonly body: Readonly<Record<string, unknown>> }
  | {
      readonly kind: 'invalid';
      readonly errors: Readonly<Partial<Record<PriceField, string>>>;
      // By the part's catalog item id.
      readonly partErrors: Readonly<Record<string, string>>;
    };

const DECIMAL = /^-?\d+(\.\d+)?$/;
const WHOLE = /^-?\d+$/;

// A number as typed: an empty text is none, anything that is not a plain number is said (the API would refuse it too, but a text
// is not a number it can read).
function readNumber(text: string, whole: boolean, example: string): { readonly value: number | null } | { readonly error: string } {
  const trimmed = text.trim();
  if (trimmed === '') {
    return { value: null };
  }
  return (whole ? WHOLE : DECIMAL).test(trimmed) ? { value: Number(trimmed) } : { error: whole ? 'Enter a whole number.' : `Enter a number, like ${example}.` };
}

// The whole entry: every field and the whole parts list, in the order shown. A new entry sends no version; an edit sends the one the
// admin saw. Nothing is checked beyond "is this a number": empty hours are 0 (the API refuses an entry that charges nothing), and an
// empty year goes as none, for the API to refuse in its words.
export function priceBody(draft: PriceDraft, parts: readonly PartDraft[], mode: { readonly kind: 'new' } | { readonly kind: 'edit'; readonly expectedUpdatedAt: string }): PriceBody {
  const errors: Partial<Record<PriceField, string>> = {};
  const numbers: Partial<Record<PriceField, number | null>> = {};
  for (const [field, whole, example] of [
    ['yearFrom', true, ''],
    ['yearTo', true, ''],
    ['laborHours', false, '2.5'],
    ['installMinutesAdjust', true, ''],
  ] as const) {
    const read = readNumber(draft[field], whole, example);
    if ('error' in read) {
      errors[field] = read.error;
    } else {
      numbers[field] = read.value;
    }
  }
  const partErrors: Record<string, string> = {};
  const lines: { catalogItemId: string; quantity: number }[] = [];
  for (const part of parts) {
    const read = readNumber(part.quantity, false, '2');
    if ('error' in read) {
      partErrors[part.catalogItemId] = read.error;
    } else if (read.value === null) {
      partErrors[part.catalogItemId] = 'The quantity is required.';
    } else {
      lines.push({ catalogItemId: part.catalogItemId, quantity: read.value });
    }
  }
  if (Object.keys(errors).length > 0 || Object.keys(partErrors).length > 0) {
    return { kind: 'invalid', errors, partErrors };
  }
  const body: Record<string, unknown> = {
    make: draft.make.trim(),
    model: draft.model.trim(),
    yearFrom: numbers['yearFrom'],
    yearTo: numbers['yearTo'],
    service: draft.service,
    laborHours: numbers['laborHours'] ?? 0,
    installMinutesAdjust: numbers['installMinutesAdjust'] ?? 0,
    parts: lines,
  };
  if (mode.kind === 'edit') {
    body['expectedUpdatedAt'] = mode.expectedUpdatedAt;
  }
  return { kind: 'ok', body };
}
