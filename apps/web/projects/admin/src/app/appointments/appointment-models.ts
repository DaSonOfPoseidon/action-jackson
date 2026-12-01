// The appointments as the admin API sends them. The page keeps no rules of its own about which status may follow which, or
// which statuses may be given a new time: every detail carries `allowedStatuses` and `rescheduleStatuses`, computed by the
// API's workflow, and the page offers exactly those. The names are the API's enum names (the same spelling the database
// stores); the labels are only how the page says them. Every day and time here is the business's: Chicago time, wherever
// the admin is looking from, and a day is never found with `toISOString()` (that is the UTC day).

import { type Site, isSite } from '../consultations/consultation-models';

export const APPOINTMENT_STATUSES = ['Scheduled', 'Confirmed', 'InProgress', 'Completed', 'Cancelled', 'NoShow', 'NeedsReview'] as const;
export type AppointmentStatus = (typeof APPOINTMENT_STATUSES)[number];

export const APPOINTMENT_STATUS_LABELS: Readonly<Record<AppointmentStatus, string>> = {
  Scheduled: 'Scheduled',
  Confirmed: 'Confirmed',
  InProgress: 'In progress',
  Completed: 'Completed',
  Cancelled: 'Cancelled',
  NoShow: 'No show',
  NeedsReview: 'Needs review',
};

export const NOTES_MAX = 4000;

// The list endpoint takes at most this many days from the first to the last date (62 after the first).
export const MAX_RANGE_DAYS = 62;

export function isAppointmentStatus(value: unknown): value is AppointmentStatus {
  return typeof value === 'string' && (APPOINTMENT_STATUSES as readonly string[]).includes(value);
}

// The label of a status the API sent: an unknown one is shown as it came, never dropped.
export function appointmentStatusLabel(status: string): string {
  return isAppointmentStatus(status) ? APPOINTMENT_STATUS_LABELS[status] : status;
}

export interface AppointmentItem {
  readonly site: Site;
  readonly id: string;
  readonly kind: string;
  readonly startsAt: string;
  readonly endsAt: string;
  readonly status: AppointmentStatus;
  readonly customerName: string;
  readonly customerEmail: string;
  readonly quoteNumber: string | null;
}

export interface AppointmentList {
  readonly items: readonly AppointmentItem[];
  // True when more appointments matched than the list holds.
  readonly truncated: boolean;
}

export interface HistoryRow {
  readonly at: string;
  readonly actor: string;
  readonly fromStatus: string | null;
  readonly toStatus: string;
  readonly fromStartsAt: string | null;
  readonly toStartsAt: string | null;
}

export interface AppointmentCustomer {
  readonly name: string;
  readonly email: string;
  readonly phone: string | null;
  readonly addressLines: readonly string[];
}

export interface AppointmentDetail {
  readonly site: Site;
  readonly id: string;
  readonly kind: string;
  readonly kindLabel: string;
  readonly startsAt: string;
  readonly endsAt: string;
  readonly durationMinutes: number;
  readonly status: AppointmentStatus;
  readonly notes: string | null;
  readonly quoteNumber: string | null;
  readonly customer: AppointmentCustomer;
  readonly createdAt: string;
  readonly updatedAt: string;
  readonly history: readonly HistoryRow[];
  readonly allowedStatuses: readonly AppointmentStatus[];
  // The statuses that may be given a new time (the API's rule): the reschedule form is offered while the chosen status is one.
  readonly rescheduleStatuses: readonly AppointmentStatus[];
}

// The open starts of one Chicago date, as "HH:mm".
export interface OpenStarts {
  readonly date: string;
  readonly starts: readonly string[];
}

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

function text(value: unknown): string | null {
  return typeof value === 'string' ? value : null;
}

function textList(value: unknown): string[] | null {
  return Array.isArray(value) && value.every((entry) => typeof entry === 'string') ? (value as string[]) : null;
}

function statusList(value: unknown): AppointmentStatus[] | null {
  return Array.isArray(value) && value.every(isAppointmentStatus) ? (value as AppointmentStatus[]) : null;
}

function parseItem(value: unknown): AppointmentItem | null {
  if (!isRecord(value)) {
    return null;
  }
  const { site, id, kind, startsAt, endsAt, status, customerName, customerEmail } = value;
  if (
    !isSite(site) ||
    !isAppointmentStatus(status) ||
    typeof id !== 'string' ||
    typeof kind !== 'string' ||
    typeof startsAt !== 'string' ||
    typeof endsAt !== 'string' ||
    typeof customerName !== 'string' ||
    typeof customerEmail !== 'string'
  ) {
    return null;
  }
  return { site, id, kind, startsAt, endsAt, status, customerName, customerEmail, quoteNumber: text(value['quoteNumber']) };
}

