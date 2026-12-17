import { ChangeDetectionStrategy, Component, computed, effect, inject, signal, untracked } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { map } from 'rxjs';
import { statusOf } from '../consultations/consultation-api';
import { SITES, SITE_LABELS, type Site, formatWhen, isSite } from '../consultations/consultation-models';
import { type AdminStatusState, AdminStatus } from '../ui/admin-status';
import { FilterBar } from '../ui/filter-bar';
import { SiteBadge } from '../ui/badges';
import { RefusalApi } from './refusal-api';
import { RefusalListMemory, paramsFromSite, siteFromParams } from './refusal-filters';
import { type RefusalItem, kindLabel } from './refusal-models';

// The requests the booking system refused after we had told the customer we had them (/refused-requests), newest first. When the system
// was down the website said "we have your request" and kept it; sent on later, the system refused it for good. The customer has heard
// nothing since, so an admin answers each by hand. The site is kept in the address (site), so a filtered view can be linked and
// survives a reload. Pages come through the API's cursor ("Load more"), and an answer for a site the admin has since left is dropped.
@Component({
  selector: 'aj-refusal-list',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [AdminStatus, FilterBar, RouterLink, SiteBadge],
  styleUrl: './refusal-list.css',
  template: `
    <div class="page-head">
      <div>
        <h1 class="page-title">Refused requests</h1>
        <p class="page-sub">
          These customers were told we have their request while the booking system was down. The system then refused it, and they have heard nothing
          since, so each needs an answer by hand.
        </p>
      </div>
      @if (loaded() && rows().length > 0) {
        <p class="count muted" aria-live="polite">{{ countText() }}</p>
      }
    </div>

    <aj-filter-bar label="Filter refused requests" [canClear]="site() !== null" (apply)="reload()" (clear)="clear()">
      <div class="control">
        <label for="filter-site">Site</label>
        <select id="filter-site" class="select" (change)="setSite($any($event.target).value)">
          <option value="">All sites</option>
          @for (option of sites; track option) {
            <option [value]="option" [selected]="site() === option">{{ siteLabels[option] }}</option>
          }
        </select>
      </div>
    </aj-filter-bar>

    <aj-admin-status [state]="status()" [retryable]="true" (retry)="reload()" />

    @if (loaded()) {
      @if (rows().length === 0) {
        <div class="panel empty">
          @if (site() !== null) {
            <p class="empty-title">No refused requests for this site.</p>
            <p class="muted">Check the other site, or look at all of them.</p>
            <button type="button" class="btn btn-quiet" (click)="clear()">Clear filters</button>
          } @else {
            <p class="empty-title">No refused requests.</p>
            <p class="muted">A request appears here when the booking system was down, we told a customer we had their request, and the system then refused it.</p>
          }
        </div>
      } @else {
        <div class="table-wrap">
          <table class="aj-table">
            <caption class="sr-only">
              Refused requests, newest first
            </caption>
            <thead>
              <tr>
                <th scope="col">Customer</th>
                <th scope="col">Site</th>
                <th scope="col">Request</th>
                <th scope="col">Sent</th>
                <th scope="col">Why it was refused</th>
              </tr>
            </thead>
            <tbody>
              @for (row of rows(); track row.site + row.id) {
                <tr>
                  <td>
                    <span class="who">
                      <a class="row-link name" [routerLink]="['/refused-requests', row.site, row.id]">{{ who(row) }}</a>
                      @if (row.name?.trim() && row.email) {
                        <span class="muted">{{ row.email }}</span>
                      }
                    </span>
                  </td>
                  <td data-label="Site"><aj-site-badge [site]="row.site" /></td>
                  <td data-label="Request">{{ kind(row) }}</td>
                  <td data-label="Sent" class="num">{{ when(row) }}</td>
                  <td data-label="Why it was refused" class="why">{{ row.detail ?? row.title }}</td>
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
export class RefusalList {
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly api = inject(RefusalApi);
  private readonly memory = inject(RefusalListMemory);

  protected readonly sites = SITES;
  protected readonly siteLabels = SITE_LABELS;

  protected readonly site = toSignal(this.route.queryParamMap.pipe(map(siteFromParams)), { initialValue: siteFromParams(this.route.snapshot.queryParamMap) });

  protected readonly rows = signal<readonly RefusalItem[]>([]);
  protected readonly next = signal<string | null>(null);
  protected readonly loaded = signal(false);
  protected readonly loadingMore = signal(false);
  protected readonly status = signal<AdminStatusState>({ kind: 'idle' });
  protected readonly countText = computed(() => {
    const count = this.rows().length;
    return `${count} ${count === 1 ? 'request' : 'requests'} shown${this.next() ? ', more to load' : ''}`;
  });

  // Each load of the first page takes a number; an answer that comes back for an older one is ignored.
  private run = 0;

  constructor() {
    effect(() => {
      const site = this.site();
      untracked(() => {
        this.memory.params.set(paramsFromSite(site));
        void this.load();
      });
    });
  }

  // The name when there is one, else the email, so that every row has a link with words in it.
  protected who(row: RefusalItem): string {
    return row.name?.trim() || row.email?.trim() || 'No name given';
  }

  protected kind(row: RefusalItem): string {
    return kindLabel(row.kind);
  }

  protected when(row: RefusalItem): string {
    return formatWhen(row.receivedAt);
  }

  protected reload(): void {
    void this.load();
  }

  protected setSite(value: string): void {
    void this.navigate(isSite(value) ? value : null);
  }

  protected clear(): void {
    void this.navigate(null);
  }

  protected async more(): Promise<void> {
    const cursor = this.next();
    if (!cursor || this.loadingMore()) {
      return;
    }
    const run = this.run;
    this.loadingMore.set(true);
    const result = await this.api.list(this.site(), cursor);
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
    this.status.set({ kind: 'working', text: 'Loading refused requests…' });
    const result = await this.api.list(this.site(), null);
    if (run !== this.run) {
      return;
    }
    if (result.kind === 'ok') {
      this.rows.set(result.value.items);
      this.next.set(result.value.next);
      this.loaded.set(true);
      this.status.set({ kind: 'idle' });
    } else {
      this.status.set(statusOf(result, 'list of refused requests'));
    }
  }

  // Puts the site in the address, which reloads the list. The same site again changes nothing in the address, so the list is asked for
  // once more instead.
  private async navigate(site: Site | null): Promise<void> {
    const next = paramsFromSite(site);
    if (JSON.stringify(next) === JSON.stringify(paramsFromSite(this.site()))) {
      await this.load();
      return;
    }
    await this.router.navigate([], { relativeTo: this.route, queryParams: next });
  }
}
