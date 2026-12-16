import { Injectable, inject } from '@angular/core';
import { type ApiProblem, ApiClient } from '@aj/shared';
import { firstValueFrom } from 'rxjs';
import { type Outcome, failureOf } from '../consultations/consultation-api';
import { type Site } from '../consultations/consultation-models';
import { type RefusalDetail, type RefusalPage, isRefusalRoute, parseDetail, parsePage } from './refusal-models';

const UNREADABLE_ANSWER = 'The admin got an answer it could not read.';

// The admin's calls for the requests the API refused after the edge had taken them in (offline_refusals). They answer like the
// consultation calls (Outcome, with its failures and the sentences `statusOf` says): the page reuses both.
@Injectable({ providedIn: 'root' })
export class RefusalApi {
  private readonly api = inject(ApiClient);

  // One page of the list, newest received first. `before` is the cursor the last page returned; no site is both sites.
  async list(site: Site | null, before: string | null, limit?: number): Promise<Outcome<RefusalPage>> {
    const params: Record<string, string> = {};
    if (site) {
      params['site'] = site;
    }
    if (before) {
      params['before'] = before;
    }
    if (limit) {
      params['limit'] = String(limit);
    }
    return this.call(() => this.api.get<unknown>('offline-refusals', params), parsePage);
  }

  async get(site: string, id: string): Promise<Outcome<RefusalDetail>> {
    if (!isRefusalRoute(site, id)) {
      return { kind: 'not-found' };
    }
    return this.call(() => this.api.get<unknown>(`${site}/offline-refusals/${id}`), parseDetail);
  }

  // Marks the request as answered: the API deletes it (204), with the customer's details. It has no version and no body.
  async resolve(site: string, id: string): Promise<Outcome<true>> {
    if (!isRefusalRoute(site, id)) {
      return { kind: 'not-found' };
    }
    return this.call(() => this.api.delete<unknown>(`${site}/offline-refusals/${id}`), () => true as const);
  }

  private async call<T>(request: () => ReturnType<ApiClient['get']>, parse: (body: unknown) => T | null): Promise<Outcome<T>> {
    let body: unknown;
    try {
      body = await firstValueFrom(request());
    } catch (error) {
      return failureOf(error as ApiProblem, []);
    }
    const value = parse(body);
    return value === null ? { kind: 'failed', detail: UNREADABLE_ANSWER } : { kind: 'ok', value };
  }
}
