// The refused offline requests as the admin API sends them. While the booking system was down the edge told a customer "we have
// your request" and kept it; when it was sent on, the API refused it for good and kept it here, for an admin to answer by hand.
//
// Everything in an answer is untrusted text: the list and detail are parsed rather than cast, and `body` (the request as the
// customer's browser sent it, which may have failed validation) is read only for strings, finite numbers and lists of strings, at
// the places the forms put them. The page shows all of it as text.

import carOptions from '@contracts/car-options.json';
import lanOptions from '@contracts/lan-options.json';
import { type Site, isSite } from '../consultations/consultation-models';

export const KIND_LABELS = { consultation: 'Consultation request', booking: 'Booking request' } as const;

// The words for a kind; one the page does not know is shown as it came, never dropped.
export function kindLabel(kind: string): string {
  return Object.hasOwn(KIND_LABELS, kind) ? KIND_LABELS[kind as keyof typeof KIND_LABELS] : kind;
}

const ID_SHAPE = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

export function isRefusalId(value: unknown): value is string {
  return typeof value === 'string' && ID_SHAPE.test(value);
}

// True for the route values that can name a refusal at all: exactly a site and a hyphenated id. Anything else is "not found"
// without a call: both come from the address bar, which anyone can type into.
export function isRefusalRoute(site: string, id: string): site is Site {
  return isSite(site) && isRefusalId(id);
}

export interface RefusalItem {
  readonly site: Site;
  readonly id: string;
  readonly kind: string;
  readonly receivedAt: string;
  readonly refusedAt: string;
  // The 4xx the API answered when the request was sent on.
  readonly status: number;
  readonly title: string;
  readonly detail: string | null;
  readonly name: string | null;
  readonly email: string | null;
  readonly phone: string | null;
}

export interface RefusalPage {
  readonly items: readonly RefusalItem[];
  // The cursor of the next page, or null on the last one.
  readonly next: string | null;
}

// The API's message for one field of the request, keyed by the field's JSON path ("customer.email").
export interface RefusalError {
  readonly path: string;
  readonly messages: readonly string[];
}

export interface RefusalDetail extends RefusalItem {
  readonly errors: readonly RefusalError[];
  // The request as it was sent: any JSON value, one string when it was not JSON, null when it could not be read.
  readonly body: unknown;
  readonly idempotencyKey: string | null;
}

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

function text(value: unknown): string | null {
  return typeof value === 'string' ? value : null;
}

// Null stands for "absent or null"; a value of another type is a different shape (unreadable).
function optionalText(value: unknown): string | null | undefined {
  if (value === null || value === undefined) {
    return null;
  }
  return typeof value === 'string' ? value : undefined;
}

function parseItem(value: unknown): RefusalItem | null {
  if (!isRecord(value)) {
    return null;
  }
  const { site, id, kind, receivedAt, refusedAt, status, title } = value;
  if (
    !isSite(site) ||
    !isRefusalId(id) ||
    typeof kind !== 'string' ||
    typeof receivedAt !== 'string' ||
    typeof refusedAt !== 'string' ||
    typeof status !== 'number' ||
    !Number.isFinite(status) ||
    typeof title !== 'string'
  ) {
    return null;
  }
  const detail = optionalText(value['detail']);
  const name = optionalText(value['name']);
  const email = optionalText(value['email']);
  const phone = optionalText(value['phone']);
  if (detail === undefined || name === undefined || email === undefined || phone === undefined) {
    return null;
  }
  return { site, id, kind, receivedAt, refusedAt, status, title, detail, name, email, phone };
}

