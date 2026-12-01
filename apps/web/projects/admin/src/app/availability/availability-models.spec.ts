import {
  DAYS,
  type DayDraft,
  draftKey,
  draftsFromRules,
  parseAvailability,
  parseBlackoutAnswer,
  rulesFromDrafts,
} from './availability-models';

const RULE = { dayOfWeek: 1, opens: '08:00', closes: '18:00', slotMinutes: 60 };

describe('the days of the editor', () => {
  it('start on Monday and end on Sunday, with the API\'s numbers', () => {
    expect(DAYS.map((day) => day.label)).toEqual(['Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday', 'Sunday']);
    expect(DAYS.map((day) => day.dayOfWeek)).toEqual([1, 2, 3, 4, 5, 6, 0]);
  });
});

describe('parseAvailability', () => {
  it('reads the rules, the blackouts and the version', () => {
    const body = { site: 'lan', timeZone: 'America/Chicago', rules: [RULE], blackouts: [{ date: '2026-12-25', reason: 'Christmas' }], version: 'abc' };

    expect(parseAvailability(body)).toEqual({ site: 'lan', rules: [RULE], blackouts: [{ date: '2026-12-25', reason: 'Christmas' }], version: 'abc' });
  });

  it('refuses an answer of another shape', () => {
    expect(parseAvailability(null)).toBeNull();
    expect(parseAvailability({ site: 'lan', rules: [], blackouts: [] })).toBeNull();
    expect(parseAvailability({ site: 'lan', rules: [{ dayOfWeek: '1' }], blackouts: [], version: 'x' })).toBeNull();
    expect(parseAvailability({ site: 'lan', rules: [], blackouts: [{ date: 5, reason: '' }], version: 'x' })).toBeNull();
    expect(parseAvailability({ site: 'lan', rules: 'x', blackouts: [], version: 'x' })).toBeNull();
  });

  it('reads the blackout the API answers a new one with', () => {
    expect(parseBlackoutAnswer({ date: '2026-12-25', reason: '' })).toEqual({ date: '2026-12-25', reason: '' });
    expect(parseBlackoutAnswer({ date: '2026-12-25' })).toBeNull();
  });
});

describe('the rows of the editor', () => {
  it('is a closed row with the usual hours ready for every day with no rule', () => {
    const drafts = draftsFromRules([]);

    expect(drafts).toHaveLength(7);
    expect(drafts.every((draft) => !draft.open && draft.opens === '08:00' && draft.closes === '18:00' && draft.slotMinutes === '60')).toBe(true);
  });

  it('opens the days that have a rule, with its times', () => {
    const drafts = draftsFromRules([{ dayOfWeek: 0, opens: '10:00', closes: '14:00', slotMinutes: 30 }, RULE]);

    expect(drafts.map((draft) => [draft.dayOfWeek, draft.open])).toEqual([[1, true], [2, false], [3, false], [4, false], [5, false], [6, false], [0, true]]);
    expect(drafts[6]).toEqual({ dayOfWeek: 0, open: true, opens: '10:00', closes: '14:00', slotMinutes: '30' });
  });

  it('makes rules from the open rows only, with the minutes as a number', () => {
    const drafts: DayDraft[] = [
      { dayOfWeek: 1, open: true, opens: '09:00', closes: '17:00', slotMinutes: ' 45 ' },
      { dayOfWeek: 2, open: false, opens: '08:00', closes: '18:00', slotMinutes: '60' },
    ];

    expect(rulesFromDrafts(drafts)).toEqual([{ dayOfWeek: 1, opens: '09:00', closes: '17:00', slotMinutes: 45 }]);
  });

  it('sends minutes that are not a whole number as -1, which the API refuses with its own sentence', () => {
    for (const typed of ['', 'abc', '1.5', '-5', '999999']) {
      const drafts: DayDraft[] = [{ dayOfWeek: 1, open: true, opens: '09:00', closes: '17:00', slotMinutes: typed }];
      expect(rulesFromDrafts(drafts)[0].slotMinutes).toBe(-1);
    }
  });

  it('tells a change from none, and ignores what was typed into a closed day', () => {
    const base = draftsFromRules([RULE]);
    const closedEdit = base.map((draft) => (draft.dayOfWeek === 2 ? { ...draft, opens: '07:00' } : draft));
    const openEdit = base.map((draft) => (draft.dayOfWeek === 1 ? { ...draft, closes: '19:00' } : draft));
    const opened = base.map((draft) => (draft.dayOfWeek === 2 ? { ...draft, open: true } : draft));

    expect(draftKey(closedEdit)).toBe(draftKey(base));
    expect(draftKey(openEdit)).not.toBe(draftKey(base));
    expect(draftKey(opened)).not.toBe(draftKey(base));
  });
});
