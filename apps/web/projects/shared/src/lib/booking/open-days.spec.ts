import { instantWhen, isTime, parseOpenDays } from './open-days';

describe('isTime', () => {
  it('takes HH:mm of a real time of day only', () => {
    expect(['00:00', '09:30', '23:59'].every(isTime)).toBe(true);
    expect(['24:00', '12:60', '9:30', '09:30:00', '', 'ab:cd'].some(isTime)).toBe(false);
  });
});

describe('parseOpenDays', () => {
  it('keeps the real days that have a list of times, and in each the times that are HH:mm', () => {
    const body = {
      days: [
        { date: '2026-12-01', starts: ['08:00', 'late', '25:00', 9, '09:00'] },
        { date: '2026-12-02', starts: [] },
        { date: '2026-02-30', starts: ['08:00'] },
        { date: 20261203, starts: ['08:00'] },
        { date: '2026-12-04', starts: 'x' },
        null,
      ],
    };
    expect(parseOpenDays(body)).toEqual([{ date: '2026-12-01', starts: ['08:00', '09:00'] }]);
  });

  it('is empty for an answer that is not a list of days', () => {
    for (const body of [null, undefined, 'x', {}, { days: 'x' }, { days: {} }]) {
      expect(parseOpenDays(body)).toEqual([]);
    }
  });
});

describe('instantWhen', () => {
  it('reads an instant with its offset as a Chicago day and time', () => {
    expect(instantWhen('2026-11-30T09:00:00-06:00')).toEqual({ date: 'Monday, November 30, 2026', time: '9:00 AM' });
    expect(instantWhen('2026-11-30T15:00:00Z')).toEqual({ date: 'Monday, November 30, 2026', time: '9:00 AM' });
  });

  it('is null for anything that is not an instant', () => {
    for (const value of [null, 5, '', '2026-11-30', '2026-11-30T09:00:00', 'tomorrow', '2026-13-45T09:00:00Z']) {
      expect(instantWhen(value)).toBeNull();
    }
  });
});
