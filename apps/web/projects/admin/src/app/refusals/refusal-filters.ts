import { Injectable, signal } from '@angular/core';
import { type ParamMap } from '@angular/router';
import { type Site, isSite } from '../consultations/consultation-models';

// The one filter of the list, in the address: ?site=lan. Anything else is dropped, so a hand-edited address shows both sites.
export function siteFromParams(params: ParamMap): Site | null {
  const site = params.get('site');
  return isSite(site) ? site : null;
}

export function paramsFromSite(site: Site | null): Record<string, string> {
  return site ? { site } : {};
}

// The filter of the list the admin last saw, so the detail page's "back" link returns to the same view.
@Injectable({ providedIn: 'root' })
export class RefusalListMemory {
  readonly params = signal<Record<string, string>>({});
}