// The answers are the API's own, but they are parsed rather than cast: an answer of another shape is "unreadable", never a
// page that renders undefined.
export function parseAppointmentList(body: unknown): AppointmentList | null {
  if (!isRecord(body) || !Array.isArray(body['items']) || typeof body['truncated'] !== 'boolean') {
    return null;
  }
  const items: AppointmentItem[] = [];
  for (const raw of body['items']) {
    const item = parseItem(raw);
    if (!item) {
      return null;
    }
    items.push(item);
  }
  return { items, truncated: body['truncated'] };
}

function parseHistory(value: unknown): HistoryRow | null {
  if (!isRecord(value)) {
    return null;
  }
  const { at, actor, toStatus } = value;
  if (typeof at !== 'string' || typeof actor !== 'string' || typeof toStatus !== 'string') {
    return null;
  }
  return {
    at,
    actor,
    fromStatus: text(value['fromStatus']),
    toStatus,
    fromStartsAt: text(value['fromStartsAt']),
    toStartsAt: text(value['toStartsAt']),
  };
}

export function parseAppointmentDetail(body: unknown): AppointmentDetail | null {
  if (!isRecord(body)) {
    return null;
  }
  const { site, id, kind, kindLabel, startsAt, endsAt, durationMinutes, status, createdAt, updatedAt, customer, history } = body;
  const allowed = statusList(body['allowedStatuses']);
  const reschedulable = statusList(body['rescheduleStatuses']);
  if (
    !isSite(site) ||
    !isAppointmentStatus(status) ||
    typeof id !== 'string' ||
    typeof kind !== 'string' ||
    typeof kindLabel !== 'string' ||
    typeof startsAt !== 'string' ||
    typeof endsAt !== 'string' ||
    typeof durationMinutes !== 'number' ||
    typeof createdAt !== 'string' ||
    typeof updatedAt !== 'string' ||
    !isRecord(customer) ||
    typeof customer['name'] !== 'string' ||
    typeof customer['email'] !== 'string' ||
    !Array.isArray(history) ||
    !allowed ||
    !reschedulable
  ) {
    return null;
  }
  const addressLines = textList(customer['addressLines']);
  if (!addressLines) {
    return null;
  }
  const rows: HistoryRow[] = [];
  for (const raw of history) {
    const row = parseHistory(raw);
    if (!row) {
      return null;
    }
    rows.push(row);
  }
  return {
    site,
    id,
    kind,
    kindLabel,
    startsAt,
    endsAt,
    durationMinutes,
    status,
    notes: text(body['notes']),
    quoteNumber: text(body['quoteNumber']),
    customer: { name: customer['name'], email: customer['email'], phone: text(customer['phone']), addressLines },
    createdAt,
    updatedAt,
    history: rows,
    allowedStatuses: allowed,
    rescheduleStatuses: reschedulable,
  };
}

export function parseOpenStarts(body: unknown): OpenStarts | null {
  if (!isRecord(body) || typeof body['date'] !== 'string') {
    return null;
  }
  const starts = textList(body['starts']);
  return starts ? { date: body['date'], starts } : null;
}

// ---- Chicago days and times ----

export const BUSINESS_ZONE = 'America/Chicago';

const PARTS = new Intl.DateTimeFormat('en-US', {
  timeZone: BUSINESS_ZONE,
  year: 'numeric',
  month: '2-digit',
  day: '2-digit',
  hour: '2-digit',
  minute: '2-digit',
  hourCycle: 'h23',
});
const TIME = new Intl.DateTimeFormat('en-US', { timeZone: BUSINESS_ZONE, hour: 'numeric', minute: '2-digit' });
const WHEN = new Intl.DateTimeFormat('en-US', { timeZone: BUSINESS_ZONE, weekday: 'short', day: 'numeric', month: 'short', year: 'numeric', hour: 'numeric', minute: '2-digit' });
// A date with no time is formatted as UTC: it is a calendar day, which has no zone.
const DAY_HEADING = new Intl.DateTimeFormat('en-US', { timeZone: 'UTC', weekday: 'short', month: 'short', day: 'numeric' });
const DAY_LONG = new Intl.DateTimeFormat('en-US', { timeZone: 'UTC', month: 'short', day: 'numeric', year: 'numeric' });
const DAY_SHORT = new Intl.DateTimeFormat('en-US', { timeZone: 'UTC', month: 'short', day: 'numeric' });

const DAY_SHAPE = /^(\d{4})-(\d{2})-(\d{2})$/;

// True for a real calendar day written YYYY-MM-DD.
export function isDay(value: unknown): value is string {
  if (typeof value !== 'string') {
    return false;
  }
  const match = DAY_SHAPE.exec(value);
  if (!match) {
    return false;
  }
  const date = new Date(Date.UTC(Number(match[1]), Number(match[2]) - 1, Number(match[3])));
  return date.toISOString().slice(0, 10) === value;
}

