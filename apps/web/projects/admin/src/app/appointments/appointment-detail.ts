import { ChangeDetectionStrategy, Component, computed, effect, inject, signal, untracked } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { type FormStatusError } from '@aj/shared';
import { map } from 'rxjs';
import { AttachmentsPanel } from '../attachments/attachments-panel';
import { statusOf } from '../consultations/consultation-api';
import { siteLabel } from '../consultations/consultation-models';
import { type AdminStatusState, AdminStatus } from '../ui/admin-status';
import { AppointmentStatusBadge, SiteBadge } from '../ui/badges';
import { DetailPanel } from '../ui/detail-panel';
import { type AppointmentChange, AppointmentApi } from './appointment-api';
import { AppointmentMemory } from './appointment-filters';
import {
  type AppointmentDetail,
  type AppointmentStatus,
  type HistoryRow,
  NOTES_MAX,
  appointmentStatusLabel,
  chicagoClock,
  chicagoDay,
  clockLabel,
  formatTime,
  formatWhen,
  isAppointmentStatus,
  isDay,
  todayInChicago,
} from './appointment-models';

type Load = 'loading' | 'ready' | 'missing' | 'failed';
type Field = 'status' | 'notes' | 'date' | 'time';

const FIELD_IDS: Readonly<Record<Field, string>> = { status: 'detail-status', notes: 'detail-notes', date: 'detail-date', time: 'detail-time' };
const FIELD_LABELS: Readonly<Record<Field, string>> = { status: 'Status', notes: 'Notes', date: 'New date', time: 'New start time' };
const FIELDS: readonly Field[] = ['status', 'notes', 'date', 'time'];
const NOT_GIVEN = 'Not given';

// What the form held when a save was sent, to tell an edit made while it was out from the part that was saved.
interface Sent {
  readonly status: AppointmentStatus;
  readonly notes: string;
  readonly date: string;
  readonly time: string;
}

