import { DOCUMENT } from '@angular/common';
import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { Router, RouterLink } from '@angular/router';
import { AppointmentQueues } from '../appointments/appointment-queues';
import { type ConsultationFailure, ConsultationApi, statusOf } from '../consultations/consultation-api';
import { NO_FILTERS, SITES, SITE_LABELS, type Site } from '../consultations/consultation-models';
import { InvoiceQueues } from '../invoices/invoice-queues';
import { AdminSession } from '../session/admin-session';
import { HostStatusPanel } from '../status/host-status';
import { QuoteQueues } from '../quotes/quote-queues';
import { RefusalQueues } from '../refusals/refusal-queues';
import { loginUrl } from '../session/next-path';
import { type AdminStatusState, AdminStatus } from '../ui/admin-status';

// The list endpoint pages at 100 at most, so a count that fills it is shown as "100+".
const COUNT_LIMIT = 100;

interface Queue {
  readonly site: Site;
  readonly label: string;
  // "3", or "100+" when there are more than a page of them.
  readonly count: string;
  readonly number: number;
}

// The admin's home page, behind the session guard. It shows what is waiting: the New consultation requests of each site, from
// the list endpoint (no endpoint of its own), each linking to the list filtered to that site and New, and the appointments of
// today and the ones that need review (AppointmentQueues), the requests refused after an outage (RefusalQueues), the Pending quotes of each site (QuoteQueues) and the Draft and Overdue invoices of each (InvoiceQueues). The admin's other
// sections arrive in later units. With no answer from the API about the session it says it cannot tell, and offers another try.
@Component({
  selector: 'aj-admin-home',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [AdminStatus, AppointmentQueues, HostStatusPanel, InvoiceQueues, QuoteQueues, RefusalQueues, RouterLink],
  styleUrl: './home.css',
  template: `
    <div class="page-head">
      <div>
        <h1 class="page-title">Home</h1>
        @if (session.user(); as user) {
          <p class="page-sub">Signed in as <strong class="email">{{ user.email }}</strong>.</p>
        }
      </div>
    </div>

    <div role="status" aria-live="polite">
      @if (!session.user() && session.unavailable()) {
        <p class="notice">Your session could not be checked right now, because the admin can't reach its server.</p>
        <button type="button" class="btn btn-primary retry" [disabled]="checking()" (click)="retry()">Try again</button>
      }
    </div>

    @if (session.user()) {
      <section class="panel" aria-labelledby="waiting-title">
        <h2 class="section-title" id="waiting-title">Waiting for an answer</h2>
        <aj-admin-status [state]="status()" [retryable]="true" (retry)="loadQueues()" />
        @if (queues().length > 0) {
          <ul class="queues">
            @for (queue of queues(); track queue.site) {
              <li>
                <a [routerLink]="['/consultations']" [queryParams]="{ site: queue.site, status: 'New' }">
                  <span class="count num">{{ queue.count }}</span>
                  <span class="what">
                    new consultation {{ queue.number === 1 ? 'request' : 'requests' }}
                    <span class="muted">{{ queue.label }}</span>
                  </span>
                </a>
              </li>
            }
          </ul>
          <p class="all"><a [routerLink]="['/consultations']">See every consultation request</a></p>
        }
      </section>
      <!-- Its own chunk: the home page loads with the app, and the count is a second call anyway. -->
      @defer (on immediate) {
        <aj-refusal-queues />
        <aj-quote-queues />
        <aj-invoice-queues />
        <aj-appointment-queues />
        <aj-host-status />
      }
    }
  `,
})
export class Home {
  protected readonly session = inject(AdminSession);
  private readonly router = inject(Router);
  private readonly document = inject(DOCUMENT);
  private readonly api = inject(ConsultationApi);

  protected readonly checking = signal(false);
  protected readonly queues = signal<readonly Queue[]>([]);
  protected readonly status = signal<AdminStatusState>({ kind: 'idle' });

  private run = 0;

  constructor() {
    // The session is checked by the route guard before this page opens, so the user is normally known; with none (the check
    // got no answer) the queues are asked for once a retry finds one.
    void this.loadQueues();
  }

  protected async retry(): Promise<void> {
    this.checking.set(true);
    try {
      const checked = await this.session.check();
      if (checked === 'signed-out') {
        await this.router.navigateByUrl(loginUrl(this.router.url, this.document.location.origin));
      } else if (checked === 'signed-in') {
        void this.loadQueues();
      }
    } finally {
      this.checking.set(false);
    }
  }

  protected async loadQueues(): Promise<void> {
    if (!this.session.user()) {
      return;
    }
    const run = ++this.run;
    this.status.set({ kind: 'working', text: 'Counting new requests…' });
    const answers = await Promise.all(SITES.map((site) => this.api.list({ ...NO_FILTERS, site, status: 'New' }, null, COUNT_LIMIT)));
    if (run !== this.run) {
      return;
    }
    const failed = answers.find((answer): answer is ConsultationFailure => answer.kind !== 'ok');
    if (failed) {
      this.queues.set([]);
      this.status.set(statusOf(failed, 'count of new requests'));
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
