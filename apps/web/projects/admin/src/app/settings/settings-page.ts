import { ChangeDetectionStrategy, Component, computed, effect, inject, signal, untracked } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router } from '@angular/router';
import { type FormStatusError } from '@aj/shared';
import { map } from 'rxjs';
import { statusOf } from '../consultations/consultation-api';
import { SITES, SITE_LABELS, type Site, isSite } from '../consultations/consultation-models';
import { type AdminStatusState, AdminStatus } from '../ui/admin-status';
import { type SettingsSave, SettingsApi } from './settings-api';
import { BOOKING_LENGTH, INSTALL_LIMITS, INSTALL_SERVICES, type Settings, formatMoney } from './settings-models';

type Load = 'loading' | 'ready' | 'failed';

const RATE = /^\d+(\.\d+)?$/;
const WHOLE = /^\d+$/;

export const LABOR_EFFECTS_COPY =
  'The quote builder prices labor lines at the new rate at once. A quote that is already saved keeps its amounts until an admin saves it again in the builder, and invoices never change. No email is sent.';

export const INSTALL_EFFECTS_COPY = `The length of a car install booking is the sum of the times of the services on its quote, plus the adjustment of the vehicle's price entry if it has one, rounded up to the whole hour and held to ${BOOKING_LENGTH.min / 60} to ${BOOKING_LENGTH.max / 60} hours. The customer never chooses it. A change applies to the next booking: an appointment that is already booked keeps its length. No email is sent.`;

// A site's settings (/settings?site=lan): its hourly labor rate, and for the car site the base install time of each service. The
// site is in the address. A save sends the version of the settings the admin saw (expectedUpdatedAt); settings changed by someone
// else since are a 409 and the page offers to reload them, never overwriting silently. The page checks only that a text is a number:
// the range, the steps and the decimals are the API's to say, in its own words, under the field. What is shown is the API's,
// formatted. What the admin types is kept through a failed save.
@Component({
  selector: 'aj-settings',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [AdminStatus],
  styleUrl: './settings-page.css',
  template: `
    <div class="page-head">
      <div>
        <h1 class="page-title">Settings</h1>
        <p class="page-sub">What each site's quotes are priced with.</p>
      </div>
    </div>

    <div class="site-pick field">
      <label for="settings-site">Site</label>
      <select id="settings-site" class="select" (change)="setSite($any($event.target).value)">
        @for (candidate of sites; track candidate) {
          <option [value]="candidate" [selected]="site() === candidate">{{ siteLabels[candidate] }}</option>
        }
      </select>
    </div>

    @switch (load()) {
      @case ('loading') {
        <aj-admin-status [state]="loadStatus()" />
      }
      @case ('failed') {
        <aj-admin-status [state]="loadStatus()" [retryable]="true" (retry)="reload()" />
      }
      @case ('ready') {
        @if (data(); as view) {
          <section class="panel" aria-labelledby="rate-title">
            <h2 class="section-title" id="rate-title">Labor rate</h2>
            <p class="current-rate" aria-live="polite">
              @if (view.laborRate !== null) {
                Labor is priced at <strong class="num">{{ money(view.laborRate) }}</strong> an hour.
              } @else {
                <span>No usable labor rate is set, so a labor line can't be priced until you save one.</span>
              }
            </p>
            <form novalidate (submit)="save($event)">
              <div class="field">
                <label for="labor-rate">Hourly labor rate (US dollars)</label>
                <input
                  id="labor-rate"
                  class="input num"
                  type="text"
                  inputmode="decimal"
                  autocomplete="off"
                  [value]="draft()"
                  [attr.aria-invalid]="rateError() ? 'true' : null"
                  [attr.aria-describedby]="rateError() ? 'rate-hint rate-error' : 'rate-hint'"
                  (input)="draft.set($any($event.target).value)"
                />
                <p id="rate-hint" class="hint">Over 0 and at most 9999.99, with at most 2 decimals.</p>
                @if (rateError(); as text) {
                  <p id="rate-error" class="field-error"><span class="sr-only">Error: </span>{{ text }}</p>
                }
              </div>
              <p class="hint effects">{{ effects }}</p>

              @if (view.installMinutes !== null) {
                <fieldset class="times">
                  <legend class="section-title">Car install times</legend>
                  <p id="times-hint" class="hint">{{ installEffects }}</p>
                  @for (service of services; track service.value) {
                    <div class="field">
                      <label [for]="'install-' + service.value">Install time: {{ service.label }} (minutes)</label>
                      <input
                        [id]="'install-' + service.value"
                        class="input num"
                        type="text"
                        inputmode="numeric"
                        autocomplete="off"
                        [value]="timeDrafts()[service.value] ?? ''"
                        [attr.aria-invalid]="timeErrors()[service.value] ? 'true' : null"
                        [attr.aria-describedby]="timeErrors()[service.value] ? 'times-hint time-hint-' + service.value + ' time-error-' + service.value : 'times-hint time-hint-' + service.value"
                        (input)="setTime(service.value, $any($event.target).value)"
                      />
                      <p [id]="'time-hint-' + service.value" class="hint">{{ timeHint }}</p>
                      @if (timeErrors()[service.value]; as text) {
                        <p [id]="'time-error-' + service.value" class="field-error"><span class="sr-only">Error: </span>{{ text }}</p>
                      }
                    </div>
                  }
                </fieldset>
              }

              <button type="submit" class="btn btn-primary" [disabled]="saving() || !changed()" [attr.aria-busy]="saving()">
                {{ saving() ? 'Saving…' : view.installMinutes !== null ? 'Save settings' : 'Save labor rate' }}
              </button>
            </form>
            <aj-admin-status class="status" [state]="saveStatus()" reloadLabel="Reload the settings" (reload)="reload()" />
          </section>
        }
      }
    }
  `,
})
export class SettingsPage {
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly api = inject(SettingsApi);

