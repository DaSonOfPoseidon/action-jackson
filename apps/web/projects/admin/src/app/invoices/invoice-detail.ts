import { ChangeDetectionStrategy, Component, computed, effect, inject, signal, untracked } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { type FormStatusError } from '@aj/shared';
import { map } from 'rxjs';
import { addDays, dayLong, todayInChicago } from '../appointments/appointment-models';
import { AttachmentsPanel } from '../attachments/attachments-panel';
import { statusOf } from '../consultations/consultation-api';
import { formatWhen, siteLabel } from '../consultations/consultation-models';
import { type AdminStatusState, AdminStatus } from '../ui/admin-status';
import { InvoiceStatusBadge, SiteBadge } from '../ui/badges';
import { DetailPanel } from '../ui/detail-panel';
import { type InvoiceChange, InvoiceApi } from './invoice-api';
import { InvoiceListMemory } from './invoice-filters';
import { InvoicePayments } from './invoice-payments';
import { DEFAULT_DUE_DAYS, NOTES_MAX, type InvoiceDetail, type InvoiceStatus, formatCount, formatMoney, formatPercent, invoiceStatusLabel, isInvoiceStatus } from './invoice-models';

type Load = 'loading' | 'ready' | 'missing' | 'failed';

const NOT_GIVEN = 'Not given';

// The fields of the manage panel the API names in a 400, with the ids the error summary links to.
const FIELDS = {
  status: { id: 'detail-status', label: 'Status' },
  dueOn: { id: 'detail-due', label: 'Due date' },
  notes: { id: 'detail-notes', label: 'Notes' },
} as const;
type Field = keyof typeof FIELDS;

