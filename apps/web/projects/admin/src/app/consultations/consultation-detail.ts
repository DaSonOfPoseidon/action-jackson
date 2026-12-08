import { ChangeDetectionStrategy, Component, computed, effect, inject, signal, untracked } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { type FormStatusError } from '@aj/shared';
import { map } from 'rxjs';
import { type AdminStatusState, AdminStatus } from '../ui/admin-status';
import { SiteBadge, StatusBadge } from '../ui/badges';
import { type CarVehicle, vehicleText } from '../ui/car-request';
import { DetailPanel } from '../ui/detail-panel';
import { StatusTrack } from '../ui/status-track';
import { type ConsultationChange, ConsultationApi, statusOf } from './consultation-api';
import { ListMemory } from './consultation-filters';
import {
  type ConsultationDetail,
  type ConsultationStatus,
  NOTES_MAX,
  STATUS_LABELS,
  formatWhen,
  isStatus,
  siteLabel,
  statusLabel,
} from './consultation-models';

type Load = 'loading' | 'ready' | 'missing' | 'failed';

const FIELD_IDS = { status: 'detail-status', adminNotes: 'detail-notes' } as const;
const FIELD_LABELS = { status: 'Status', adminNotes: 'Admin notes' } as const;
const NOT_GIVEN = 'Not given';

// One request (/consultations/:site/:requestNumber): everything the customer sent, and a form to move it along and keep notes.
// The status select offers the current status and exactly the moves the API listed in `allowedStatuses`; the page has no
// rules of its own about them. A save sends the status and the version (updatedAt) the admin saw (expectedStatus, expectedUpdatedAt), and
// when someone else has changed the request since, the API says so with a 409 and the page offers to reload it, never overwriting silently.
@Component({
  selector: 'aj-consultation-detail',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [AdminStatus, DetailPanel, RouterLink, SiteBadge, StatusBadge, StatusTrack],
  styleUrl: './consultation-detail.css',
  template: `
    <p class="back"><a [routerLink]="['/consultations']" [queryParams]="memory.params()">Back to consultations</a></p>

    @switch (load()) {
      @case ('loading') {
        <aj-admin-status [state]="loadStatus()" />
      }
      @case ('missing') {
        <div class="panel">
          <h1 class="page-title">Request not found</h1>
          <p class="muted">There is no consultation request with this number on this site. It may have been mistyped.</p>
        </div>
      }
      @case ('failed') {
        <aj-admin-status [state]="loadStatus()" [retryable]="true" (retry)="reload()" />
      }
      @case ('ready') {
        @if (detail(); as d) {
          <div class="page-head">
            <div>
              <h1 class="page-title">{{ d.name }}</h1>
              <p class="page-sub identity">
                <span class="num">Request {{ d.requestNumber }}</span>
                <aj-site-badge [site]="d.site" />
                <aj-status-badge [status]="d.status" />
              </p>
            </div>
          </div>

          <div class="progress">
            <aj-status-track [status]="d.status" [full]="true" />
          </div>

          <div class="layout">
            <aj-detail-panel class="manage" heading="Update this request" titleId="manage-title">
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
                      A completed request is final, so its status can't change. You can still keep notes.
                    }
                  </p>
                  @if (fieldError('status'); as text) {
                    <p id="status-error" class="field-error"><span class="sr-only">Error: </span>{{ text }}</p>
                  }
                </div>

                <div class="field">
                  <label for="detail-notes">Admin notes</label>
                  <textarea
                    id="detail-notes"
                    class="textarea"
                    [attr.maxlength]="notesMax"
                    [value]="notesDraft()"
                    [attr.aria-invalid]="fieldInvalid('adminNotes')"
                    [attr.aria-describedby]="describedBy('adminNotes', 'notes-hint')"
                    (input)="notesDraft.set($any($event.target).value)"
                  ></textarea>
                  <p id="notes-hint" class="hint num">{{ notesDraft().length }} of {{ notesMax }} characters. Only admins see these notes.</p>
                  @if (fieldError('adminNotes'); as text) {
                    <p id="adminNotes-error" class="field-error"><span class="sr-only">Error: </span>{{ text }}</p>
                  }
                </div>

                <button type="submit" class="btn btn-primary" [disabled]="saving() || !changed()" [attr.aria-busy]="saving()">
                  {{ saving() ? 'Saving…' : 'Save changes' }}
                </button>
              </form>
              <aj-admin-status class="save-status" [state]="saveStatus()" reloadLabel="Reload this request" (reload)="reload()" />
            </aj-detail-panel>

            <div class="facts-column">
              <aj-detail-panel heading="Customer" titleId="customer-title">
                <dl class="facts">
                  <dt>Name</dt>
                  <dd>{{ d.name }}</dd>
                  <dt>Email</dt>
                  <dd><a [href]="'mailto:' + d.email">{{ d.email }}</a></dd>
                  <dt>Phone</dt>
                  <dd>
                    @if (d.phone) {
                      <a [href]="'tel:' + dialable(d.phone)">{{ d.phone }}</a>
                    } @else {
                      <span class="muted">{{ notGiven }}</span>
                    }
                  </dd>
                  <dt>Received</dt>
                  <dd class="num">{{ when(d.createdAt) }}</dd>
                  <dt>Last changed</dt>
                  <dd class="num">{{ when(d.updatedAt) }}</dd>
                </dl>
              </aj-detail-panel>

              <aj-detail-panel heading="What they asked for" titleId="project-title">
                <dl class="facts">
                  <dt>Site</dt>
                  <dd>{{ siteName(d.site) }}</dd>
                  @if (d.details.car; as car) {
                    <dt>Vehicle</dt>
                    <dd>{{ vehicleLine(car.vehicle) ?? notGiven }}</dd>
                    <dt>Services</dt>
                    <dd>{{ listText(car.interestedServices) }}</dd>
                    @if (car.message) {
                      <dt>Message</dt>
                      <dd class="message">{{ car.message }}</dd>
                    }
                  } @else {
                    <dt>Home size</dt>
                    <dd>{{ d.details.squareFootage ?? notGiven }}</dd>
                    <dt>Internet provider</dt>
                    <dd>{{ d.details.isp ?? notGiven }}</dd>
                    <dt>Current issues</dt>
                    <dd>{{ listText(d.details.currentIssues) }}</dd>
                    <dt>Services</dt>
                    <dd>{{ listText(d.details.interestedServices) }}</dd>
                    <dt>Package</dt>
                    <dd>{{ d.details.interestedPackage ?? notGiven }}</dd>
                  }
                  @if (d.message) {
                    <dt>Message</dt>
                    <dd class="message">{{ d.message }}</dd>
                  }
                </dl>
              </aj-detail-panel>
            </div>
          </div>
        }
      }
    }
  `,
})
export class ConsultationDetailPage {
  private readonly route = inject(ActivatedRoute);
  private readonly api = inject(ConsultationApi);
  protected readonly memory = inject(ListMemory);

