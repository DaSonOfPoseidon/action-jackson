import { ChangeDetectionStrategy, Component, computed, effect, inject, signal, untracked } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { map } from 'rxjs';
import { statusOf } from '../consultations/consultation-api';
import { formatWhen } from '../consultations/consultation-models';
import { type AdminStatusState, AdminStatus } from '../ui/admin-status';
import { FilterBar } from '../ui/filter-bar';
import { ErrorSourceBadge, TelemetrySiteBadge } from './telemetry-badge';
import { TelemetryApi } from './telemetry-api';
import { ErrorListMemory, errorFiltersFromParams, errorParamsFromFilters } from './telemetry-filters';
import {
  type ErrorFilters,
  type ErrorItem,
  ERROR_SOURCES,
  ERROR_SOURCE_LABELS,
  NO_ERROR_FILTERS,
  SEARCH_MAX,
  TELEMETRY_SITES,
  TELEMETRY_SITE_LABELS,
  formatCount,
  isErrorSource,
  isTelemetrySite,
  routeOfSource,
} from './telemetry-models';

// The errors the API and the browsers reported (/errors), grouped by fingerprint (one row for the same fault however often it
// happened), last seen first, with how many times, when it was first and last seen, and where. The filters live in the address
// (source, site and q), so a filtered view can be linked and survives a reload; a select applies when changed and the search when
// submitted. Pages of 50 come through the API's cursor ("Load more"), and an answer for filters the admin has since changed is
// dropped. A message is shown as text, whatever it holds.
@Component({
  selector: 'aj-error-list',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [AdminStatus, ErrorSourceBadge, FilterBar, RouterLink, TelemetrySiteBadge],
  styleUrl: './telemetry.css',
  template: `
    <div class="page-head">
      <div>
        <h1 class="page-title">Errors</h1>
        <p class="page-sub">Faults the API and the visitors' browsers reported, grouped, last seen first.</p>
      </div>
      @if (loaded() && rows().length > 0) {
        <p class="count muted" aria-live="polite">{{ countText() }}</p>
      }
    </div>

    <aj-filter-bar label="Filter errors" [canClear]="hasFilters() || draftQ() !== ''" (apply)="search()" (clear)="clear()">
      <div class="control q">
        <label for="filter-q">Message or type</label>
        <input id="filter-q" class="input" type="search" autocomplete="off" spellcheck="false" [attr.maxlength]="searchMax" [value]="draftQ()" (input)="draftQ.set($any($event.target).value)" />
      </div>
      <div class="control">
        <label for="filter-source">Source</label>
        <select id="filter-source" class="select" (change)="setSource($any($event.target).value)">
          <option value="">Any source</option>
          @for (source of sources; track source) {
            <option [value]="source" [selected]="filters().source === source">{{ sourceLabels[source] }}</option>
          }
        </select>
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
    </aj-filter-bar>

    <aj-admin-status [state]="status()" [retryable]="true" (retry)="reload()" />

    @if (loaded()) {
      @if (rows().length === 0) {
        <div class="panel empty">
          @if (hasFilters()) {
            <p class="empty-title">No errors match these filters.</p>
            <p class="muted">Check the spelling, or widen the filters.</p>
            <button type="button" class="btn btn-quiet" (click)="clear()">Clear filters</button>
          } @else {
            <p class="empty-title">No errors reported.</p>
            <p class="muted">A fault appears here when the API fails a request or a visitor's browser reports one.</p>
          }
        </div>
      } @else {
        <div class="table-wrap">
          <table class="aj-table">
            <caption class="sr-only">
              Errors, last seen first
            </caption>
            <thead>
              <tr>
                <th scope="col">Error</th>
                <th scope="col">Source</th>
                <th scope="col">Site</th>
                <th scope="col">Times</th>
                <th scope="col">First seen</th>
                <th scope="col">Last seen</th>
              </tr>
            </thead>
            <tbody>
              @for (row of rows(); track row.source + row.id) {
                <tr>
                  <td>
                    <span class="who">
                      <a class="row-link name" [routerLink]="['/errors', routeOf(row), row.id]">{{ row.type }}</a>
                      <span class="muted">{{ row.message }}</span>
                      <span class="muted path">{{ row.pathOrUrl }}</span>
                    </span>
                  </td>
                  <td data-label="Source"><aj-error-source [source]="row.source" /></td>
                  <td data-label="Site">
                    @if (row.site) {
                      <aj-telemetry-site [site]="row.site" />
                    } @else {
                      <span class="muted">None</span>
                    }
                  </td>
                  <td data-label="Times" class="num">{{ format(row.count) }}</td>
                  <td data-label="First seen" class="num">{{ when(row.firstSeen) }}</td>
                  <td data-label="Last seen" class="num">{{ when(row.lastSeen) }}</td>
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
export class ErrorList {
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly api = inject(TelemetryApi);
  private readonly memory = inject(ErrorListMemory);

  protected readonly sources = ERROR_SOURCES;
  protected readonly sourceLabels = ERROR_SOURCE_LABELS;
  protected readonly sites = TELEMETRY_SITES;
  protected readonly siteLabels = TELEMETRY_SITE_LABELS;
  protected readonly searchMax = SEARCH_MAX;

  protected readonly filters = toSignal(this.route.queryParamMap.pipe(map(errorFiltersFromParams)), {
    initialValue: errorFiltersFromParams(this.route.snapshot.queryParamMap),
  });
  protected readonly hasFilters = computed(() => {
    const filters = this.filters();
    return filters.source !== null || filters.site !== null || filters.q !== '';
  });
  // What is typed in the search box, applied when the form is submitted.
  protected readonly draftQ = signal(this.filters().q);

  protected readonly rows = signal<readonly ErrorItem[]>([]);
  protected readonly next = signal<string | null>(null);
  protected readonly loaded = signal(false);
  protected readonly loadingMore = signal(false);
  protected readonly status = signal<AdminStatusState>({ kind: 'idle' });
  protected readonly countText = computed(() => {
    const count = this.rows().length;
    return `${count} ${count === 1 ? 'error' : 'errors'} shown${this.next() ? ', more to load' : ''}`;
  });

  // Each load of the first page takes a number; an answer that comes back for an older one is ignored.
  private run = 0;

  constructor() {
    effect(() => {
      const filters = this.filters();
      untracked(() => {
        this.draftQ.set(filters.q);
        this.memory.params.set(errorParamsFromFilters(filters));
        void this.load();
      });
    });
  }

  protected format(value: number): string {
    return formatCount(value);
  }

  protected when(iso: string): string {
    return formatWhen(iso);
  }

  protected routeOf(row: ErrorItem): string {
    return routeOfSource(row.source);
  }

  protected reload(): void {
    void this.load();
  }

  protected setSource(value: string): void {
    void this.navigate({ ...this.filters(), source: isErrorSource(value) ? value : null, q: this.draftQ() });
  }

  protected setSite(value: string): void {
    void this.navigate({ ...this.filters(), site: isTelemetrySite(value) ? value : null, q: this.draftQ() });
  }

  protected search(): void {
    void this.navigate({ ...this.filters(), q: this.draftQ() });
  }

  protected clear(): void {
    this.draftQ.set('');
    void this.navigate(NO_ERROR_FILTERS);
  }

  protected async more(): Promise<void> {
    const cursor = this.next();
    if (!cursor || this.loadingMore()) {
      return;
    }
    const run = this.run;
    this.loadingMore.set(true);
    const result = await this.api.errors(this.filters(), cursor);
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
    this.status.set({ kind: 'working', text: 'Loading errors…' });
    const result = await this.api.errors(this.filters(), null);
    if (run !== this.run) {
      return;
    }
    if (result.kind === 'ok') {
      this.rows.set(result.value.items);
      this.next.set(result.value.next);
      this.loaded.set(true);
      this.status.set({ kind: 'idle' });
    } else {
      this.status.set(statusOf(result, 'error list'));
    }
  }

  // Puts the filters in the address, which reloads the list. The same filters again change nothing in the address, so the list is
  // asked for once more instead (Search is also how the admin looks for new errors).
  private async navigate(filters: ErrorFilters): Promise<void> {
    const next = errorParamsFromFilters(filters);
    if (JSON.stringify(next) === JSON.stringify(errorParamsFromFilters(this.filters()))) {
      await this.load();
      return;
    }
    await this.router.navigate([], { relativeTo: this.route, queryParams: next });
  }
}
