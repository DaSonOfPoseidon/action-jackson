import { ChangeDetectionStrategy, Component, computed, effect, inject, signal, untracked } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { map } from 'rxjs';
import { statusOf } from '../consultations/consultation-api';
import { SITES, SITE_LABELS, isSite } from '../consultations/consultation-models';
import { type AdminStatusState, AdminStatus } from '../ui/admin-status';
import { FilterBar } from '../ui/filter-bar';
import { CatalogApi } from './catalog-api';
import { CatalogListMemory, filtersFromParams, paramsFromFilters } from './catalog-filters';
import {
  ACTIVE_FILTERS,
  ACTIVE_FILTER_LABELS,
  type CatalogFilters,
  type CatalogList as CatalogListData,
  NO_CATALOG_FILTERS,
  SEARCH_MAX,
  formatMoney,
  isActiveFilter,
  unitTypeLabel,
} from './catalog-models';

// A site's catalog (/catalog?site=lan). The filters live in the address (site, active, q and category), so a filtered view can be
// linked and survives a reload; a select applies when changed and the search when submitted. Every row says in words whether the
// item is on or off, and the items the public quote cannot do without say so too. The prices are the API's, only formatted here.
@Component({
  selector: 'aj-catalog-list',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [AdminStatus, FilterBar, RouterLink],
  styleUrl: './catalog-list.css',
  template: `
    <div class="page-head">
      <div>
        <h1 class="page-title">Catalog</h1>
        <p class="page-sub">The items and prices that quotes and invoices are made from.</p>
      </div>
      <div class="head-actions">
        @if (loaded()) {
          <p class="count muted" aria-live="polite">{{ countText() }}</p>
        }
        <a class="btn btn-primary" [routerLink]="['/catalog', filters().site, 'new']">New item</a>
      </div>
    </div>

    <aj-filter-bar label="Filter the catalog" [canClear]="hasFilters() || draftQ() !== ''" (apply)="search()" (clear)="clear()">
      <div class="control q">
        <label for="filter-q">Name or code</label>
        <input id="filter-q" class="input" type="search" autocomplete="off" spellcheck="false" [attr.maxlength]="searchMax" [value]="draftQ()" (input)="draftQ.set($any($event.target).value)" />
      </div>
      <div class="control">
        <label for="filter-site">Site</label>
        <select id="filter-site" class="select" (change)="setSite($any($event.target).value)">
          @for (site of sites; track site) {
            <option [value]="site" [selected]="filters().site === site">{{ siteLabels[site] }}</option>
          }
        </select>
      </div>
      <div class="control">
        <label for="filter-active">State</label>
        <select id="filter-active" class="select" (change)="setActive($any($event.target).value)">
          @for (state of activeFilters; track state) {
            <option [value]="state" [selected]="filters().active === state">{{ activeLabels[state] }}</option>
          }
        </select>
      </div>
      <div class="control">
        <label for="filter-category">Category</label>
        <select id="filter-category" class="select" (change)="setCategory($any($event.target).value)">
          <option value="">Any category</option>
          @for (category of categoryChoices(); track category) {
            <option [value]="category" [selected]="filters().category === category">{{ category }}</option>
          }
        </select>
      </div>
    </aj-filter-bar>

    <aj-admin-status [state]="status()" [retryable]="true" (retry)="reload()" />

    @if (loaded()) {
      @if (rows().length === 0) {
        <div class="panel empty">
          @if (hasFilters()) {
            <p class="empty-title">No items match these filters.</p>
            <p class="muted">Check the spelling, or widen the filters.</p>
            <button type="button" class="btn btn-quiet" (click)="clear()">Clear filters</button>
          } @else {
            <p class="empty-title">This site has no catalog items yet.</p>
            <p class="muted">Make the first one with New item.</p>
          }
        </div>
      } @else {
        <div class="table-wrap">
          <table class="aj-table">
            <caption class="sr-only">
              Catalog items, by category
            </caption>
            <thead>
              <tr>
                <th scope="col">Item</th>
                <th scope="col">Category</th>
                <th scope="col">Unit</th>
                <th scope="col">Price</th>
                <th scope="col">State</th>
              </tr>
            </thead>
            <tbody>
              @for (row of rows(); track row.id) {
                <tr>
                  <td>
                    <span class="who">
                      <a class="row-link" [routerLink]="['/catalog', filters().site, row.id]">{{ row.name }}</a>
                      <span class="muted num">{{ row.code }}</span>
                      @if (row.protected) {
                        <span class="badge badge-active need">Needed by the public quote</span>
                      }
                    </span>
                  </td>
                  <td data-label="Category">{{ row.category }}</td>
                  <td data-label="Unit">{{ unit(row.unitType, row.unitLabel) }}</td>
                  <td data-label="Price" class="num">{{ money(row.price) }}</td>
                  <td data-label="State">
                    <span class="badge" [class]="row.isActive ? 'badge-done' : 'badge-closed'">
                      @if (row.isActive) {
                        <span aria-hidden="true">&#10003;</span>
                      }
                      {{ row.isActive ? 'On' : 'Off' }}
                    </span>
                  </td>
                </tr>
              }
            </tbody>
          </table>
        </div>
      }
    }
  `,
})
export class CatalogList {
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly api = inject(CatalogApi);
  private readonly memory = inject(CatalogListMemory);

