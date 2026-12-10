import { describe, expect, it } from 'vitest';
import { newestVehicleYear } from './form-support';

describe('newestVehicleYear', () => {
  it('is next year by the clock in Chicago, the API\'s zone', () => {
    expect(newestVehicleYear(new Date('2026-06-15T12:00:00-05:00'))).toBe(2027);
  });

  it('is still 2027 at 23:30 on 31 December 2026 in Chicago, though UTC has moved on to 2027', () => {
    const instant = new Date('2026-12-31T23:30:00-06:00');
    expect(instant.getUTCFullYear()).toBe(2027);
    expect(newestVehicleYear(instant)).toBe(2027);
  });

  it('moves on at midnight in Chicago, whatever zone the browser is in', () => {
    // 00:30 on 1 January 2027 in Chicago is still 31 December 2026 in Los Angeles, which a browser's getFullYear() would read as 2026.
    expect(newestVehicleYear(new Date('2027-01-01T00:30:00-06:00'))).toBe(2028);
  });
});
