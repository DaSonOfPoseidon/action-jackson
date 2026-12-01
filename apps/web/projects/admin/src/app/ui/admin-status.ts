import { DOCUMENT } from '@angular/common';
import { ChangeDetectionStrategy, Component, ElementRef, Injector, afterNextRender, effect, inject, input, output, viewChild } from '@angular/core';
import { type FormStatusError, retryText } from '@aj/shared';
import { ADMIN_OFFLINE_COPY } from './admin-frame';

// What an admin page says about a call it made. The page decides the state; this component says it, in one place, so
// every admin page reads the same. It is the admin's own: the shared <aj-form-status> speaks to a visitor of the public
// forms ("your answers are still in the form"), which is not what an admin who saved a note needs to hear.
export type AdminStatusState =
  | { readonly kind: 'idle' }
  // Progress: "Loading consultations…", "Saving…".
  | { readonly kind: 'working'; readonly text: string }
  // What was done: "Saved.".
  | { readonly kind: 'done'; readonly text: string }
  // Field errors, plus generic messages for errors that belong to no field.
  | { readonly kind: 'invalid'; readonly errors: readonly FormStatusError[]; readonly other: readonly string[] }
  // The API's 409: its sentence, and a button that reloads what the page shows.
  | { readonly kind: 'conflict'; readonly detail: string }
  | { readonly kind: 'rate-limited'; readonly detail?: string; readonly retryAfter?: number }
  | { readonly kind: 'offline' }
  // Anything else. With `detail` the page says that sentence instead of the generic one.
  | { readonly kind: 'failed'; readonly detail?: string };

export const FAILED_COPY = 'That did not work. Try again.';

// Both live regions are always in the page and only their content comes and goes, because a screen reader announces a change
// inside an existing region, not a region that appears with its text already in it. Progress and confirmations are polite
// (role="status"); problems are assertive (role="alert"). The error summary takes focus when it appears, and each of its links
// focuses its field. `retry` is offered with an offline or failed state when the page can repeat the call; `reload` with a 409.
@Component({
  selector: 'aj-admin-status',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @let current = state();
    <div class="polite" role="status" aria-live="polite">
      @switch (current.kind) {
        @case ('working') {
          <p class="muted">{{ current.text }}</p>
        }
        @case ('done') {
          <p class="confirm">{{ current.text }}</p>
        }
      }
    </div>
    <div class="assertive" role="alert">
      @switch (current.kind) {
        @case ('invalid') {
          <div #summary class="notice" tabindex="-1">
            <h2 class="summary-title">{{ problemCount(current) }}</h2>
            <ul>
              @for (error of current.errors; track error.fieldId) {
                <li>
                  <a [href]="'#' + error.fieldId" (click)="focusField($event, error.fieldId)">{{ error.label }}: {{ error.message }}</a>
                </li>
              }
              @for (message of current.other; track $index) {
                <li>{{ message }}</li>
              }
            </ul>
          </div>
        }
        @case ('conflict') {
          <div class="notice">
            <p>{{ current.detail }}</p>
            <button type="button" class="btn btn-quiet" (click)="reload.emit()">{{ reloadLabel() }}</button>
          </div>
        }
        @case ('rate-limited') {
          <p class="notice">
            {{ current.detail ?? 'Too many requests just now.' }}
            @if (retryIn(current.retryAfter); as when) {
              You can {{ when }}.
            }
          </p>
        }
        @case ('offline') {
          <div class="notice">
            <p>{{ offlineCopy }}</p>
            @if (retryable()) {
              <button type="button" class="btn btn-quiet" (click)="retry.emit()">Try again</button>
            }
          </div>
        }
        @case ('failed') {
          <div class="notice">
            <p>{{ current.detail ?? failedCopy }}</p>
            @if (retryable()) {
              <button type="button" class="btn btn-quiet" (click)="retry.emit()">Try again</button>
            }
          </div>
        }
      }
    </div>
  `,
  styles: `
    :host {
      display: block;
    }

    .notice ul {
      margin: 0.5rem 0 0;
      padding-left: 1.25rem;
    }

    .notice p {
      margin: 0 0 0.75rem;
    }

    .notice p:last-child {
      margin-bottom: 0;
    }

    .summary-title {
      font-size: 1rem;
    }

    .muted {
      margin: 0 0 1rem;
    }
  `,
})
export class AdminStatus {
  private readonly document = inject(DOCUMENT);
  private readonly injector = inject(Injector);

  readonly state = input.required<AdminStatusState>();
  readonly retryable = input(false);
  readonly reloadLabel = input('Reload');
  readonly reload = output<void>();
  readonly retry = output<void>();

  protected readonly offlineCopy = ADMIN_OFFLINE_COPY;
  protected readonly failedCopy = FAILED_COPY;
  private readonly summary = viewChild<ElementRef<HTMLElement>>('summary');

  constructor() {
    // Every new set of errors moves focus to the summary once it is in the page.
    effect(() => {
      if (this.state().kind === 'invalid') {
        afterNextRender(() => this.summary()?.nativeElement.focus(), { injector: this.injector });
      }
    });
  }

  protected problemCount(state: Extract<AdminStatusState, { kind: 'invalid' }>): string {
    const count = state.errors.length + state.other.length;
    return count === 1 ? '1 problem to fix' : `${count} problems to fix`;
  }

  protected retryIn(seconds: number | undefined): string {
    return retryText(seconds);
  }

  // The link goes to the control itself, never to the hash (with <base href="/"> a hash change would leave the page).
  protected focusField(event: Event, fieldId: string): void {
    event.preventDefault();
    this.document.getElementById(fieldId)?.focus();
  }
}
