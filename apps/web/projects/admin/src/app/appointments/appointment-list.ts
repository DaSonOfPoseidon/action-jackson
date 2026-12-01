import { ChangeDetectionStrategy, Component, computed, effect, inject, signal, untracked } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { map } from 'rxjs';
import { statusOf } from '../consultations/consultation-api';
import { SITES, SITE_LABELS, isSite } from '../consultations/consultation-models';
import { type AdminStatusState, AdminStatus } from '../ui/admin-status';
import { AppointmentStatusBadge, SiteBadge } from '../ui/badges';
import { FilterBar } from '../ui/filter-bar';
import { AppointmentApi } from './appointment-api';
import {
  type AppointmentFilters,
  type View,
  AppointmentMemory,
  NO_APPOINTMENT_FILTERS,
  SEARCH_MAX,
  filtersFromParams,
  paramsFromFilters,
  rangeOf,
  stepped,
} from './appointment-filters';
import {
  APPOINTMENT_STATUSES,
  APPOINTMENT_STATUS_LABELS,
  type AppointmentItem,
  dayHeading,
  formatTime,
  groupByDay,
  isAppointmentStatus,
  isDay,
  rangeText,
  todayInChicago,
  weekColumns,
} from './appointment-models';

// The appointments of both sites (/appointments), as a list grouped by day or as a week of seven columns, Monday to Sunday.
// Everything the admin chose lives in the address (view, site, status, q, from), so a view can be linked and survives a reload;
// a select applies when changed and the search when submitted. Days are Chicago days, wherever the admin is. The page asks the
// API for the range it shows (a week, or the days of the list) and an answer for a range the admin has since left is dropped.
@Component({
  selector: 'aj-appointment-list',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [AdminStatus, AppointmentStatusBadge, FilterBar, RouterLink, SiteBadge],
  styleUrl: './appointment-list.css',
  template: `
    <div class="page-head">
      <div>
        <h1 class="page-title">Appointments</h1>
        <p class="page-sub">Surveys and installs booked on the websites. Times are Central Time.</p>
      </div>
      @if (loaded() && rows().length > 0) {
        <p class="count muted" aria-live="polite">{{ countText() }}</p>
      }
    </div>

    <div class="toolbar">
      <div class="views" role="group" aria-label="View">
        <button type="button" class="btn btn-quiet" [attr.aria-pressed]="filters().view === 'list'" (click)="setView('list')">List</button>
        <button type="button" class="btn btn-quiet" [attr.aria-pressed]="filters().view === 'week'" (click)="setView('week')">Week</button>
      </div>
      <div class="steps" role="group" aria-label="Move through the calendar">
        <button type="button" class="btn btn-quiet" (click)="step(-1)">Previous week</button>
        <button type="button" class="btn btn-quiet" (click)="step(0)">Today</button>
        <button type="button" class="btn btn-quiet" (click)="step(1)">Next week</button>
      </div>
      <p class="range num" aria-live="polite">{{ range() }}</p>
    </div>

    <aj-filter-bar label="Filter appointments" [canClear]="hasFilters() || draftQ() !== ''" (apply)="search()" (clear)="clear()">
      <div class="control q">
        <label for="filter-q">Customer, email, phone or quote number</label>
        <input id="filter-q" class="input" type="search" autocomplete="off" spellcheck="false" [attr.maxlength]="searchMax" [value]="draftQ()" (input)="draftQ.set($any($event.target).value)" />
      </div>
      <div class="control">
        <label for="filter-from">{{ filters().view === 'week' ? 'Week of' : 'Starting' }}</label>
        <input id="filter-from" class="input" type="date" [value]="draftFrom()" (input)="draftFrom.set($any($event.target).value)" />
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
      @if (truncated()) {
        <p class="notice">Only the first 1000 appointments of these days are shown. Narrow the filters or the days to see the rest.</p>
      }
      @if (rows().length === 0) {
        <div class="panel empty">
          @if (hasFilters()) {
            <p class="empty-title">No appointments match these filters.</p>
            <p class="muted">Check the spelling, or widen the filters.</p>
            <button type="button" class="btn btn-quiet" (click)="clear()">Clear filters</button>
          } @else {
            <p class="empty-title">No appointments in these days.</p>
            <p class="muted">An appointment appears here when a customer books on a website. Try another week.</p>
          }
        </div>
      }
      @if (filters().view === 'list' && rows().length > 0) {
        @for (group of groups(); track group.day) {
          <section class="day-group" [attr.aria-labelledby]="'day-' + group.day">
            <h2 class="day-title" [id]="'day-' + group.day">{{ heading(group.day) }}</h2>
            <div class="table-wrap">
              <table class="aj-table">
                <caption class="sr-only">
                  Appointments on {{ heading(group.day) }}
                </caption>
                <thead>
                  <tr>
                    <th scope="col">Time</th>
                    <th scope="col">Customer</th>
                    <th scope="col">Site</th>
                    <th scope="col">Status</th>
                    <th scope="col">Quote</th>
                  </tr>
                </thead>
                <tbody>
                  @for (row of group.items; track row.site + row.id) {
                    <tr>
                      <td>
                        <a class="row-link num" [routerLink]="['/appointments', row.site, row.id]">{{ span(row) }}</a>
                      </td>
                      <td data-label="Customer">
                        <span class="who">
                          <span class="name">{{ row.customerName }}</span>
                          <span class="muted">{{ row.customerEmail }}</span>
                        </span>
                      </td>
                      <td data-label="Site"><aj-site-badge [site]="row.site" /></td>
                      <td data-label="Status"><aj-appointment-status [status]="row.status" /></td>
                      <td data-label="Quote" class="num">{{ row.quoteNumber ?? 'None' }}</td>
                    </tr>
                  }
                </tbody>
              </table>
            </div>
          </section>
        }
      }
      @if (filters().view === 'week' && rows().length > 0) {
        <div class="week">
          @for (column of columns(); track column.day) {
            <section class="column" [class.today]="column.day === today()" [attr.aria-labelledby]="'col-' + column.day">
              <h2 class="day-title" [id]="'col-' + column.day">
                {{ heading(column.day) }}
                @if (column.day === today()) {
                  <span class="today-mark">Today</span>
                }
              </h2>
              @if (column.items.length === 0) {
                <p class="none muted">Nothing booked</p>
              } @else {
                <ul class="blocks">
                  @for (row of column.items; track row.site + row.id) {
                    <li>
                      <a class="block" [routerLink]="['/appointments', row.site, row.id]">
                        <span class="time num">{{ span(row) }}</span>
                        <span class="name">{{ row.customerName }}</span>
                        <span class="tags">
                          <aj-site-badge [site]="row.site" />
                          <aj-appointment-status [status]="row.status" />
                        </span>
                      </a>
                    </li>
                  }
                </ul>
              }
            </section>
          }
        </div>
      }
    }
  `,
})
export class AppointmentList {
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly api = inject(AppointmentApi);
  private readonly memory = inject(AppointmentMemory);