  protected readonly notesMax = NOTES_MAX;
  protected readonly notGiven = NOT_GIVEN;

  private readonly params = toSignal(this.route.paramMap.pipe(map((params) => ({ site: params.get('site') ?? '', number: params.get('requestNumber') ?? '' }))), {
    initialValue: { site: this.route.snapshot.paramMap.get('site') ?? '', number: this.route.snapshot.paramMap.get('requestNumber') ?? '' },
  });

  protected readonly load = signal<Load>('loading');
  protected readonly loadStatus = signal<AdminStatusState>({ kind: 'working', text: 'Loading the request…' });
  protected readonly detail = signal<ConsultationDetail | null>(null);

  // The form: what the select and the textarea hold now. The status draft is the current status until the admin picks a move.
  protected readonly statusDraft = signal<ConsultationStatus>('New');
  protected readonly notesDraft = signal('');
  protected readonly saving = signal(false);
  protected readonly saveStatus = signal<AdminStatusState>({ kind: 'idle' });
  // The API's messages by field, from its last 400. They go when the admin changes the form.
  private readonly fieldErrors = signal<Readonly<Record<string, readonly string[]>>>({});

  protected readonly moved = computed(() => {
    const d = this.detail();
    return d !== null && this.statusDraft() !== d.status;
  });
  protected readonly notesChanged = computed(() => {
    const d = this.detail();
    return d !== null && this.notesDraft().trim() !== (d.adminNotes ?? '');
  });
  protected readonly changed = computed(() => this.moved() || this.notesChanged());

  // Each load takes a number; an answer for an older load, or for a request the admin has since left, is ignored.
  private run = 0;

