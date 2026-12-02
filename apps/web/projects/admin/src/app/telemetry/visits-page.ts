import { ChangeDetectionStrategy, Component, computed, effect, inject, signal, untracked } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router } from '@angular/router';
import { map } from 'rxjs';
import { dayLong, rangeText, todayInChicago } from '../appointments/appointment-models';
import { statusOf } from '../consultations/consultation-api';
import { type AdminStatusState, AdminStatus } from '../ui/admin-status';
import { DetailPanel } from '../ui/detail-panel';
import { FilterBar } from '../ui/filter-bar';
import { TelemetrySiteBadge } from './telemetry-badge';
import { TelemetryApi } from './telemetry-api';
import { defaultWindow, rangeProblem, visitsFiltersFromParams, visitsParamsFromFilters } from './telemetry-filters';
import {
  type VisitDay,
  type Visits,
  type VisitsFilters,
  TELEMETRY_SITES,
  TELEMETRY_SITE_LABELS,
  countryName,
  deviceLabel,
  formatCount,
  isTelemetrySite,
} from './telemetry-models';

// The visits of the public sites (/visits): cookieless page views from the beacon, per Chicago day, with the top pages, the
// referring sites, the countries and the device classes. The filters live in the address (site, from, to), so a view can be linked
// and survives a reload; the site applies when changed and the days when Search is pressed. With no days in the address the page
// shows today and the 29 days before it. Every number is the API's, only formatted; a bar beside a number is decoration (a
// width, hidden from assistive technology) and the number is always in the row.
@Component({
  selector: 'aj-visits-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [AdminStatus, DetailPanel, FilterBar, TelemetrySiteBadge],
  styleUrl: './telemetry.css',
  template: `
    <div class="page-head">
      <div>
        <h1 class="page-title">Visits</h1>
        <p class="page-sub">Page views of the public sites, counted without cookies. Days are Chicago time.</p>
      </div>
      @if (visits(); as v) {
        <p class="count muted" aria-live="polite">{{ rangeLabel() }}</p>
      }
    </div>

    <aj-filter-bar label="Filter visits" [canClear]="hasFilters()" (apply)="search()" (clear)="clear()">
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
        <label for="filter-from">First day</label>
        <input
          id="filter-from"
          class="input"
          type="date"
          min="2000-01-01"
          max="2099-12-31"
          [value]="draftFrom()"
          [attr.aria-invalid]="problem() ? 'true' : null"
          [attr.aria-describedby]="problem() ? 'range-error' : null"
          (input)="draftFrom.set($any($event.target).value)"
        />
      </div>
      <div class="control">
        <label for="filter-to">Last day</label>
        <input
          id="filter-to"
          class="input"
          type="date"
          min="2000-01-01"
          max="2099-12-31"
          [value]="draftTo()"
          [attr.aria-invalid]="problem() ? 'true' : null"
          [attr.aria-describedby]="problem() ? 'range-error' : null"
          (input)="draftTo.set($any($event.target).value)"
        />
      </div>
    </aj-filter-bar>
    @if (problem(); as text) {
      <p id="range-error" class="field-error" role="alert">{{ text }}</p>
    }

    <aj-admin-status [state]="status()" [retryable]="true" (retry)="reload()" />

    @if (visits(); as v) {
      <aj-detail-panel heading="Totals" titleId="totals-title">
        <dl class="facts totals">
          <dt>Views</dt>
          <dd class="num">{{ format(v.total) }}</dd>
          <dt>Direct (no referrer)</dt>
          <dd class="num">{{ format(v.direct) }}</dd>
        </dl>
      </aj-detail-panel>

      @if (v.total === 0) {
        <div class="panel empty">
          <p class="empty-title">No visits in these days.</p>
          <p class="muted">A view is counted when a visitor opens a page of a public site. Try a longer stretch of days, or another site.</p>
        </div>
      } @else {
        <aj-detail-panel heading="Views per day" titleId="days-title">
          <div class="table-wrap">
            <table class="aj-table">
              <caption class="sr-only">
                Views per day
              </caption>
              <thead>
                <tr>
                  <th scope="col">Day</th>
                  <th scope="col">Views</th>
                  <th scope="col" class="bar-col"><span class="sr-only">Share of the busiest day</span></th>
                </tr>
              </thead>
              <tbody>
                @for (row of v.days; track row.date) {
                  <tr>
                    <td data-label="Day">{{ dayText(row) }}</td>
                    <td data-label="Views" class="num">{{ format(row.views) }}</td>
                    <td class="bar-col"><span class="bar" aria-hidden="true"><span class="fill" [style.width.%]="share(row.views, busiestDay())"></span></span></td>
                  </tr>
                }
              </tbody>
            </table>
          </div>
        </aj-detail-panel>

        <aj-detail-panel heading="Top pages" titleId="pages-title">
          @if (v.pages.length === 0) {
            <p class="muted">No pages.</p>
          } @else {
            <div class="table-wrap">
              <table class="aj-table">
                <caption class="sr-only">
                  The twenty most viewed pages
                </caption>
                <thead>
                  <tr>
                    <th scope="col">Page</th>
                    <th scope="col">Site</th>
                    <th scope="col">Views</th>
                    <th scope="col" class="bar-col"><span class="sr-only">Share of the most viewed page</span></th>
                  </tr>
                </thead>
                <tbody>
                  @for (row of v.pages; track row.site + row.path) {
                    <tr>
                      <td data-label="Page" class="path">{{ row.path }}</td>
                      <td data-label="Site"><aj-telemetry-site [site]="row.site" /></td>
                      <td data-label="Views" class="num">{{ format(row.views) }}</td>
                      <td class="bar-col"><span class="bar" aria-hidden="true"><span class="fill" [style.width.%]="share(row.views, topPage())"></span></span></td>
                    </tr>
                  }
                </tbody>
              </table>
            </div>
          }
        </aj-detail-panel>

        <aj-detail-panel heading="Referrers" titleId="referrers-title">
          <p class="muted note">The sites that sent visitors, the twenty with the most views. {{ format(v.direct) }} views had no referrer.</p>
          @if (v.referrers.length > 0) {
            <div class="table-wrap">
              <table class="aj-table">
                <caption class="sr-only">
                  Referring sites
                </caption>
                <thead>
                  <tr>
                    <th scope="col">Site</th>
                    <th scope="col">Views</th>
                    <th scope="col" class="bar-col"><span class="sr-only">Share of the top referrer</span></th>
                  </tr>
                </thead>
                <tbody>
                  @for (row of v.referrers; track row.host) {
                    <tr>
                      <td data-label="Site" class="path">{{ row.host }}</td>
                      <td data-label="Views" class="num">{{ format(row.views) }}</td>
                      <td class="bar-col"><span class="bar" aria-hidden="true"><span class="fill" [style.width.%]="share(row.views, topReferrer())"></span></span></td>
                    </tr>
                  }
                </tbody>
              </table>
            </div>
          }
        </aj-detail-panel>

        <aj-detail-panel heading="Countries" titleId="countries-title">
          <div class="table-wrap">
            <table class="aj-table">
              <caption class="sr-only">
                Views by country
              </caption>
              <thead>
                <tr>
                  <th scope="col">Country</th>
                  <th scope="col">Views</th>
                  <th scope="col" class="bar-col"><span class="sr-only">Share of the top country</span></th>
                </tr>
              </thead>
              <tbody>
                @for (row of v.countries; track row.country) {
                  <tr>
                    <td data-label="Country">{{ country(row.country) }}</td>
                    <td data-label="Views" class="num">{{ format(row.views) }}</td>
                    <td class="bar-col"><span class="bar" aria-hidden="true"><span class="fill" [style.width.%]="share(row.views, topCountry())"></span></span></td>
                  </tr>
                }
              </tbody>
            </table>
          </div>
        </aj-detail-panel>

        <aj-detail-panel heading="Devices" titleId="devices-title">
          <div class="table-wrap">
            <table class="aj-table">
              <caption class="sr-only">
                Views by device class
              </caption>
              <thead>
                <tr>
                  <th scope="col">Device</th>
                  <th scope="col">Views</th>
                  <th scope="col" class="bar-col"><span class="sr-only">Share of the top device class</span></th>
                </tr>
              </thead>
              <tbody>
                @for (row of v.devices; track row.deviceClass) {
                  <tr>
                    <td data-label="Device">{{ device(row.deviceClass) }}</td>
                    <td data-label="Views" class="num">{{ format(row.views) }}</td>
                    <td class="bar-col"><span class="bar" aria-hidden="true"><span class="fill" [style.width.%]="share(row.views, topDevice())"></span></span></td>
                  </tr>
                }
              </tbody>
            </table>
          </div>
        </aj-detail-panel>
      }
    }
  `,
})
export class VisitsPage {
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly api = inject(TelemetryApi);