  protected readonly sites = SITES;
  protected readonly siteLabels = SITE_LABELS;
  protected readonly statuses = APPOINTMENT_STATUSES;
  protected readonly statusLabels = APPOINTMENT_STATUS_LABELS;
  protected readonly searchMax = SEARCH_MAX;

  protected readonly filters = toSignal(this.route.queryParamMap.pipe(map(filtersFromParams)), {
    initialValue: filtersFromParams(this.route.snapshot.queryParamMap),
  });
  protected readonly hasFilters = computed(() => {
    const filters = this.filters();
    return filters.site !== null || filters.status !== null || filters.q !== '';
  });
  // What is typed in the search box and the date field, applied when the form is submitted.
  protected readonly draftQ = signal(this.filters().q);
  protected readonly draftFrom = signal('');

  // Today in Chicago, read once per page: the week it opens on and the column it marks.
  protected readonly today = signal(todayInChicago());
  private readonly shown = computed(() => rangeOf(this.filters(), this.today()));
  protected readonly range = computed(() => rangeText(this.shown().from, this.shown().to));

  protected readonly rows = signal<readonly AppointmentItem[]>([]);
  protected readonly truncated = signal(false);
  protected readonly loaded = signal(false);
  protected readonly status = signal<AdminStatusState>({ kind: 'idle' });
  protected readonly groups = computed(() => groupByDay(this.rows()));
  protected readonly columns = computed(() => weekColumns(this.rows(), this.shown().from));
  protected readonly countText = computed(() => {
    const count = this.rows().length;
    return `${count} ${count === 1 ? 'appointment' : 'appointments'} shown`;
  });

