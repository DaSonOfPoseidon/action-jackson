// A site's opening hours as the admin API sends them: one rule for each open day (a day with no rule is closed), the
// blackout dates from today on, and the version of the rules. The page keeps no rules of its own: what is open and what
// is allowed is the API's; the page only shapes the form (a row for each day) and refuses what could never be sent.

export const OPENING_STEP_MIN = 15;
export const OPENING_STEP_MAX = 240;
export const REASON_MAX = 200;

// The API's own sentence for a set with no open day, said here too so the page can refuse to send one.
export const EMPTY_SET_SENTENCE = 'Keep at least one open day: close a day with a blackout date instead.';

// The days in the order the editor shows them (Monday first); `dayOfWeek` is the API's 0 (Sunday) to 6.
export const DAYS: readonly { readonly dayOfWeek: number; readonly label: string }[] = [
  { dayOfWeek: 1, label: 'Monday' },
  { dayOfWeek: 2, label: 'Tuesday' },
  { dayOfWeek: 3, label: 'Wednesday' },
  { dayOfWeek: 4, label: 'Thursday' },
  { dayOfWeek: 5, label: 'Friday' },
  { dayOfWeek: 6, label: 'Saturday' },
  { dayOfWeek: 0, label: 'Sunday' },
];

export interface OpeningRule {
  readonly dayOfWeek: number;
  readonly opens: string;
  readonly closes: string;
  readonly slotMinutes: number;
}

export interface Blackout {
  readonly date: string;
  readonly reason: string;
}

export interface Availability {
  readonly site: string;
  readonly rules: readonly OpeningRule[];
  readonly blackouts: readonly Blackout[];
  readonly version: string;
}

// One row of the editor: the checkbox and the three fields it shows. A closed day keeps what was typed, so opening it again
// brings the times back.
export interface DayDraft {
  readonly dayOfWeek: number;
  readonly open: boolean;
  readonly opens: string;
  readonly closes: string;
  readonly slotMinutes: string;
}

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

function parseRule(value: unknown): OpeningRule | null {
  if (!isRecord(value)) {
    return null;
  }
  const { dayOfWeek, opens, closes, slotMinutes } = value;
  if (typeof dayOfWeek !== 'number' || typeof opens !== 'string' || typeof closes !== 'string' || typeof slotMinutes !== 'number') {
    return null;
  }
  return { dayOfWeek, opens, closes, slotMinutes };
}

function parseBlackout(value: unknown): Blackout | null {
  if (!isRecord(value) || typeof value['date'] !== 'string' || typeof value['reason'] !== 'string') {
    return null;
  }
  return { date: value['date'], reason: value['reason'] };
}

export function parseAvailability(body: unknown): Availability | null {
  if (!isRecord(body) || typeof body['site'] !== 'string' || typeof body['version'] !== 'string') {
    return null;
  }
  const { rules: rawRules, blackouts: rawBlackouts } = body;
  if (!Array.isArray(rawRules) || !Array.isArray(rawBlackouts)) {
    return null;
  }
  const rules: OpeningRule[] = [];
  for (const raw of rawRules) {
    const rule = parseRule(raw);
    if (!rule) {
      return null;
    }
    rules.push(rule);
  }
  const blackouts: Blackout[] = [];
  for (const raw of rawBlackouts) {
    const blackout = parseBlackout(raw);
    if (!blackout) {
      return null;
    }
    blackouts.push(blackout);
  }
  return { site: body['site'], rules, blackouts, version: body['version'] };
}

export function parseBlackoutAnswer(body: unknown): Blackout | null {
  return parseBlackout(body);
}

const DEFAULT_OPENS = '08:00';
const DEFAULT_CLOSES = '18:00';
const DEFAULT_STEP = '60';

// A row for each day: open with its rule's times, or closed with the usual hours ready for when it is opened.
export function draftsFromRules(rules: readonly OpeningRule[]): readonly DayDraft[] {
  return DAYS.map(({ dayOfWeek }) => {
    const rule = rules.find((candidate) => candidate.dayOfWeek === dayOfWeek);
    return rule
      ? { dayOfWeek, open: true, opens: rule.opens, closes: rule.closes, slotMinutes: String(rule.slotMinutes) }
      : { dayOfWeek, open: false, opens: DEFAULT_OPENS, closes: DEFAULT_CLOSES, slotMinutes: DEFAULT_STEP };
  });
}

// The rules the drafts say: the open days only, as the API takes them. A field that is not a time or a number is sent as
// typed, so the API's own sentence tells the admin what is wrong with it.
export function rulesFromDrafts(drafts: readonly DayDraft[]): readonly { dayOfWeek: number; opens: string; closes: string; slotMinutes: number }[] {
  return drafts
    .filter((draft) => draft.open)
    .map((draft) => ({
      dayOfWeek: draft.dayOfWeek,
      opens: draft.opens,
      closes: draft.closes,
      slotMinutes: /^[0-9]{1,5}$/.test(draft.slotMinutes.trim()) ? Number(draft.slotMinutes.trim()) : -1,
    }));
}

// The drafts as a comparable text, for "has the admin changed anything" and "is this still what was sent".
export function draftKey(drafts: readonly DayDraft[]): string {
  return JSON.stringify(drafts.map((draft) => (draft.open ? [draft.dayOfWeek, draft.opens, draft.closes, draft.slotMinutes.trim()] : [draft.dayOfWeek])));
}
