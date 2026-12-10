import { ChangeDetectionStrategy, Component, computed, effect, inject, signal, untracked } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { map } from 'rxjs';
import { statusOf } from '../consultations/consultation-api';
import { type AdminStatusState, AdminStatus } from '../ui/admin-status';
import { FilterBar } from '../ui/filter-bar';
import { VehiclePriceApi } from './vehicle-price-api';
import { VehiclePriceListMemory, filtersFromParams, paramsFromFilters } from './vehicle-price-filters';
import {
  ACTIVE_FILTERS,
  ACTIVE_FILTER_LABELS,
  NO_VEHICLE_FILTERS,
  SEARCH_MAX,
  SERVICE_OPTIONS,
  type VehiclePriceFilters,
  type VehiclePriceList as VehiclePriceListData,
  adjustText,
  formatCount,
  isActiveFilter,
  isServiceValue,
  yearsText,
} from './vehicle-price-models';

// The API cuts the list here (VehiclePriceRules.MaxListed) and says so with `truncated`; the number is only said in words.
const LISTED_MAX = 1000;

// The car site's vehicle price list (/vehicle-prices): the vehicles that get an instant price on a car quote. The filters live in the
// address (service, state and search), so a filtered view can be linked and survives a reload; a select applies when changed and the
// search when submitted. Every row says in words whether the entry is on or off. Whether an entry would price a quote is on its own
// page (the API says so there): the list only says what is stored.
@Component({
  selector: 'aj-vehicle-price-list',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [AdminStatus, FilterBar, RouterLink],
  styleUrl: './vehicle-price-list.css',
  template: `
    <div class="page-head">
      <div>
        <h1 class="page-title">Vehicle prices</h1>
        <p class="page-sub">The car vehicles that get an instant price on a quote: a make, a model, the model years, one service, the labor hours and the parts.</p>
      </div>
      <div class="head-actions">
        @if (loaded()) {
          <p class="count muted" aria-live="polite">{{ countText() }}</p>
        }
        <a class="btn btn-primary" routerLink="/vehicle-prices/new">New vehicle price</a>
      </div>
    </div>

    <aj-filter-bar label="Filter the vehicle prices" [canClear]="hasFilters() || draftQ() !== ''" (apply)="search()" (clear)="clear()">
      <div class="control q">
        <label for="filter-q">Make or model</label>
        <input id="filter-q" class="input" type="search" autocomplete="off" spellcheck="false" [attr.maxlength]="searchMax" [value]="draftQ()" (input)="draftQ.set($any($event.target).value)" />
      </div>
      <div class="control">
        <label for="filter-service">Service</label>
        <select id="filter-service" class="select" (change)="setService($any($event.target).value)">
          <option value="" [selected]="filters().service === ''">Any service</option>
          @for (service of services; track service.value) {
            <option [value]="service.value" [selected]="filters().service === service.value">{{ service.label }}</option>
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
    </aj-filter-bar>

    <aj-admin-status [state]="status()" [retryable]="true" (retry)="reload()" />

    @if (loaded()) {
      @if (rows().length === 0) {
        <div class="panel empty">
          @if (hasFilters()) {
            <p class="empty-title">No vehicle prices match these filters.</p>
            <p class="muted">Check the spelling, or widen the filters.</p>
            <button type="button" class="btn btn-quiet" (click)="clear()">Clear filters</button>
          } @else {
            <p class="empty-title">No vehicle prices yet.</p>
            <p class="muted">A car quote for a vehicle not on this list is a request you price in the quote builder.</p>
          }
        </div>
      } @else {
        <div class="table-wrap">
          <table class="aj-table">
            <caption class="sr-only">
              Vehicle prices, by make and model
            </caption>
            <thead>
              <tr>
                <th scope="col">Vehicle</th>
                <th scope="col">Years</th>
                <th scope="col">Service</th>
                <th scope="col">Labor hours</th>
                <th scope="col">Install time</th>
                <th scope="col">Parts</th>
                <th scope="col">State</th>
              </tr>
            </thead>
            <tbody>
              @for (row of rows(); track row.id) {
                <tr>
                  <td>
                    <a class="row-link" [routerLink]="['/vehicle-prices', row.id]">{{ row.make }} {{ row.model }}</a>
                  </td>
                  <td data-label="Years" class="num">{{ years(row.yearFrom, row.yearTo) }}</td>
                  <td data-label="Service">{{ row.serviceLabel }}</td>
                  <td data-label="Labor hours" class="num">{{ count(row.laborHours) }}</td>
                  <td data-label="Install time" class="num">{{ adjust(row.installMinutesAdjust) }}</td>
                  <td data-label="Parts" class="num">{{ count(row.partCount) }}</td>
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
        @if (truncated()) {
          <p class="notice truncated">Showing the first {{ listedMax }} prices. Narrow the search or the filters to see the others.</p>
        }
      }
    }
  `,
})
export class VehiclePriceListPage {
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly api = inject(VehiclePriceApi);
  private readonly memory = inject(VehiclePriceListMemory);

