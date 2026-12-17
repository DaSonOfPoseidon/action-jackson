import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { type ConsultationFailure, statusOf } from '../consultations/consultation-api';
import { SITES, SITE_LABELS, type Site } from '../consultations/consultation-models';
import { type AdminStatusState, AdminStatus } from '../ui/admin-status';
import { RefusalApi } from './refusal-api';

// The list endpoint pages at 100 at most, so a count that fills it is shown as "100+".
const COUNT_LIMIT = 100;

interface Queue {
  readonly site: Site;
  readonly label: string;
  // "3", or "100+" when there are more than a page of them.
  readonly count: string;
  readonly number: number;
}

// The requests we told a customer we had while the booking system was down, which the system then refused, on the home page: the
// count of each site, from the list endpoint (one call a site, so each count has its own page of 100), each linking to the list
// filtered to that site. They wait for an answer by hand.
@Component({
  selector: 'aj-refusal-queues',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [AdminStatus, RouterLink],
  styleUrl: './refusal-queues.css',
  template: `
    <section class="panel" aria-labelledby="refusals-title">
      <h2 class="section-title" id="refusals-title">Refused after an outage</h2>
      <aj-admin-status [state]="status()" [retryable]="true" (retry)="load()" />
      @if (queues().length > 0) {
        <ul class="queues">
          @for (queue of queues(); track queue.site) {
            <li>
              <a [routerLink]="['/refused-requests']" [queryParams]="{ site: queue.site }">
                <span class="count num">{{ queue.count }}</span>
                <span class="what">
                  refused {{ queue.number === 1 ? 'request' : 'requests' }}
                  <span class="muted">{{ queue.label }}</span>
                </span>
              </a>
            </li>
          }
        </ul>
        <p class="all"><a [routerLink]="['/refused-requests']">See every refused request</a></p>
      }
    </section>
  `,
})
export class RefusalQueues {
  private readonly api = inject(RefusalApi);

  protected readonly queues = signal<readonly Queue[]>([]);
  protected readonly status = signal<AdminStatusState>({ kind: 'idle' });

  private run = 0;

  constructor() {
    void this.load();
  }

  protected async load(): Promise<void> {
    const run = ++this.run;
    this.status.set({ kind: 'working', text: 'Counting refused requests…' });
    const answers = await Promise.all(SITES.map((site) => this.api.list(site, null, COUNT_LIMIT)));
    if (run !== this.run) {
      return;
    }
    const failed = answers.find((answer): answer is ConsultationFailure => answer.kind !== 'ok');
    if (failed) {
      this.queues.set([]);
      this.status.set(statusOf(failed, 'count of refused requests'));
      return;
    }
    this.status.set({ kind: 'idle' });
    this.queues.set(
      SITES.map((site, index) => {
        const answer = answers[index];
        const page = answer.kind === 'ok' ? answer.value : { items: [], next: null };
        const number = page.items.length;
        return { site, label: SITE_LABELS[site], count: page.next ? `${number}+` : String(number), number };
      }),
    );
  }
}
