import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import { STATUS_LABELS, STATUS_LINE, type ConsultationStatus } from '../consultations/consultation-models';

// A request's place on the line from New to Completed: one mark per step, filled up to where it is. It is the one thing in
// the admin that is drawn rather than ruled, because the content really is a sequence. The compact form (a row of marks,
// hidden from a screen reader: the status badge beside it says the word) goes in a table row; the full form names every
// step and is the detail page's. A Closed request is off the line, so every mark is empty and dashed.
@Component({
  selector: 'aj-status-track',
  changeDetection: ChangeDetectionStrategy.OnPush,
  styleUrl: './status-track.css',
  template: `
    <ol class="track" [class.full]="full()" [class.closed]="closed()" [attr.aria-hidden]="full() ? null : 'true'" [attr.aria-label]="full() ? 'Progress' : null">
      @for (step of steps; track step.status; let i = $index) {
        <li [class.done]="i < index()" [class.current]="i === index()" [attr.aria-current]="i === index() ? 'step' : null">
          <span class="mark"></span>
          @if (full()) {
            <span class="step-label">{{ step.label }}@if (i < index()) {<span class="sr-only"> (done)</span>}</span>
          }
        </li>
      }
    </ol>
  `,
})
export class StatusTrack {
  readonly status = input.required<ConsultationStatus>();
  readonly full = input(false);

  protected readonly steps = STATUS_LINE.map((status) => ({ status, label: STATUS_LABELS[status] }));
  protected readonly closed = computed(() => this.status() === 'Closed');
  // -1 for a status that is off the line (Closed), so no mark is current.
  protected readonly index = computed(() => STATUS_LINE.indexOf(this.status()));
}