// One invoice (/invoices/:site/:invoiceNumber): the customer, the quote it came from, its lines and amounts, the payments, and a panel
// to manage it. The status select offers the current status and exactly the moves the API listed in `allowedStatuses`; the due date
// is editable when the API says `canEditDueDate`; the payments panel records a payment only when the API says `canRecordPayment`. The
// page has no rules of its own about any of them, and no arithmetic: every amount is the API's, only formatted. Every change sends the
// status and the version (updatedAt) the admin saw, and when someone else has changed the invoice since, the API says so with a 409
// and the page offers to reload it, never overwriting silently. What was typed is kept through a failed save, and through a payment
// that changes the invoice under it.
@Component({
  selector: 'aj-invoice-detail',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [AdminStatus, AttachmentsPanel, DetailPanel, InvoicePayments, InvoiceStatusBadge, RouterLink, SiteBadge],
  styleUrl: './invoice-detail.css',
  template: `
    <p class="back"><a [routerLink]="['/invoices']" [queryParams]="memory.params()">Back to invoices</a></p>

    @switch (load()) {
      @case ('loading') {
        <aj-admin-status [state]="loadStatus()" />
      }
      @case ('missing') {
        <div class="panel">
          <h1 class="page-title">Invoice not found</h1>
          <p class="muted">There is no invoice with this number on this site. It may have been mistyped.</p>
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
                <span class="num">Invoice {{ d.invoiceNumber }}</span>
                <aj-site-badge [site]="d.site" />
                <aj-invoice-status [status]="d.status" />
                @if (d.pastDue) {
                  <strong class="past-due">Past due</strong>
                }
              </p>
            </div>
          </div>

          <div class="layout">
            <aj-detail-panel class="manage" heading="Manage this invoice" titleId="manage-title">
              <form novalidate (submit)="save($event)">
                <div class="field">
                  <label for="detail-status">Status</label>
                  <select
                    id="detail-status"
                    class="select"
                    [disabled]="d.allowedStatuses.length === 0"
                    [attr.aria-invalid]="errorsOf('status').length > 0 ? 'true' : null"
                    [attr.aria-describedby]="describedBy('status', 'status-hint')"
                    (change)="pickStatus($any($event.target).value)"
                  >
                    <option [value]="d.status" [selected]="statusDraft() === d.status">{{ label(d.status) }} (current)</option>
                    @for (allowed of d.allowedStatuses; track allowed) {
                      <option [value]="allowed" [selected]="statusDraft() === allowed">{{ label(allowed) }}</option>
                    }
                  </select>
                  <p id="status-hint" class="hint">{{ statusHint(d) }}</p>
                  @if (errorsOf('status').length > 0) {
                    <p id="detail-status-error" class="field-error"><span class="sr-only">Error: </span>{{ errorsOf('status').join(' ') }}</p>
                  }
                </div>

                <div class="field">
                  <label for="detail-due">Due date</label>
                  <input
                    id="detail-due"
                    class="input"
                    type="date"
                    [value]="dueDraft()"
                    [disabled]="!d.canEditDueDate"
                    [attr.aria-invalid]="errorsOf('dueOn').length > 0 ? 'true' : null"
                    [attr.aria-describedby]="describedBy('dueOn', 'due-hint')"
                    (input)="editDue($any($event.target).value)"
                  />
                  <p id="due-hint" class="hint">
                    @if (d.canEditDueDate) {
                      The due date is on or after the day the invoice is issued, and at most a year after it. The dates are Central Time.
                    } @else {
                      The due date of a {{ label(d.status).toLowerCase() }} invoice can't be changed.
                    }
                  </p>
                  @if (suggested()) {
                    <p class="notice-soft suggestion" role="status">This date is a suggestion: {{ defaultDays }} days from today. Change it if the customer was told another date.</p>
                  }
                  @if (errorsOf('dueOn').length > 0) {
                    <p id="detail-due-error" class="field-error"><span class="sr-only">Error: </span>{{ errorsOf('dueOn').join(' ') }}</p>
                  }
                </div>

                <div class="field">
                  <label for="detail-notes">Notes</label>
                  <textarea
                    id="detail-notes"
                    class="textarea"
                    rows="4"
                    [attr.maxlength]="notesMax"
                    [value]="notesDraft()"
                    [attr.aria-invalid]="errorsOf('notes').length > 0 ? 'true' : null"
                    [attr.aria-describedby]="describedBy('notes', 'notes-hint')"
                    (input)="notesDraft.set($any($event.target).value)"
                  ></textarea>
                  <p id="notes-hint" class="hint">At most {{ notesMax }} characters. Notes are for you: nothing is sent to the customer.</p>
                  @if (errorsOf('notes').length > 0) {
                    <p id="detail-notes-error" class="field-error"><span class="sr-only">Error: </span>{{ errorsOf('notes').join(' ') }}</p>
                  }
                </div>

                <button type="submit" class="btn btn-primary" [disabled]="saving() || !dirty()" [attr.aria-busy]="saving()">
                  {{ saving() ? 'Saving…' : 'Save changes' }}
                </button>
              </form>
              <aj-admin-status class="save-status" [state]="saveStatus()" reloadLabel="Reload this invoice" (reload)="reload()" />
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
                  <dt>Site</dt>
                  <dd>{{ siteName(d.site) }}</dd>
                </dl>
              </aj-detail-panel>

              <aj-detail-panel heading="Invoice" titleId="invoice-title">
                <dl class="facts">
                  <dt>Quote</dt>
                  <dd><a class="num" [routerLink]="['/quotes', d.site, d.quoteNumber]">{{ d.quoteNumber }}</a></dd>
                  <dt>Issued</dt>
                  <dd class="num">
                    @if (d.issuedOn) {
                      {{ day(d.issuedOn) }}
                    } @else {
                      <span class="muted">Not issued yet</span>
                    }
                  </dd>
                  <dt>Due</dt>
                  <dd class="num">
                    @if (d.dueOn) {
                      {{ day(d.dueOn) }}
                    } @else {
                      <span class="muted">Not set</span>
                    }
                    @if (d.pastDue) {
                      <strong class="past-due"> Past due</strong>
                    }
                  </dd>
                  <dt>Created</dt>
                  <dd class="num">{{ when(d.createdAt) }}</dd>
                  <dt>Last changed</dt>
                  <dd class="num">{{ when(d.updatedAt) }}</dd>
                </dl>
              </aj-detail-panel>
            </div>
          </div>

          <aj-detail-panel heading="Lines and amounts" titleId="lines-title">
            <p class="muted">The lines and amounts are copied from quote {{ d.quoteNumber }} and are not worked out again.</p>
            <div class="table-wrap">
              <table class="aj-table">
                <caption class="sr-only">
                  Lines of invoice {{ d.invoiceNumber }}
                </caption>
                <thead>
                  <tr>
                    <th scope="col">Line</th>
                    <th scope="col">Quantity</th>
                    <th scope="col">Unit price</th>
                    <th scope="col">Amount</th>
                  </tr>
                </thead>
                <tbody>
                  @for (line of d.lines; track line.id) {
                    <tr>
                      <td>
                        {{ line.description }}
                        @if (line.isLabor) {
                          <span class="muted"> (labor)</span>
                        }
                      </td>
                      <td data-label="Quantity" class="num">{{ count(line.quantity) }}</td>
                      <td data-label="Unit price" class="num">{{ money(line.unitPrice) }}</td>
                      <td data-label="Amount" class="num">{{ money(line.lineTotal) }}</td>
                    </tr>
                  }
                </tbody>
              </table>
            </div>
            <dl class="facts amounts">
              <dt>Subtotal</dt>
              <dd class="num">{{ money(d.subtotal) }}</dd>
              <dt>Discount</dt>
              <dd class="num">{{ percent(d.discountPercent) }}</dd>
              <dt>Total</dt>
              <dd class="num total">{{ money(d.total) }}</dd>
              <dt>Paid</dt>
              <dd class="num">{{ money(d.paid) }}</dd>
              <dt>Balance</dt>
              <dd class="num total">{{ money(d.balance) }}</dd>
            </dl>
          </aj-detail-panel>

          <aj-invoice-payments [detail]="d" (changed)="applied($event)" (stale)="reload()" />

          <aj-attachments-panel [site]="d.site" kind="invoices" [owner]="d.invoiceNumber" />
        }
      }
    }
  `,
})
export class InvoiceDetailPage {
  private readonly route = inject(ActivatedRoute);
  private readonly api = inject(InvoiceApi);
  protected readonly memory = inject(InvoiceListMemory);