  // Each load takes a number; an answer that comes back for an older one is ignored.
  private run = 0;

  constructor() {
    effect(() => {
      const filters = this.filters();
      untracked(() => {
        this.draftQ.set(filters.q);
        this.draftFrom.set(this.shown().from);
        this.memory.params.set(paramsFromFilters(filters));
        void this.load();
      });
    });
  }

  protected heading(day: string): string {
    return dayHeading(day);
  }

  // "9:00 AM – 11:00 AM".
  protected span(row: AppointmentItem): string {
    return `${formatTime(row.startsAt)} – ${formatTime(row.endsAt)}`;
  }

  protected reload(): void {
    void this.load();
  }

  protected setView(view: View): void {
    void this.navigate({ ...this.filters(), view, q: this.draftQ() });
  }

  protected step(direction: -1 | 0 | 1): void {
    void this.navigate(stepped({ ...this.filters(), q: this.draftQ() }, this.today(), direction));
  }

  protected setSite(value: string): void {
    void this.navigate({ ...this.filters(), site: isSite(value) ? value : null, q: this.draftQ() });
  }

  protected setStatus(value: string): void {
    void this.navigate({ ...this.filters(), status: isAppointmentStatus(value) ? value : null, q: this.draftQ() });
  }

  protected search(): void {
    // A date the admin typed becomes the first day; the one the page filled in itself is left as the address has it.
    const typed = isDay(this.draftFrom()) && this.draftFrom() !== this.shown().from ? this.draftFrom() : null;
    void this.navigate(
      typed ? { ...this.filters(), q: this.draftQ(), from: typed, to: null } : { ...this.filters(), q: this.draftQ() },
    );
  }

  protected clear(): void {
    this.draftQ.set('');
    void this.navigate({ ...NO_APPOINTMENT_FILTERS, view: this.filters().view, from: this.filters().from, to: this.filters().to });
  }

  private async load(): Promise<void> {
    const run = ++this.run;
    this.rows.set([]);
    this.truncated.set(false);
    this.loaded.set(false);
    this.status.set({ kind: 'working', text: 'Loading appointments…' });
    const filters = this.filters();
    const result = await this.api.list({ site: filters.site, status: filters.status, q: filters.q, ...this.shown() });
    if (run !== this.run) {
      return;
    }
    if (result.kind === 'ok') {
      this.rows.set(result.value.items);
      this.truncated.set(result.value.truncated);
      this.loaded.set(true);
      this.status.set({ kind: 'idle' });
    } else {
      this.status.set(statusOf(result, 'appointment list'));
    }
  }

  // Puts the filters in the address, which reloads the list. The same filters again change nothing in the address, so the list
  // is asked for once more instead (Search is also how the admin looks for new bookings).
  private async navigate(filters: AppointmentFilters): Promise<void> {
    const next = paramsFromFilters(filters);
    if (JSON.stringify(next) === JSON.stringify(paramsFromFilters(this.filters()))) {
      await this.load();
      return;
    }
    await this.router.navigate([], { relativeTo: this.route, queryParams: next });
  }
}