  protected readonly sites = SITES;
  protected readonly siteLabels = SITE_LABELS;
  protected readonly effects = LABOR_EFFECTS_COPY;
  protected readonly installEffects = INSTALL_EFFECTS_COPY;
  protected readonly services = INSTALL_SERVICES;
  protected readonly timeHint = `Whole minutes from ${INSTALL_LIMITS.min} to ${INSTALL_LIMITS.max}, in steps of ${INSTALL_LIMITS.step}.`;

  protected readonly site = toSignal(this.route.queryParamMap.pipe(map((params) => siteOf(params.get('site')))), {
    initialValue: siteOf(this.route.snapshot.queryParamMap.get('site')),
  });

  protected readonly load = signal<Load>('loading');
  protected readonly loadStatus = signal<AdminStatusState>({ kind: 'working', text: 'Loading the settings…' });
  protected readonly data = signal<Settings | null>(null);

  // The fields: what they hold now, and what they held as last loaded (to tell whether anything changed).
  protected readonly draft = signal('');
  private readonly loadedText = signal('');
  protected readonly timeDrafts = signal<Readonly<Record<string, string>>>({});
  private readonly loadedTimes = signal<Readonly<Record<string, string>>>({});
  protected readonly changed = computed(
    () => this.draft().trim() !== this.loadedText() || this.changedServices().length > 0,
  );
  protected readonly saving = signal(false);
  protected readonly saveStatus = signal<AdminStatusState>({ kind: 'idle' });
  // The message under the field: the API's from its last 400, or the page's own when the text is not a number. It goes when the
  // admin changes the field.
  protected readonly rateError = signal('');
  protected readonly timeErrors = signal<Readonly<Record<string, string>>>({});

  // Each load takes a number; an answer for an older load, or for a site the admin has since left, is ignored.
  private run = 0;

  constructor() {
    effect(() => {
      this.site();
      untracked(() => void this.fetch());
    });
    effect(() => {
      this.draft();
      untracked(() => {
        if (this.rateError() !== '') {
          this.rateError.set('');
        }
      });
    });
  }

  protected money(amount: number): string {
    return formatMoney(amount);
  }

  protected reload(): void {
    void this.fetch();
  }

  protected setSite(value: string): void {
    if (isSite(value) && value !== this.site()) {
      void this.router.navigate([], { relativeTo: this.route, queryParams: value === 'lan' ? {} : { site: value } });
    }
  }

  protected setTime(service: string, text: string): void {
    this.timeDrafts.update((drafts) => ({ ...drafts, [service]: text }));
    if (this.timeErrors()[service] !== undefined) {
      this.timeErrors.update(({ [service]: _gone, ...rest }) => rest);
    }
  }

  // The services whose field holds something other than it did when the settings were loaded (car only: lan has no times).
  private changedServices(): string[] {
    if (this.data()?.installMinutes == null) {
      return [];
    }
    const drafts = this.timeDrafts();
    const loaded = this.loadedTimes();
    return this.services.map((service) => service.value).filter((value) => (drafts[value] ?? '').trim() !== (loaded[value] ?? ''));
  }

