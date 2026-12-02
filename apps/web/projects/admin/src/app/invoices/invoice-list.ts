import { ChangeDetectionStrategy, Component, computed, effect, inject, signal, untracked } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { map } from 'rxjs';
import { dayLong } from '../appointments/appointment-models';
import { statusOf } from '../consultations/consultation-api';
import { SITES, SITE_LABELS, isSite } from '../consultations/consultation-models';
import { type AdminStatusState, AdminStatus } from '../ui/admin-status';
import { InvoiceStatusBadge, SiteBadge } from '../ui/badges';
import { FilterBar } from '../ui/filter-bar';
import { InvoiceApi } from './invoice-api';
import { SEARCH_MAX, InvoiceListMemory, filtersFromParams, paramsFromFilters } from './invoice-filters';
import {
  INVOICE_STATUSES,
  INVOICE_STATUS_LABELS,
  NO_INVOICE_FILTERS,
  type InvoiceFilters,
  type InvoiceListItem,
  formatMoney,
  isInvoiceStatus,
} from './invoice-models';

// The invoices of both sites, newest first (/invoices). The filters live in the address (site, status and q), so a filtered view can
// be linked and survives a reload; a select applies when changed and the search when submitted. Pages of 50 come through the API's
// cursor ("Load more"), and an answer for filters the admin has since changed is dropped. Every amount is the API's: the balance is
// not worked out here. "Past due" is said in words (the API's `pastDue`), never by colour alone.
@Component({
  selector: 'aj-invoice-list',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [AdminStatus, FilterBar, InvoiceStatusBadge, RouterLink, SiteBadge],
  styleUrl: './invoice-list.css',
  template: `
    <div class="page-head">
      <div>
        <h1 class="page-title">Invoices</h1>
        <p class="page-sub">Invoices made from approved quotes, newest first.</p>
      </div>
      @if (loaded() && rows().length > 0) {
        <p class="count muted" aria-live="polite">{{ countText() }}</p>
      }
    </div>

    <aj-filter-bar label="Filter invoices" [canClear]="hasFilters() || draftQ() !== ''" (apply)="search()" (clear)="clear()">
      <div class="control q">
        <label for="filter-q">Name, email, invoice or quote number</label>
        <input id="filter-q" class="input" type="search" autocomplete="off" spellcheck="false" [attr.maxlength]="searchMax" [value]="draftQ()" (input)="draftQ.set($any($event.target).value)" />
      </div>
      <div class="control">
        <label for="filter-site">Site</label>
        <select id="filter-site" class="select" (change)="setSite($any($event.target).value)">
          <option value="">All sites</option>
          @for (site of sites; track site) {
            <option [value]="site" [selected]="filters().site === site">{{ siteLabels[site] }}</option>
          }
        </select>
      </div>
      <div class="control">
        <label for="filter-status">Status</label>
        <select id="filter-status" class="select" (change)="setStatus($any($event.target).value)">
          <option value="">Any status</option>
          @for (status of statuses; track status) {
            <option [value]="status" [selected]="filters().status === status">{{ statusLabels[status] }}</option>
          }
        </select>
      </div>
    </aj-filter-bar>

    <aj-admin-status [state]="status()" [retryable]="true" (retry)="reload()" />

    @if (loaded()) {
      @if (rows().length === 0) {
        <div class="panel empty">
          @if (hasFilters()) {
            <p class="empty-title">No invoices match these filters.</p>
            <p class="muted">Check the spelling, or widen the filters.</p>
            <button type="button" class="btn btn-quiet" (click)="clear()">Clear filters</button>
          } @else {
            <p class="empty-title">No invoices yet.</p>
            <p class="muted">An invoice is made from an approved quote, on the quote's page.</p>
          }
        </div>
      } @else {
        <div class="table-wrap">
          <table class="aj-table">
            <caption class="sr-only">
              Invoices, newest first
            </caption>
            <thead>
              <tr>
                <th scope="col">Invoice</th>
                <th scope="col">Customer</th>
                <th scope="col">Site</th>
                <th scope="col">Status</th>
                <th scope="col">Total</th>
                <th scope="col">Balance</th>
                <th scope="col">Due</th>
              </tr>
            </thead>
            <tbody>
              @for (row of rows(); track row.site + row.invoiceNumber) {
                <tr>
                  <td>
                    <span class="who">
                      <a class="row-link num" [routerLink]="['/invoices', row.site, row.invoiceNumber]">{{ row.invoiceNumber }}</a>
                      <span class="muted">Quote {{ row.quoteNumber }}</span>
                    </span>
                  </td>
                  <td data-label="Customer">
                    <span class="name">{{ row.customerName }}</span>
                  </td>
                  <td data-label="Site"><aj-site-badge [site]="row.site" /></td>
                  <td data-label="Status"><aj-invoice-status [status]="row.status" /></td>
                  <td data-label="Total" class="num">{{ money(row.total) }}</td>
                  <td data-label="Balance" class="num">{{ money(row.balance) }}</td>
                  <td data-label="Due" class="num">
                    @if (row.dueOn) {
                      {{ due(row.dueOn) }}
                    } @else {
                      <span class="muted">Not set</span>
                    }
                    @if (row.pastDue) {
                      <strong class="past-due">Past due</strong>
                    }
                  </td>
                </tr>
              }
            </tbody>
          </table>
        </div>
        @if (next()) {
          <div class="more">
            <button type="button" class="btn btn-quiet" [disabled]="loadingMore()" [attr.aria-busy]="loadingMore()" (click)="more()">
              {{ loadingMore() ? 'Loading…' : 'Load more' }}
            </button>
          </div>
        }
      }
    }
  `,
})
export class InvoiceList {
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly api = inject(InvoiceApi);
  private readonly memory = inject(InvoiceListMemory);