// One appointment (/appointments/:site/:id): who and when, a form to move it along, keep notes and give it a new time, and
// the history of every change. The status select offers the current status and exactly the moves the API listed in
// `allowedStatuses`; the new-time fields are offered while the chosen status is one the API listed in `rescheduleStatuses`; the
// page has no rules of its own about either. A new date asks the API which starts are open that day (the same rules as the
// public booking, with this appointment not counted as taking its own time). A save sends the version the admin saw
// (expectedStatus, expectedUpdatedAt), and when someone else has changed the appointment since, the API says so with a 409 and
// the page offers to reload it, never overwriting silently. What the admin types while a save is out is kept.
@Component({
  selector: 'aj-appointment-detail',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [AdminStatus, AppointmentStatusBadge, AttachmentsPanel, DetailPanel, RouterLink, SiteBadge],
  styleUrl: './appointment-detail.css',
  template: `
    <p class="back"><a [routerLink]="['/appointments']" [queryParams]="memory.params()">Back to appointments</a></p>

    @switch (load()) {
      @case ('loading') {
        <aj-admin-status [state]="loadStatus()" />
      }
      @case ('missing') {
        <div class="panel">
          <h1 class="page-title">Appointment not found</h1>
          <p class="muted">There is no appointment with this address on this site. It may have been mistyped.</p>
        </div>
      }
      @case ('failed') {
        <aj-admin-status [state]="loadStatus()" [retryable]="true" (retry)="reload()" />
      }
      @case ('ready') {
        @if (detail(); as d) {
          <div class="page-head">
            <div>
              <h1 class="page-title">{{ d.customer.name }}</h1>
              <p class="page-sub identity">
                <span>{{ d.kindLabel }}</span>
                <aj-site-badge [site]="d.site" />
                <aj-appointment-status [status]="d.status" />
              </p>
              <p class="when num">{{ when(d.startsAt) }} – {{ time(d.endsAt) }} Central Time</p>
            </div>
          </div>

          <div class="layout">
            <aj-detail-panel class="manage" heading="Update this appointment" titleId="manage-title">
              <form novalidate (submit)="save($event)">
                <div class="field">
                  <label for="detail-status">Status</label>
                  <select
                    id="detail-status"
                    class="select"
                    [disabled]="d.allowedStatuses.length === 0"
                    [attr.aria-invalid]="fieldInvalid('status')"
                    [attr.aria-describedby]="describedBy('status', 'status-hint')"
                    (change)="statusDraft.set($any($event.target).value)"
                  >
                    <option [value]="d.status" [selected]="statusDraft() === d.status">{{ label(d.status) }} (current)</option>
                    @for (allowed of d.allowedStatuses; track allowed) {
                      <option [value]="allowed" [selected]="statusDraft() === allowed">{{ label(allowed) }}</option>
                    }
                  </select>
                  <p id="status-hint" class="hint">
                    @if (d.allowedStatuses.length > 0) {
                      Only the moves allowed from {{ label(d.status) }} are listed.
                    } @else {
                      A completed appointment is final, so its status can't change. You can still keep notes.
                    }
                  </p>
                  @if (fieldError('status'); as text) {
                    <p id="status-error" class="field-error"><span class="sr-only">Error: </span>{{ text }}</p>
                  }
                </div>

                <div class="field">
                  <label for="detail-notes">Notes</label>
                  <textarea
                    id="detail-notes"
                    class="textarea"
                    [attr.maxlength]="notesMax"
                    [value]="notesDraft()"
                    [attr.aria-invalid]="fieldInvalid('notes')"
                    [attr.aria-describedby]="describedBy('notes', 'notes-hint')"
                    (input)="notesDraft.set($any($event.target).value)"
                  ></textarea>
                  <p id="notes-hint" class="hint num">{{ notesDraft().length }} of {{ notesMax }} characters. These are the notes the customer wrote when booking, and what an admin adds.</p>
                  @if (fieldError('notes'); as text) {
                    <p id="notes-error" class="field-error"><span class="sr-only">Error: </span>{{ text }}</p>
                  }
                </div>

                @if (canReschedule()) {
                  <fieldset class="field reschedule">
                    <legend>Give it a new time</legend>
                    <p id="reschedule-hint" class="hint">Leave the date blank to keep {{ when(d.startsAt) }}. The length stays {{ lengthText(d) }}. Times are Central Time.</p>
                    <div class="field">
                      <label for="detail-date">New date</label>
                      <input
                        id="detail-date"
                        class="input"
                        type="date"
                        [attr.min]="today"
                        [value]="dateDraft()"
                        [attr.aria-invalid]="fieldInvalid('date')"
                        [attr.aria-describedby]="describedBy('date', 'reschedule-hint')"
                        (input)="pickDate($any($event.target).value)"
                      />
                      @if (fieldError('date'); as text) {
                        <p id="date-error" class="field-error"><span class="sr-only">Error: </span>{{ text }}</p>
                      }
                    </div>
                    @if (dateDraft() !== '') {
                      <div class="field">
                        <label for="detail-time">New start time (Central Time)</label>
                        <select
                          id="detail-time"
                          class="select"
                          [disabled]="starts().kind !== 'ready' || starts().list.length === 0"
                          [attr.aria-invalid]="fieldInvalid('time')"
                          [attr.aria-describedby]="describedBy('time', 'time-hint')"
                          (change)="timeDraft.set($any($event.target).value)"
                        >
                          <option value="" [selected]="timeDraft() === ''">Choose a start</option>
                          @for (start of starts().list; track start) {
                            <option [value]="start" [selected]="timeDraft() === start">{{ clock(start) }}</option>
                          }
                        </select>
                        <p id="time-hint" class="hint" role="status">{{ startsHint() }}</p>
                        @if (fieldError('time'); as text) {
                          <p id="time-error" class="field-error"><span class="sr-only">Error: </span>{{ text }}</p>
                        }
                      </div>
                    }
                    <aj-admin-status [state]="startsStatus()" [retryable]="true" (retry)="loadStarts()" />
                  </fieldset>
                }

                <button type="submit" class="btn btn-primary" [disabled]="saving() || !changed()" [attr.aria-busy]="saving()">
                  {{ saving() ? 'Saving…' : 'Save changes' }}
                </button>
              </form>
              <aj-admin-status class="save-status" [state]="saveStatus()" reloadLabel="Reload this appointment" (reload)="reload()" />
            </aj-detail-panel>

            <div class="facts-column">
              <aj-detail-panel heading="Customer" titleId="customer-title">
                <dl class="facts">
                  <dt>Name</dt>
                  <dd>{{ d.customer.name }}</dd>
                  <dt>Email</dt>
                  <dd><a [href]="'mailto:' + d.customer.email">{{ d.customer.email }}</a></dd>
                  <dt>Phone</dt>
                  <dd>
                    @if (d.customer.phone) {
                      <a [href]="'tel:' + dialable(d.customer.phone)">{{ d.customer.phone }}</a>
                    } @else {
                      <span class="muted">{{ notGiven }}</span>
                    }
                  </dd>
                  <dt>Address</dt>
                  <dd>
                    @for (line of d.customer.addressLines; track $index) {
                      <span class="line">{{ line }}</span>
                    } @empty {
                      <span class="muted">{{ notGiven }}</span>
                    }
                  </dd>
                </dl>
              </aj-detail-panel>

              <aj-detail-panel heading="Appointment" titleId="appointment-title">
                <dl class="facts">
                  <dt>Site</dt>
                  <dd>{{ siteName(d.site) }}</dd>
                  <dt>Kind</dt>
                  <dd>{{ d.kindLabel }}</dd>
                  <dt>Starts</dt>
                  <dd class="num">{{ when(d.startsAt) }}</dd>
                  <dt>Ends</dt>
                  <dd class="num">{{ when(d.endsAt) }}</dd>
                  <dt>Length</dt>
                  <dd>{{ lengthText(d) }}</dd>
                  <dt>Quote</dt>
                  <dd class="num">
                    @if (d.quoteNumber) {
                      <a [routerLink]="['/quotes', d.site, d.quoteNumber]">{{ d.quoteNumber }}</a>
                    } @else {
                      None
                    }
                  </dd>
                  <dt>Booked</dt>
                  <dd class="num">{{ when(d.createdAt) }}</dd>
                  <dt>Last changed</dt>
                  <dd class="num">{{ when(d.updatedAt) }}</dd>
                </dl>
              </aj-detail-panel>

              <aj-detail-panel heading="History" titleId="history-title">
                @if (d.history.length === 0) {
                  <p class="muted">No changes are recorded for this appointment.</p>
                } @else {
                  <ol class="history">
                    @for (row of d.history; track $index) {
                      <li>
                        <span class="at num">{{ when(row.at) }}</span>{{ ' ' }}
                        <span class="what">{{ historyText(row) }}</span>{{ ' ' }}
                        <span class="by muted">by {{ row.actor }}</span>
                      </li>
                    }
                  </ol>
                }
              </aj-detail-panel>
            </div>
          </div>

          <aj-attachments-panel [site]="d.site" kind="appointments" [owner]="d.id" />
        }
      }
    }
  `,
})
export class AppointmentDetailPage {
  private readonly route = inject(ActivatedRoute);
  private readonly api = inject(AppointmentApi);
  protected readonly memory = inject(AppointmentMemory);

