import { ChangeDetectionStrategy, Component, computed, effect, inject, signal, untracked } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { type FormStatusError } from '@aj/shared';
import { map } from 'rxjs';
import { formatWhen, siteLabel } from '../consultations/consultation-models';
import { statusOf } from '../consultations/consultation-api';
import { type AdminStatusState, AdminStatus } from '../ui/admin-status';
import { AppointmentStatusBadge, InvoiceStatusBadge, QuoteStatusBadge, SiteBadge } from '../ui/badges';
import { vehicleText } from '../ui/car-request';
import { DetailPanel } from '../ui/detail-panel';
import { AttachmentsPanel } from '../attachments/attachments-panel';
import { InvoiceApi } from '../invoices/invoice-api';
import { QuoteApi } from './quote-api';
import { QuoteBuilder } from './quote-builder';
import { QuoteListMemory } from './quote-filters';
import { type QuoteDetail, type QuoteStatus, formatCount, formatMoney, formatPercent, isQuoteStatus, quoteStatusLabel } from './quote-models';

type Load = 'loading' | 'ready' | 'missing' | 'failed';

const NOT_GIVEN = 'Not given';

// One quote (/quotes/:site/:quoteNumber): the customer, what they asked for, the lines and the amounts, the appointments booked
// against it, and two ways to change it. The status select offers the current status and exactly the moves the API listed in
// `allowedStatuses`, and the builder is shown only when the API says the quote is `editable`: the page has no rules of its own about
// either. Every save sends the status and the version (updatedAt) the admin saw, and when someone else has changed the quote since,
// the API says so with a 409 and the page offers to reload it, never overwriting silently. Every amount is the API's.
@Component({
  selector: 'aj-quote-detail',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [AdminStatus, AppointmentStatusBadge, AttachmentsPanel, DetailPanel, InvoiceStatusBadge, QuoteBuilder, QuoteStatusBadge, RouterLink, SiteBadge],
  styleUrl: './quote-detail.css',
  template: `
    <p class="back"><a [routerLink]="['/quotes']" [queryParams]="memory.params()">Back to quotes</a></p>

    @switch (load()) {
      @case ('loading') {
        <aj-admin-status [state]="loadStatus()" />
      }
      @case ('missing') {
        <div class="panel">
          <h1 class="page-title">Quote not found</h1>
          <p class="muted">There is no quote with this number on this site. It may have been mistyped.</p>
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
                <span class="num">Quote {{ d.quoteNumber }}</span>
                <aj-site-badge [site]="d.site" />
                <aj-quote-status [status]="d.status" />
              </p>
            </div>
          </div>

          <div class="layout">
            <aj-detail-panel class="manage" heading="Move this quote" titleId="manage-title">
              <form novalidate (submit)="move($event)">
                <div class="field">
                  <label for="detail-status">Status</label>
                  <select
                    id="detail-status"
                    class="select"
                    [disabled]="d.allowedStatuses.length === 0"
                    [attr.aria-invalid]="statusErrors().length > 0 ? 'true' : null"
                    [attr.aria-describedby]="statusErrors().length > 0 ? 'status-hint status-error' : 'status-hint'"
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
                      A completed quote is final, so its status can't change.
                    }
                  </p>
                  @if (statusErrors().length > 0) {
                    <p id="status-error" class="field-error"><span class="sr-only">Error: </span>{{ statusErrors().join(' ') }}</p>
                  }
                </div>
                <button type="submit" class="btn btn-primary" [disabled]="moving() || !moved()" [attr.aria-busy]="moving()">
                  {{ moving() ? 'Saving…' : 'Save status' }}
                </button>
              </form>
              <aj-admin-status class="save-status" [state]="moveStatus()" reloadLabel="Reload this quote" (reload)="reload()" />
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
                  <dt>Kind</dt>
                  <dd>{{ d.kindLabel }}</dd>
                  <dt>Received</dt>
                  <dd class="num">{{ when(d.createdAt) }}</dd>
                  <dt>Last changed</dt>
                  <dd class="num">{{ when(d.updatedAt) }}</dd>
                </dl>
              </aj-detail-panel>

              <aj-detail-panel heading="What they asked for" titleId="request-title">
                @if (requestRows().length === 0) {
                  <p class="muted">The quote has no details from the customer.</p>
                } @else {
                  <dl class="facts">
                    @for (row of requestRows(); track row.label) {
                      <dt>{{ row.label }}</dt>
                      <dd class="request-value">{{ row.value }}</dd>
                    }
                  </dl>
                }
              </aj-detail-panel>

              <aj-detail-panel heading="Invoice" titleId="invoice-title">
                @if (d.invoice; as made) {
                  <p class="invoice-line">
                    <a class="num" [routerLink]="['/invoices', d.site, made.invoiceNumber]">{{ made.invoiceNumber }}</a>
                    <aj-invoice-status [status]="made.status" />
                  </p>
                  <p class="muted">This invoice was made from the quote's lines and price, copied as they were.</p>
                } @else if (d.canInvoice) {
                  <p class="muted">Makes a draft invoice from this quote's lines and price, copied exactly. Nothing is sent to the customer.</p>
                  <button type="button" class="btn btn-primary" [disabled]="creating()" [attr.aria-busy]="creating()" (click)="createInvoice()">
                    {{ creating() ? 'Creating…' : 'Create invoice' }}
                  </button>
                } @else if (invoicable(d)) {
                  <p class="muted">This quote has no price yet (no lines, or a total of $0.00), so there is nothing to invoice. Price it first.</p>
                } @else {
                  <p class="muted">An invoice can be made once the customer has approved the quote.</p>
                }
                <aj-admin-status class="invoice-status" [state]="invoiceStatus()" reloadLabel="Reload this quote" (reload)="reload()" />
              </aj-detail-panel>

              <aj-detail-panel heading="Appointments" titleId="appointments-title">
                @if (d.appointments.length === 0) {
                  <p class="muted">No appointment is booked against this quote.</p>
                } @else {
                  <ul class="appointments">
                    @for (appointment of d.appointments; track appointment.id) {
                      <li>
                        <a class="num" [routerLink]="['/appointments', d.site, appointment.id]">{{ when(appointment.startsAt) }}</a>
                        <aj-appointment-status [status]="appointment.status" />
                      </li>
                    }
                  </ul>
                }
              </aj-detail-panel>
            </div>
          </div>

          @if (d.editable) {
            <aj-quote-builder [detail]="d" (saved)="saved($event)" (stale)="reload()" />
          } @else {
            <aj-detail-panel heading="Lines and price" titleId="lines-title">
              <p class="muted fixed-note">{{ fixedNote(d) }}</p>
              @if (d.lines.length === 0) {
                <p class="muted">This quote has no lines, so it has no price.</p>
              } @else {
                <div class="table-wrap">
                  <table class="aj-table">
                    <caption class="sr-only">
                      Lines of quote {{ d.quoteNumber }}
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
                            <div class="line-name">
                              {{ line.description }}
                              @if (line.isLabor) {
                                <span class="muted"> (labor)</span>
                              }
                              @if (line.unitCost !== null && line.fee !== null) {
                                <span class="muted"> (equipment)</span>
                                <span class="cost muted">Our cost {{ money(line.unitCost) }} for one, fee {{ money(line.fee) }}</span>
                              }
                            </div>
                          </td>
                          <td data-label="Quantity" class="num">{{ count(line.quantity) }}</td>
                          <td data-label="Unit price" class="num">{{ money(line.unitPrice) }}</td>
                          <td data-label="Amount" class="num">{{ money(line.lineTotal) }}</td>
                        </tr>
                      }
                    </tbody>
                  </table>
                </div>
              }
              <dl class="facts amounts">
                <dt>Subtotal</dt>
                <dd class="num">{{ d.priced ? money(d.subtotal) : 'Not priced' }}</dd>
                <dt>Discount</dt>
                <dd class="num">{{ percent(d.discountPercent) }}</dd>
                <dt>Total</dt>
                <dd class="num total">{{ d.priced ? money(d.total) : 'Not priced' }}</dd>
                <dt>Deposit</dt>
                <dd class="num">{{ money(d.deposit) }}</dd>
              </dl>
            </aj-detail-panel>
          }

          <aj-attachments-panel [site]="d.site" kind="quotes" [owner]="d.quoteNumber" />
        }
      }
    }
  `,
})
export class QuoteDetailPage {
  private readonly route = inject(ActivatedRoute);
  private readonly api = inject(QuoteApi);
  private readonly invoices = inject(InvoiceApi);
  private readonly router = inject(Router);
  protected readonly memory = inject(QuoteListMemory);

