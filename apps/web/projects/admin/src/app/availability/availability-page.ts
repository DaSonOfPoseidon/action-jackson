import { ChangeDetectionStrategy, Component, computed, effect, inject, signal, untracked } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router } from '@angular/router';
import { map } from 'rxjs';
import { dayLong, todayInChicago } from '../appointments/appointment-models';
import { statusOf } from '../consultations/consultation-api';
import { SITES, SITE_LABELS, type Site, isSite } from '../consultations/consultation-models';
import { type AdminStatusState, AdminStatus } from '../ui/admin-status';
import { AvailabilityApi } from './availability-api';
import {
  type Availability,
  type DayDraft,
  DAYS,
  EMPTY_SET_SENTENCE,
  OPENING_STEP_MAX,
  OPENING_STEP_MIN,
  REASON_MAX,
  draftKey,
  draftsFromRules,
  rulesFromDrafts,
} from './availability-models';

type Load = 'loading' | 'ready' | 'failed';
type Edit = 'open' | 'opens' | 'closes' | 'slotMinutes';

// A site's opening hours and blackout dates (/availability?site=lan). The site is in the address. The rules editor has a row for
// each day: a checkbox that opens or closes the day, and its first start, last start and the minutes between starts. Saving
// replaces the whole set and sends the version the admin saw (expectedVersion); a set changed by someone else since is a 409
// and the page offers to reload it. A set with no open day is refused here with the API's own sentence, and by the API too: days
// are closed with blackout dates, which are listed below and added or removed one at a time. Admins follow the same rules as
// customers, so a day is opened or closed here and nowhere else; appointments already booked are never touched. What the admin
// types while a save is out is kept.
@Component({
  selector: 'aj-availability',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [AdminStatus],
  styleUrl: './availability-page.css',
  template: `
    <div class="page-head">
      <div>
        <h1 class="page-title">Availability</h1>
        <p class="page-sub">When customers can book, and the dates the business is closed. Times are Central Time.</p>
      </div>
    </div>

    <div class="site-pick field">
      <label for="availability-site">Site</label>
      <select id="availability-site" class="select" (change)="setSite($any($event.target).value)">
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
          <section class="panel" aria-labelledby="rules-title">
            <h2 class="section-title" id="rules-title">Opening hours</h2>
            @if (view.rules.length === 0) {
              <p class="notice empty-note">No opening hours yet. Open a day and save to add the first hours.</p>
            }
            <form novalidate (submit)="saveRules($event)">
              <p class="hint" id="rules-hint">
                Customers can start an appointment at the first start, and then every step until the last start, on an open day. A day
                that is not open has no starts. Appointments that are already booked do not change.
              </p>
              @for (day of drafts(); track day.dayOfWeek) {
                <fieldset class="day" [class.closed]="!day.open">
                  <legend>{{ dayName(day.dayOfWeek) }}</legend>
                  <div class="open-line">
                    <input
                      type="checkbox"
                      [id]="'open-' + day.dayOfWeek"
                      [checked]="day.open"
                      (change)="edit(day.dayOfWeek, 'open', $any($event.target).checked)"
                    />
                    <label [for]="'open-' + day.dayOfWeek">Open on {{ dayName(day.dayOfWeek) }}</label>
                  </div>
                  <div class="times">
                    <div class="field">
                      <label [for]="'opens-' + day.dayOfWeek">First start</label>
                      <input
                        [id]="'opens-' + day.dayOfWeek"
                        class="input"
                        type="time"
                        [disabled]="!day.open"
                        [value]="day.opens"
                        (input)="edit(day.dayOfWeek, 'opens', $any($event.target).value)"
                      />
                    </div>
                    <div class="field">
                      <label [for]="'closes-' + day.dayOfWeek">Last start</label>
                      <input
                        [id]="'closes-' + day.dayOfWeek"
                        class="input"
                        type="time"
                        [disabled]="!day.open"
                        [value]="day.closes"
                        (input)="edit(day.dayOfWeek, 'closes', $any($event.target).value)"
                      />
                    </div>
                    <div class="field">
                      <label [for]="'step-' + day.dayOfWeek">Minutes between starts</label>
                      <input
                        [id]="'step-' + day.dayOfWeek"
                        class="input"
                        type="number"
                        inputmode="numeric"
                        [attr.min]="stepMin"
                        [attr.max]="stepMax"
                        step="5"
                        [disabled]="!day.open"
                        [value]="day.slotMinutes"
                        (input)="edit(day.dayOfWeek, 'slotMinutes', $any($event.target).value)"
                      />
                    </div>
                  </div>
                </fieldset>
              }
              <button type="submit" class="btn btn-primary" [disabled]="savingRules() || !rulesChanged()" [attr.aria-busy]="savingRules()">
                {{ savingRules() ? 'Saving…' : 'Save opening hours' }}
              </button>
            </form>
            <aj-admin-status class="status" [state]="rulesStatus()" reloadLabel="Reload the opening hours" (reload)="reload()" />
          </section>

          <section class="panel" aria-labelledby="blackouts-title">
            <h2 class="section-title" id="blackouts-title">Blackout dates</h2>
            <p class="hint">The business takes no bookings on these dates. A date that already has appointments can't be blacked out: move or cancel them first.</p>
            @if (view.blackouts.length === 0) {
              <p class="muted">No blackout dates from today on.</p>
            } @else {
              <ul class="blackouts">
                @for (blackout of view.blackouts; track blackout.date) {
                  <li>
                    <span class="date num">{{ dateText(blackout.date) }}</span>{{ ' ' }}
                    <span class="reason">{{ blackout.reason || 'No reason given' }}</span>{{ ' ' }}
                    <button
                      type="button"
                      class="btn btn-quiet"
                      [disabled]="removing() !== ''"
                      [attr.aria-label]="'Remove the blackout on ' + dateText(blackout.date)"
                      (click)="remove(blackout.date)"
                    >
                      Remove
                    </button>
                  </li>
                }
              </ul>
            }
            <form class="add" novalidate (submit)="add($event)">
              <h3 class="add-title">Add a blackout date</h3>
              <div class="add-fields">
                <div class="field">
                  <label for="blackout-date">Date</label>
                  <input id="blackout-date" class="input" type="date" [attr.min]="today" [value]="dateDraft()" (input)="dateDraft.set($any($event.target).value)" />
                </div>
                <div class="field grow">
                  <label for="blackout-reason">Reason (optional)</label>
                  <input
                    id="blackout-reason"
                    class="input"
                    type="text"
                    autocomplete="off"
                    [attr.maxlength]="reasonMax"
                    [value]="reasonDraft()"
                    (input)="reasonDraft.set($any($event.target).value)"
                  />
                </div>
              </div>
              <button type="submit" class="btn btn-primary" [disabled]="adding() || dateDraft() === ''" [attr.aria-busy]="adding()">
                {{ adding() ? 'Adding…' : 'Add blackout date' }}
              </button>
            </form>
            <aj-admin-status class="status" [state]="blackoutStatus()" reloadLabel="Reload the opening hours" (reload)="reload()" />
          </section>
        }
      }
    }
  `,
})
export class AvailabilityPage {
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly api = inject(AvailabilityApi);

