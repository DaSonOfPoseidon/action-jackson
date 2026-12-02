import { Injectable, inject } from '@angular/core';
import { type ApiProblem, ApiClient } from '@aj/shared';
import { firstValueFrom } from 'rxjs';
import { type ConsultationFailure, type Outcome, failureOf } from '../consultations/consultation-api';
import { type Site } from '../consultations/consultation-models';
import { ITEM_FIELDS } from './catalog-draft';
import { type CatalogDetail, type CatalogFilters, type CatalogList, isItemRoute, parseCatalogDetail, parseCatalogList } from './catalog-models';

const UNREADABLE_ANSWER = 'The admin got an answer it could not read.';
const CHANGE_FAILED = 'This item changed since you opened it; reload it.';
const PART_PATH = /^components\[(\d+)\]\.(componentId|quantity)$/;

// The JSON paths the item form has a place for: every field of the item, and the version.
export const ITEM_ERROR_FIELDS: readonly string[] = [...ITEM_FIELDS, 'expectedUpdatedAt'];

// The admin's calls for the catalog of a site. Every call is a user action in the browser (the admin is client-rendered). The
// site and the id come from the address bar: a value that cannot name an item is "not found" without a call.
@Injectable({ providedIn: 'root' })
export class CatalogApi {
  private readonly api = inject(ApiClient);

  async list(filters: CatalogFilters): Promise<Outcome<CatalogList>> {
    const params: Record<string, string> = {};
    if (filters.active !== 'all') {
      params['active'] = filters.active;
    }
    if (filters.q.trim()) {
      params['q'] = filters.q.trim();
    }
    if (filters.category.trim()) {
      params['category'] = filters.category.trim();
    }
    return this.call(() => this.api.get<unknown>(`${filters.site}/catalog`, params), parseCatalogList, ITEM_ERROR_FIELDS);
  }

  async get(site: string, id: string): Promise<Outcome<CatalogDetail>> {
    if (!isItemRoute(site, id)) {
      return { kind: 'not-found' };
    }
    return this.call(() => this.api.get<unknown>(`${site}/catalog/${id}`), parseCatalogDetail, ITEM_ERROR_FIELDS);
  }

  // Makes an item. The answer is its detail (a 201).
  async create(site: Site, body: Readonly<Record<string, unknown>>): Promise<Outcome<CatalogDetail>> {
    return this.call(() => this.api.post<unknown>(`${site}/catalog`, body), parseCatalogDetail, ITEM_ERROR_FIELDS);
  }

  async save(site: Site, id: string, body: Readonly<Record<string, unknown>>): Promise<Outcome<CatalogDetail>> {
    if (!isItemRoute(site, id)) {
      return { kind: 'not-found' };
    }
    return this.call(() => this.api.put<unknown>(`${site}/catalog/${id}`, body), parseCatalogDetail, ITEM_ERROR_FIELDS);
  }

  async setActive(site: Site, id: string, isActive: boolean, expectedUpdatedAt: string): Promise<Outcome<CatalogDetail>> {
    if (!isItemRoute(site, id)) {
      return { kind: 'not-found' };
    }
    return this.call(
      () => this.api.patch<unknown>(`${site}/catalog/${id}/active`, { isActive, expectedUpdatedAt }),
      parseCatalogDetail,
      ['isActive', 'expectedUpdatedAt'],
    );
  }

  // Replaces the item's whole parts list. `sent` is the codes of the parts in the order sent, so a 400 about a line can say which part.
  async saveParts(site: Site, id: string, body: Readonly<Record<string, unknown>>, sent: readonly string[]): Promise<Outcome<CatalogDetail>> {
    if (!isItemRoute(site, id)) {
      return { kind: 'not-found' };
    }
    return this.call(
      () => this.api.put<unknown>(`${site}/catalog/${id}/components`, body),
      parseCatalogDetail,
      [],
      (problem) => partsFailure(problem, sent),
    );
  }

  async remove(site: Site, id: string, expectedUpdatedAt: string): Promise<Outcome<true>> {
    if (!isItemRoute(site, id)) {
      return { kind: 'not-found' };
    }
    return this.call(() => this.api.delete<unknown>(`${site}/catalog/${id}`, { expectedUpdatedAt }), () => true as const, ['expectedUpdatedAt']);
  }

  private async call<T>(
    request: () => ReturnType<ApiClient['get']>,
    parse: (body: unknown) => T | null,
    fields: readonly string[],
    failure?: (problem: ApiProblem) => ConsultationFailure | null,
  ): Promise<Outcome<T>> {
    let body: unknown;
    try {
      body = await firstValueFrom(request());
    } catch (error) {
      const problem = error as ApiProblem;
      const failed = failure?.(problem) ?? failureOf(problem, fields);
      // The default sentence of a 409 talks about a request; this is an item.
      return failed.kind === 'conflict' && problem.detail === undefined ? { kind: 'conflict', detail: CHANGE_FAILED } : failed;
    }
    const value = parse(body);
    return value === null ? { kind: 'failed', detail: UNREADABLE_ANSWER } : { kind: 'ok', value };
  }
}

// A 400 of the parts list, said part by part: the API's messages are fixed sentences keyed by the JSON path of the field
// ("components[2].quantity"), and the index is the part that was sent, so each sentence is put under its part's code. Anything that
// is not a part's ("components", "expectedUpdatedAt") is said as it came.
function partsFailure(problem: ApiProblem, sent: readonly string[]): ConsultationFailure | null {
  if (problem.status !== 400) {
    return null;
  }
  const other: string[] = [];
  for (const [path, messages] of Object.entries(problem.errors ?? {})) {
    const part = PART_PATH.exec(path);
    const code = part ? sent[Number(part[1])] : undefined;
    for (const message of messages) {
      const text = code ? `${code}: ${message}` : message;
      if (!other.includes(text)) {
        other.push(text);
      }
    }
  }
  return { kind: 'invalid', byField: {}, other: other.length > 0 ? other : ['The parts could not be read. Reload the item and try again.'] };
}
