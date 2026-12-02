import { Injectable, inject } from '@angular/core';
import { type ApiProblem, ApiClient } from '@aj/shared';
import { firstValueFrom } from 'rxjs';
import { type Outcome, failureOf } from '../consultations/consultation-api';
import { type Performance, parsePerformance } from './performance-models';
import {
  type ErrorDetail,
  type ErrorFilters,
  type ErrorPage,
  type Visits,
  type VisitsFilters,
  isErrorRoute,
  parseErrorDetail,
  parseErrorPage,
  parseVisits,
} from './telemetry-models';

const UNREADABLE_ANSWER = 'The admin got an answer it could not read.';

// The admin's reads of the telemetry. Every call is a user action in the browser (the admin is client-rendered). None of them
// has a form, so a 400 has no field to go on: it is said as a failure of the question.
@Injectable({ providedIn: 'root' })
export class TelemetryApi {
  private readonly api = inject(ApiClient);

  async visits(filters: VisitsFilters): Promise<Outcome<Visits>> {
    const params: Record<string, string> = { from: filters.from, to: filters.to };
    if (filters.site) {
      params['site'] = filters.site;
    }
    return this.call(() => this.api.get<unknown>('telemetry/visits', params), parseVisits);
  }

  // The web vitals' p75 and the API's latency over the same days as the visits (the site narrows the vitals only).
  async performance(filters: VisitsFilters): Promise<Outcome<Performance>> {
    const params: Record<string, string> = { from: filters.from, to: filters.to };
    if (filters.site) {
      params['site'] = filters.site;
    }
    return this.call(() => this.api.get<unknown>('telemetry/performance', params), parsePerformance);
  }

  // One page of the error list, last seen first. `before` is the cursor the last page returned.
  async errors(filters: ErrorFilters, before: string | null): Promise<Outcome<ErrorPage>> {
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
    if (before) {
      params['before'] = before;
    }
    return this.call(() => this.api.get<unknown>('telemetry/errors', params), parseErrorPage);
  }

  async error(source: string, id: string): Promise<Outcome<ErrorDetail>> {
    if (!isErrorRoute(source, id)) {
      return { kind: 'not-found' };
    }
    return this.call(() => this.api.get<unknown>(`telemetry/errors/${source}/${id}`), parseErrorDetail);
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
