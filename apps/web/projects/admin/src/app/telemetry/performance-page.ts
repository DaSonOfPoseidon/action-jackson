import { ChangeDetectionStrategy, Component, computed, effect, inject, signal, untracked } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router } from '@angular/router';
import { map } from 'rxjs';
import { rangeText, todayInChicago } from '../appointments/appointment-models';
import { statusOf } from '../consultations/consultation-api';
import { HostStatusPanel } from '../status/host-status';
import { type AdminStatusState, AdminStatus } from '../ui/admin-status';
import { DetailPanel } from '../ui/detail-panel';
import { FilterBar } from '../ui/filter-bar';
import {
  type Performance,
  type Rating,
  type VitalPerformance,
  MAX_ROWS,
  MIN_SAMPLES,
  RATING_LABELS,
  VITAL_METRICS,
  formatMs,
  formatVital,
  metricName,
  ratingOf,
  thresholdText,
} from './performance-models';
import { TelemetrySiteBadge } from './telemetry-badge';
import { TelemetryApi } from './telemetry-api';
import { defaultWindow, rangeProblem, visitsFiltersFromParams, visitsParamsFromFilters } from './telemetry-filters';
import { type VisitsFilters, TELEMETRY_SITES, TELEMETRY_SITE_LABELS, formatCount, isTelemetrySite } from './telemetry-models';

// How the sites and the API perform (/performance): the web vitals the visitors' browsers reported (a 75th percentile per page and
// metric, with how to read it) and the API's own request latency (the median and the 95th percentile per route), over the same
// days as the visits, with the host's status above them. The filters live in the address (site, from, to) and work as the visits'
// do. The site narrows the vitals only: the API's requests have no site. Every number is the API's, only formatted; a rating is a
// word (and a mark) from comparing a number with its metric's thresholds, never a colour alone.
@Component({
  selector: 'aj-performance-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [AdminStatus, DetailPanel, FilterBar, HostStatusPanel, TelemetrySiteBadge],
  styleUrl: './telemetry.css',
  template: `
    <div class="page-head">
      <div>
        <h1 class="page-title">Performance</h1>
        <p class="page-sub">How fast the public sites load for visitors, and how fast the API answers. Days are Chicago time.</p>
      </div>
      @if (performance()) {
        <p class="count muted" aria-live="polite">{{ rangeLabel() }}</p>
      }
    </div>

    <aj-host-status />

    <aj-filter-bar label="Filter performance" [canClear]="hasFilters()" (apply)="search()" (clear)="clear()">
      <div class="control">
        <label for="filter-site">Site</label>
        <select id="filter-site" class="select" aria-describedby="site-note" (change)="setSite($any($event.target).value)">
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
    <p id="site-note" class="muted note">The site narrows the page timings only. The API's requests are not tied to a site.</p>
    @if (problem(); as text) {
      <p id="range-error" class="field-error" role="alert">{{ text }}</p>
    }

    <aj-admin-status [state]="status()" [retryable]="true" (retry)="reload()" />

    @if (performance(); as p) {
      <aj-detail-panel heading="Page timings" titleId="vitals-title">
        <p class="muted note">
          The 75th percentile of what visitors' browsers measured: three in four visits were as fast as the number or faster. A page and
          metric is listed once it has at least {{ minSamples }} samples in these days.
        </p>
        @if (p.vitals.length === 0) {
          <div class="empty">
            <p class="empty-title">No page has enough samples in these days.</p>
            <p class="muted">Timings arrive with visits to the public sites. Try a longer stretch of days, or another site.</p>
          </div>
        } @else {
          <div class="table-wrap">
            <table class="aj-table">
              <caption class="sr-only">
                Page timings at the 75th percentile
              </caption>
              <thead>
                <tr>
                  <th scope="col">Page</th>
                  <th scope="col">Site</th>
                  <th scope="col">Metric</th>
                  <th scope="col">75th percentile</th>
                  <th scope="col">Rating</th>
                  <th scope="col">Samples</th>
                </tr>
              </thead>
              <tbody>
                @for (row of p.vitals; track row.site + row.path + row.metric) {
                  <tr>
                    <td data-label="Page" class="path">{{ row.path }}</td>
                    <td data-label="Site"><aj-telemetry-site [site]="row.site" /></td>
                    <td data-label="Metric">
                      <abbr [title]="metricName(row.metric)">{{ row.metric }}</abbr>
                    </td>
                    <td data-label="75th percentile" class="num">{{ vitalText(row) }}</td>
                    <td data-label="Rating">
                      @if (rating(row); as rated) {
                        <span class="badge" [class]="ratingTone(rated)">@if (rated === 'good') {<span aria-hidden="true">&#10003;</span>}{{ ratingLabel(rated) }}</span>
                        <span class="muted rating-hint">{{ thresholds(row.metric) }}</span>
                      } @else {
                        <span class="muted">No threshold for this metric.</span>
                      }
                    </td>
                    <td data-label="Samples" class="num">{{ format(row.samples) }}</td>
                  </tr>
                }
              </tbody>
            </table>
          </div>
        }
        @if (p.sparse > 0) {
          <p class="muted note" data-note="sparse">
            {{ format(p.sparse) }} {{ p.sparse === 1 ? 'page and metric has' : 'pages and metrics have' }} fewer than {{ minSamples }} samples and
            {{ p.sparse === 1 ? 'is' : 'are' }} not listed.
          </p>
        }
        @if (p.vitalsTruncated) {
          <p class="muted note" data-note="vitals-cut">Only the {{ maxRows }} with the most samples are listed.</p>
        }
      </aj-detail-panel>

      <aj-detail-panel heading="How to read the ratings" titleId="ratings-title">
        <div class="table-wrap">
          <table class="aj-table">
            <caption class="sr-only">
              What each rating means for each metric
            </caption>
            <thead>
              <tr>
                <th scope="col">Metric</th>
                <th scope="col">Thresholds</th>
              </tr>
            </thead>
            <tbody>
              @for (metric of metrics; track metric) {
                <tr>
                  <td data-label="Metric">{{ metricName(metric) }} ({{ metric }})</td>
                  <td data-label="Thresholds">{{ thresholds(metric) }}</td>
                </tr>
              }
            </tbody>
          </table>
        </div>
        <p class="muted note">The thresholds are the ones web.dev gives, read at the 75th percentile.</p>
      </aj-detail-panel>

      <aj-detail-panel heading="API latency" titleId="api-title">
        <p class="muted note">How long the API took to answer each route, in milliseconds, for every request in these days.</p>
        @if (p.api.length === 0) {
          <div class="empty">
            <p class="empty-title">No API requests in these days.</p>
            <p class="muted">The API records its requests as they arrive. Try a longer stretch of days.</p>
          </div>
        } @else {
          <div class="table-wrap">
            <table class="aj-table">
              <caption class="sr-only">
                API latency per route
              </caption>
              <thead>
                <tr>
                  <th scope="col">Route</th>
                  <th scope="col">Method</th>
                  <th scope="col">Median</th>
                  <th scope="col">95th percentile</th>
                  <th scope="col">Requests</th>
                  <th scope="col">Server errors (5xx)</th>
                </tr>
              </thead>
              <tbody>
                @for (row of p.api; track row.method + row.route) {
                  <tr>
                    <td data-label="Route" class="path">{{ row.route }}</td>
                    <td data-label="Method">{{ row.method }}</td>
                    <td data-label="Median" class="num">{{ ms(row.p50) }}</td>
                    <td data-label="95th percentile" class="num">{{ ms(row.p95) }}</td>
                    <td data-label="Requests" class="num">{{ format(row.count) }}</td>
                    <td data-label="Server errors (5xx)" class="num">{{ format(row.errors5xx) }}</td>
                  </tr>
                }
              </tbody>
            </table>
          </div>
        }
        @if (p.apiTruncated) {
          <p class="muted note" data-note="api-cut">Only the {{ maxRows }} routes with the most requests are listed.</p>
        }
      </aj-detail-panel>
    }
  `,
})
export class PerformancePage {
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly api = inject(TelemetryApi);