  protected readonly sites = TELEMETRY_SITES;
  protected readonly siteLabels = TELEMETRY_SITE_LABELS;

  // Today in Chicago, read once: the page's default window.
  private readonly today = todayInChicago();

  protected readonly filters = toSignal(this.route.queryParamMap.pipe(map((params) => visitsFiltersFromParams(params, this.today))), {
    initialValue: visitsFiltersFromParams(this.route.snapshot.queryParamMap, this.today),
  });
  protected readonly hasFilters = computed(() => {
    const filters = this.filters();
    const window = defaultWindow(this.today);
    return filters.site !== null || filters.from !== window.from || filters.to !== window.to;
  });

  // What the day fields hold now, applied when the form is submitted.
  protected readonly draftFrom = signal(this.filters().from);
  protected readonly draftTo = signal(this.filters().to);
  protected readonly problem = computed(() => rangeProblem(this.draftFrom(), this.draftTo()));

  protected readonly visits = signal<Visits | null>(null);
  protected readonly status = signal<AdminStatusState>({ kind: 'idle' });

  protected readonly rangeLabel = computed(() => {
    const filters = this.filters();
    return rangeText(filters.from, filters.to);
  });

  // The largest number of each table, for the widths of its bars (decoration: the number is in the row).
  protected readonly busiestDay = computed(() => this.largest(this.visits()?.days));
  protected readonly topPage = computed(() => this.largest(this.visits()?.pages));
  protected readonly topReferrer = computed(() => this.largest(this.visits()?.referrers));
  protected readonly topCountry = computed(() => this.largest(this.visits()?.countries));
  protected readonly topDevice = computed(() => this.largest(this.visits()?.devices));