export function parsePage(body: unknown): RefusalPage | null {
  if (!isRecord(body) || !Array.isArray(body['items'])) {
    return null;
  }
  const items: RefusalItem[] = [];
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

export function parseDetail(body: unknown): RefusalDetail | null {
  const item = parseItem(body);
  if (!item || !isRecord(body)) {
    return null;
  }
  const raw = body['errors'];
  if (!isRecord(raw)) {
    return null;
  }
  // The paths are the answer's own keys, so a key such as "__proto__" is a path like any other, never looked up.
  const errors: RefusalError[] = [];
  for (const [path, messages] of Object.entries(raw)) {
    if (!Array.isArray(messages) || !messages.every((message) => typeof message === 'string')) {
      return null;
    }
    errors.push({ path, messages: messages as string[] });
  }
  const key = optionalText(body['idempotencyKey']);
  if (key === undefined) {
    return null;
  }
  return { ...item, errors, body: body['body'] ?? null, idempotencyKey: key };
}

// What the page says for each line of a request, "label: value". Never throws, whatever the body is.
export interface RequestRow {
  readonly label: string;
  readonly value: string;
}

interface Option {
  readonly value: string;
  readonly label: string;
}

// Lookup by a Map built from the contract: a value such as "constructor" is never found through the prototype.
function labels(options: readonly Option[]): ReadonlyMap<string, string> {
  return new Map(options.map((option) => [option.value, option.label]));
}

const LAN = {
  squareFootage: labels(lanOptions.consultation.squareFootage),
  currentIssues: labels(lanOptions.consultation.currentIssues),
  services: labels(lanOptions.consultation.interestedServices),
  package: labels(lanOptions.consultation.interestedPackage),
  bookingKinds: labels(lanOptions.booking.kinds),
};
const CAR = {
  services: labels(carOptions.consultation.interestedServices),
  bookingKinds: labels(carOptions.booking.kinds),
};

function field(record: Record<string, unknown>, key: string): unknown {
  return Object.hasOwn(record, key) ? record[key] : undefined;
}

// A string with something in it, or null.
function given(value: unknown): string | null {
  return typeof value === 'string' && value.trim() !== '' ? value : null;
}

function givenList(value: unknown): string[] | null {
  if (!Array.isArray(value) || !value.every((entry) => typeof entry === 'string')) {
    return null;
  }
  const entries = (value as string[]).filter((entry) => entry.trim() !== '');
  return entries.length > 0 ? entries : null;
}

function wordsOf(map: ReadonlyMap<string, string>, value: string): string {
  return map.get(value) ?? value;
}

function vehicleLine(value: unknown): string | null {
  if (!isRecord(value)) {
    return null;
  }
  const year = field(value, 'year');
  const parts = [typeof year === 'number' && Number.isFinite(year) ? String(year) : null, given(field(value, 'make')), given(field(value, 'model')), given(field(value, 'trim'))];
  const line = parts.filter((part): part is string => part !== null).join(' ');
  return line === '' ? null : line;
}

const MONTHS = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec'];
const DATE = /^(\d{4})-(\d{2})-(\d{2})$/;
const TIME = /^(\d{2}):(\d{2})$/;

// "Nov 24, 2026, 9:00 AM Central Time" for a real date and time (the booking form's own text, "2026-11-24" and "09:00", is Chicago
// time already); what was sent, as it was, when either is not real.
function requestedTime(date: string | null, time: string | null): string | null {
  if (date === null && time === null) {
    return null;
  }
  const d = date === null ? null : DATE.exec(date);
  const t = time === null ? null : TIME.exec(time);
  if (d && t) {
    const [year, month, day] = [Number(d[1]), Number(d[2]), Number(d[3])];
    const [hour, minute] = [Number(t[1]), Number(t[2])];
    const real = new Date(Date.UTC(year, month - 1, day));
    if (real.getUTCFullYear() === year && real.getUTCMonth() === month - 1 && real.getUTCDate() === day && hour < 24 && minute < 60) {
      const clock = `${hour % 12 === 0 ? 12 : hour % 12}:${String(minute).padStart(2, '0')} ${hour < 12 ? 'AM' : 'PM'}`;
      return `${MONTHS[month - 1]} ${day}, ${year}, ${clock} Central Time`;
    }
  }
  return [date, time].filter((part): part is string => part !== null).join(' ');
}

// The lines of what the customer asked for, in the order of the form. The customer's name, email and phone are left out (the item has
// them) and so is the honeypot. A missing, blank or wrong-typed value gives no row.
export function requestRows(site: Site, kind: string, body: unknown): readonly RequestRow[] {
  if (!isRecord(body)) {
    return [];
  }
  const rows: RequestRow[] = [];
  const add = (label: string, value: string | null): void => {
    if (value !== null) {
      rows.push({ label, value });
    }
  };
  const words = (map: ReadonlyMap<string, string>, values: string[] | null): string | null => (values === null ? null : values.map((value) => wordsOf(map, value)).join(', '));

  if (kind === 'consultation' && site === 'lan') {
    const property = field(body, 'property');
    const home = isRecord(property) ? property : {};
    const size = given(field(home, 'squareFootage'));
    add('Home size', size === null ? null : wordsOf(LAN.squareFootage, size));
    add('Internet provider', given(field(home, 'isp')));
    add('Current issues', words(LAN.currentIssues, givenList(field(home, 'currentIssues'))));
    add('Services', words(LAN.services, givenList(field(body, 'interestedServices'))));
    const choice = given(field(body, 'interestedPackage'));
    add('Package', choice === null ? null : wordsOf(LAN.package, choice));
  } else if (kind === 'consultation' && site === 'car') {
    add('Vehicle', vehicleLine(field(body, 'vehicle')));
    add('Services', words(CAR.services, givenList(field(body, 'interestedServices'))));
    add('Message', given(field(body, 'message')));
  } else if (kind === 'booking') {
    add('Quote number', given(field(body, 'quoteNumber')));
    const what = given(field(body, 'kind'));
    add('What for', what === null ? null : wordsOf(site === 'lan' ? LAN.bookingKinds : CAR.bookingKinds, what));
    add('Requested time', requestedTime(given(field(body, 'date')), given(field(body, 'time'))));
    const minutes = field(body, 'durationMinutes');
    if (typeof minutes === 'number' && Number.isFinite(minutes)) {
      add('Length', `${minutes} ${minutes === 1 ? 'minute' : 'minutes'}`);
    }
    add('Notes', given(field(body, 'notes')));
  }
  return rows;
}

const QUOTE_NUMBER = /^[0-9]{8}$/;

// The quote a booking asked about, when it names one the quotes list can look for.
export function quoteNumberOf(kind: string, body: unknown): string | null {
  if (kind !== 'booking' || !isRecord(body)) {
    return null;
  }
  const number = field(body, 'quoteNumber');
  return typeof number === 'string' && QUOTE_NUMBER.test(number) ? number : null;
}
