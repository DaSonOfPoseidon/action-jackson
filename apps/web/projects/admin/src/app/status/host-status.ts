import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { formatWhen } from '../appointments/appointment-models';
import { formatCount } from '../telemetry/telemetry-models';
import { HostStatusApi } from './host-status-api';
import { type HostStatus } from './host-status-models';

// What each machine's check came to. `error` is the PC answering with something the page cannot use (a 429, a body it cannot read):
// it did answer, so it is not "down", and the page says so. `server-error` is its 5xx (but the edge's 503): the sign-in check reads the
// database on every request, so the usual cause is a database that is down, which the status handler never got to report.
type Check = 'checking' | 'up' | 'down';
type PcCheck = Check | 'error' | 'server-error';

// Whether the host is well: the PC (the API and its database), the Pi (the edge) and the email outbox. The PC is up when
// /api/admin/status answers; the Pi is up when the edge, which served this page, answers /healthz on this same origin. The
// database and the outbox come from the status answer, so with the PC not answering they are unknown, never "ok". The page says
// only what the API knows: with SMTP unset, queued email waits and nothing is delivered (issue #15), and it never says one is
// being sent. Every state is a word, never a colour alone. It is its own chunk (the home page defers it).
@Component({
  selector: 'aj-host-status',
  changeDetection: ChangeDetectionStrategy.OnPush,
  styleUrl: './host-status.css',
  template: `
    <section class="panel" aria-labelledby="host-status-title">
      <div class="head">
        <h2 class="section-title" id="host-status-title">Host status</h2>
        <button type="button" class="btn btn-quiet" [disabled]="working()" (click)="check()">Check again</button>
      </div>
      <div role="status" aria-live="polite">
        @if (working()) {
          <p class="muted">Checking the host…</p>
        }
      </div>

      <dl class="facts host">
        <dt>PC (the API)</dt>
        <dd>
          @switch (pc()) {
            @case ('up') {
              <span class="badge badge-done" data-check="pc"><span aria-hidden="true">&#10003;</span>Up</span>
            }
            @case ('down') {
              <span class="badge badge-new" data-check="pc">Not answering</span>
            }
            @case ('error') {
              <span class="badge badge-new" data-check="pc">Answered with an error</span>
            }
            @case ('server-error') {
              <span class="badge badge-new" data-check="pc">Answered with an error</span>
            }
            @default {
              <span class="muted" data-check="pc">Checking…</span>
            }
          }
        </dd>
        <dt>Database</dt>
        <dd>
          @if (status(); as s) {
            @if (s.db === 'ok') {
              <span class="badge badge-done" data-check="db"><span aria-hidden="true">&#10003;</span>Up</span>
            } @else {
              <span class="badge badge-new" data-check="db">Not answering</span>
            }
          } @else if (pc() === 'checking') {
            <span class="muted" data-check="db">Checking…</span>
          } @else {
            <span class="muted" data-check="db">Unknown: the PC's status could not be read.</span>
          }
        </dd>
        <dt>Pi (the edge)</dt>
        <dd>
          @switch (edge()) {
            @case ('up') {
              <span class="badge badge-done" data-check="edge"><span aria-hidden="true">&#10003;</span>Up</span>
            }
            @case ('down') {
              <span class="badge badge-new" data-check="edge">Not answering</span>
            }
            @default {
              <span class="muted" data-check="edge">Checking…</span>
            }
          }
        </dd>
        <dt>Email outbox</dt>
        <dd data-check="outbox">
          @if (status()?.outbox; as outbox) {
            <span class="num">{{ format(outbox.pending) }}</span> waiting, <span class="num">{{ format(outbox.failed) }}</span> failed
            @if (outbox.oldestPendingAt; as oldest) {
              <span class="muted block">The longest waiting was queued {{ when(oldest) }} (Chicago time).</span>
            }
          } @else if (pc() === 'checking') {
            <span class="muted">Checking…</span>
          } @else {
            <span class="muted">Unknown: the PC's status could not be read.</span>
          }
        </dd>
        <dt>Email delivery</dt>
        <dd data-check="smtp">
          @if (status(); as s) {
            {{ s.smtpConfigured ? 'SMTP is set.' : 'SMTP is not set (issue #15): queued email waits and none is sent.' }}
          } @else if (pc() === 'checking') {
            <span class="muted">Checking…</span>
          } @else {
            <span class="muted">Unknown: the PC's status could not be read.</span>
          }
        </dd>
      </dl>

      @if (pc() === 'down') {
        <p class="notice">The PC is not answering, so the API, the database and the email outbox cannot be checked.</p>
      } @else if (pc() === 'error') {
        <p class="notice">The PC answered, but its status could not be read. Check again in a moment.</p>
      } @else if (pc() === 'server-error') {
        <p class="notice">
          The PC answered with a server error before it could read its status. Signing in is checked against the database on every
          request, so the usual cause is a database that is not answering, but this page cannot tell. Check again in a moment.
        </p>
      }
      @if (status(); as s) {
        @if (s.db === 'down') {
          <p class="notice">The database is not answering.</p>
        }
        @if (s.outbox; as outbox) {
          @if (outbox.failed > 0) {
            <p class="notice" data-notice="failed">
              {{ format(outbox.failed) }} {{ outbox.failed === 1 ? 'email has' : 'emails have' }} failed to send and will not be tried again.
              @if (!s.smtpConfigured) {
                SMTP is not set (issue #15), so no email is delivered.
              }
            </p>
          }
          @if (outbox.pending > 0 && !s.smtpConfigured) {
            <p class="notice" data-notice="pending">
              {{ format(outbox.pending) }} queued {{ outbox.pending === 1 ? 'email waits' : 'emails wait' }} and none is sent, because SMTP is not
              set (issue #15).
            </p>
          }
        }
      }
      @if (edge() === 'down') {
        <p class="notice">The Pi (the edge) did not answer its health check.</p>
      }
    </section>
  `,
})
export class HostStatusPanel {
  private readonly api = inject(HostStatusApi);

  protected readonly pc = signal<PcCheck>('checking');
  protected readonly edge = signal<Check>('checking');
  protected readonly status = signal<HostStatus | null>(null);
  protected readonly working = computed(() => this.pc() === 'checking' || this.edge() === 'checking');

  // Each check takes a number; an answer that comes back for an older one is ignored.
  private run = 0;

  constructor() {
    void this.check();
  }

  protected format(value: number): string {
    return formatCount(value);
  }

  protected when(iso: string): string {
    return formatWhen(iso);
  }

  protected async check(): Promise<void> {
    const run = ++this.run;
    this.pc.set('checking');
    this.edge.set('checking');
    this.status.set(null);
    const [answer, edge] = await Promise.all([this.api.status(), this.api.edgeIsUp()]);
    if (run !== this.run) {
      return;
    }
    this.edge.set(edge ? 'up' : 'down');
    if (answer.kind === 'ok') {
      this.status.set(answer.value);
      this.pc.set('up');
    } else {
      this.pc.set(answer.kind === 'offline' ? 'down' : answer.kind === 'server-error' ? 'server-error' : 'error');
    }
  }
}
