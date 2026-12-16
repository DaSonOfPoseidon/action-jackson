import { ChangeDetectionStrategy, Component, DestroyRef, computed, effect, inject, signal, untracked } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { map } from 'rxjs';
import { type Outcome, statusOf } from '../consultations/consultation-api';
import { formatWhen } from '../consultations/consultation-models';
import { type AdminStatusState, AdminStatus } from '../ui/admin-status';
import { SiteBadge } from '../ui/badges';
import { DetailPanel } from '../ui/detail-panel';
import { RefusalApi } from './refusal-api';
import { RefusalListMemory } from './refusal-filters';
import { mailtoHref, telHref } from './refusal-links';
import { type RefusalDetail, kindLabel, quoteNumberOf, requestRows } from './refusal-models';

type Load = 'loading' | 'ready' | 'missing' | 'failed';

const NOT_GIVEN = 'Not given';
const RESOLVE_FAILED = 'Marking it as answered did not work. Try again.';

// One refused request (/refused-requests/:site/:id): who it was for, why the booking system refused it, what they asked for in words,
// and the request exactly as it was sent. All of it is text, whatever it holds: the request may have failed validation, which is why
// it was refused. "Mark as answered" removes the request for good, with the customer's name, email and phone, so it asks twice.
@Component({
  selector: 'aj-refusal-detail',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [AdminStatus, DetailPanel, RouterLink, SiteBadge],
  styleUrl: './refusal-detail.css',
  template: `
    <p class="back"><a [routerLink]="['/refused-requests']" [queryParams]="memory.params()">Back to refused requests</a></p>

    @switch (load()) {
      @case ('loading') {
        <aj-admin-status [state]="loadStatus()" />
      }
      @case ('missing') {
        <div class="panel">
          <h1 class="page-title">Request not found</h1>
          <p class="muted">There is no refused request with this address. It may have been mistyped, or it may already be marked as answered.</p>
        </div>
      }
      @case ('failed') {
        <aj-admin-status [state]="loadStatus()" [retryable]="true" (retry)="reload()" />
      }
      @case ('ready') {
        @if (detail(); as d) {
          <div class="page-head">
            <div>
              <h1 class="page-title">{{ who() }}</h1>
              <p class="page-sub identity">
                <span>{{ kind() }}</span>
                <aj-site-badge [site]="d.site" />
              </p>
            </div>
          </div>

          <div class="layout">
            <div class="facts-column">
              <aj-detail-panel heading="Who to answer" titleId="who-title">
                <dl class="facts">
                  <dt>Name</dt>
                  <dd>{{ d.name?.trim() ? d.name : notGiven }}</dd>
                  <dt>Email</dt>
                  <dd>
                    @if (d.email) {
                      @if (mail(); as href) {
                        <a [href]="href">{{ d.email }}</a>
                      } @else {
                        {{ d.email }}
                      }
                    } @else {
                      <span class="muted">{{ notGiven }}</span>
                    }
                  </dd>
                  <dt>Phone</dt>
                  <dd>
                    @if (d.phone) {
                      @if (tel(); as href) {
                        <a [href]="href">{{ d.phone }}</a>
                      } @else {
                        {{ d.phone }}
                      }
                    } @else {
                      <span class="muted">{{ notGiven }}</span>
                    }
                  </dd>
                  <dt>Sent</dt>
                  <dd class="num">{{ when(d.receivedAt) }}</dd>
                  <dt>Refused</dt>
                  <dd class="num">{{ when(d.refusedAt) }}</dd>
                </dl>
              </aj-detail-panel>

              <aj-detail-panel heading="Why it was refused" titleId="why-title">
                <p class="reason">{{ d.title }}</p>
                @if (d.detail) {
                  <p class="reason-detail">{{ d.detail }}</p>
                }
                <p class="hint">The booking system's answer code was {{ d.status }}.</p>
                @if (d.errors.length > 0) {
                  <ul class="errors">
                    @for (error of d.errors; track error.path) {
                      <li>
                        <span class="path">{{ error.path || 'The request' }}</span>
                        <span>{{ error.messages.join(' ') }}</span>
                      </li>
                    }
                  </ul>
                }
              </aj-detail-panel>
            </div>

            <div class="facts-column">
              <aj-detail-panel heading="What they asked for" titleId="asked-title">
                @if (d.body === null) {
                  <p class="muted">The request could not be read, so only the reason is kept.</p>
                } @else {
                  @if (rows().length > 0) {
                    <dl class="facts">
                      @for (row of rows(); track row.label) {
                        <dt>{{ row.label }}</dt>
                        <dd class="asked">{{ row.value }}</dd>
                      }
                    </dl>
                  } @else {
                    <p class="muted">Nothing in it could be put into words. The request as it was sent is below.</p>
                  }
                  @if (quote(); as number) {
                    <p class="quote-link"><a [routerLink]="['/quotes']" [queryParams]="{ site: d.site, q: number }">Find quote {{ number }}</a></p>
                  }
                  <details class="sent">
                    <summary>The request as it was sent</summary>
                    <pre class="raw">{{ bodyText() }}</pre>
                  </details>
                }
              </aj-detail-panel>

              <aj-detail-panel heading="Mark as answered" titleId="answered-title">
                @if (!confirming()) {
                  <p class="hint">
                    Marking it as answered removes the request for good, with the customer's name, email and phone, so answer them first. We don't send
                    them anything from here.
                  </p>
                  <button type="button" class="btn btn-quiet answered-open" (click)="confirming.set(true)">Mark as answered</button>
                } @else {
                  <div class="notice confirm-answered" role="group" aria-labelledby="confirm-title">
                    <p id="confirm-title">Remove this request for good, with the customer's name, email and phone? Only do it once you have answered them.</p>
                    <div class="confirm-actions">
                      <button type="button" class="btn btn-primary" [disabled]="resolving()" [attr.aria-busy]="resolving()" (click)="resolve()">
                        {{ resolving() ? 'Removing…' : 'Yes, remove it' }}
                      </button>
                      <button type="button" class="btn btn-quiet" [disabled]="resolving()" (click)="confirming.set(false)">Keep it</button>
                    </div>
                  </div>
                }
                <aj-admin-status class="status" [state]="resolveStatus()" />
              </aj-detail-panel>
            </div>
          </div>
        }
      }
    }
  `,
})
export class RefusalDetailPage {
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly api = inject(RefusalApi);
  private readonly destroyRef = inject(DestroyRef);
  protected readonly memory = inject(RefusalListMemory);

