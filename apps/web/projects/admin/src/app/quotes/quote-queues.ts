import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { type ConsultationFailure, statusOf } from '../consultations/consultation-api';
import { SITES, SITE_LABELS, type Site } from '../consultations/consultation-models';
import { type AdminStatusState, AdminStatus } from '../ui/admin-status';
import { QuoteApi } from './quote-api';
import { NO_QUOTE_FILTERS } from './quote-models';

// The list endpoint pages at 100 at most, so a count that fills it is shown as "100+".
const COUNT_LIMIT = 100;

interface Queue {
  readonly site: Site;
  readonly label: string;
  // "3", or "100+" when there are more than a page of them.
  readonly count: string;
  readonly number: number;
}

// The quotes waiting for the admin, on the home page: the Pending quotes of each site, from the list endpoint (no endpoint of its
// own), each linking to the quote list filtered to that site and Pending.
@Component({
  selector: 'aj-quote-queues',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [AdminStatus, RouterLink],
  styleUrl: './quote-queues.css',
  template: `
    <section class="panel" aria-labelledby="quotes-title">
      <h2 class="section-title" id="quotes-title">Quotes</h2>
      <aj-admin-status [state]="status()" [retryable]="true" (retry)="load()" />
      @if (queues().length > 0) {
        <ul class="queues">
          @for (queue of queues(); track queue.site) {
            <li>
              <a [routerLink]="['/quotes']" [queryParams]="{ site: queue.site, status: 'Pending' }">
                <span class="count num">{{ queue.count }}</span>
                <span class="what">
                  pending {{ queue.number === 1 ? 'quote' : 'quotes' }}
                  <span class="muted">{{ queue.label }}</span>
                </span>
              </a>
            </li>
          }
        </ul>
        <p class="all"><a [routerLink]="['/quotes']">See every quote</a></p>
      }
    </section>
  `,
})
export class QuoteQueues {
  private readonly api = inject(QuoteApi);

  protected readonly queues = signal<readonly Queue[]>([]);
  protected readonly status = signal<AdminStatusState>({ kind: 'idle' });

  private run = 0;

  constructor() {
    void this.load();
  }

  protected async load(): Promise<void> {
    const run = ++this.run;
    this.status.set({ kind: 'working', text: 'Counting pending quotes…' });
    const answers = await Promise.all(SITES.map((site) => this.api.list({ ...NO_QUOTE_FILTERS, site, status: 'Pending' }, null, COUNT_LIMIT)));
    if (run !== this.run) {
      return;
    }
    const failed = answers.find((answer): answer is ConsultationFailure => answer.kind !== 'ok');
    if (failed) {
      this.queues.set([]);
      this.status.set(statusOf(failed, 'count of pending quotes'));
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
