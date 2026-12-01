import { convertToParamMap } from '@angular/router';
import {
  NO_APPOINTMENT_FILTERS,
  filtersFromParams,
  paramsFromFilters,
  rangeOf,
  stepped,
} from './appointment-filters';

const params = (values: Record<string, string>) => filtersFromParams(convertToParamMap(values));

describe('the appointment filters in the address', () => {
  it('is the list of today with no filter for an empty address', () => {
    expect(params({})).toEqual(NO_APPOINTMENT_FILTERS);
  });

  it('reads every filter', () => {
    expect(params({ view: 'week', site: 'car', status: 'NeedsReview', q: ' smith ', from: '2026-11-30' })).toEqual({
      view: 'week',
      site: 'car',
      status: 'NeedsReview',
      q: 'smith',
      from: '2026-11-30',
      to: null,
    });
  });

  it('drops what it does not recognise, so a hand-edited address shows the unfiltered view', () => {
    expect(params({ view: 'month', site: 'main', status: 'needsreview', from: '2026-02-30', to: '2026-03-01' })).toEqual(NO_APPOINTMENT_FILTERS);
    expect(params({ site: 'LAN', status: '3', from: '11/30/2026' })).toEqual(NO_APPOINTMENT_FILTERS);
  });

  it('cuts a search at 100 characters', () => {
    expect(params({ q: 'a'.repeat(150) }).q).toHaveLength(100);
  });

  it('keeps an end only with a start, after it, and within the 62 days the API takes', () => {
    expect(params({ from: '2026-11-30', to: '2026-11-30' }).to).toBe('2026-11-30');
    expect(params({ from: '2026-11-30', to: '2027-01-31' }).to).toBe('2027-01-31');
    expect(params({ from: '2026-11-30', to: '2027-02-01' }).to).toBeNull();
    expect(params({ from: '2026-11-30', to: '2026-11-29' }).to).toBeNull();
    expect(params({ to: '2026-11-30' }).to).toBeNull();
  });

  it('writes back only what is set, and a week view says so', () => {
    expect(paramsFromFilters(NO_APPOINTMENT_FILTERS)).toEqual({});
    expect(paramsFromFilters({ view: 'week', site: 'lan', status: 'Confirmed', q: ' x ', from: '2026-11-30', to: '2026-12-02' })).toEqual({
      view: 'week',
      site: 'lan',
      status: 'Confirmed',
      q: 'x',
      from: '2026-11-30',
    });
    expect(paramsFromFilters({ ...NO_APPOINTMENT_FILTERS, from: '2026-11-30', to: '2026-12-02' })).toEqual({ from: '2026-11-30', to: '2026-12-02' });
  });
});

describe('the days a view asks for', () => {
  const today = '2026-12-02';

  it('is the week that holds the first day, Monday to Sunday, for a week view', () => {
    expect(rangeOf({ ...NO_APPOINTMENT_FILTERS, view: 'week' }, today)).toEqual({ from: '2026-11-30', to: '2026-12-06' });
    expect(rangeOf({ ...NO_APPOINTMENT_FILTERS, view: 'week', from: '2026-12-06' }, today)).toEqual({ from: '2026-11-30', to: '2026-12-06' });
    // The end the address names is not a week's.
    expect(rangeOf({ ...NO_APPOINTMENT_FILTERS, view: 'week', from: '2026-12-02', to: '2026-12-02' }, today)).toEqual({ from: '2026-11-30', to: '2026-12-06' });
  });

  it('is seven days from the first day, or the end the address names, for a list', () => {
    expect(rangeOf(NO_APPOINTMENT_FILTERS, today)).toEqual({ from: '2026-12-02', to: '2026-12-08' });
    expect(rangeOf({ ...NO_APPOINTMENT_FILTERS, from: '2026-12-10' }, today)).toEqual({ from: '2026-12-10', to: '2026-12-16' });
    expect(rangeOf({ ...NO_APPOINTMENT_FILTERS, from: '2026-12-02', to: '2026-12-02' }, today)).toEqual({ from: '2026-12-02', to: '2026-12-02' });
  });

  it('steps a week back and on from the days shown, and back to today', () => {
    const week = { ...NO_APPOINTMENT_FILTERS, view: 'week' as const, site: 'lan' as const };

    expect(stepped(week, today, 1)).toEqual({ ...week, from: '2026-12-07', to: null });
    expect(stepped(week, today, -1)).toEqual({ ...week, from: '2026-11-23', to: null });
    expect(stepped({ ...week, from: '2026-12-07' }, today, -1)).toEqual({ ...week, from: '2026-11-30', to: null });
    expect(stepped({ ...week, from: '2026-12-07' }, today, 0)).toEqual({ ...week, from: null, to: null });
  });

  it('steps a list seven days from where it starts, and drops its end', () => {
    const list = { ...NO_APPOINTMENT_FILTERS, from: '2026-12-02', to: '2026-12-02' };

    expect(stepped(list, today, 1)).toEqual({ ...list, from: '2026-12-09', to: null });
    expect(stepped(list, today, -1)).toEqual({ ...list, from: '2026-11-25', to: null });
  });

  it('steps across the end of a year and a clock change by calendar days', () => {
    const week = { ...NO_APPOINTMENT_FILTERS, view: 'week' as const, from: '2026-10-26' };

    expect(stepped(week, today, 1).from).toBe('2026-11-02');
    expect(stepped({ ...week, from: '2026-12-28' }, today, 1).from).toBe('2027-01-04');
  });
});