  protected readonly notesMax = NOTES_MAX;
  protected readonly notGiven = NOT_GIVEN;
  // The earliest date the date field offers: today in Chicago.
  protected readonly today = todayInChicago();

  private readonly params = toSignal(this.route.paramMap.pipe(map((params) => ({ site: params.get('site') ?? '', id: params.get('id') ?? '' }))), {
    initialValue: { site: this.route.snapshot.paramMap.get('site') ?? '', id: this.route.snapshot.paramMap.get('id') ?? '' },
  });

  protected readonly load = signal<Load>('loading');
  protected readonly loadStatus = signal<AdminStatusState>({ kind: 'working', text: 'Loading the appointment…' });
  protected readonly detail = signal<AppointmentDetail | null>(null);

  // The form: what the controls hold now. The status draft is the current status until the admin picks a move; the date and
  // time drafts are empty until the admin gives the appointment a new time.
  protected readonly statusDraft = signal<AppointmentStatus>('Scheduled');
  protected readonly notesDraft = signal('');
  protected readonly dateDraft = signal('');
  protected readonly timeDraft = signal('');
  protected readonly saving = signal(false);
  protected readonly saveStatus = signal<AdminStatusState>({ kind: 'idle' });
  // The API's messages by field, from its last 400. They go when the admin changes the form.
  private readonly fieldErrors = signal<Readonly<Record<string, readonly string[]>>>({});

  // The open starts of the chosen date: loading, the list, or why there is none.
  protected readonly starts = signal<{ readonly kind: 'idle' | 'loading' | 'ready' | 'failed'; readonly date: string; readonly list: readonly string[] }>({
    kind: 'idle',
    date: '',
    list: [],
  });
  protected readonly startsStatus = signal<AdminStatusState>({ kind: 'idle' });

