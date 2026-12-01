import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { type ConsultationFailure, statusOf } from '../consultations/consultation-api';
import { SITES, SITE_LABELS, type Site } from '../consultations/consultation-models';
import { type AdminStatusState, AdminStatus } from '../ui/admin-status';
import { InvoiceApi } from './invoice-api';
import { type InvoiceStatus, NO_INVOICE_FILTERS } from './invoice-models';

// The list endpoint pages at 100 at most, so a count that fills it is shown as "100+".
const COUNT_LIMIT = 100;

// The two kinds of invoice that wait for the admin: a Draft to send, and an Overdue one to chase.
const WAITING: readonly { readonly status: InvoiceStatus; readonly one: string; readonly many: string }[] = [
  { status: 'Draft', one: 'draft invoice to send', many: 'draft invoices to send' },
  { status: 'Overdue', one: 'overdue invoice', many: 'overdue invoices' },
];

interface Queue {
  readonly site: Site;
  readonly status: InvoiceStatus;
  readonly label: string;
  // "3", or "100+" when there are more than a page of them.
  readonly count: string;
  readonly what: string;
}

// The invoices waiting for the admin, on the home page: the Draft and the Overdue invoices of each site, from the list endpoint (no
// endpoint of its own), each linking to the invoice list filtered to that site and status.
@Component({
  selector: 'aj-invoice-queues',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [AdminStatus, RouterLink],
  styleUrl: './invoice-queues.css',
  template: `
    <section class="panel" aria-labelledby="invoices-title">
      <h2 class="section-title" id="invoices-title">Invoices</h2>
      <aj-admin-status [state]="status()" [retryable]="true" (retry)="load()" />
      @if (queues().length > 0) {
        <ul class="queues">
          @for (queue of queues(); track queue.site + queue.status) {
            <li>
              <a [routerLink]="['/invoices']" [queryParams]="{ site: queue.site, status: queue.status }">
                <span class="count num">{{ queue.count }}</span>
                <span class="what">
                  {{ queue.what }}
                  <span class="muted">{{ queue.label }}</span>
                </span>
              </a>
            </li>
          }
        </ul>
        <p class="all"><a [routerLink]="['/invoices']">See every invoice</a></p>
      }
    </section>
  `,
})
export class InvoiceQueues {
  private readonly api = inject(InvoiceApi);

  protected readonly queues = signal<readonly Queue[]>([]);
  protected readonly status = signal<AdminStatusState>({ kind: 'idle' });

  private run = 0;

  constructor() {
    void this.load();
  }

  protected async load(): Promise<void> {
    const run = ++this.run;
    this.status.set({ kind: 'working', text: 'Counting invoices…' });
    const wanted = SITES.flatMap((site) => WAITING.map((waiting) => ({ site, ...waiting })));
    const answers = await Promise.all(wanted.map((want) => this.api.list({ ...NO_INVOICE_FILTERS, site: want.site, status: want.status }, null, COUNT_LIMIT)));
    if (run !== this.run) {
      return;
    }
    const failed = answers.find((answer): answer is ConsultationFailure => answer.kind !== 'ok');
    if (failed) {
      this.queues.set([]);
      this.status.set(statusOf(failed, 'count of invoices'));
      return;
    }
    this.status.set({ kind: 'idle' });
    this.queues.set(
      wanted.map((want, index) => {
        const answer = answers[index];
        const page = answer.kind === 'ok' ? answer.value : { items: [], next: null };
        const number = page.items.length;
        return {
          site: want.site,
          status: want.status,
          label: SITE_LABELS[want.site],
          count: page.next ? `${number}+` : String(number),
          what: number === 1 ? want.one : want.many,
        };
      }),
    );
  }
}
