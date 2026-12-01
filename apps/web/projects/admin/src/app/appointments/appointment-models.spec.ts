import { detail, item } from './appointment-fixtures';
import {
  APPOINTMENT_STATUSES,
  addDays,
  appointmentStatusLabel,
  chicagoClock,
  chicagoDay,
  clockLabel,
  dayHeading,
  dayLong,
  formatTime,
  formatWhen,
  groupByDay,
  isAppointmentStatus,
  isDay,
  mondayOf,
  parseAppointmentDetail,
  parseAppointmentList,
  parseOpenStarts,
  rangeText,
  todayInChicago,
  weekColumns,
  weekDays,
} from './appointment-models';

describe('appointment statuses', () => {
  it('knows exactly the API names, and says them as words', () => {
    expect(APPOINTMENT_STATUSES.every(isAppointmentStatus)).toBe(true);
    for (const wrong of ['scheduled', 'No-Show', 'Rescheduled', '', null, 3]) {
      expect(isAppointmentStatus(wrong)).toBe(false);
    }
    expect(appointmentStatusLabel('InProgress')).toBe('In progress');
    expect(appointmentStatusLabel('NoShow')).toBe('No show');
    expect(appointmentStatusLabel('NeedsReview')).toBe('Needs review');
    // A status this page does not know is shown as it came.
    expect(appointmentStatusLabel('Archived')).toBe('Archived');
  });
});

describe('parsing the API answers', () => {
  it('reads a list and its truncated flag', () => {
    expect(parseAppointmentList({ items: [item()], truncated: false })).toEqual({ items: [item()], truncated: false });
    expect(parseAppointmentList({ items: [], truncated: true })).toEqual({ items: [], truncated: true });
  });

  it('reads a missing quote number as none', () => {
    const parsed = parseAppointmentList({ items: [{ ...item(), quoteNumber: null }], truncated: false });
    expect(parsed!.items[0].quoteNumber).toBeNull();
  });

  it('refuses a list, or a row of it, of another shape', () => {
    expect(parseAppointmentList(null)).toBeNull();
    expect(parseAppointmentList({ items: 'x', truncated: false })).toBeNull();
    expect(parseAppointmentList({ items: [] })).toBeNull();
    expect(parseAppointmentList({ items: [{ ...item(), status: 'Done' }], truncated: false })).toBeNull();
    expect(parseAppointmentList({ items: [{ ...item(), site: 'main' }], truncated: false })).toBeNull();
    expect(parseAppointmentList({ items: [{ ...item(), id: 5 }], truncated: false })).toBeNull();
  });

  it('reads a detail with its history and the moves the API allows', () => {
    expect(parseAppointmentDetail(detail())).toEqual(detail());
  });

  it('refuses a detail of another shape', () => {
    expect(parseAppointmentDetail(null)).toBeNull();
    expect(parseAppointmentDetail({ ...detail(), status: 'Done' })).toBeNull();
    expect(parseAppointmentDetail({ ...detail(), allowedStatuses: ['Confirmed', 'Done'] })).toBeNull();
    expect(parseAppointmentDetail({ ...detail(), rescheduleStatuses: 'Scheduled' })).toBeNull();
    expect(parseAppointmentDetail({ ...detail(), history: [{ at: 'x' }] })).toBeNull();
    expect(parseAppointmentDetail({ ...detail(), customer: { name: 'x' } })).toBeNull();
    expect(parseAppointmentDetail({ ...detail(), durationMinutes: '120' })).toBeNull();
  });

  it('reads the open starts of a date', () => {
    expect(parseOpenStarts({ date: '2026-12-01', timeZone: 'America/Chicago', starts: ['09:00', '10:00'] })).toEqual({
      date: '2026-12-01',
      starts: ['09:00', '10:00'],
    });
    expect(parseOpenStarts({ date: '2026-12-01', starts: [1] })).toBeNull();
    expect(parseOpenStarts('x')).toBeNull();
  });
});