  protected readonly canReschedule = computed(() => {
    const d = this.detail();
    return d !== null && d.rescheduleStatuses.includes(this.statusDraft());
  });
  protected readonly moved = computed(() => {
    const d = this.detail();
    return d !== null && this.statusDraft() !== d.status;
  });
  protected readonly notesChanged = computed(() => {
    const d = this.detail();
    return d !== null && this.notesDraft().trim() !== (d.notes ?? '');
  });
  // A new time is a date and one of its open starts that differ from the appointment's own.
  protected readonly rescheduled = computed(() => {
    const d = this.detail();
    if (d === null || !this.canReschedule() || !isDay(this.dateDraft()) || this.timeDraft() === '') {
      return false;
    }
    return this.dateDraft() !== chicagoDay(d.startsAt) || this.timeDraft() !== chicagoClock(d.startsAt);
  });
  protected readonly changed = computed(() => this.moved() || this.notesChanged() || this.rescheduled());
  protected readonly startsHint = computed(() => {
    const starts = this.starts();
    if (starts.kind === 'loading') {
      return 'Looking for open starts…';
    }
    if (starts.kind === 'ready' && starts.list.length === 0) {
      return 'No start is open on that date: it is closed, fully booked or outside the dates that can be booked.';
    }
    return starts.kind === 'ready' ? 'Only starts that are open are listed.' : '';
  });

  // Each load takes a number; an answer for an older load, or for an appointment the admin has since left, is ignored.
  private run = 0;
  private startsRun = 0;

  constructor() {
    effect(() => {
      this.params();
      untracked(() => void this.fetch());
    });
    // Editing the form clears the messages of the last failed save.
    effect(() => {
      this.statusDraft();
      this.notesDraft();
      this.dateDraft();
      this.timeDraft();
      untracked(() => {
        if (Object.keys(this.fieldErrors()).length > 0) {
          this.fieldErrors.set({});
        }
      });
    });
  }

  protected label(status: string): string {
    return appointmentStatusLabel(status);
  }

  protected siteName(site: string): string {
    return siteLabel(site);
  }

  protected when(iso: string): string {
    return formatWhen(iso);
  }

  protected time(iso: string): string {
    return formatTime(iso);
  }

  protected clock(start: string): string {
    return clockLabel(start);
  }

  // "2 hours", "90 minutes".
  protected lengthText(d: AppointmentDetail): string {
    const minutes = d.durationMinutes;
    if (minutes % 60 === 0) {
      const hours = minutes / 60;
      return `${hours} ${hours === 1 ? 'hour' : 'hours'}`;
    }
    return `${minutes} minutes`;
  }

  // A number a phone can dial: digits and a leading plus only.
  protected dialable(phone: string): string {
    return phone.replace(/[^0-9+]/g, '');
  }

  // One change as a sentence: what moved, from where to where. A row with nothing else to say is a change of the notes.
  protected historyText(row: HistoryRow): string {
    if (row.fromStatus === null) {
      return `Booked as ${this.label(row.toStatus)}${row.toStartsAt ? ` for ${formatWhen(row.toStartsAt)}` : ''}`;
    }
    const parts: string[] = [];
    if (row.fromStatus !== row.toStatus) {
      parts.push(`status ${this.label(row.fromStatus)} to ${this.label(row.toStatus)}`);
    }
    if (row.fromStartsAt && row.toStartsAt) {
      parts.push(`moved from ${formatWhen(row.fromStartsAt)} to ${formatWhen(row.toStartsAt)}`);
    }
    return parts.length > 0 ? parts.join('; ') : 'Notes changed';
  }

  protected fieldError(field: Field): string {
    return this.fieldErrors()[field]?.join(' ') ?? '';
  }

  protected fieldInvalid(field: Field): 'true' | null {
    return this.fieldErrors()[field] ? 'true' : null;
  }

  protected describedBy(field: Field, hint: string): string {
    return this.fieldErrors()[field] ? `${hint} ${field}-error` : hint;
  }

  protected reload(): void {
    void this.fetch();
  }

  // A new date: the time chosen for the old one no longer applies, and the open starts of the new one are asked for.
  protected pickDate(value: string): void {
    this.dateDraft.set(value);
    this.timeDraft.set('');
    void this.loadStarts();
  }

  protected async loadStarts(): Promise<void> {
    const d = this.detail();
    const date = this.dateDraft();
    const run = ++this.startsRun;
    if (!d || !isDay(date)) {
      this.starts.set({ kind: 'idle', date: '', list: [] });
      this.startsStatus.set({ kind: 'idle' });
      return;
    }
    this.starts.set({ kind: 'loading', date, list: [] });
    this.startsStatus.set({ kind: 'idle' });
    const result = await this.api.starts(d.site, d.id, date);
    if (run !== this.startsRun) {
      return;
    }
    if (result.kind === 'ok') {
      this.starts.set({ kind: 'ready', date, list: result.value.starts });
      this.startsStatus.set({ kind: 'idle' });
    } else {
      this.starts.set({ kind: 'failed', date, list: [] });
      this.startsStatus.set(statusOf(result, 'open starts'));
    }
  }