  protected readonly sites = SITES;
  protected readonly siteLabels = SITE_LABELS;
  protected readonly statuses = INVOICE_STATUSES;
  protected readonly statusLabels = INVOICE_STATUS_LABELS;
  protected readonly searchMax = SEARCH_MAX;

  protected readonly filters = toSignal(this.route.queryParamMap.pipe(map(filtersFromParams)), {
    initialValue: filtersFromParams(this.route.snapshot.queryParamMap),
  });
  protected readonly hasFilters = computed(() => {
    const filters = this.filters();
    return filters.site !== null || filters.status !== null || filters.q !== '';
  });
  // What is typed in the search box, applied when the form is submitted.
  protected readonly draftQ = signal(this.filters().q);

  protected readonly rows = signal<readonly InvoiceListItem[]>([]);
  protected readonly next = signal<string | null>(null);
  protected readonly loaded = signal(false);
  protected readonly loadingMore = signal(false);
  protected readonly status = signal<AdminStatusState>({ kind: 'idle' });
  protected readonly countText = computed(() => {
    const count = this.rows().length;
    return `${count} ${count === 1 ? 'invoice' : 'invoices'} shown${this.next() ? ', more to load' : ''}`;
  });

  // Each load of the first page takes a number; an answer that comes back for an older one is ignored.
  private run = 0;

  constructor() {
    effect(() => {
      const filters = this.filters();
      untracked(() => {
        this.draftQ.set(filters.q);
        this.memory.params.set(paramsFromFilters(filters));
        void this.load();
      });
    });
  }

  protected money(amount: number): string {
    return formatMoney(amount);
  }

  protected due(day: string): string {
    return dayLong(day);
  }

  protected reload(): void {
    void this.load();
  }

  protected setSite(value: string): void {
    void this.navigate({ ...this.filters(), site: isSite(value) ? value : null, q: this.draftQ() });
  }

  protected setStatus(value: string): void {
    void this.navigate({ ...this.filters(), status: isInvoiceStatus(value) ? value : null, q: this.draftQ() });
  }

  protected search(): void {
    void this.navigate({ ...this.filters(), q: this.draftQ() });
  }

  protected clear(): void {
    this.draftQ.set('');
    void this.navigate(NO_INVOICE_FILTERS);
  }

  protected async more(): Promise<void> {
    const cursor = this.next();
    if (!cursor || this.loadingMore()) {
      return;
    }
    const run = this.run;
    this.loadingMore.set(true);
    const result = await this.api.list(this.filters(), cursor);
    if (run !== this.run) {
      return;
    }
    this.loadingMore.set(false);
    if (result.kind === 'ok') {
      this.rows.update((rows) => [...rows, ...result.value.items]);
      this.next.set(result.value.next);
      this.status.set({ kind: 'idle' });
    } else {
      this.status.set(statusOf(result, 'next page'));
    }
  }

  private async load(): Promise<void> {
    const run = ++this.run;
    this.rows.set([]);
    this.next.set(null);
    this.loaded.set(false);
    this.loadingMore.set(false);
    this.status.set({ kind: 'working', text: 'Loading invoices…' });
    const result = await this.api.list(this.filters(), null);
    if (run !== this.run) {
      return;
    }
    if (result.kind === 'ok') {
      this.rows.set(result.value.items);
      this.next.set(result.value.next);
      this.loaded.set(true);
      this.status.set({ kind: 'idle' });
    } else {
      this.status.set(statusOf(result, 'invoice list'));
    }
  }

  // Puts the filters in the address, which reloads the list. The same filters again change nothing in the address, so the list
  // is asked for once more instead (Search is also how the admin looks for new invoices).
  private async navigate(filters: InvoiceFilters): Promise<void> {
    const next = paramsFromFilters(filters);
    if (JSON.stringify(next) === JSON.stringify(paramsFromFilters(this.filters()))) {
      await this.load();
      return;
    }
    await this.router.navigate([], { relativeTo: this.route, queryParams: next });
  }
}