  protected async save(event: Event): Promise<void> {
    event.preventDefault();
    const view = this.data();
    if (!view || this.saving() || !this.changed()) {
      return;
    }
    const text = this.draft().trim();
    const changedServices = this.changedServices();
    const timeProblems: Record<string, string> = {};
    for (const service of changedServices) {
      const typed = (this.timeDrafts()[service] ?? '').trim();
      if (!WHOLE.test(typed)) {
        timeProblems[service] = typed === '' ? 'Enter the time in minutes.' : 'Enter a whole number of minutes, like 90.';
      }
    }
    const rateProblem = RATE.test(text) ? '' : text === '' ? 'Enter the hourly labor rate.' : 'Enter a number, like 50 or 47.50.';
    if (rateProblem !== '' || Object.keys(timeProblems).length > 0) {
      // Said here without a call: a text that is not a number is not one the API could read.
      this.showInvalid(rateProblem, timeProblems);
      return;
    }
    const run = this.run;
    // What the fields held when they were sent: an edit made while the save is out is not part of it, and is kept.
    const sent = this.draft();
    const sentTimes = this.timeDrafts();
    const body: SettingsSave =
      changedServices.length === 0
        ? { laborRate: Number(text) }
        : { laborRate: Number(text), installMinutes: Object.fromEntries(changedServices.map((service) => [service, Number((sentTimes[service] ?? '').trim())])) };
    this.saving.set(true);
    this.rateError.set('');
    this.timeErrors.set({});
    this.saveStatus.set({ kind: 'working', text: 'Saving…' });
    const result = await this.api.save(this.site(), body, view.updatedAt);
    if (run !== this.run) {
      return;
    }
    this.saving.set(false);
    switch (result.kind) {
      case 'ok': {
        this.data.set(result.value);
        this.loadedText.set(textOf(result.value));
        const loaded = timesOf(result.value);
        this.loadedTimes.set(loaded);
        if (this.draft() === sent) {
          this.draft.set(textOf(result.value));
        }
        // A time field the admin has not touched since the send takes the saved value; one typed meanwhile is kept.
        this.timeDrafts.update((drafts) =>
          Object.fromEntries(Object.entries(loaded).map(([service, minutes]) => [service, drafts[service] === sentTimes[service] ? minutes : (drafts[service] ?? minutes)])),
        );
        this.saveStatus.set({ kind: 'done', text: result.value.installMinutes === null ? 'Saved: the labor rate is updated.' : 'Saved: the settings are updated.' });
        return;
      }
      case 'invalid': {
        const byService: Record<string, string> = {};
        for (const service of this.services) {
          const messages = result.byField[`installMinutes.${service.value}`];
          if (messages !== undefined) {
            byService[service.value] = messages.join(' ');
          }
        }
        this.showInvalid(result.byField['laborRate']?.join(' ') ?? '', byService, [
          ...result.other,
          ...(result.byField['expectedUpdatedAt'] ?? []),
          ...(result.byField['installMinutes'] ?? []),
        ]);
        return;
      }
      default:
        this.saveStatus.set(statusOf(result, 'settings'));
    }
  }

  private showInvalid(rateMessage: string, timeMessages: Readonly<Record<string, string>>, other: readonly string[] = []): void {
    const errors: FormStatusError[] = [];
    if (rateMessage !== '') {
      errors.push({ fieldId: 'labor-rate', label: 'Hourly labor rate', message: rateMessage });
    }
    for (const service of this.services) {
      const message = timeMessages[service.value];
      if (message !== undefined) {
        errors.push({ fieldId: `install-${service.value}`, label: `Install time: ${service.label}`, message });
      }
    }
    this.rateError.set(rateMessage);
    this.timeErrors.set(timeMessages);
    this.saveStatus.set({ kind: 'invalid', errors, other });
  }

  private async fetch(): Promise<void> {
    const run = ++this.run;
    this.load.set('loading');
    this.loadStatus.set({ kind: 'working', text: 'Loading the settings…' });
    this.saveStatus.set({ kind: 'idle' });
    this.rateError.set('');
    this.timeErrors.set({});
    this.saving.set(false);
    const result = await this.api.get(this.site());
    if (run !== this.run) {
      return;
    }
    if (result.kind === 'ok') {
      this.data.set(result.value);
      this.draft.set(textOf(result.value));
      this.loadedText.set(textOf(result.value));
      const loaded = timesOf(result.value);
      this.timeDrafts.set(loaded);
      this.loadedTimes.set(loaded);
      this.load.set('ready');
    } else {
      this.data.set(null);
      this.loadStatus.set(statusOf(result, 'settings'));
      this.load.set('failed');
    }
  }
}

// The rate as the field shows it: empty when there is none.
function textOf(settings: Settings): string {
  return settings.laborRate === null ? '' : String(settings.laborRate);
}

// The install time of each contract service as its field shows it (a service the API did not send has an empty field).
function timesOf(settings: Settings): Record<string, string> {
  const times: Record<string, string> = {};
  for (const service of INSTALL_SERVICES) {
    const minutes = settings.installMinutes?.[service.value];
    if (minutes !== undefined) {
      times[service.value] = String(minutes);
    }
  }
  return times;
}

function siteOf(value: string | null): Site {
  return isSite(value) ? value : 'lan';
}
