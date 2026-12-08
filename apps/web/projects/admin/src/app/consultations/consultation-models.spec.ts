import { CONSULTATION_STATUSES, STATUS_LABELS, STATUS_LINE, formatDay, formatWhen, isSite, isStatus, parseDetail, parsePage, siteLabel, statusLabel } from './consultation-models';
import { carDetail, detail, listItem } from './consultation-fixtures';

describe('consultation models', () => {
  it('knows the seven statuses of the API and labels each one', () => {
    expect(CONSULTATION_STATUSES).toHaveLength(7);
    for (const status of CONSULTATION_STATUSES) {
      expect(STATUS_LABELS[status]).toBeTruthy();
    }
    expect(statusLabel('ConsultationScheduled')).toBe('Consultation scheduled');
  });

  it('draws the line from New to Completed, with Closed off it', () => {
    expect(STATUS_LINE[0]).toBe('New');
    expect(STATUS_LINE[STATUS_LINE.length - 1]).toBe('Completed');
    expect(STATUS_LINE).not.toContain('Closed');
  });

  it('shows a status or site it does not know as it came', () => {
    expect(statusLabel('Archived')).toBe('Archived');
    expect(siteLabel('main')).toBe('main');
    expect(siteLabel('lan')).toBe('Networking');
    expect(siteLabel('car')).toBe('Car audio');
  });

  it('accepts only the exact names', () => {
    expect(isStatus('New')).toBe(true);
    expect(isStatus('new')).toBe(false);
    expect(isStatus(1)).toBe(false);
    expect(isSite('lan')).toBe(true);
    expect(isSite('LAN')).toBe(false);
    expect(isSite('main')).toBe(false);
  });

  describe('parsePage', () => {
    it('reads a page and its cursor', () => {
      const page = parsePage({ items: [listItem()], next: 'abc' });
      expect(page?.items).toHaveLength(1);
      expect(page?.next).toBe('abc');
    });

    it('reads a missing phone as null', () => {
      const raw = { ...listItem(), phone: undefined };
      expect(parsePage({ items: [raw], next: null })?.items[0].phone).toBeNull();
    });

    it.each([
      ['not an object', 'x'],
      ['no items', { next: null }],
      ['a row with an unknown status', { items: [{ ...listItem(), status: 'Maybe' }], next: null }],
      ['a row with an unknown site', { items: [{ ...listItem(), site: 'main' }], next: null }],
      ['a row with no name', { items: [{ ...listItem(), name: undefined }], next: null }],
      ['a cursor that is a number', { items: [], next: 5 }],
    ])('refuses %s', (_label, body) => {
      expect(parsePage(body)).toBeNull();
    });
  });

  describe('parseDetail', () => {
    it('reads a car request, and a lan one has no car part', () => {
      const parsed = parseDetail(carDetail())!;

      expect(parsed.details.car).toEqual({
        vehicle: { year: 2019, make: 'Ford', model: 'F-150', trim: 'XLT' },
        interestedServices: ['Car audio', 'Remote start'],
        message: 'Two subs <b>please</b>',
      });
      expect(parsed.details.squareFootage).toBeNull();
      expect(parsed.details.interestedServices).toEqual([]);
      expect(parseDetail(detail())!.details.car).toBeNull();
      expect(parseDetail({ ...detail(), details: { ...detail().details, car: 'junk' } })!.details.car).toBeNull();
    });

    it('reads a detail with its allowed moves', () => {
      expect(parseDetail(detail())?.allowedStatuses).toContain('Contacted');
    });

    it.each([
      ['an unknown allowed status', { ...detail(), allowedStatuses: ['Contacted', 'Teleported'] }],
      ['allowed statuses that are not a list', { ...detail(), allowedStatuses: 'Contacted' }],
      ['details that are not an object', { ...detail(), details: null }],
      ['issues that are not text', { ...detail(), details: { ...detail().details, currentIssues: [1] } }],
      ['no dates', { ...detail(), createdAt: undefined }],
    ])('refuses %s', (_label, body) => {
      expect(parseDetail(body)).toBeNull();
    });
  });

  describe('dates', () => {
    it('are the business\'s, in Chicago time', () => {
      expect(formatDay('2026-11-20T03:30:00+00:00')).toBe('Nov 19, 2026');
      expect(formatWhen('2026-11-20T21:30:00+00:00')).toBe('Nov 20, 2026, 3:30 PM');
    });

    it('shows a date it cannot read as it came', () => {
      expect(formatDay('soon')).toBe('soon');
      expect(formatWhen('soon')).toBe('soon');
    });
  });
});