  protected readonly notGiven = NOT_GIVEN;
  protected readonly notesMax = NOTES_MAX;
  protected readonly defaultDays = DEFAULT_DUE_DAYS;

  private readonly params = toSignal(this.route.paramMap.pipe(map((params) => ({ site: params.get('site') ?? '', number: params.get('invoiceNumber') ?? '' }))), {
    initialValue: { site: this.route.snapshot.paramMap.get('site') ?? '', number: this.route.snapshot.paramMap.get('invoiceNumber') ?? '' },
  });

  protected readonly load = signal<Load>('loading');
  protected readonly loadStatus = signal<AdminStatusState>({ kind: 'working', text: 'Loading the invoice…' });
  protected readonly detail = signal<InvoiceDetail | null>(null);

  // The manage panel's drafts: the current values until the admin changes them, and kept through a save that failed.
  protected readonly statusDraft = signal<InvoiceStatus>('Draft');
  protected readonly dueDraft = signal('');
  protected readonly notesDraft = signal('');
  // The due date in the field is the page's suggestion, not something the admin chose.
  protected readonly suggested = signal(false);

  protected readonly saving = signal(false);
  protected readonly saveStatus = signal<AdminStatusState>({ kind: 'idle' });
  private readonly errors = signal<Readonly<Partial<Record<Field, readonly string[]>>>>({});

