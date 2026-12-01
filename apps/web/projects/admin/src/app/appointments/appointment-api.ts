import { Injectable, inject } from '@angular/core';
import { type ApiProblem, ApiClient } from '@aj/shared';
import { firstValueFrom } from 'rxjs';
import { type Outcome, failureOf } from '../consultations/consultation-api';
import { type Site, isSite } from '../consultations/consultation-models';
import {
  type AppointmentDetail,
  type AppointmentList,
  type AppointmentStatus,
  type OpenStarts,
  isDay,
  parseAppointmentDetail,
  parseAppointmentList,
  parseOpenStarts,
} from './appointment-models';
import { type AppointmentFilters } from './appointment-filters';

// The calls of the appointment pages answer like the consultation calls (Outcome): ok, or why not (offline, not found, a 409
// with the API's sentence, field errors from a 400, rate limited, failed).

// The JSON paths of a save that the detail form has a place for.
export const SAVE_FIELDS = ['status', 'notes', 'date', 'time'] as const;

const UNREADABLE_ANSWER = 'The admin got an answer it could not read.';
const ID_SHAPE = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/;

// What a save sends: the status and version the admin saw (always), and what they changed.
export interface AppointmentChange {
  readonly expectedStatus: AppointmentStatus;
  // The detail's updatedAt, sent back exactly as it came: the appointment's version. The API refuses (409) a save made on an
  // older one, so a note typed over someone else's note at the same status is a conflict, not an overwrite.
  readonly expectedUpdatedAt: string;
  readonly status?: AppointmentStatus;
  readonly notes?: string;
  // A new start, in Chicago time: both together or neither.
  readonly date?: string;
  readonly time?: string;
}

// True for the route values that can name an appointment at all. Anything else is "not found" without a call: the site and the
// id come from the address bar, which anyone can type into.
export function isAppointmentRoute(site: string, id: string): site is Site {
  return isSite(site) && ID_SHAPE.test(id);
}

// The range a list is asked for, with the other filters.
export interface AppointmentQuery extends Pick<AppointmentFilters, 'site' | 'status' | 'q'> {
  readonly from: string;
  readonly to: string;
}

// The admin's calls for appointments. Every call is a user action in the browser (the admin is client-rendered).
@Injectable({ providedIn: 'root' })
export class AppointmentApi {
  private readonly api = inject(ApiClient);

  async list(query: AppointmentQuery): Promise<Outcome<AppointmentList>> {
    const params: Record<string, string> = { from: query.from, to: query.to };
    if (query.site) {
      params['site'] = query.site;
    }
    if (query.status) {
      params['status'] = query.status;
    }
    if (query.q.trim()) {
      params['q'] = query.q.trim();
    }
    return this.call(() => this.api.get<unknown>('appointments', params), parseAppointmentList);
  }

  async get(site: string, id: string): Promise<Outcome<AppointmentDetail>> {
    if (!isAppointmentRoute(site, id)) {
      return { kind: 'not-found' };
    }
    return this.call(() => this.api.get<unknown>(`${site}/appointments/${id}`), parseAppointmentDetail);
  }

  // The open starts of a Chicago date for this appointment (the appointment itself is not counted as taking its own time).
  async starts(site: string, id: string, date: string): Promise<Outcome<OpenStarts>> {
    if (!isAppointmentRoute(site, id) || !isDay(date)) {
      return { kind: 'not-found' };
    }
    return this.call(() => this.api.get<unknown>(`${site}/appointments/${id}/availability`, { date }), parseOpenStarts);
  }

  async save(site: Site, id: string, change: AppointmentChange): Promise<Outcome<AppointmentDetail>> {
    if (!isAppointmentRoute(site, id)) {
      return { kind: 'not-found' };
    }
    return this.call(() => this.api.patch<unknown>(`${site}/appointments/${id}`, change), parseAppointmentDetail);
  }

  private async call<T>(request: () => ReturnType<ApiClient['get']>, parse: (body: unknown) => T | null): Promise<Outcome<T>> {
    let body: unknown;
    try {
      body = await firstValueFrom(request());
    } catch (error) {
      return failureOf(error as ApiProblem, SAVE_FIELDS);
    }
    const value = parse(body);
    return value === null ? { kind: 'failed', detail: UNREADABLE_ANSWER } : { kind: 'ok', value };
  }
}