  protected readonly notGiven = NOT_GIVEN;

  private readonly params = toSignal(this.route.paramMap.pipe(map((params) => ({ site: params.get('site') ?? '', number: params.get('quoteNumber') ?? '' }))), {
    initialValue: { site: this.route.snapshot.paramMap.get('site') ?? '', number: this.route.snapshot.paramMap.get('quoteNumber') ?? '' },
  });

  protected readonly load = signal<Load>('loading');
  protected readonly loadStatus = signal<AdminStatusState>({ kind: 'working', text: 'Loading the quote…' });
  protected readonly detail = signal<QuoteDetail | null>(null);

  // The select: the current status until the admin picks a move.
  protected readonly statusDraft = signal<QuoteStatus>('Pending');
  protected readonly moving = signal(false);
  protected readonly moveStatus = signal<AdminStatusState>({ kind: 'idle' });
  protected readonly statusErrors = signal<readonly string[]>([]);

  // The "Create invoice" button: the API makes the invoice from the quote as the admin saw it (its status and version).
  protected readonly creating = signal(false);
  protected readonly invoiceStatus = signal<AdminStatusState>({ kind: 'idle' });

  protected readonly moved = computed(() => {
    const d = this.detail();
    return d !== null && this.statusDraft() !== d.status;
  });