  // What the admin changed, as a save would send it: only the fields that differ from the invoice. A due date field that was
  // cleared sends nothing (a due date is changed, not removed).
  private readonly change = computed(() => {
    const d = this.detail();
    if (d === null) {
      return null;
    }
    const status = this.statusDraft();
    const due = this.dueDraft();
    const notes = this.notesDraft();
    return {
      status: status !== d.status ? status : null,
      dueOn: d.canEditDueDate && due !== '' && due !== (d.dueOn ?? '') ? due : null,
      notes: notes.trim() !== (d.notes ?? '') ? notes : null,
    };
  });

  protected readonly dirty = computed(() => {
    const change = this.change();
    return change !== null && (change.status !== null || change.dueOn !== null || change.notes !== null);
  });

  // Each load takes a number; an answer for an older load, or for an invoice the admin has since left, is ignored.
  private run = 0;

  constructor() {
    effect(() => {
      this.params();
      untracked(() => void this.fetch());
    });
  }

  protected errorsOf(field: Field): readonly string[] {
    return this.errors()[field] ?? [];
  }

  // The ids an input is described by: its hint, and its error when it has one.
  protected describedBy(field: Field, hint: string): string {
    return this.errorsOf(field).length > 0 ? `${hint} ${FIELDS[field].id}-error` : hint;
  }

  protected label(status: string): string {
    return invoiceStatusLabel(status);
  }

  protected statusHint(d: InvoiceDetail): string {
    if (d.allowedStatuses.length > 0) {
      return `Only the moves allowed from ${this.label(d.status).toLowerCase()} are listed. An invoice becomes paid when its payments cover the total.`;
    }
    switch (d.status) {
      case 'Paid':
        return 'A paid invoice has no move: remove a payment to reopen it.';
      case 'Cancelled':
        return 'A cancelled invoice is final.';
      default:
        return 'No status change is offered for this invoice now.';
    }
  }

  protected siteName(site: string): string {
    return siteLabel(site);
  }

  protected when(iso: string): string {
    return formatWhen(iso);
  }

  protected day(day: string): string {
    return dayLong(day);
  }

  protected money(amount: number): string {
    return formatMoney(amount);
  }

  protected count(amount: number): string {
    return formatCount(amount);
  }

  protected percent(amount: number): string {
    return formatPercent(amount);
  }

  // A number a phone can dial: digits and a leading plus only.
  protected dialable(phone: string): string {
    return phone.replace(/[^0-9+]/g, '');
  }

  protected reload(): void {
    void this.fetch();
  }

  // The status select changed. Sending an invoice that has no due date offers one (today in Chicago and a fortnight on), and says so.
  protected pickStatus(value: string): void {
    this.clearErrors();
    if (!isInvoiceStatus(value)) {
      return;
    }
    this.statusDraft.set(value);
    const d = this.detail();
    if (d && value === 'Sent' && d.canEditDueDate && this.dueDraft() === '') {
      this.dueDraft.set(addDays(todayInChicago(), DEFAULT_DUE_DAYS));
      this.suggested.set(true);
    } else if (d && value !== 'Sent' && this.suggested()) {
      // Not sending after all: the date the page suggested goes, as it was never the admin's.
      this.dueDraft.set(d.dueOn ?? '');
      this.suggested.set(false);
    }
  }

  protected editDue(value: string): void {
    this.clearErrors();
    this.dueDraft.set(value);
    this.suggested.set(false);
  }

  // A payment was recorded or removed: the API's answer is the page's new detail, and what was typed here stays.
  protected applied(next: InvoiceDetail): void {
    const prev = this.detail();
    this.detail.set(next);
    this.rebase(prev, next);
  }