describe('Chicago days', () => {
  it('finds the Chicago day of an instant, not the UTC day', () => {
    // 23:30 on the 30th in Chicago (CST) is already the 1st in UTC.
    expect(chicagoDay('2026-12-01T05:30:00+00:00')).toBe('2026-11-30');
    expect(chicagoClock('2026-12-01T05:30:00+00:00')).toBe('23:30');
    // 00:30 on the 1st in Chicago is 06:30 UTC the same day.
    expect(chicagoDay('2026-12-01T06:30:00+00:00')).toBe('2026-12-01');
    expect(chicagoClock('2026-12-01T06:30:00+00:00')).toBe('00:30');
    expect(chicagoDay('not a date')).toBe('');
  });

  it('follows the clock change: the same wall time is a different instant on either side of it', () => {
    // Saturday 2026-10-31 09:00 is CDT (UTC-5); Monday 2026-11-02 09:00 is CST (UTC-6).
    expect(chicagoClock('2026-10-31T14:00:00+00:00')).toBe('09:00');
    expect(chicagoClock('2026-11-02T15:00:00+00:00')).toBe('09:00');
    // The hour that repeats: 06:30 UTC is 01:30 CDT and 07:30 UTC is 01:30 CST, on the same Chicago day.
    expect(chicagoDay('2026-11-01T06:30:00+00:00')).toBe('2026-11-01');
    expect(chicagoDay('2026-11-01T07:30:00+00:00')).toBe('2026-11-01');
    expect(chicagoClock('2026-11-01T06:30:00+00:00')).toBe('01:30');
    expect(chicagoClock('2026-11-01T07:30:00+00:00')).toBe('01:30');
  });

  it('knows today in Chicago for a given instant', () => {
    expect(todayInChicago(new Date('2026-12-01T05:30:00Z'))).toBe('2026-11-30');
    expect(todayInChicago(new Date('2026-12-01T06:00:00Z'))).toBe('2026-12-01');
  });

  it('checks a day is a real calendar day written exactly', () => {
    expect(isDay('2026-11-30')).toBe(true);
    expect(isDay('2028-02-29')).toBe(true);
    for (const wrong of ['2026-02-30', '2026-13-01', '2026-1-1', '2026-11-30T00:00', '', null, 20261130, '11/30/2026']) {
      expect(isDay(wrong)).toBe(false);
    }
  });

  it('adds days to the calendar day alone, across month, year and clock-change dates', () => {
    expect(addDays('2026-11-30', 1)).toBe('2026-12-01');
    expect(addDays('2026-12-31', 1)).toBe('2027-01-01');
    expect(addDays('2026-11-01', -1)).toBe('2026-10-31');
    expect(addDays('2027-03-13', 1)).toBe('2027-03-14');
    expect(addDays('2028-02-28', 1)).toBe('2028-02-29');
    expect(addDays('2026-11-30', 0)).toBe('2026-11-30');
  });

  it('starts a week on Monday', () => {
    expect(mondayOf('2026-11-30')).toBe('2026-11-30');
    expect(mondayOf('2026-12-06')).toBe('2026-11-30');
    expect(mondayOf('2026-12-02')).toBe('2026-11-30');
    expect(mondayOf('2026-11-01')).toBe('2026-10-26');
    expect(weekDays('2026-12-03')).toEqual(['2026-11-30', '2026-12-01', '2026-12-02', '2026-12-03', '2026-12-04', '2026-12-05', '2026-12-06']);
  });

  it('has seven days in the week the clocks go back, and the week they go forward', () => {
    expect(weekDays('2026-11-01')).toEqual(['2026-10-26', '2026-10-27', '2026-10-28', '2026-10-29', '2026-10-30', '2026-10-31', '2026-11-01']);
    expect(weekDays('2027-03-14')).toEqual(['2027-03-08', '2027-03-09', '2027-03-10', '2027-03-11', '2027-03-12', '2027-03-13', '2027-03-14']);
  });

  it('formats days and times in Chicago time', () => {
    expect(dayHeading('2026-11-30')).toBe('Mon, Nov 30');
    expect(dayLong('2026-11-30')).toBe('Nov 30, 2026');
    expect(dayHeading('nonsense')).toBe('nonsense');
    expect(formatTime('2026-11-30T15:00:00+00:00')).toBe('9:00 AM');
    expect(formatTime('2026-12-01T05:30:00+00:00')).toBe('11:30 PM');
    expect(formatWhen('2026-11-30T15:00:00+00:00')).toBe('Mon, Nov 30, 2026, 9:00 AM');
    expect(formatWhen('nope')).toBe('nope');
    expect(rangeText('2026-11-30', '2026-12-06')).toBe('Nov 30 – Dec 6, 2026');
    expect(rangeText('2026-12-28', '2027-01-03')).toBe('Dec 28, 2026 – Jan 3, 2027');
    expect(rangeText('2026-11-30', '2026-11-30')).toBe('Nov 30, 2026');
    expect(rangeText('x', 'y')).toBe('');
  });

  it('labels a 24-hour clock time as the customer says it', () => {
    expect(clockLabel('09:00')).toBe('9:00 AM');
    expect(clockLabel('12:00')).toBe('12:00 PM');
    expect(clockLabel('00:30')).toBe('12:30 AM');
    expect(clockLabel('18:00')).toBe('6:00 PM');
    expect(clockLabel('noon')).toBe('noon');
  });
});

