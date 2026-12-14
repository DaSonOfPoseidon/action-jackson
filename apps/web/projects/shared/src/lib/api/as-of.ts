import { chicagoWhen } from '../booking/booking-dates';

// The instant the edge writes in X-Data-As-Of: UTC, ISO 8601, `Z`, a fraction of 1 to 7 digits or none (the edge writes 7).
const AS_OF = /^(\d{4})-(\d{2})-(\d{2})T(\d{2}):(\d{2}):(\d{2})(?:\.(\d{1,7}))?Z$/;

// The instant a header value names, or null when it is not exactly that shape or not a real instant. The header is untrusted
// (a proxy in between could write anything), so a value that is not exactly the edge's form is never shown as a time.
export function parseAsOf(text: string): Date | null {
  const match = AS_OF.exec(text);
  if (!match) {
    return null;
  }
  const [year, month, day, hour, minute, second] = match.slice(1, 7).map(Number);
  const millis = Number((match[7] ?? '').padEnd(3, '0').slice(0, 3));
  const instant = new Date(0);
  instant.setUTCFullYear(year, month - 1, day);
  instant.setUTCHours(hour, minute, second, millis);
  // A date that rolled over (February 30, an hour of 24, a second of 60) is not the instant the text names.
  const same =
    year >= 1 &&
    instant.getUTCFullYear() === year &&
    instant.getUTCMonth() === month - 1 &&
    instant.getUTCDate() === day &&
    instant.getUTCHours() === hour &&
    instant.getUTCMinutes() === minute &&
    instant.getUTCSeconds() === second;
  return same ? instant : null;
}

// "Monday, November 23, 2026 at 12:00 PM Central Time": the time of a snapshot as the customer reads it, in the business's
// Chicago time (never the browser's zone, never toISOString()).
export function formatAsOf(instant: Date): string {
  const { date, time } = chicagoWhen(instant);
  return `${date} at ${time} Central Time`;
}
