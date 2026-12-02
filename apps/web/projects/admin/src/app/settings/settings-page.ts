import { ChangeDetectionStrategy, Component, computed, effect, inject, signal, untracked } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router } from '@angular/router';
import { type FormStatusError } from '@aj/shared';
import { map } from 'rxjs';
import { statusOf } from '../consultations/consultation-api';
import { SITES, SITE_LABELS, type Site, isSite } from '../consultations/consultation-models';
import { type AdminStatusState, AdminStatus } from '../ui/admin-status';
import { SettingsApi } from './settings-api';
import { type Settings, formatMoney } from './settings-models';

type Load = 'loading' | 'ready' | 'failed';

const RATE = /^\d+(\.\d+)?$/;

export const LABOR_EFFECTS_COPY =
  'The quote builder prices labor lines at the new rate at once. A quote that is already saved keeps its amounts until an admin saves it again in the builder, and invoices never change. No email is sent.';

// A site's settings (/settings?site=lan): its hourly labor rate. The site is in the address. A save sends the version of the settings
// the admin saw (expectedUpdatedAt); settings changed by someone else since are a 409 and the page offers to reload them, never
// overwriting silently. The page checks only that the text is a number: the range and the decimals are the API's to say, in its own
// words, under the field. The rate shown is the API's, formatted. What the admin types is kept through a failed save.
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
              <button type="submit" class="btn btn-primary" [disabled]="saving() || !changed()" [attr.aria-busy]="saving()">
                {{ saving() ? 'Saving…' : 'Save labor rate' }}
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

  protected readonly site = toSignal(this.route.queryParamMap.pipe(map((params) => siteOf(params.get('site')))), {
    initialValue: siteOf(this.route.snapshot.queryParamMap.get('site')),
  });

  protected readonly load = signal<Load>('loading');
  protected readonly loadStatus = signal<AdminStatusState>({ kind: 'working', text: 'Loading the settings…' });
  protected readonly data = signal<Settings | null>(null);

  // The field: what it holds now, and what it held as last loaded (to tell whether anything changed).
  protected readonly draft = signal('');
  private readonly loadedText = signal('');
  protected readonly changed = computed(() => this.draft().trim() !== this.loadedText());
  protected readonly saving = signal(false);
  protected readonly saveStatus = signal<AdminStatusState>({ kind: 'idle' });
  // The message under the field: the API's from its last 400, or the page's own when the text is not a number. It goes when the
  // admin changes the field.
  protected readonly rateError = signal('');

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

  protected async save(event: Event): Promise<void> {
    event.preventDefault();
    const view = this.data();
    if (!view || this.saving() || !this.changed()) {
      return;
    }
    const text = this.draft().trim();
    if (!RATE.test(text)) {
      // Said here without a call: a text that is not a number is not a rate the API could read.
      this.showInvalid(text === '' ? 'Enter the hourly labor rate.' : 'Enter a number, like 50 or 47.50.');
      return;
    }
    const run = this.run;
    // What the field held when it was sent: an edit made while the save is out is not part of it, and is kept.
    const sent = this.draft();
    this.saving.set(true);
    this.rateError.set('');
    this.saveStatus.set({ kind: 'working', text: 'Saving…' });
    const result = await this.api.saveLaborRate(this.site(), Number(text), view.updatedAt);
    if (run !== this.run) {
      return;
    }
    this.saving.set(false);
    switch (result.kind) {
      case 'ok':
        this.data.set(result.value);
        this.loadedText.set(textOf(result.value));
        if (this.draft() === sent) {
          this.draft.set(textOf(result.value));
        }
        this.saveStatus.set({ kind: 'done', text: 'Saved: the labor rate is updated.' });
        return;
      case 'invalid':
        this.showInvalid(result.byField['laborRate']?.join(' ') ?? '', result.other, result.byField['expectedUpdatedAt']);
        return;
      default:
        this.saveStatus.set(statusOf(result, 'settings'));
    }
  }

  private showInvalid(rateMessage: string, other: readonly string[] = [], versionMessages: readonly string[] = []): void {
    const errors: FormStatusError[] = rateMessage === '' ? [] : [{ fieldId: 'labor-rate', label: 'Hourly labor rate', message: rateMessage }];
    this.rateError.set(rateMessage);
    this.saveStatus.set({ kind: 'invalid', errors, other: [...other, ...versionMessages] });
  }

  private async fetch(): Promise<void> {
    const run = ++this.run;
    this.load.set('loading');
    this.loadStatus.set({ kind: 'working', text: 'Loading the settings…' });
    this.saveStatus.set({ kind: 'idle' });
    this.rateError.set('');
    this.saving.set(false);
    const result = await this.api.get(this.site());
    if (run !== this.run) {
      return;
    }
    if (result.kind === 'ok') {
      this.data.set(result.value);
      this.draft.set(textOf(result.value));
      this.loadedText.set(textOf(result.value));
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

function siteOf(value: string | null): Site {
  return isSite(value) ? value : 'lan';
}