describe('the week layout', () => {
  // Late evening on the 30th and early morning on the 1st, in Chicago (CST): 05:30 UTC is 23:30 the 30th, 06:30 UTC is 00:30 the 1st.
  const lateOn30th = item({ id: 'a', startsAt: '2026-12-01T05:30:00+00:00', endsAt: '2026-12-01T06:00:00+00:00' });
  const earlyOn1st = item({ id: 'b', startsAt: '2026-12-01T06:30:00+00:00', endsAt: '2026-12-01T07:30:00+00:00' });
  const morningOn2nd = item({ id: 'c', startsAt: '2026-12-02T15:00:00+00:00', endsAt: '2026-12-02T17:00:00+00:00' });

  it('groups a list by the Chicago day each appointment starts on, not the UTC day', () => {
    const groups = groupByDay([lateOn30th, earlyOn1st, morningOn2nd]);

    expect(groups.map((g) => [g.day, g.items.map((i) => i.id)])).toEqual([
      ['2026-11-30', ['a']],
      ['2026-12-01', ['b']],
      ['2026-12-02', ['c']],
    ]);
  });

  it('makes seven columns Monday to Sunday with each appointment in its own, and empty days kept', () => {
    const columns = weekColumns([lateOn30th, earlyOn1st, morningOn2nd], '2026-11-30');

    expect(columns.map((c) => c.day)).toEqual(weekDays('2026-11-30'));
    expect(columns.map((c) => c.items.map((i) => i.id))).toEqual([['a'], ['b'], ['c'], [], [], [], []]);
  });

  it('puts an appointment in the week of its Chicago day even when UTC says the next week', () => {
    // Sunday 2026-12-06 at 23:30 Chicago is Monday the 7th in UTC: it belongs to the week that ends on the 6th.
    const sunday = item({ id: 's', startsAt: '2026-12-07T05:30:00+00:00', endsAt: '2026-12-07T06:00:00+00:00' });

    expect(weekColumns([sunday], '2026-11-30')[6].items.map((i) => i.id)).toEqual(['s']);
    expect(weekColumns([sunday], '2026-12-07').every((c) => c.items.length === 0)).toBe(true);
  });

  it('lays out the week the clocks go back with the repeated hour on one day', () => {
    // Sunday 2026-11-01 has 25 hours: 01:30 happens twice, and both are that Sunday.
    const first = item({ id: 'first', startsAt: '2026-11-01T06:30:00+00:00', endsAt: '2026-11-01T07:00:00+00:00' });
    const second = item({ id: 'second', startsAt: '2026-11-01T07:30:00+00:00', endsAt: '2026-11-01T08:00:00+00:00' });
    // Saturday 09:00 CDT and Monday 09:00 CST.
    const saturday = item({ id: 'sat', startsAt: '2026-10-31T14:00:00+00:00', endsAt: '2026-10-31T16:00:00+00:00' });
    const monday = item({ id: 'mon', startsAt: '2026-11-02T15:00:00+00:00', endsAt: '2026-11-02T17:00:00+00:00' });

    const columns = weekColumns([saturday, first, second], '2026-10-26');
    const next = weekColumns([monday], '2026-11-02');

    expect(columns.map((c) => c.items.map((i) => i.id))).toEqual([[], [], [], [], [], ['sat'], ['first', 'second']]);
    expect(next[0].items.map((i) => i.id)).toEqual(['mon']);
  });

  it('lays out the week the clocks go forward with the skipped hour missing', () => {
    // Sunday 2027-03-14: 01:30 CST is 07:30 UTC, and 03:30 CDT is 08:30 UTC. Both are Sunday.
    const before = item({ id: 'before', startsAt: '2027-03-14T07:30:00+00:00', endsAt: '2027-03-14T08:00:00+00:00' });
    const after = item({ id: 'after', startsAt: '2027-03-14T08:30:00+00:00', endsAt: '2027-03-14T09:00:00+00:00' });

    const columns = weekColumns([before, after], '2027-03-08');

    expect(columns[6].day).toBe('2027-03-14');
    expect(columns[6].items.map((i) => i.id)).toEqual(['before', 'after']);
    expect(chicagoClock(before.startsAt)).toBe('01:30');
    expect(chicagoClock(after.startsAt)).toBe('03:30');
  });
});
