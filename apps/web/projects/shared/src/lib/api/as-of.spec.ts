import { formatAsOf } from './as-of';

describe('formatAsOf', () => {
  it('writes an instant in Chicago time and labels it Central Time', () => {
    // 18:00 UTC in November is 12:00 noon in Chicago (CST).
    expect(formatAsOf(new Date('2026-11-23T18:00:00Z'))).toBe('Monday, November 23, 2026 at 12:00 PM Central Time');
  });

  it('follows daylight saving time, and the Chicago day, not the UTC one', () => {
    // 02:30 UTC on 1 July is 9:30 PM on 30 June in Chicago (CDT).
    expect(formatAsOf(new Date('2026-07-01T02:30:00Z'))).toBe('Tuesday, June 30, 2026 at 9:30 PM Central Time');
  });
});
