import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { type ApiProblem, ApiClient, isOffline } from '@aj/shared';
import { firstValueFrom } from 'rxjs';
import { type Outcome, failureOf } from '../consultations/consultation-api';
import { type HostStatus, parseHostStatus } from './host-status-models';

const UNREADABLE_ANSWER = 'The admin got an answer it could not read.';

// What the status call came to: an outcome, or a server error (a 5xx that is not the edge's 503). The sign-in check reads the database on
// every request, so a database that is down answers this before the status handler can say `db: "down"`; the page words it as that.
export type StatusOutcome = Outcome<HostStatus> | { readonly kind: 'server-error' };

// The admin's reads of the host. The PC is up when the API answers its status; the Pi is up when the edge, which served this page,
// answers its own /healthz (the same origin, so there is no cross-origin call, and the edge never calls the API for it).
@Injectable({ providedIn: 'root' })
export class HostStatusApi {
  private readonly api = inject(ApiClient);
  private readonly http = inject(HttpClient);

  async status(): Promise<StatusOutcome> {
    let body: unknown;
    try {
      body = await firstValueFrom(this.api.get<unknown>('status'));
    } catch (error) {
      const problem = error as ApiProblem;
      return !isOffline(problem) && problem.status >= 500 ? { kind: 'server-error' } : failureOf(problem, []);
    }
    const value = parseHostStatus(body);
    return value === null ? { kind: 'failed', detail: UNREADABLE_ANSWER } : { kind: 'ok', value };
  }

  // True when the edge answers `{"status":"ok"}` with a 200. Anything else (no answer, another status, another body) is false.
  async edgeIsUp(): Promise<boolean> {
    try {
      const body = await firstValueFrom(this.http.get<unknown>('/healthz'));
      return typeof body === 'object' && body !== null && (body as { status?: unknown }).status === 'ok';
    } catch {
      return false;
    }
  }
}
