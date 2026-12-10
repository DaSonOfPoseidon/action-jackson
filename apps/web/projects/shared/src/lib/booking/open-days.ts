import { chicagoWhen, isDay } from './booking-dates';

// What the booking pages read of the API's answers, which are untrusted input: the open days of GET /availability and the
// instants of a 201.

// One open day: its date and its start times ("HH:mm", Chicago time).
export interface OpenDay {
  readonly date: string;
  readonly starts: readonly string[];
}

const TIME = /^\d{2}:\d{2}$/;
// An instant with its offset, as the API writes it (2026-11-30T09:00:00-06:00).
const INSTANT = /^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}(?::\d{2}(?:\.\d+)?)?(?:Z|[+-]\d{2}:\d{2})$/;

// Whether the text is a time of day in the shape the API writes it: "HH:mm", 00:00 to 23:59.
export function isTime(text: string): boolean {
  const match = TIME.test(text) ? text.split(':').map(Number) : null;
  return match !== null && match[0] < 24 && match[1] < 60;
}

// The days of an availability answer that are a real date with a list of times, and in each the times that are "HH:mm". A day
// with no time left is dropped: nothing can be chosen on it.
export function parseOpenDays(body: unknown): OpenDay[] {
  const days = (body as { days?: unknown } | null)?.days;
  if (!Array.isArray(days)) {
    return [];
  }
  const open: OpenDay[] = [];
  for (const day of days as unknown[]) {
    const item = day as { date?: unknown; starts?: unknown } | null;
    if (typeof item?.date !== 'string' || !isDay(item.date) || !Array.isArray(item.starts)) {
      continue;
    }
    const starts = (item.starts as unknown[]).filter((start): start is string => typeof start === 'string' && isTime(start));
    if (starts.length > 0) {
      open.push({ date: item.date, starts });
    }
  }
  return open;
}

// "2026-11-30T09:00:00-06:00" as a Chicago day and time, or null when it is not an instant.
export function instantWhen(value: unknown): { date: string; time: string } | null {
  if (typeof value !== 'string' || !INSTANT.test(value)) {
    return null;
  }
  const instant = new Date(value);
  return Number.isNaN(instant.getTime()) ? null : chicagoWhen(instant);
}
