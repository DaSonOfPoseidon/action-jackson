import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import { appointmentStatusLabel, isAppointmentStatus } from '../appointments/appointment-models';
import { isStatus, siteLabel, statusLabel } from '../consultations/consultation-models';
import { invoiceStatusLabel, isInvoiceStatus } from '../invoices/invoice-models';
import { isQuoteStatus, quoteStatusLabel } from '../quotes/quote-models';

// The status of a request as a pill. The word is always there: the fill, the outline and the check carry the rest, so no
// colour is ever the only sign. New is the one solid pill, so the rows that want an answer stand out in a long list.
@Component({
  selector: 'aj-status-badge',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `<span class="badge" [class]="tone()">@if (done()) {<span aria-hidden="true">&#10003;</span>}{{ label() }}</span>`,
})
export class StatusBadge {
  readonly status = input.required<string>();

  protected readonly label = computed(() => statusLabel(this.status()));
  protected readonly done = computed(() => this.status() === 'Completed');
  protected readonly tone = computed(() => {
    const status = this.status();
    if (!isStatus(status)) {
      return '';
    }
    switch (status) {
      case 'New':
        return 'badge-new';
      case 'Completed':
        return 'badge-done';
      case 'Closed':
        return 'badge-closed';
      default:
        return 'badge-active';
    }
  });
}

// The status of an appointment as a pill, on the same terms as a request's: the word is always there. Needs review is the one
// solid pill, because it is the one that wants an answer; Cancelled and No show are dashed, as a Closed request is.
@Component({
  selector: 'aj-appointment-status',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `<span class="badge" [class]="tone()">@if (done()) {<span aria-hidden="true">&#10003;</span>}{{ label() }}</span>`,
})
export class AppointmentStatusBadge {
  readonly status = input.required<string>();

  protected readonly label = computed(() => appointmentStatusLabel(this.status()));
  protected readonly done = computed(() => this.status() === 'Completed');
  protected readonly tone = computed(() => {
    const status = this.status();
    if (!isAppointmentStatus(status)) {
      return '';
    }
    switch (status) {
      case 'NeedsReview':
        return 'badge-new';
      case 'Completed':
        return 'badge-done';
      case 'Cancelled':
      case 'NoShow':
        return 'badge-closed';
      default:
        return 'badge-active';
    }
  });
}

// The status of a quote as a pill, on the same terms: the word is always there. Pending is the one solid pill, because it is the
// one that wants an answer; Rejected is dashed, as a Closed request is.
@Component({
  selector: 'aj-quote-status',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `<span class="badge" [class]="tone()">@if (done()) {<span aria-hidden="true">&#10003;</span>}{{ label() }}</span>`,
})
export class QuoteStatusBadge {
  readonly status = input.required<string>();

  protected readonly label = computed(() => quoteStatusLabel(this.status()));
  protected readonly done = computed(() => this.status() === 'Completed');
  protected readonly tone = computed(() => {
    const status = this.status();
    if (!isQuoteStatus(status)) {
      return '';
    }
    switch (status) {
      case 'Pending':
        return 'badge-new';
      case 'Completed':
        return 'badge-done';
      case 'Rejected':
        return 'badge-closed';
      default:
        return 'badge-active';
    }
  });
}

// The status of an invoice as a pill, on the same terms: the word is always there. Overdue is the one solid pill, because it is the
// one that wants an answer; Paid has the check; Cancelled is dashed, as a Closed request is.
@Component({
  selector: 'aj-invoice-status',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `<span class="badge" [class]="tone()">@if (done()) {<span aria-hidden="true">&#10003;</span>}{{ label() }}</span>`,
})
export class InvoiceStatusBadge {
  readonly status = input.required<string>();

  protected readonly label = computed(() => invoiceStatusLabel(this.status()));
  protected readonly done = computed(() => this.status() === 'Paid');
  protected readonly tone = computed(() => {
    const status = this.status();
    if (!isInvoiceStatus(status)) {
      return '';
    }
    switch (status) {
      case 'Overdue':
        return 'badge-new';
      case 'Paid':
        return 'badge-done';
      case 'Cancelled':
        return 'badge-closed';
      default:
        return 'badge-active';
    }
  });
}

// Which of the business's sites a row belongs to, by name.
@Component({
  selector: 'aj-site-badge',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `<span class="badge badge-site" [class]="tone()">{{ label() }}</span>`,
})
export class SiteBadge {
  readonly site = input.required<string>();

  protected readonly label = computed(() => siteLabel(this.site()));
  protected readonly tone = computed(() => (this.site() === 'lan' ? 'badge-lan' : this.site() === 'car' ? 'badge-car' : ''));
}