  protected readonly sites = SITES;
  protected readonly siteLabels = SITE_LABELS;
  protected readonly stepMin = OPENING_STEP_MIN;
  protected readonly stepMax = OPENING_STEP_MAX;
  protected readonly reasonMax = REASON_MAX;
  // The earliest date the blackout field offers: today in Chicago.
  protected readonly today = todayInChicago();

  protected readonly site = toSignal(this.route.queryParamMap.pipe(map((params) => siteOf(params.get('site')))), {
    initialValue: siteOf(this.route.snapshot.queryParamMap.get('site')),
  });

  protected readonly load = signal<Load>('loading');
  protected readonly loadStatus = signal<AdminStatusState>({ kind: 'working', text: 'Loading the opening hours…' });
  protected readonly data = signal<Availability | null>(null);

  // The rules form: a row for each day, and the key of the rows as last loaded (to tell whether anything changed).
  protected readonly drafts = signal<readonly DayDraft[]>(draftsFromRules([]));
  private readonly loadedKey = signal('');
  protected readonly rulesChanged = computed(() => draftKey(this.drafts()) !== this.loadedKey());
  protected readonly savingRules = signal(false);
  protected readonly rulesStatus = signal<AdminStatusState>({ kind: 'idle' });

  // The blackout form.
  protected readonly dateDraft = signal('');
  protected readonly reasonDraft = signal('');
  protected readonly adding = signal(false);
  // The date being removed, or an empty text.
  protected readonly removing = signal('');
  protected readonly blackoutStatus = signal<AdminStatusState>({ kind: 'idle' });

  // Each load takes a number; an answer for an older load, or for a site the admin has since left, is ignored.
  private run = 0;

  constructor() {
    effect(() => {
      this.site();
      untracked(() => void this.fetch());
    });
  }

  protected dayName(dayOfWeek: number): string {
    return DAYS.find((day) => day.dayOfWeek === dayOfWeek)?.label ?? String(dayOfWeek);
  }

  protected dateText(date: string): string {
    return dayLong(date);
  }

  protected reload(): void {
    void this.fetch();
  }

  protected setSite(value: string): void {
    if (isSite(value) && value !== this.site()) {
      void this.router.navigate([], { relativeTo: this.route, queryParams: value === 'lan' ? {} : { site: value } });
    }
  }

  protected edit(dayOfWeek: number, field: Edit, value: string | boolean): void {
    this.drafts.update((drafts) =>
      drafts.map((draft) => (draft.dayOfWeek === dayOfWeek ? { ...draft, [field]: field === 'open' ? value === true : String(value) } : draft)),
    );
  }

