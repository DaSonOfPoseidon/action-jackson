import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { statusOf } from '../consultations/consultation-api';
import { SITES, SITE_LABELS, type Site } from '../consultations/consultation-models';
import { type AdminStatusState, AdminStatus } from '../ui/admin-status';
import { AppointmentApi } from './appointment-api';
import { MAX_RANGE_DAYS, addDays, todayInChicago, type AppointmentItem } from './appointment-models';

interface Queue {
  readonly key: string;
  readonly site: Site;
  readonly label: string;
  // "3", or "1000+" when the list was cut off.
  readonly count: string;
  readonly number: number;
  readonly noun: string;
  readonly params: Readonly<Record<string, string>>;
}

// What the admin may want to act on today, on the home page: the appointments of each site that start today, and the ones
// that need review (a booking that clashed with another, which an admin has to settle), each linking to the appointment list
// filtered to it. A site also gets a line for the ones that need review whose time has already passed (an outage makes those: a
// booking the system took in later for a time that was gone by then), when it has any. The counts come from the list endpoint (no
// endpoint of its own) and are Chicago-day counts.
@Component({
  selector: 'aj-appointment-queues',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [AdminStatus, RouterLink],
  styleUrl: './appointment-queues.css',
  template: `
    <section class="panel" aria-labelledby="appointments-title">
      <h2 class="section-title" id="appointments-title">Appointments</h2>
      <aj-admin-status [state]="status()" [retryable]="true" (retry)="load()" />
      @if (queues().length > 0) {
        <ul class="queues">
          @for (queue of queues(); track queue.key) {
            <li>
              <a [routerLink]="['/appointments']" [queryParams]="queue.params">
                <span class="count num">{{ queue.count }}</span>
                <span class="what">
                  {{ queue.noun }}
                  <span class="muted">{{ queue.label }}</span>
                </span>
              </a>
            </li>
          }
        </ul>
        <p class="all"><a [routerLink]="['/appointments']" [queryParams]="{ view: 'week' }">See the week</a></p>
      }
    </section>
  `,
})
export class AppointmentQueues {
  private readonly api = inject(AppointmentApi);

  protected readonly queues = signal<readonly Queue[]>([]);
  protected readonly status = signal<AdminStatusState>({ kind: 'idle' });

  private run = 0;

  constructor() {
    void this.load();
  }

  protected async load(): Promise<void> {
    const run = ++this.run;
    const today = todayInChicago();
    // The most the list takes in one call, counted from today: "needs review" looks as far ahead as it can.
    const horizon = addDays(today, MAX_RANGE_DAYS);
    this.status.set({ kind: 'working', text: 'Counting appointments…' });
    // The days before today, as far back as the list can look: today's own are never past, so the range ends yesterday.
    const lookBack = addDays(today, -MAX_RANGE_DAYS);
    const yesterday = addDays(today, -1);
    const [todays, reviews, pastReviews] = await Promise.all([
      this.api.list({ site: null, status: null, q: '', from: today, to: today }),
      this.api.list({ site: null, status: 'NeedsReview', q: '', from: today, to: horizon }),
      this.api.list({ site: null, status: 'NeedsReview', q: '', from: lookBack, to: yesterday }),
    ]);
    if (run !== this.run) {
      return;
    }
    if (todays.kind !== 'ok') {
      this.queues.set([]);
      this.status.set(statusOf(todays, 'count of appointments'));
      return;
    }
    if (reviews.kind !== 'ok') {
      this.queues.set([]);
      this.status.set(statusOf(reviews, 'count of appointments'));
      return;
    }
    if (pastReviews.kind !== 'ok') {
      this.queues.set([]);
      this.status.set(statusOf(pastReviews, 'count of appointments'));
      return;
    }
    this.status.set({ kind: 'idle' });
    const rows: Queue[] = [];
    for (const site of SITES) {
      rows.push(
        queue(site, 'today', 'appointments today', todays.value.items, todays.value.truncated, { view: 'list', site, from: today, to: today }),
        queue(site, 'review', 'appointments needing review', reviews.value.items, reviews.value.truncated, {
          view: 'list',
          site,
          status: 'NeedsReview',
          from: today,
          to: horizon,
        }),
      );
      const late = queue(site, 'past', 'past appointments needing review', pastReviews.value.items, pastReviews.value.truncated, {
        view: 'list',
        site,
        status: 'NeedsReview',
        from: lookBack,
        to: yesterday,
      });
      // A site with none has no line. When the list was cut off, a site's own count may be above what it shows, so it keeps its line.
      if (late.number > 0 || pastReviews.value.truncated) {
        rows.push(late);
      }
    }
    this.queues.set(rows);
  }
}

function queue(
  site: Site,
  key: string,
  noun: string,
  items: readonly AppointmentItem[],
  truncated: boolean,
  params: Readonly<Record<string, string>>,
): Queue {
  const number = items.filter((item) => item.site === site).length;
  return {
    key: `${site}-${key}`,
    site,
    label: SITE_LABELS[site],
    count: truncated ? `${number}+` : String(number),
    number,
    noun: number === 1 ? noun.replace('appointments', 'appointment') : noun,
    params,
  };
}