  // What the customer sent, as rows of the facts list: only what was given.
  protected readonly requestRows = computed(() => {
    const d = this.detail();
    return d ? requestRowsOf(d) : [];
  });

  // Each load takes a number; an answer for an older load, or for a quote the admin has since left, is ignored.
  private run = 0;

  constructor() {
    effect(() => {
      this.params();
      untracked(() => void this.fetch());
    });
    // Picking another move clears the messages of the last failed one.
    effect(() => {
      this.statusDraft();
      untracked(() => {
        if (this.statusErrors().length > 0) {
          this.statusErrors.set([]);
        }
      });
    });
  }

  protected label(status: string): string {
    return quoteStatusLabel(status);
  }

  protected siteName(site: string): string {
    return siteLabel(site);
  }

  protected when(iso: string): string {
    return formatWhen(iso);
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

  protected fixedNote(d: QuoteDetail): string {
    return `This quote is ${quoteStatusLabel(d.status).toLowerCase()}, so its lines and price can't be changed.`;
  }

  protected reload(): void {
    void this.fetch();
  }

  // A quote the customer has agreed to (the API's `canInvoice` is false for it only because it has no price).
  protected invoicable(d: QuoteDetail): boolean {
    return d.status === 'Approved' || d.status === 'Completed';
  }

  protected async createInvoice(): Promise<void> {
    const d = this.detail();
    if (!d || this.creating() || !d.canInvoice) {
      return;
    }
    const run = this.run;
    this.creating.set(true);
    this.invoiceStatus.set({ kind: 'working', text: 'Creating the invoice…' });
    const result = await this.invoices.createFromQuote(d.site, d.quoteNumber, d.status, d.updatedAt);
    if (run !== this.run) {
      return;
    }
    this.creating.set(false);
    switch (result.kind) {
      case 'ok':
        await this.router.navigate(['/invoices', result.value.site, result.value.invoiceNumber]);
        return;
      case 'not-found':
        this.detail.set(null);
        this.load.set('missing');
        return;
      default:
        this.invoiceStatus.set(statusOf(result, 'invoice'));
    }
  }

  // The builder saved the lines: the API's answer is the page's new detail.
  protected saved(detail: QuoteDetail): void {
    this.detail.set(detail);
    this.moveStatus.set({ kind: 'idle' });
    this.syncDraft(detail, true);
  }

  protected async move(event: Event): Promise<void> {
    event.preventDefault();
    const d = this.detail();
    if (!d || this.moving() || !this.moved()) {
      return;
    }
    const to = this.statusDraft();
    const run = this.run;
    this.moving.set(true);
    this.statusErrors.set([]);
    this.moveStatus.set({ kind: 'working', text: 'Saving…' });
    const result = await this.api.move(d.site, d.quoteNumber, { expectedStatus: d.status, expectedUpdatedAt: d.updatedAt, status: to });
    if (run !== this.run) {
      return;
    }
    this.moving.set(false);
    switch (result.kind) {
      case 'ok':
        this.detail.set(result.value);
        this.syncDraft(result.value, false);
        this.moveStatus.set({ kind: 'done', text: `Saved: moved from ${quoteStatusLabel(d.status)} to ${quoteStatusLabel(result.value.status)}.` });
        return;
      case 'not-found':
        this.detail.set(null);
        this.load.set('missing');
        return;
      case 'invalid': {
        const messages = result.byField['status'] ?? [];
        const errors: FormStatusError[] = messages.map((message) => ({ fieldId: 'detail-status', label: 'Status', message }));
        this.statusErrors.set(messages);
        this.moveStatus.set({ kind: 'invalid', errors, other: result.other });
        return;
      }
      default:
        this.moveStatus.set(statusOf(result, 'change'));
    }
  }

  private async fetch(): Promise<void> {
    const run = ++this.run;
    const { site, number } = this.params();
    this.load.set('loading');
    this.loadStatus.set({ kind: 'working', text: 'Loading the quote…' });
    this.moveStatus.set({ kind: 'idle' });
    this.invoiceStatus.set({ kind: 'idle' });
    this.statusErrors.set([]);
    this.moving.set(false);
    this.creating.set(false);
    const result = await this.api.get(site, number);
    if (run !== this.run) {
      return;
    }
    switch (result.kind) {
      case 'ok':
        this.detail.set(result.value);
        this.syncDraft(result.value, false);
        this.load.set('ready');
        return;
      case 'not-found':
        this.detail.set(null);
        this.load.set('missing');
        return;
      default:
        this.detail.set(null);
        this.loadStatus.set(statusOf(result, 'quote'));
        this.load.set('failed');
    }
  }

  // The select goes back to the current status of an answer, except that a pick the admin made stays when the answer still offers it
  // (the builder's save does not change the status).
  private syncDraft(detail: QuoteDetail, keepPick: boolean): void {
    const draft = this.statusDraft();
    const offered = draft === detail.status || detail.allowedStatuses.includes(draft);
    if (!keepPick || !offered) {
      this.statusDraft.set(isQuoteStatus(detail.status) ? detail.status : 'Pending');
    }
  }
}

interface Row {
  readonly label: string;
  readonly value: string;
}

function yesNo(value: boolean | null): string | null {
  return value === null ? null : value ? 'Yes' : 'No';
}

function requestRowsOf(d: QuoteDetail): Row[] {
  const rows: Row[] = [];
  const add = (label: string, value: string | null | undefined): void => {
    if (value !== null && value !== undefined && value.trim() !== '') {
      rows.push({ label, value });
    }
  };
  const { address, homeInfo, centralization, wholeHome, car } = d.request;
  if (car) {
    add('Vehicle', vehicleText(car.vehicle));
    add('Services', car.services.length > 0 ? car.services.join(', ') : null);
    add('Equipment', car.equipment);
    add('Description', car.description);
  }
  if (address) {
    add('Address', [address.street, [address.city, address.state].filter(Boolean).join(', '), address.zip].filter((part) => part && part.trim() !== '').join(' · '));
  }
  if (homeInfo) {
    add('Home age', homeInfo.homeAge);
    add('Stories', homeInfo.stories === null ? null : String(homeInfo.stories));
    add('Attic access', homeInfo.atticAccess);
    add('Has a media panel', yesNo(homeInfo.hasMediaPanel));
    add('Media panel location', homeInfo.mediaPanelLocation);
    add('Crawlspace or basement', yesNo(homeInfo.hasCrawlspaceOrBasement));
  }
  add('Centralization', centralization);
  if (wholeHome) {
    const scope = wholeHome.scope;
    if (scope) {
      const parts = [scope.networking ? 'Networking' : '', scope.security ? 'Security' : '', scope.voip ? 'VoIP' : ''].filter(Boolean);
      add('Scope', parts.length > 0 ? parts.join(', ') : 'None selected');
    }
    add('Internet speed', wholeHome.internetSpeed);
    add('Has their own equipment', yesNo(wholeHome.hasOwnEquipment));
    add('Equipment', wholeHome.equipmentDescription);
    add('Networking brand', wholeHome.networkingBrand);
    add('Security brand', wholeHome.securityBrand);
    add('Survey preference', wholeHome.surveyPreference);
    add('Networking details', wholeHome.networkingDetails);
    add('Security details', wholeHome.securityDetails);
    add('VoIP details', wholeHome.voipDetails);
    add('Notes', wholeHome.notes);
  }
  return rows;
}