function parts(at: Date): { day: string; time: string } | null {
  if (Number.isNaN(at.getTime())) {
    return null;
  }
  const found: Record<string, string> = {};
  for (const part of PARTS.formatToParts(at)) {
    found[part.type] = part.value;
  }
  return { day: `${found['year']}-${found['month']}-${found['day']}`, time: `${found['hour']}:${found['minute']}` };
}

// The Chicago calendar day (YYYY-MM-DD) of an instant. An unreadable instant gives an empty text.
export function chicagoDay(iso: string): string {
  return parts(new Date(iso))?.day ?? '';
}

// The Chicago clock time (HH:mm, 24 hours) of an instant.
export function chicagoClock(iso: string): string {
  return parts(new Date(iso))?.time ?? '';
}

// Today in Chicago.
export function todayInChicago(now: Date = new Date()): string {
  return parts(now)?.day ?? '';
}

// A calendar day moved by whole days. Day arithmetic is done on the calendar day alone, so a clock change never shifts it.
export function addDays(day: string, days: number): string {
  const match = DAY_SHAPE.exec(day);
  if (!match) {
    return day;
  }
  return new Date(Date.UTC(Number(match[1]), Number(match[2]) - 1, Number(match[3]) + days)).toISOString().slice(0, 10);
}

// The Monday on or before a day (a Chicago week runs Monday to Sunday).
export function mondayOf(day: string): string {
  const match = DAY_SHAPE.exec(day);
  if (!match) {
    return day;
  }
  const weekday = new Date(Date.UTC(Number(match[1]), Number(match[2]) - 1, Number(match[3]))).getUTCDay();
  return addDays(day, -((weekday + 6) % 7));
}

// The seven days of the week that holds `day`, Monday first.
export function weekDays(day: string): readonly string[] {
  const monday = mondayOf(day);
  return Array.from({ length: 7 }, (_, index) => addDays(monday, index));
}

// "Mon, Nov 30".
export function dayHeading(day: string): string {
  return isDay(day) ? DAY_HEADING.format(new Date(`${day}T00:00:00Z`)) : day;
}

// "Nov 30, 2026".
export function dayLong(day: string): string {
  return isDay(day) ? DAY_LONG.format(new Date(`${day}T00:00:00Z`)) : day;
}

// "Nov 30 – Dec 6, 2026", or "Nov 30, 2026" for one day.
export function rangeText(from: string, to: string): string {
  if (!isDay(from) || !isDay(to)) {
    return '';
  }
  if (from === to) {
    return dayLong(from);
  }
  const first = DAY_SHORT.format(new Date(`${from}T00:00:00Z`));
  return from.slice(0, 4) === to.slice(0, 4) ? `${first} – ${dayLong(to)}` : `${dayLong(from)} – ${dayLong(to)}`;
}

// "9:00 AM", in Chicago time.
export function formatTime(iso: string): string {
  const at = new Date(iso);
  return Number.isNaN(at.getTime()) ? iso : TIME.format(at);
}

// "Mon, Nov 30, 2026, 9:00 AM", in Chicago time.
export function formatWhen(iso: string): string {
  const at = new Date(iso);
  return Number.isNaN(at.getTime()) ? iso : WHEN.format(at);
}

// "9:00 AM" for a clock time written HH:mm.
export function clockLabel(clock: string): string {
  const match = /^(\d{2}):(\d{2})$/.exec(clock);
  if (!match) {
    return clock;
  }
  const hours = Number(match[1]);
  const suffix = hours >= 12 ? 'PM' : 'AM';
  return `${hours % 12 === 0 ? 12 : hours % 12}:${match[2]} ${suffix}`;
}

export interface DayGroup<T> {
  readonly day: string;
  readonly items: readonly T[];
}

// The items of a list grouped by the Chicago day they start on, in the order given (the API sorts by start). Only the days that
// have an item are returned.
export function groupByDay<T extends { readonly startsAt: string }>(items: readonly T[]): readonly DayGroup<T>[] {
  const groups: { day: string; items: T[] }[] = [];
  for (const item of items) {
    const day = chicagoDay(item.startsAt);
    const last = groups[groups.length - 1];
    if (last && last.day === day) {
      last.items.push(item);
    } else {
      groups.push({ day, items: [item] });
    }
  }
  return groups;
}

// The seven columns of a week: each day of it with its appointments (maybe none), in start order.
export function weekColumns<T extends { readonly startsAt: string }>(items: readonly T[], first: string): readonly DayGroup<T>[] {
  const byDay = new Map<string, T[]>();
  for (const item of items) {
    const day = chicagoDay(item.startsAt);
    byDay.set(day, [...(byDay.get(day) ?? []), item]);
  }
  return weekDays(first).map((day) => ({ day, items: byDay.get(day) ?? [] }));
}
