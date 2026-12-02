import { ChangeDetectionStrategy, Component, effect, inject, signal, untracked } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { map } from 'rxjs';
import { statusOf } from '../consultations/consultation-api';
import { formatWhen } from '../consultations/consultation-models';
import { type AdminStatusState, AdminStatus } from '../ui/admin-status';
import { DetailPanel } from '../ui/detail-panel';
import { ErrorSourceBadge, TelemetrySiteBadge } from './telemetry-badge';
import { TelemetryApi } from './telemetry-api';
import { ErrorListMemory } from './telemetry-filters';
import { type ErrorDetail, formatCount } from './telemetry-models';

type Load = 'loading' | 'ready' | 'missing' | 'failed';

// One group of errors (/errors/:source/:id): what was reported last (the message, the page, the browser) and its stack, with
// how many times and when it was first and last seen. The source and the id come from the address, which anyone can type into:
// anything that is not `api` or `browser` with a positive whole number is "not found" without a call. Every value is shown as
// text, the stack in a block that wraps.
@Component({
  selector: 'aj-error-detail',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [AdminStatus, DetailPanel, ErrorSourceBadge, RouterLink, TelemetrySiteBadge],
  styleUrl: './telemetry.css',
  template: `
    <p class="back"><a [routerLink]="['/errors']" [queryParams]="memory.params()">Back to errors</a></p>

    @switch (load()) {
      @case ('loading') {
        <aj-admin-status [state]="loadStatus()" />
      }
      @case ('missing') {
        <div class="panel">
          <h1 class="page-title">Error not found</h1>
          <p class="muted">There is no such error. It may have been removed with the old reports, or the address may be mistyped.</p>
        </div>
      }
      @case ('failed') {
        <aj-admin-status [state]="loadStatus()" [retryable]="true" (retry)="reload()" />
      }
      @case ('ready') {
        @if (detail(); as d) {
          <div class="page-head">
            <div>
              <h1 class="page-title">{{ d.type }}</h1>
              <p class="page-sub identity">
                <aj-error-source [source]="d.source" />
                @if (d.site) {
                  <aj-telemetry-site [site]="d.site" />
                }
                <span class="num">Seen {{ format(d.count) }} {{ d.count === 1 ? 'time' : 'times' }}</span>
              </p>
            </div>
          </div>

          <aj-detail-panel heading="What was reported" titleId="reported-title">
            <dl class="facts">
              <dt>Message</dt>
              <dd class="message">{{ d.message }}</dd>
              <dt>{{ d.source === 'Browser' ? 'Page' : 'Request path' }}</dt>
              <dd class="path">{{ d.pathOrUrl }}</dd>
              <dt>First seen</dt>
              <dd class="num">{{ when(d.firstSeen) }}</dd>
              <dt>Last seen</dt>
              <dd class="num">{{ when(d.lastSeen) }}</dd>
              <dt>Browser</dt>
              <dd class="path">{{ d.userAgent ?? 'Not recorded' }}</dd>
              <dt>Group</dt>
              <dd class="path num">{{ d.fingerprint }}</dd>
            </dl>
            <p class="muted note">The page, the browser and the stack are those of the last report of this group.</p>
          </aj-detail-panel>

          <aj-detail-panel heading="Stack" titleId="stack-title">
            @if (d.stack) {
              <pre class="stack">{{ d.stack }}</pre>
            } @else {
              <p class="muted">No stack was reported.</p>
            }
          </aj-detail-panel>
        }
      }
    }
  `,
})
export class ErrorDetailPage {
  private readonly route = inject(ActivatedRoute);
  private readonly api = inject(TelemetryApi);
  protected readonly memory = inject(ErrorListMemory);

  private readonly params = toSignal(this.route.paramMap.pipe(map((params) => ({ source: params.get('source') ?? '', id: params.get('id') ?? '' }))), {
    initialValue: { source: this.route.snapshot.paramMap.get('source') ?? '', id: this.route.snapshot.paramMap.get('id') ?? '' },
  });

  protected readonly load = signal<Load>('loading');
  protected readonly loadStatus = signal<AdminStatusState>({ kind: 'working', text: 'Loading the error…' });
  protected readonly detail = signal<ErrorDetail | null>(null);

  // Each load takes a number; an answer for an older load, or for an error the admin has since left, is ignored.
  private run = 0;

  constructor() {
    effect(() => {
      this.params();
      untracked(() => void this.fetch());
    });
  }

  protected format(value: number): string {
    return formatCount(value);
  }

  protected when(iso: string): string {
    return formatWhen(iso);
  }

  protected reload(): void {
    void this.fetch();
  }

  private async fetch(): Promise<void> {
    const run = ++this.run;
    const { source, id } = this.params();
    this.load.set('loading');
    this.loadStatus.set({ kind: 'working', text: 'Loading the error…' });
    const result = await this.api.error(source, id);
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
        this.loadStatus.set(statusOf(result, 'error'));
        this.load.set('failed');
    }
  }
}