  protected readonly sites = TELEMETRY_SITES;
  protected readonly siteLabels = TELEMETRY_SITE_LABELS;
  protected readonly metrics = VITAL_METRICS;
  protected readonly minSamples = MIN_SAMPLES;
  protected readonly maxRows = MAX_ROWS;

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

  protected readonly performance = signal<Performance | null>(null);
  protected readonly status = signal<AdminStatusState>({ kind: 'idle' });

  protected readonly rangeLabel = computed(() => {
    const filters = this.filters();
    return rangeText(filters.from, filters.to);
  });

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

  protected metricName(metric: string): string {
    return metricName(metric);
  }

  protected thresholds(metric: string): string {
    return thresholdText(metric);
  }

  protected vitalText(row: VitalPerformance): string {
    return formatVital(row.metric, row.p75);
  }

  protected ms(value: number): string {
    return formatMs(value);
  }

  protected rating(row: VitalPerformance): Rating | null {
    return ratingOf(row.metric, row.p75);
  }

  protected ratingLabel(rating: Rating): string {
    return RATING_LABELS[rating];
  }

  // Good wears the checked pill, needs work the outlined one and poor the solid one: the word is on each.
  protected ratingTone(rating: Rating): string {
    return rating === 'good' ? 'badge-done' : rating === 'needs-work' ? 'badge-active' : 'badge-new';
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

  private async load(): Promise<void> {
    const run = ++this.run;
    this.performance.set(null);
    this.status.set({ kind: 'working', text: 'Loading performance…' });
    const result = await this.api.performance(this.filters());
    if (run !== this.run) {
      return;
    }
    if (result.kind === 'ok') {
      this.performance.set(result.value);
      this.status.set({ kind: 'idle' });
    } else {
      this.status.set(statusOf(result, 'performance'));
    }
  }

  // Puts the filters in the address, which reloads the page. The same filters again change nothing in the address, so the numbers
  // are asked for once more instead (Search is also how the admin looks for new timings).
  private async navigate(filters: VisitsFilters): Promise<void> {
    const next = visitsParamsFromFilters(filters, this.today);
    if (JSON.stringify(next) === JSON.stringify(visitsParamsFromFilters(this.filters(), this.today))) {
      await this.load();
      return;
    }
    await this.router.navigate([], { relativeTo: this.route, queryParams: next });
  }
}