  protected readonly sites = SITES;
  protected readonly siteLabels = SITE_LABELS;
  protected readonly activeFilters = ACTIVE_FILTERS;
  protected readonly activeLabels = ACTIVE_FILTER_LABELS;
  protected readonly searchMax = SEARCH_MAX;

  protected readonly filters = toSignal(this.route.queryParamMap.pipe(map(filtersFromParams)), {
    initialValue: filtersFromParams(this.route.snapshot.queryParamMap),
  });
  protected readonly hasFilters = computed(() => {
    const filters = this.filters();
    return filters.active !== 'all' || filters.q !== '' || filters.category !== '';
  });
  // What is typed in the search box, applied when the form is submitted.
  protected readonly draftQ = signal(this.filters().q);

  protected readonly data = signal<CatalogListData | null>(null);
  protected readonly rows = computed(() => this.data()?.items ?? []);
  // The categories the site has, as the API lists them; the chosen one is always offered, so a category typed into the address
  // that no item has any more is still shown as what is filtered.
  protected readonly categoryChoices = computed(() => {
    const known = this.data()?.categories ?? [];
    const chosen = this.filters().category;
    return chosen !== '' && !known.includes(chosen) ? [...known, chosen] : known;
  });
  protected readonly loaded = signal(false);
  protected readonly status = signal<AdminStatusState>({ kind: 'idle' });
  protected readonly countText = computed(() => {
    const count = this.rows().length;
    return `${count} ${count === 1 ? 'item' : 'items'} shown`;
  });

  // Each load takes a number; an answer that comes back for an older one is ignored.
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

  // "Per unit", or "Per unit (each)" when the item has a label for its unit that the unit type does not already say ("Per run" is
  // not "Per run (per run)").
  protected unit(unitType: string, unitLabel: string): string {
    const type = unitTypeLabel(unitType);
    const label = unitLabel.trim();
    return label === '' || type.toLowerCase().includes(label.toLowerCase()) ? type : `${type} (${label})`;
  }

  protected reload(): void {
    void this.load();
  }

  protected setSite(value: string): void {
    // The category of one site means nothing on the other.
    void this.navigate({ ...this.filters(), site: isSite(value) ? value : 'lan', category: '', q: this.draftQ() });
  }

  protected setActive(value: string): void {
    void this.navigate({ ...this.filters(), active: isActiveFilter(value) ? value : 'all', q: this.draftQ() });
  }

  protected setCategory(value: string): void {
    void this.navigate({ ...this.filters(), category: value, q: this.draftQ() });
  }

  protected search(): void {
    void this.navigate({ ...this.filters(), q: this.draftQ() });
  }

  protected clear(): void {
    this.draftQ.set('');
    void this.navigate({ ...NO_CATALOG_FILTERS, site: this.filters().site });
  }

  private async load(): Promise<void> {
    const run = ++this.run;
    this.data.set(null);
    this.loaded.set(false);
    this.status.set({ kind: 'working', text: 'Loading the catalog…' });
    const result = await this.api.list(this.filters());
    if (run !== this.run) {
      return;
    }
    if (result.kind === 'ok') {
      this.data.set(result.value);
      this.loaded.set(true);
      this.status.set({ kind: 'idle' });
    } else {
      this.status.set(statusOf(result, 'catalog'));
    }
  }

  // Puts the filters in the address, which reloads the list. The same filters again change nothing in the address, so the list
  // is asked for once more instead (Search is also how the admin looks for new items).
  private async navigate(filters: CatalogFilters): Promise<void> {
    const next = paramsFromFilters(filters);
    if (JSON.stringify(next) === JSON.stringify(paramsFromFilters(this.filters()))) {
      await this.load();
      return;
    }
    await this.router.navigate([], { relativeTo: this.route, queryParams: next });
  }
}
