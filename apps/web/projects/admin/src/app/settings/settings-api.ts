import { Injectable, inject } from '@angular/core';
import { type ApiProblem, ApiClient } from '@aj/shared';
import { firstValueFrom } from 'rxjs';
import { type Outcome, failureOf } from '../consultations/consultation-api';
import { type Site, isSite } from '../consultations/consultation-models';
import { type Settings, parseSettings } from './settings-models';

// The JSON paths of the labor rate form.
export const SETTINGS_FIELDS = ['laborRate', 'expectedUpdatedAt'] as const;

const UNREADABLE_ANSWER = 'The admin got an answer it could not read.';
const CHANGED = 'These settings changed since you opened them; reload them.';

// The admin's calls for a site's settings. Every call is a user action in the browser (the admin is client-rendered).
@Injectable({ providedIn: 'root' })
export class SettingsApi {
  private readonly api = inject(ApiClient);

  async get(site: string): Promise<Outcome<Settings>> {
    if (!isSite(site)) {
      return { kind: 'not-found' };
    }
    return this.call(() => this.api.get<unknown>(`${site}/settings`));
  }

  // Saves the labor rate. `expectedUpdatedAt` is the version the admin saw: settings that have changed since are a 409.
  async saveLaborRate(site: Site, laborRate: number, expectedUpdatedAt: string): Promise<Outcome<Settings>> {
    return this.call(() => this.api.put<unknown>(`${site}/settings`, { laborRate, expectedUpdatedAt }));
  }

  private async call(request: () => ReturnType<ApiClient['get']>): Promise<Outcome<Settings>> {
    let body: unknown;
    try {
      body = await firstValueFrom(request());
    } catch (error) {
      const problem = error as ApiProblem;
      const failed = failureOf(problem, SETTINGS_FIELDS);
      // The default sentence of a 409 talks about a request; these are settings.
      return failed.kind === 'conflict' && problem.detail === undefined ? { kind: 'conflict', detail: CHANGED } : failed;
    }
    const value = parseSettings(body);
    return value === null ? { kind: 'failed', detail: UNREADABLE_ANSWER } : { kind: 'ok', value };
  }
}
