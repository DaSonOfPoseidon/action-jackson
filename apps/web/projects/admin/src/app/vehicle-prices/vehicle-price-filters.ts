import { Injectable, signal } from '@angular/core';
import { type ParamMap } from '@angular/router';
import { SEARCH_MAX, type VehiclePriceFilters, isActiveFilter, isServiceValue } from './vehicle-price-models';

// The filters in the address: ?service=car-audio&active=off&q=civ. Anything the page does not recognise is dropped (a service that is
// not in the contract, a state that is not all, on or off), so a hand-edited address shows the unfiltered list rather than an error.
export function filtersFromParams(params: ParamMap): VehiclePriceFilters {
  const service = params.get('service');
  const active = params.get('active');
  return {
    service: isServiceValue(service) ? service : '',
    active: isActiveFilter(active) ? active : 'all',
    q: (params.get('q') ?? '').trim().slice(0, SEARCH_MAX),
  };
}

// Only what differs from the defaults goes into the address, so the plain list has a plain address.
export function paramsFromFilters(filters: VehiclePriceFilters): Record<string, string> {
  const params: Record<string, string> = {};
  if (filters.service !== '') {
    params['service'] = filters.service;
  }
  if (filters.active !== 'all') {
    params['active'] = filters.active;
  }
  if (filters.q.trim()) {
    params['q'] = filters.q.trim();
  }
  return params;
}

// The filters of the list the admin last saw, so an entry page's "back" link returns to the same view.
@Injectable({ providedIn: 'root' })
export class VehiclePriceListMemory {
  readonly params = signal<Record<string, string>>({});
}