  // Each load takes a number; an answer that comes back for an older one is ignored.
  private run = 0;

  constructor() {
    effect(() => {
      const filters = this.filters();
      untracked(() => {
        this.draftFrom.set(filters.from);
        this.draftTo.set(filters.to);
        void this.load();
      });
    });
  }

  protected format(value: number): string {
    return formatCount(value);
  }

  protected dayText(row: VisitDay): string {
    return dayLong(row.date);
  }

  protected country(code: string): string {
    return countryName(code);
  }

  protected device(deviceClass: string): string {
    return deviceLabel(deviceClass);
  }

  // The width of a bar, as a percent of the largest in its table. It is only a picture: no number on the page comes from it.
  protected share(views: number, largest: number): number {
    return largest > 0 ? (views / largest) * 100 : 0;
  }

  protected reload(): void {
    void this.load();
  }

  protected setSite(value: string): void {
    void this.navigate({ ...this.filters(), site: isTelemetrySite(value) ? value : null });
  }

  protected search(): void {
    if (this.problem() !== null) {
      return;
    }
    void this.navigate({ ...this.filters(), from: this.draftFrom(), to: this.draftTo() });
  }

  protected clear(): void {
    const window = defaultWindow(this.today);
    void this.navigate({ site: null, from: window.from, to: window.to });
  }

  private largest(rows: readonly { readonly views: number }[] | undefined): number {
    return rows?.reduce((most, row) => Math.max(most, row.views), 0) ?? 0;
  }

  private async load(): Promise<void> {
    const run = ++this.run;
    this.visits.set(null);
    this.status.set({ kind: 'working', text: 'Loading visits…' });
    const result = await this.api.visits(this.filters());
    if (run !== this.run) {
      return;
    }
    if (result.kind === 'ok') {
      this.visits.set(result.value);
      this.status.set({ kind: 'idle' });
    } else {
      this.status.set(statusOf(result, 'visits'));
    }
  }

  // Puts the filters in the address, which reloads the page. The same filters again change nothing in the address, so the numbers
  // are asked for once more instead (Search is also how the admin looks for new views).
  private async navigate(filters: VisitsFilters): Promise<void> {
    const next = visitsParamsFromFilters(filters, this.today);
    if (JSON.stringify(next) === JSON.stringify(visitsParamsFromFilters(this.filters(), this.today))) {
      await this.load();
      return;
    }
    await this.router.navigate([], { relativeTo: this.route, queryParams: next });
  }
}
