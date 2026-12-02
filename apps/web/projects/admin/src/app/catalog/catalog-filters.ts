import { Injectable, signal } from '@angular/core';
import { type ParamMap } from '@angular/router';
import { isSite } from '../consultations/consultation-models';
import { CATEGORY_MAX, SEARCH_MAX, type CatalogFilters, isActiveFilter } from './catalog-models';

// The filters in the address: ?site=car&active=off&q=cam&category=Services. Anything the page does not recognise is dropped, so a
// hand-edited address shows the unfiltered list rather than an error. The site is lan when the address names none.
export function filtersFromParams(params: ParamMap): CatalogFilters {
  const site = params.get('site');
  const active = params.get('active');
  return {
    site: isSite(site) ? site : 'lan',
    active: isActiveFilter(active) ? active : 'all',
    q: (params.get('q') ?? '').trim().slice(0, SEARCH_MAX),
    category: (params.get('category') ?? '').trim().slice(0, CATEGORY_MAX),
  };
}

// Only what differs from the defaults goes into the address, so the plain list has a plain address.
export function paramsFromFilters(filters: CatalogFilters): Record<string, string> {
  const params: Record<string, string> = {};
  if (filters.site !== 'lan') {
    params['site'] = filters.site;
  }
  if (filters.active !== 'all') {
    params['active'] = filters.active;
  }
  if (filters.q.trim()) {
    params['q'] = filters.q.trim();
  }
  if (filters.category.trim()) {
    params['category'] = filters.category.trim();
  }
  return params;
}

// The filters of the list the admin last saw, so an item page's "back" link returns to the same view.
@Injectable({ providedIn: 'root' })
export class CatalogListMemory {
  readonly params = signal<Record<string, string>>({});
}
