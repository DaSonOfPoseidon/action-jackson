import { Injectable, signal } from '@angular/core';
import { type ParamMap } from '@angular/router';
import { type Site, isSite } from '../consultations/consultation-models';
import {
  type AppointmentStatus,
  MAX_RANGE_DAYS,
  addDays,
  isAppointmentStatus,
  isDay,
  mondayOf,
} from './appointment-models';

export const SEARCH_MAX = 100;

export type View = 'list' | 'week';

// The appointment list's view of the calendar, as the URL carries it: ?view=week&site=lan&status=Confirmed&q=smith&from=2026-11-30.
// `from` is the first day shown (a week view starts on the Monday of its week), and `to` is the last day of a list that is not a
// week (the home page links to one day, or to the next two months). Anything the page does not recognise is dropped.
export interface AppointmentFilters {
  readonly view: View;
  readonly site: Site | null;
  readonly status: AppointmentStatus | null;
  readonly q: string;
  readonly from: string | null;
  readonly to: string | null;
}

export const NO_APPOINTMENT_FILTERS: AppointmentFilters = { view: 'list', site: null, status: null, q: '', from: null, to: null };

// The days of a list that names no end: a week's worth, so a list and a week show the same stretch of the calendar.
const LIST_DAYS = 7;

export function filtersFromParams(params: ParamMap): AppointmentFilters {
  const site = params.get('site');
  const status = params.get('status');
  const from = params.get('from');
  const to = params.get('to');
  const fromDay = isDay(from) ? from : null;
  return {
    view: params.get('view') === 'week' ? 'week' : 'list',
    site: isSite(site) ? site : null,
    status: isAppointmentStatus(status) ? status : null,
    q: (params.get('q') ?? '').trim().slice(0, SEARCH_MAX),
    from: fromDay,
    // An end is kept only with a start, and only when the range is one the API takes.
    to: fromDay !== null && isDay(to) && to >= fromDay && to <= addDays(fromDay, MAX_RANGE_DAYS) ? to : null,
  };
}

export function paramsFromFilters(filters: AppointmentFilters): Record<string, string> {
  const params: Record<string, string> = {};
  if (filters.view === 'week') {
    params['view'] = 'week';
  }
  if (filters.site) {
    params['site'] = filters.site;
  }
  if (filters.status) {
    params['status'] = filters.status;
  }
  if (filters.q.trim()) {
    params['q'] = filters.q.trim();
  }
  if (filters.from) {
    params['from'] = filters.from;
  }
  if (filters.to && filters.view === 'list') {
    params['to'] = filters.to;
  }
  return params;
}

// The first and last day the page asks for. A week is the Monday-to-Sunday week that holds `from` (today when there is none).
export function rangeOf(filters: AppointmentFilters, today: string): { readonly from: string; readonly to: string } {
  const start = filters.from ?? today;
  if (filters.view === 'week') {
    const monday = mondayOf(start);
    return { from: monday, to: addDays(monday, 6) };
  }
  return { from: start, to: filters.to ?? addDays(start, LIST_DAYS - 1) };
}

// The filters one step along the calendar: a week back or on (a list is stepped by the same seven days, from its start),
// or back to today.
export function stepped(filters: AppointmentFilters, today: string, direction: -1 | 0 | 1): AppointmentFilters {
  if (direction === 0) {
    return { ...filters, from: null, to: null };
  }
  const { from } = rangeOf(filters, today);
  return { ...filters, from: addDays(from, direction * LIST_DAYS), to: null };
}

// The filters of the list the admin last saw, so the detail page's "back" link returns to the same view.
@Injectable({ providedIn: 'root' })
export class AppointmentMemory {
  readonly params = signal<Record<string, string>>({});
}
