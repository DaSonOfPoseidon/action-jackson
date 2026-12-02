import { Injectable, signal } from '@angular/core';
import { type ParamMap } from '@angular/router';
import { addDays, isDay } from '../appointments/appointment-models';
import {
  type ErrorFilters,
  type VisitsFilters,
  DEFAULT_WINDOW_DAYS,
  MAX_RANGE_DAYS,
  SEARCH_MAX,
  isErrorSource,
  isTelemetrySite,
} from './telemetry-models';

// The first and last day the API takes.
const EARLIEST = '2000-01-01';
const LATEST = '2099-12-31';

// The days between two calendar days (the first to the second), counted on the calendar alone so a clock change never shifts it.
function daysBetween(from: string, to: string): number {
  const start = Date.UTC(Number(from.slice(0, 4)), Number(from.slice(5, 7)) - 1, Number(from.slice(8, 10)));
  const end = Date.UTC(Number(to.slice(0, 4)), Number(to.slice(5, 7)) - 1, Number(to.slice(8, 10)));
  return Math.round((end - start) / 86_400_000);
}

// The window the page opens with: today in Chicago and the 29 days before it.
export function defaultWindow(today: string): { readonly from: string; readonly to: string } {
  return { from: addDays(today, 1 - DEFAULT_WINDOW_DAYS), to: today };
}

// Why two days are not a window the API takes, in the API's own words, or null when they are. The page checks this before it asks.
export function rangeProblem(from: string, to: string): string | null {
  if (!isDay(from)) {
    return 'Enter the first day.';
  }
  if (!isDay(to)) {
    return 'Enter the last day.';
  }
  if (from < EARLIEST || from > LATEST || to < EARLIEST || to > LATEST) {
    return 'Choose days from 2000 to 2099.';
  }
  if (to < from) {
    return 'The last day must not be before the first.';
  }
  if (daysBetween(from, to) > MAX_RANGE_DAYS) {
    return `Ask for at most ${MAX_RANGE_DAYS} days after the first day.`;
  }
  return null;
}

// The filters of the visits page in the address: ?site=lan&from=2026-11-01&to=2026-11-30. Anything the page does not recognise is
// dropped, and a window the API would refuse is the default window, so a hand-edited address shows the last 30 days.
export function visitsFiltersFromParams(params: ParamMap, today: string): VisitsFilters {
  const site = params.get('site');
  const from = params.get('from') ?? '';
  const to = params.get('to') ?? '';
  const window = rangeProblem(from, to) === null ? { from, to } : defaultWindow(today);
  return { site: isTelemetrySite(site) ? site : null, ...window };
}

export function visitsParamsFromFilters(filters: VisitsFilters, today: string): Record<string, string> {
  const params: Record<string, string> = {};
  if (filters.site) {
    params['site'] = filters.site;
  }
  const window = defaultWindow(today);
  if (filters.from !== window.from || filters.to !== window.to) {
    params['from'] = filters.from;
    params['to'] = filters.to;
  }
  return params;
}

// The filters of the error list in the address: ?source=Browser&site=lan&q=TypeError.
export function errorFiltersFromParams(params: ParamMap): ErrorFilters {
  const source = params.get('source');
  const site = params.get('site');
  return {
    source: isErrorSource(source) ? source : null,
    site: isTelemetrySite(site) ? site : null,
    q: (params.get('q') ?? '').trim().slice(0, SEARCH_MAX),
  };
}

export function errorParamsFromFilters(filters: ErrorFilters): Record<string, string> {
  const params: Record<string, string> = {};
  if (filters.source) {
    params['source'] = filters.source;
  }
  if (filters.site) {
    params['site'] = filters.site;
  }
  if (filters.q.trim()) {
    params['q'] = filters.q.trim();
  }
  return params;
}

// The filters of the error list the admin last saw, so an error's "back" link returns to the same view.
@Injectable({ providedIn: 'root' })
export class ErrorListMemory {
  readonly params = signal<Record<string, string>>({});
}
