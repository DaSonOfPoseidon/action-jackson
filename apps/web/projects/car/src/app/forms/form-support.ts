import { computed, signal } from '@angular/core';
import { type ApiProblem, type FormStatusError, type FormStatusState, SOCIALS, isOffline, mapFieldErrors } from '@aj/shared';
import { MESSAGES } from '../data/form-copy';

// What the two car forms share: where an API error can land, what each field shows, and how a failure is told.

// The email address the page offers beside a failure and while the page is not yet running.
export const CONTACT_EMAIL = SOCIALS.find((social) => social.key === 'email')!;

export const CURRENCY = new Intl.NumberFormat('en-US', { style: 'currency', currency: 'USD' });

export const isNumber = (value: unknown): value is number => typeof value === 'number' && Number.isFinite(value);

// POST /api/car/consultations and /api/car/quotes answer with a number of eight digits.
export const DOCUMENT_NUMBER = /^\d{8}$/;

// The quote form's live price is asked for this long after the last change.
export const PRICE_DEBOUNCE_MS = 500;

// A year in its text: four digits. Null when it is not that shape (the contract's range is checked by the caller).
export function parseYear(text: string): number | null {
  const trimmed = text.trim();
  return /^\d{4}$/.test(trimmed) ? Number(trimmed) : null;
}

// The API takes a vehicle year up to next year by Chicago's clock (the business's zone), so the page asks the same clock, never the
// browser's own zone: at 23:30 on 31 December in Chicago a browser in UTC is already in the next year.
const CHICAGO_YEAR = new Intl.DateTimeFormat('en-US', { timeZone: 'America/Chicago', year: 'numeric' });

export function newestVehicleYear(now: Date = new Date()): number {
  return Number(CHICAGO_YEAR.format(now)) + 1;
}

// A length the API answered in minutes, as words: "3 hours", "1 hour", "2 hours 30 minutes". Formatting only: the number is the API's.
export function durationWords(minutes: number): string {
  const hours = Math.floor(minutes / 60);
  const rest = minutes % 60;
  const part = (count: number, unit: string): string => `${count} ${unit}${count === 1 ? '' : 's'}`;
  if (hours === 0) {
    return part(rest, 'minute');
  }
  return rest === 0 ? part(hours, 'hour') : `${part(hours, 'hour')} ${part(rest, 'minute')}`;
}

// One place on the page an API error path can land: the JSON path the API uses, the id of the control to focus, the label,
// and the form's own state for it (client checks, touched).
export interface FieldInfo {
  readonly path: string;
  readonly id: string;
  readonly label: string;
  readonly state: () => { readonly errors: () => readonly { readonly message?: string }[]; readonly touched: () => boolean };
}

// The messages each field shows, and the API's last 400. A field shows its own client checks (once it was left, or a submit
// was tried), else what the API said about it, else what the page learned from a call of its own (`learned`); an edit makes the
// API's words out of date.
export class FormErrors {
  // Set once a submit was tried: from then on every field shows its client error, not only the ones already left.
  private readonly attempted = signal(false);
  // The API's messages by field path, from its last 400.
  private readonly server = signal<Readonly<Record<string, readonly string[]>>>({});
  // The fields edited since the request went out: the API judged their old values, so its errors for them are dropped.
  private readonly editedWhileSending = new Set<string>();

  readonly messages = computed(() => {
    const shown: Record<string, readonly string[]> = {};
    const attempted = this.attempted();
    const server = this.server();
    const learned = this.learned();
    for (const field of this.fields) {
      const state = field.state();
      const client = attempted || state.touched() ? state.errors().flatMap((error) => (error.message ? [error.message] : [])) : [];
      const list = client.length > 0 ? client : (server[field.path] ?? learned[field.path] ?? []);
      if (list.length > 0) {
        shown[field.path] = list;
      }
    }
    return shown;
  });

  // `learned` gives the messages the page got from a call of its own (the booking page's length call), by field path. It is read
  // inside `messages`, so it must come from state the page keeps with the request it answers: it is never cleared by an edit.
  constructor(
    private readonly fields: readonly FieldInfo[],
    private readonly sending: () => boolean,
    private readonly learned: () => Readonly<Record<string, readonly string[]>> = () => ({}),
  ) {}

  text(path: string): string {
    return this.messages()[path]?.join(' ') ?? '';
  }

  invalid(path: string): 'true' | null {
    return this.messages()[path] ? 'true' : null;
  }

  // The hint and the error message of a control, for aria-describedby; null when there is neither.
  describedBy(path: string, errorId: string, hintId?: string): string | null {
    const ids = [hintId, this.messages()[path] ? errorId : undefined].filter((id): id is string => !!id);
    return ids.length > 0 ? ids.join(' ') : null;
  }

  // An edit makes what the API said about the field out of date. While a request is out, the answer is not here yet: the
  // field is noted, and its error is dropped when the answer comes.
  clear(path: string): void {
    if (this.sending()) {
      this.editedWhileSending.add(path);
    }
    if (this.server()[path]) {
      this.server.update(({ [path]: _gone, ...rest }) => rest);
    }
  }

  // The summary entries of the fields that show a message, in the order of the page.
  summary(): FormStatusError[] {
    const shown = this.messages();
    return this.fields.flatMap((field) => (shown[field.path] ? [{ fieldId: field.id, label: field.label, message: shown[field.path][0] }] : []));
  }

  // A submit was tried: every client error shows from now on.
  tried(): void {
    this.attempted.set(true);
  }

  // A request goes out: the API's old words go, and edits are counted from here.
  sent(): void {
    this.server.set({});
    this.editedWhileSending.clear();
  }

  // What went wrong, said once: field errors on the fields, a limit or an outage as a notice, the rest as a generic one.
  // Everything the visitor typed stays, and they can send again.
  statusFor(problem: ApiProblem): FormStatusState {
    if (problem.status === 400 && problem.errors) {
      const sorted = mapFieldErrors(problem.errors, this.fields.map((field) => field.path), MESSAGES.otherError);
      if (Object.keys(sorted.byField).length > 0 || sorted.other.length > 0) {
        // A field the visitor corrected while the request was out keeps no error: it was about the value they replaced.
        const byField = Object.fromEntries(Object.entries(sorted.byField).filter(([path]) => !this.editedWhileSending.has(path)));
        this.server.set(byField);
        if (Object.keys(byField).length === 0 && sorted.other.length === 0) {
          return { kind: 'idle' };
        }
        return { kind: 'invalid', errors: this.summary(), other: sorted.other };
      }
    }
    if (problem.status === 429) {
      return { kind: 'rate-limited', detail: problem.detail, retryAfter: problem.retryAfter };
    }
    return isOffline(problem) ? { kind: 'offline' } : { kind: 'failed' };
  }
}
