import { Injectable, inject } from '@angular/core';
import { type ApiProblem, ApiClient, isOffline, mapFieldErrors } from '@aj/shared';
import { firstValueFrom } from 'rxjs';
import { type AdminStatusState } from '../ui/admin-status';
import {
  type ConsultationDetail,
  type ConsultationFilters,
  type ConsultationPage,
  type ConsultationStatus,
  type Site,
  isSite,
  parseDetail,
  parsePage,
} from './consultation-models';

// Why a call did not give its answer. The page turns these into its status message; the sentences of a 404, a 409 and a
// 429 are the API's own, written to be read by the admin.
export type ConsultationFailure =
  | { readonly kind: 'offline' }
  | { readonly kind: 'not-found' }
  | { readonly kind: 'conflict'; readonly detail: string }
  | { readonly kind: 'invalid'; readonly byField: Readonly<Record<string, readonly string[]>>; readonly other: readonly string[] }
  | { readonly kind: 'rate-limited'; readonly detail?: string; readonly retryAfter?: number }
  | { readonly kind: 'failed'; readonly detail?: string };

export type Outcome<T> = { readonly kind: 'ok'; readonly value: T } | ConsultationFailure;

export const SAVE_FIELDS = ['status', 'adminNotes'] as const;
const UNREADABLE_CHANGE = 'The change could not be read. Reload the request and try again.';
const UNREADABLE_ANSWER = 'The admin got an answer it could not read.';
const REQUEST_NUMBER = /^[0-9]{8}$/;

// What a save sends: the status the admin saw (always), and what they changed.
export interface ConsultationChange {
  readonly expectedStatus: ConsultationStatus;
  // The detail's updatedAt, sent back exactly as it came: the request's version. The API refuses (409) a save made on an
  // older one, so a note typed over someone else's note at the same status is a conflict, not an overwrite.
  readonly expectedUpdatedAt: string;
  readonly status?: ConsultationStatus;
  readonly adminNotes?: string;
}

// True for the route values that can name a request at all. Anything else is "not found" without a call: the site and the
// number come from the address bar, which anyone can type into.
export function isRequestRoute(site: string, requestNumber: string): site is Site {
  return isSite(site) && REQUEST_NUMBER.test(requestNumber);
}

// The admin's calls for consultation requests. Every call is a user action in the browser (the admin is client-rendered).
@Injectable({ providedIn: 'root' })
export class ConsultationApi {
  private readonly api = inject(ApiClient);

  // One page of the list, newest first. `before` is the cursor the last page returned.
  async list(filters: ConsultationFilters, before: string | null, limit?: number): Promise<Outcome<ConsultationPage>> {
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
    if (before) {
      params['before'] = before;
    }
    if (limit) {
      params['limit'] = String(limit);
    }
    return this.call(() => this.api.get<unknown>('consultations', params), parsePage);
  }

  async get(site: string, requestNumber: string): Promise<Outcome<ConsultationDetail>> {
    if (!isRequestRoute(site, requestNumber)) {
      return { kind: 'not-found' };
    }
    return this.call(() => this.api.get<unknown>(`${site}/consultations/${requestNumber}`), parseDetail);
  }

  async save(site: Site, requestNumber: string, change: ConsultationChange): Promise<Outcome<ConsultationDetail>> {
    if (!isRequestRoute(site, requestNumber)) {
      return { kind: 'not-found' };
    }
    return this.call(() => this.api.patch<unknown>(`${site}/consultations/${requestNumber}`, change), parseDetail);
  }

  private async call<T>(request: () => ReturnType<ApiClient['get']>, parse: (body: unknown) => T | null): Promise<Outcome<T>> {
    let body: unknown;
    try {
      body = await firstValueFrom(request());
    } catch (error) {
      return failureOf(error as ApiProblem);
    }
    const value = parse(body);
    return value === null ? { kind: 'failed', detail: UNREADABLE_ANSWER } : { kind: 'ok', value };
  }
}

// `fields` are the JSON paths the page has a place for (the consultation form's by default).
export function failureOf(problem: ApiProblem, fields: readonly string[] = SAVE_FIELDS): ConsultationFailure {
  if (isOffline(problem)) {
    return { kind: 'offline' };
  }
  switch (problem.status) {
    case 404:
      return { kind: 'not-found' };
    case 409:
      return { kind: 'conflict', detail: problem.detail ?? 'This request changed since you opened it; reload it.' };
    case 400: {
      const sorted = mapFieldErrors(problem.errors, fields, UNREADABLE_CHANGE);
      return { kind: 'invalid', byField: sorted.byField, other: sorted.other };
    }
    case 429:
      return { kind: 'rate-limited', detail: problem.detail, retryAfter: problem.retryAfter };
    default:
      return { kind: 'failed', detail: undefined };
  }
}

// The failure of a call as the status component says it. `loadFailed` names what could not be loaded.
export function statusOf(failure: ConsultationFailure, noun: string): AdminStatusState {
  switch (failure.kind) {
    case 'offline':
      return { kind: 'offline' };
    case 'rate-limited':
      return { kind: 'rate-limited', detail: failure.detail, retryAfter: failure.retryAfter };
    case 'conflict':
      return { kind: 'conflict', detail: failure.detail };
    case 'not-found':
      return { kind: 'failed', detail: `The ${noun} could not be found.` };
    case 'invalid':
      return { kind: 'failed', detail: `The ${noun} could not be asked for.` };
    default:
      return { kind: 'failed', detail: failure.detail ?? `The ${noun} could not be loaded.` };
  }
}