  protected readonly notGiven = NOT_GIVEN;

  private readonly params = toSignal(this.route.paramMap.pipe(map((params) => ({ site: params.get('site') ?? '', id: params.get('id') ?? '' }))), {
    initialValue: { site: this.route.snapshot.paramMap.get('site') ?? '', id: this.route.snapshot.paramMap.get('id') ?? '' },
  });

  protected readonly load = signal<Load>('loading');
  protected readonly loadStatus = signal<AdminStatusState>({ kind: 'working', text: 'Loading the request…' });
  protected readonly detail = signal<RefusalDetail | null>(null);
  protected readonly confirming = signal(false);
  protected readonly resolving = signal(false);
  protected readonly resolveStatus = signal<AdminStatusState>({ kind: 'idle' });

  protected readonly who = computed(() => {
    const d = this.detail();
    return d?.name?.trim() || d?.email?.trim() || 'No name given';
  });
  protected readonly kind = computed(() => kindLabel(this.detail()?.kind ?? ''));
  protected readonly rows = computed(() => {
    const d = this.detail();
    return d ? requestRows(d.site, d.kind, d.body) : [];
  });
  protected readonly quote = computed(() => {
    const d = this.detail();
    return d ? quoteNumberOf(d.kind, d.body) : null;
  });
  protected readonly mail = computed(() => mailtoHref(this.detail()?.email ?? null));
  protected readonly tel = computed(() => telHref(this.detail()?.phone ?? null));
  // The request exactly as it was sent: a string body as it is, anything else as indented JSON. It goes into the page as text.
  protected readonly bodyText = computed(() => {
    const body = this.detail()?.body;
    return typeof body === 'string' ? body : JSON.stringify(body ?? null, null, 2);
  });

  // Each load takes a number; an answer for an older load, for another request, or for a page that has gone, is ignored.
  private run = 0;

  constructor() {
    effect(() => {
      this.params();
      untracked(() => void this.fetch());
    });
    // A call still out when the page goes must not navigate, or set state, afterwards.
    this.destroyRef.onDestroy(() => this.run++);
  }

  protected when(iso: string): string {
    return formatWhen(iso);
  }

  protected reload(): void {
    void this.fetch();
  }

  protected async resolve(): Promise<void> {
    const d = this.detail();
    if (!d || this.resolving()) {
      return;
    }
    const run = this.run;
    this.resolving.set(true);
    this.resolveStatus.set({ kind: 'working', text: 'Removing…' });
    const result = await this.api.resolve(d.site, d.id);
    if (run !== this.run) {
      return;
    }
    this.resolving.set(false);
    if (result.kind === 'ok' || result.kind === 'not-found') {
      // A request that is already gone is what the admin wanted.
      await this.router.navigate(['/refused-requests'], { queryParams: this.memory.params() });
      return;
    }
    this.confirming.set(false);
    this.resolveStatus.set(failureStatus(result));
  }

  private async fetch(): Promise<void> {
    const run = ++this.run;
    const { site, id } = this.params();
    this.load.set('loading');
    this.loadStatus.set({ kind: 'working', text: 'Loading the request…' });
    this.resolveStatus.set({ kind: 'idle' });
    this.confirming.set(false);
    this.resolving.set(false);
    const result = await this.api.get(site, id);
    if (run !== this.run) {
      return;
    }
    switch (result.kind) {
      case 'ok':
        this.detail.set(result.value);
        this.load.set('ready');
        return;
      case 'not-found':
        this.detail.set(null);
        this.load.set('missing');
        return;
      default:
        this.detail.set(null);
        this.loadStatus.set(statusOf(result, 'request'));
        this.load.set('failed');
    }
  }
}

// What a failed removal says: the generic sentence of a failed load would say "could not be loaded".
function failureStatus(result: Exclude<Outcome<true>, { kind: 'ok' }>): AdminStatusState {
  return result.kind === 'failed' && result.detail === undefined ? { kind: 'failed', detail: RESOLVE_FAILED } : statusOf(result, 'request');
}