  protected readonly services = SERVICE_OPTIONS;
  protected readonly activeFilters = ACTIVE_FILTERS;
  protected readonly activeLabels = ACTIVE_FILTER_LABELS;
  protected readonly searchMax = SEARCH_MAX;
  protected readonly listedMax = formatCount(LISTED_MAX);

  protected readonly filters = toSignal(this.route.queryParamMap.pipe(map(filtersFromParams)), {
    initialValue: filtersFromParams(this.route.snapshot.queryParamMap),
  });
  protected readonly hasFilters = computed(() => {
    const filters = this.filters();
    return filters.service !== '' || filters.active !== 'all' || filters.q !== '';
  });
  // What is typed in the search box, applied when the form is submitted.
  protected readonly draftQ = signal(this.filters().q);

  protected readonly data = signal<VehiclePriceListData | null>(null);
  protected readonly rows = computed(() => this.data()?.items ?? []);
  protected readonly truncated = computed(() => this.data()?.truncated ?? false);
  protected readonly loaded = signal(false);
  protected readonly status = signal<AdminStatusState>({ kind: 'idle' });
  protected readonly countText = computed(() => {
    const count = this.rows().length;
    return `${formatCount(count)} ${count === 1 ? 'price' : 'prices'} shown`;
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

  protected years(from: number, to: number): string {
    return yearsText(from, to);
  }

  protected count(value: number): string {
    return formatCount(value);
  }

  protected adjust(minutes: number): string {
    return adjustText(minutes);
  }

  protected reload(): void {
    void this.load();
  }

  protected setService(value: string): void {
    void this.navigate({ ...this.filters(), service: isServiceValue(value) ? value : '', q: this.draftQ() });
  }

  protected setActive(value: string): void {
    void this.navigate({ ...this.filters(), active: isActiveFilter(value) ? value : 'all', q: this.draftQ() });
  }

  protected search(): void {
    void this.navigate({ ...this.filters(), q: this.draftQ() });
  }

  protected clear(): void {
    this.draftQ.set('');
    void this.navigate(NO_VEHICLE_FILTERS);
  }

  private async load(): Promise<void> {
    const run = ++this.run;
    this.data.set(null);
    this.loaded.set(false);
    this.status.set({ kind: 'working', text: 'Loading the vehicle prices…' });
    const result = await this.api.list(this.filters());
    if (run !== this.run) {
      return;
    }
    if (result.kind === 'ok') {
      this.data.set(result.value);
      this.loaded.set(true);
      this.status.set({ kind: 'idle' });
    } else {
      this.status.set(statusOf(result, 'vehicle prices'));
    }
  }

  // Puts the filters in the address, which reloads the list. The same filters again change nothing in the address, so the list
  // is asked for once more instead (Search is also how the admin looks for new entries).
  private async navigate(filters: VehiclePriceFilters): Promise<void> {
    const next = paramsFromFilters(filters);
    if (JSON.stringify(next) === JSON.stringify(paramsFromFilters(this.filters()))) {
      await this.load();
      return;
    }
    await this.router.navigate([], { relativeTo: this.route, queryParams: next });
  }
}