  constructor() {
    effect(() => {
      this.params();
      untracked(() => void this.fetch());
    });
    // Editing the form clears the messages of the last failed save.
    effect(() => {
      this.statusDraft();
      this.notesDraft();
      untracked(() => {
        if (Object.keys(this.fieldErrors()).length > 0) {
          this.fieldErrors.set({});
        }
      });
    });
  }

  protected label(status: string): string {
    return statusLabel(status);
  }

  protected siteName(site: string): string {
    return siteLabel(site);
  }

  protected when(iso: string): string {
    return formatWhen(iso);
  }

  // "2019 Ford F-150 XLT", or null when the customer gave none of it.
  protected vehicleLine(vehicle: CarVehicle | null): string | null {
    return vehicleText(vehicle);
  }

  protected listText(values: readonly string[]): string {
    return values.length > 0 ? values.join(', ') : 'None selected';
  }

  // A number a phone can dial: digits and a leading plus only.
  protected dialable(phone: string): string {
    return phone.replace(/[^0-9+]/g, '');
  }

  protected fieldError(field: 'status' | 'adminNotes'): string {
    return this.fieldErrors()[field]?.join(' ') ?? '';
  }

  protected fieldInvalid(field: 'status' | 'adminNotes'): 'true' | null {
    return this.fieldErrors()[field] ? 'true' : null;
  }

  protected describedBy(field: 'status' | 'adminNotes', hint: string): string {
    return this.fieldErrors()[field] ? `${hint} ${field === 'status' ? 'status' : 'adminNotes'}-error` : hint;
  }

  protected reload(): void {
    void this.fetch();
  }

  protected async save(event: Event): Promise<void> {
    event.preventDefault();
    const d = this.detail();
    if (!d || this.saving() || !this.changed()) {
      return;
    }
    const change: ConsultationChange = {
      expectedStatus: d.status,
      expectedUpdatedAt: d.updatedAt,
      ...(this.moved() ? { status: this.statusDraft() } : {}),
      ...(this.notesChanged() ? { adminNotes: this.notesDraft() } : {}),
    };
    const run = this.run;
    // What the form held when it was sent: an edit made while the save is out is not part of it, and is kept.
    const sent = { status: this.statusDraft(), notes: this.notesDraft() };
    this.saving.set(true);
    this.fieldErrors.set({});
    this.saveStatus.set({ kind: 'working', text: 'Saving…' });
    const result = await this.api.save(d.site, d.requestNumber, change);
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
        for (const field of ['status', 'adminNotes'] as const) {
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
    const { site, number } = this.params();
    this.load.set('loading');
    this.loadStatus.set({ kind: 'working', text: 'Loading the request…' });
    this.saveStatus.set({ kind: 'idle' });
    this.fieldErrors.set({});
    this.saving.set(false);
    const result = await this.api.get(site, number);
    if (run !== this.run) {
      return;
    }
    switch (result.kind) {
      case 'ok':
        this.show(result.value);
        this.load.set('ready');
        return;
      case 'not-found':
        this.detail.set(null);
        this.load.set('missing');
        return;
      default:
        this.detail.set(null);
        this.loadStatus.set(statusOf(result, 'request'));
        this.load.set('failed');
    }
  }

  // Puts an answer on the page and the form back to match it. After a save, `sent` is what that save carried: a field the admin
  // has edited since still holds their edit (the next save sends it against the version just answered), and only a field that
  // still equals what was sent is brought back to the answer. A picked move that the answer no longer allows is dropped.
  private show(detail: ConsultationDetail, sent?: { readonly status: ConsultationStatus; readonly notes: string }): void {
    this.detail.set(detail);
    const draft = this.statusDraft();
    const offered = draft === detail.status || detail.allowedStatuses.includes(draft);
    if (!sent || draft === sent.status || !offered) {
      this.statusDraft.set(isStatus(detail.status) ? detail.status : 'New');
    }
    if (!sent || this.notesDraft() === sent.notes) {
      this.notesDraft.set(detail.adminNotes ?? '');
    }
  }

  private savedText(before: ConsultationDetail, after: ConsultationDetail, change: ConsultationChange): string {
    const parts: string[] = [];
    if (change.status) {
      parts.push(`moved from ${STATUS_LABELS[before.status]} to ${STATUS_LABELS[after.status]}`);
    }
    if (change.adminNotes !== undefined) {
      parts.push(after.adminNotes ? 'notes saved' : 'notes cleared');
    }
    const text = parts.join(' and ');
    return `Saved: ${text}.`;
  }
}
