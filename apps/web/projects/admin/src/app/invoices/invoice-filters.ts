import { Injectable, signal } from '@angular/core';
import { type ParamMap } from '@angular/router';
import { isSite } from '../consultations/consultation-models';
import { type InvoiceFilters, isInvoiceStatus } from './invoice-models';

export const SEARCH_MAX = 100;

// The filters in the address: ?site=lan&status=Overdue&q=smith. Anything the page does not recognise is dropped, so a hand-edited
// address shows the unfiltered list rather than an error.
export function filtersFromParams(params: ParamMap): InvoiceFilters {
  const site = params.get('site');
  const status = params.get('status');
  return {
    site: isSite(site) ? site : null,
    status: isInvoiceStatus(status) ? status : null,
    q: (params.get('q') ?? '').trim().slice(0, SEARCH_MAX),
  };
}

export function paramsFromFilters(filters: InvoiceFilters): Record<string, string> {
  const params: Record<string, string> = {};
  if (filters.site) {
    params['site'] = filters.site;
  }
  if (filters.status) {
    params['status'] = filters.status;
  }
  if (filters.q.trim()) {
    params['q'] = filters.q.trim();
  }
  return params;
}

// The filters of the list the admin last saw, so the detail page's "back" link returns to the same view.
@Injectable({ providedIn: 'root' })
export class InvoiceListMemory {
  readonly params = signal<Record<string, string>>({});
}