  protected async save(event: Event): Promise<void> {
    event.preventDefault();
    const d = this.detail();
    const change = this.change();
    if (!d || !change || this.saving() || !this.dirty()) {
      return;
    }
    const run = this.run;
    const body: InvoiceChange = {
      expectedStatus: d.status,
      expectedUpdatedAt: d.updatedAt,
      ...(change.status ? { status: change.status } : {}),
      ...(change.dueOn ? { dueOn: change.dueOn } : {}),
      ...(change.notes !== null ? { notes: change.notes } : {}),
    };
    const sentNotes = change.notes;
    this.saving.set(true);
    this.errors.set({});
    this.saveStatus.set({ kind: 'working', text: 'Saving…' });
    const result = await this.api.save(d.site, d.invoiceNumber, body);
    if (run !== this.run) {
      return;
    }
    this.saving.set(false);
    switch (result.kind) {
      case 'ok': {
        this.detail.set(result.value);
        this.rebase(d, result.value);
        // The API trims the notes it stores: a box that still holds what was sent takes the stored text, so the page is not
        // left unsaved. Text typed while the save was out stays.
        if (sentNotes !== null && this.notesDraft() === sentNotes) {
          this.notesDraft.set(result.value.notes ?? '');
        }
        this.saveStatus.set({ kind: 'done', text: this.savedText(d, result.value) });
        return;
      }
      case 'not-found':
        this.detail.set(null);
        this.load.set('missing');
        return;
      case 'invalid': {
        const found: Partial<Record<Field, readonly string[]>> = {};
        const summary: FormStatusError[] = [];
        for (const field of Object.keys(FIELDS) as Field[]) {
          const messages = result.byField[field] ?? [];
          if (messages.length > 0) {
            found[field] = messages;
            summary.push(...messages.map((message) => ({ fieldId: FIELDS[field].id, label: FIELDS[field].label, message })));
          }
        }
        this.errors.set(found);
        this.saveStatus.set({ kind: 'invalid', errors: summary, other: result.other });
        return;
      }
      default:
        this.saveStatus.set(statusOf(result, 'change'));
    }
  }

  private savedText(before: InvoiceDetail, after: InvoiceDetail): string {
    return before.status !== after.status ? `Saved: moved from ${this.label(before.status).toLowerCase()} to ${this.label(after.status).toLowerCase()}.` : 'Saved.';
  }

  private clearErrors(): void {
    if (Object.keys(this.errors()).length > 0) {
      this.errors.set({});
    }
  }

  private async fetch(): Promise<void> {
    const run = ++this.run;
    const { site, number } = this.params();
    this.load.set('loading');
    this.loadStatus.set({ kind: 'working', text: 'Loading the invoice…' });
    this.saveStatus.set({ kind: 'idle' });
    this.errors.set({});
    this.saving.set(false);
    const result = await this.api.get(site, number);
    if (run !== this.run) {
      return;
    }
    switch (result.kind) {
      case 'ok':
        this.detail.set(result.value);
        this.rebase(null, result.value);
        this.load.set('ready');
        return;
      case 'not-found':
        this.detail.set(null);
        this.load.set('missing');
        return;
      default:
        this.detail.set(null);
        this.loadStatus.set(statusOf(result, 'invoice'));
        this.load.set('failed');
    }
  }

  // Sets the drafts for an invoice the page has just been given. A field the admin has not touched (it still equals what the last
  // invoice held) takes the new value; one they changed keeps what they typed, as long as the new invoice still offers it. With no
  // earlier invoice (a load) every field starts again from the invoice.
  private rebase(prev: InvoiceDetail | null, next: InvoiceDetail): void {
    const untouchedStatus = prev === null || this.statusDraft() === prev.status;
    const offered = this.statusDraft() === next.status || next.allowedStatuses.includes(this.statusDraft());
    if (untouchedStatus || !offered) {
      this.statusDraft.set(next.status);
    }
    if (prev === null || this.dueDraft() === (prev.dueOn ?? '') || (this.suggested() && next.dueOn !== null)) {
      this.dueDraft.set(next.dueOn ?? '');
      this.suggested.set(false);
    }
    if (prev === null || this.notesDraft() === (prev.notes ?? '')) {
      this.notesDraft.set(next.notes ?? '');
    }
  }
}