  protected async save(event: Event): Promise<void> {
    event.preventDefault();
    const d = this.detail();
    if (!d || this.saving() || !this.changed()) {
      return;
    }
    const rescheduled = this.rescheduled();
    const change: AppointmentChange = {
      expectedStatus: d.status,
      expectedUpdatedAt: d.updatedAt,
      ...(this.moved() ? { status: this.statusDraft() } : {}),
      ...(this.notesChanged() ? { notes: this.notesDraft() } : {}),
      ...(rescheduled ? { date: this.dateDraft(), time: this.timeDraft() } : {}),
    };
    const run = this.run;
    // What the form held when it was sent: an edit made while the save is out is not part of it, and is kept.
    const sent: Sent = { status: this.statusDraft(), notes: this.notesDraft(), date: this.dateDraft(), time: this.timeDraft() };
    this.saving.set(true);
    this.fieldErrors.set({});
    this.saveStatus.set({ kind: 'working', text: 'Saving…' });
    const result = await this.api.save(d.site, d.id, change);
    if (run !== this.run) {
      return;
    }
    this.saving.set(false);
    switch (result.kind) {
      case 'ok':
        this.show(result.value, sent);
        this.saveStatus.set({ kind: 'done', text: this.savedText(d, result.value, change) });
        return;
      case 'not-found':
        this.detail.set(null);
        this.load.set('missing');
        return;
      case 'invalid': {
        const errors: FormStatusError[] = [];
        for (const field of FIELDS) {
          for (const message of result.byField[field] ?? []) {
            errors.push({ fieldId: FIELD_IDS[field], label: FIELD_LABELS[field], message });
          }
        }
        this.fieldErrors.set(result.byField);
        this.saveStatus.set({ kind: 'invalid', errors, other: result.other });
        return;
      }
      default:
        this.saveStatus.set(statusOf(result, 'change'));
    }
  }

  private async fetch(): Promise<void> {
    const run = ++this.run;
    const { site, id } = this.params();
    this.load.set('loading');
    this.loadStatus.set({ kind: 'working', text: 'Loading the appointment…' });
    this.saveStatus.set({ kind: 'idle' });
    this.fieldErrors.set({});
    this.saving.set(false);
    const result = await this.api.get(site, id);
    if (run !== this.run) {
      return;
    }
    switch (result.kind) {
      case 'ok':
        this.dateDraft.set('');
        this.timeDraft.set('');
        this.starts.set({ kind: 'idle', date: '', list: [] });
        this.startsStatus.set({ kind: 'idle' });
        this.show(result.value);
        this.load.set('ready');
        return;
      case 'not-found':
        this.detail.set(null);
        this.load.set('missing');
        return;
      default:
        this.detail.set(null);
        this.loadStatus.set(statusOf(result, 'appointment'));
        this.load.set('failed');
    }
  }

  // Puts an answer on the page and the form back to match it. After a save, `sent` is what that save carried: a field the admin
  // has edited since still holds their edit (the next save sends it against the version just answered), and only a field that
  // still equals what was sent is brought back to the answer. A picked move that the answer no longer allows is dropped, and so
  // is a new time the answer no longer offers.
  private show(detail: AppointmentDetail, sent?: Sent): void {
    this.detail.set(detail);
    const draft = this.statusDraft();
    const offered = draft === detail.status || detail.allowedStatuses.includes(draft);
    if (!sent || draft === sent.status || !offered) {
      this.statusDraft.set(isAppointmentStatus(detail.status) ? detail.status : 'Scheduled');
    }
    if (!sent || this.notesDraft() === sent.notes) {
      this.notesDraft.set(detail.notes ?? '');
    }
    if (sent && this.dateDraft() === sent.date && this.timeDraft() === sent.time) {
      this.dateDraft.set('');
      this.timeDraft.set('');
      this.starts.set({ kind: 'idle', date: '', list: [] });
      this.startsStatus.set({ kind: 'idle' });
    } else if (sent && this.dateDraft() !== '') {
      // The admin kept editing the new time while the save was out: its open starts are asked for again, because the
      // appointment's own time (which the starts leave out) may have moved.
      void this.loadStarts();
    }
  }

  private savedText(before: AppointmentDetail, after: AppointmentDetail, change: AppointmentChange): string {
    const parts: string[] = [];
    if (change.status) {
      parts.push(`moved from ${appointmentStatusLabel(before.status)} to ${appointmentStatusLabel(after.status)}`);
    }
    if (change.date) {
      parts.push(`rescheduled to ${formatWhen(after.startsAt)}`);
    }
    if (change.notes !== undefined) {
      parts.push(after.notes ? 'notes saved' : 'notes cleared');
    }
    return `Saved: ${parts.join(' and ')}.`;
  }
}
