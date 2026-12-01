import { Injectable, inject } from '@angular/core';
import { type ApiProblem, ApiClient } from '@aj/shared';
import { firstValueFrom } from 'rxjs';
import { type ConsultationFailure, type Outcome, failureOf } from '../consultations/consultation-api';
import { type Site, isSite } from '../consultations/consultation-models';
import { isDay } from '../appointments/appointment-models';
import { type Availability, type Blackout, DAYS, type OpeningRule, parseAvailability, parseBlackoutAnswer } from './availability-models';

// The JSON paths of the blackout form.
export const BLACKOUT_FIELDS = ['date', 'reason'] as const;

const UNREADABLE_ANSWER = 'The admin got an answer it could not read.';

// The admin's calls for a site's opening hours. Every call is a user action in the browser (the admin is client-rendered).
@Injectable({ providedIn: 'root' })
export class AvailabilityApi {
  private readonly api = inject(ApiClient);

  async get(site: string): Promise<Outcome<Availability>> {
    if (!isSite(site)) {
      return { kind: 'not-found' };
    }
    return this.call(() => this.api.get<unknown>(`${site}/availability`), parseAvailability, []);
  }

  // Replaces the whole set of rules. `expectedVersion` is the version the admin saw: a set that has changed since is a 409.
  async saveRules(site: Site, rules: readonly OpeningRule[], expectedVersion: string): Promise<Outcome<Availability>> {
    return this.call(
      () => this.api.put<unknown>(`${site}/availability/rules`, { rules, expectedVersion }),
      parseAvailability,
      [],
      (problem) => rulesFailure(problem, rules),
    );
  }

  async addBlackout(site: Site, date: string, reason: string): Promise<Outcome<Blackout>> {
    return this.call(
      () => this.api.post<unknown>(`${site}/availability/blackouts`, reason.trim() === '' ? { date } : { date, reason }),
      parseBlackoutAnswer,
      BLACKOUT_FIELDS,
    );
  }

  async removeBlackout(site: Site, date: string): Promise<Outcome<true>> {
    if (!isDay(date)) {
      return { kind: 'not-found' };
    }
    return this.call(() => this.api.delete<unknown>(`${site}/availability/blackouts/${date}`), () => true as const, BLACKOUT_FIELDS);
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
      return failure?.(error as ApiProblem) ?? failureOf(error as ApiProblem, fields);
    }
    const value = parse(body);
    return value === null ? { kind: 'failed', detail: UNREADABLE_ANSWER } : { kind: 'ok', value };
  }
}

// A 400 of the rules, said row by row: the API's messages are fixed sentences keyed by the JSON path of the field
// ("rules[2].closes"), and the row's index is the rule that was sent, so each sentence is put under its day's name. Anything
// that is not a row's ("rules", "expectedVersion") is said as it came.
function rulesFailure(problem: ApiProblem, sent: readonly OpeningRule[]): ConsultationFailure | null {
  if (problem.status !== 400) {
    return null;
  }
  const other: string[] = [];
  for (const [path, messages] of Object.entries(problem.errors ?? {})) {
    const row = /^rules\[(\d+)\]/.exec(path);
    const rule = row ? sent[Number(row[1])] : undefined;
    const day = rule ? DAYS.find((candidate) => candidate.dayOfWeek === rule.dayOfWeek)?.label : undefined;
    for (const message of messages) {
      const text = day ? `${day}: ${message}` : message;
      if (!other.includes(text)) {
        other.push(text);
      }
    }
  }
  return { kind: 'invalid', byField: {}, other: other.length > 0 ? other : ['The opening hours could not be read. Reload them and try again.'] };
}