  protected async saveRules(event: Event): Promise<void> {
    event.preventDefault();
    const view = this.data();
    if (!view || this.savingRules() || !this.rulesChanged()) {
      return;
    }
    const rules = rulesFromDrafts(this.drafts());
    if (rules.length === 0) {
      // Said here without a call, in the API's own words: it would refuse the same set.
      this.rulesStatus.set({ kind: 'invalid', errors: [], other: [EMPTY_SET_SENTENCE] });
      return;
    }
    const run = this.run;
    const site = this.site();
    // What the form held when it was sent: an edit made while the save is out is not part of it, and is kept.
    const sent = draftKey(this.drafts());
    this.savingRules.set(true);
    this.rulesStatus.set({ kind: 'working', text: 'Saving…' });
    const result = await this.api.saveRules(site, rules, view.version);
    if (run !== this.run) {
      return;
    }
    this.savingRules.set(false);
    if (result.kind === 'ok') {
      this.data.set(result.value);
      this.loadedKey.set(draftKey(draftsFromRules(result.value.rules)));
      if (draftKey(this.drafts()) === sent) {
        this.drafts.set(draftsFromRules(result.value.rules));
      }
      this.rulesStatus.set({ kind: 'done', text: 'Saved: the opening hours are updated.' });
    } else if (result.kind === 'invalid') {
      // The API's sentences, row by row (the API puts the day's name on each one).
      this.rulesStatus.set({ kind: 'invalid', errors: [], other: result.other });
    } else {
      this.rulesStatus.set(statusOf(result, 'opening hours'));
    }
  }

  protected async add(event: Event): Promise<void> {
    event.preventDefault();
    const view = this.data();
    if (!view || this.adding() || this.dateDraft() === '') {
      return;
    }
    const run = this.run;
    const sent = { date: this.dateDraft(), reason: this.reasonDraft() };
    this.adding.set(true);
    this.blackoutStatus.set({ kind: 'working', text: 'Adding…' });
    const result = await this.api.addBlackout(this.site(), sent.date, sent.reason);
    if (run !== this.run) {
      return;
    }
    this.adding.set(false);
    if (result.kind === 'ok') {
      this.data.update((current) =>
        current === null
          ? current
          : { ...current, blackouts: [...current.blackouts.filter((b) => b.date !== result.value.date), result.value].sort((a, b) => (a.date < b.date ? -1 : 1)) },
      );
      if (this.dateDraft() === sent.date && this.reasonDraft() === sent.reason) {
        this.dateDraft.set('');
        this.reasonDraft.set('');
      }
      this.blackoutStatus.set({ kind: 'done', text: `${dayLong(result.value.date)} is a blackout date.` });
    } else if (result.kind === 'invalid') {
      // The API's sentences for the date or the reason, said once each.
      const messages = [...Object.values(result.byField).flat(), ...result.other];
      this.blackoutStatus.set({ kind: 'invalid', errors: [], other: messages });
    } else {
      this.blackoutStatus.set(statusOf(result, 'blackout date'));
    }
  }

  protected async remove(date: string): Promise<void> {
    if (this.removing() !== '') {
      return;
    }
    const run = this.run;
    this.removing.set(date);
    this.blackoutStatus.set({ kind: 'working', text: 'Removing…' });
    const result = await this.api.removeBlackout(this.site(), date);
    if (run !== this.run) {
      return;
    }
    this.removing.set('');
    if (result.kind === 'ok' || result.kind === 'not-found') {
      // A date that is already gone is what the admin wanted: the list drops it either way.
      this.data.update((current) => (current === null ? current : { ...current, blackouts: current.blackouts.filter((b) => b.date !== date) }));
      this.blackoutStatus.set({ kind: 'done', text: `${dayLong(date)} is open for bookings again.` });
    } else {
      this.blackoutStatus.set(statusOf(result, 'blackout date'));
    }
  }

  private async fetch(): Promise<void> {
    const run = ++this.run;
    this.load.set('loading');
    this.loadStatus.set({ kind: 'working', text: 'Loading the opening hours…' });
    this.rulesStatus.set({ kind: 'idle' });
    this.blackoutStatus.set({ kind: 'idle' });
    this.savingRules.set(false);
    this.adding.set(false);
    this.removing.set('');
    const result = await this.api.get(this.site());
    if (run !== this.run) {
      return;
    }
    if (result.kind === 'ok') {
      this.data.set(result.value);
      const drafts = draftsFromRules(result.value.rules);
      this.drafts.set(drafts);
      this.loadedKey.set(draftKey(drafts));
      this.load.set('ready');
    } else {
      this.data.set(null);
      this.loadStatus.set(statusOf(result, 'opening hours'));
      this.load.set('failed');
    }
  }
}

function siteOf(value: string | null): Site {
  return isSite(value) ? value : 'lan';
}
