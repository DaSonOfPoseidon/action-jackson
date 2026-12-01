import { ChangeDetectionStrategy, Component, computed, effect, inject, input, output, signal, untracked } from '@angular/core';
import { type FormStatusError } from '@aj/shared';
import { dayLong, todayInChicago } from '../appointments/appointment-models';
import { statusOf } from '../consultations/consultation-api';
import { type AdminStatusState, AdminStatus } from '../ui/admin-status';
import { InvoiceApi } from './invoice-api';
import {
  type InvoiceDetail,
  type Payment,
  type PaymentMethod,
  PAYMENT_METHODS,
  PAYMENT_METHOD_LABELS,
  PAYMENT_NOTE_MAX,
  REFERENCE_MAX,
  amountText,
  formatMoney,
  isAmountText,
  isPaymentMethod,
  paymentMethodLabel,
} from './invoice-models';

const AMOUNT_SHAPE_SENTENCE = 'Enter the amount in dollars and cents, like 25 or 25.50.';
const DATE_SENTENCE = 'Choose the date the payment was made.';

// The fields of the form, with their ids and the words an error summary names them by.
const FIELDS = {
  amount: { id: 'pay-amount', label: 'Amount' },
  paidOn: { id: 'pay-date', label: 'Date' },
  method: { id: 'pay-method', label: 'Method' },
  reference: { id: 'pay-reference', label: 'Reference' },
  note: { id: 'pay-note', label: 'Note' },
} as const;
type Field = keyof typeof FIELDS;

// The payments of an invoice (the ledger, oldest first, as the API sent it), and the form that records one. The form is offered only
// when the API says `canRecordPayment`. The amount is text the page checks for shape only (dollars and cents): whether it is more than
// the balance is the API's to say, from the balance it reads under the invoice's lock, and a 400 puts the API's sentence on the
// field. "Pay the balance" writes the API's own balance into the field. A payment is removed after an inline question (no
// window.confirm). Every call sends the invoice's version; a 409 says so with a Reload button, and the answer of a call that worked
// is the invoice's new detail, which the page shows. What was typed is kept through a failed save.
@Component({
  selector: 'aj-invoice-payments',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [AdminStatus],
  styleUrl: './invoice-payments.css',
  template: `
    @let d = detail();
    <section class="panel" aria-labelledby="payments-title">
      <h2 class="section-title" id="payments-title">Payments</h2>

      <aj-admin-status class="ledger-status" [state]="removeStatus()" reloadLabel="Reload this invoice" (reload)="stale.emit()" />

      @if (d.payments.length === 0) {
        <p class="muted">No payment has been recorded on this invoice.</p>
      } @else {
        <div class="table-wrap">
          <table class="aj-table">
            <caption class="sr-only">
              Payments on invoice {{ d.invoiceNumber }}, oldest first
            </caption>
            <thead>
              <tr>
                <th scope="col">Date</th>
                <th scope="col">Method</th>
                <th scope="col">Reference</th>
                <th scope="col">Amount</th>
                <th scope="col"><span class="sr-only">Remove</span></th>
              </tr>
            </thead>
            <tbody>
              @for (payment of d.payments; track payment.id) {
                <tr>
                  <td class="num">{{ day(payment) }}</td>
                  <td data-label="Method">{{ method(payment) }}</td>
                  <td data-label="Reference">
                    @if (payment.reference) {
                      {{ payment.reference }}
                    } @else {
                      <span class="muted">None</span>
                    }
                    @if (payment.note) {
                      <span class="note muted">{{ payment.note }}</span>
                    }
                  </td>
                  <td data-label="Amount" class="num">{{ money(payment.amount) }}</td>
                  <td class="actions">
                    @if (confirming() === payment.id) {
                      <span class="ask" role="group" [attr.aria-label]="'Remove the payment of ' + money(payment.amount)">
                        <span>Remove this payment?</span>
                        <button type="button" class="btn btn-primary" [disabled]="removing()" [attr.aria-busy]="removing()" (click)="remove(payment)">
                          {{ removing() ? 'Removing…' : 'Yes, remove it' }}
                        </button>
                        <button type="button" class="btn btn-quiet" [disabled]="removing()" (click)="keep()">Keep it</button>
                      </span>
                    } @else {
                      <button type="button" class="btn btn-quiet" (click)="ask(payment)">
                        Remove<span class="sr-only"> the payment of {{ money(payment.amount) }} on {{ day(payment) }}</span>
                      </button>
                    }
                  </td>
                </tr>
              }
            </tbody>
          </table>
        </div>
      }

      @if (d.canRecordPayment) {
        <form class="record" novalidate aria-labelledby="record-title" (submit)="record($event)">
          <h3 class="sub-title" id="record-title">Record a payment</h3>

          <div class="field">
            <label for="pay-amount">Amount</label>
            <div class="amount-row">
              <input
                id="pay-amount"
                class="input amount"
                type="text"
                inputmode="decimal"
                autocomplete="off"
                spellcheck="false"
                [value]="amount()"
                [attr.aria-invalid]="errorsOf('amount').length > 0 ? 'true' : null"
                [attr.aria-describedby]="describedBy('amount', 'pay-amount-hint')"
                (input)="amount.set($any($event.target).value)"
              />
              <button type="button" class="btn btn-quiet" (click)="payBalance()">Pay the balance ({{ money(d.balance) }})</button>
            </div>
            <p id="pay-amount-hint" class="hint">Dollars and cents, like 25 or 25.50. What is still owed is {{ money(d.balance) }}.</p>
            @if (errorsOf('amount').length > 0) {
              <p id="pay-amount-error" class="field-error"><span class="sr-only">Error: </span>{{ errorsOf('amount').join(' ') }}</p>
            }
          </div>

          <div class="pair">
            <div class="field">
              <label for="pay-date">Date paid</label>
              <input
                id="pay-date"
                class="input"
                type="date"
                [value]="paidOn()"
                [attr.aria-invalid]="errorsOf('paidOn').length > 0 ? 'true' : null"
                [attr.aria-describedby]="describedBy('paidOn', null)"
                (input)="paidOn.set($any($event.target).value)"
              />
              @if (errorsOf('paidOn').length > 0) {
                <p id="pay-date-error" class="field-error"><span class="sr-only">Error: </span>{{ errorsOf('paidOn').join(' ') }}</p>
              }
            </div>
            <div class="field">
              <label for="pay-method">Method</label>
              <select
                id="pay-method"
                class="select"
                [attr.aria-invalid]="errorsOf('method').length > 0 ? 'true' : null"
                [attr.aria-describedby]="describedBy('method', null)"
                (change)="pickMethod($any($event.target).value)"
              >
                @for (option of methods; track option) {
                  <option [value]="option" [selected]="methodDraft() === option">{{ methodLabels[option] }}</option>
                }
              </select>
              @if (errorsOf('method').length > 0) {
                <p id="pay-method-error" class="field-error"><span class="sr-only">Error: </span>{{ errorsOf('method').join(' ') }}</p>
              }
            </div>
          </div>

          <div class="field">
            <label for="pay-reference">Reference (optional)</label>
            <input
              id="pay-reference"
              class="input"
              type="text"
              autocomplete="off"
              [attr.maxlength]="referenceMax"
              [value]="reference()"
              [attr.aria-invalid]="errorsOf('reference').length > 0 ? 'true' : null"
              [attr.aria-describedby]="describedBy('reference', 'pay-reference-hint')"
              (input)="reference.set($any($event.target).value)"
            />
            <p id="pay-reference-hint" class="hint">A check number or a transaction number. At most {{ referenceMax }} characters.</p>
            @if (errorsOf('reference').length > 0) {
              <p id="pay-reference-error" class="field-error"><span class="sr-only">Error: </span>{{ errorsOf('reference').join(' ') }}</p>
            }
          </div>

          <div class="field">
            <label for="pay-note">Note (optional)</label>
            <textarea
              id="pay-note"
              class="textarea"
              rows="2"
              [attr.maxlength]="noteMax"
              [value]="note()"
              [attr.aria-invalid]="errorsOf('note').length > 0 ? 'true' : null"
              [attr.aria-describedby]="describedBy('note', 'pay-note-hint')"
              (input)="note.set($any($event.target).value)"
            ></textarea>
            <p id="pay-note-hint" class="hint">At most {{ noteMax }} characters. Kept with the payment, never in the activity log.</p>
            @if (errorsOf('note').length > 0) {
              <p id="pay-note-error" class="field-error"><span class="sr-only">Error: </span>{{ errorsOf('note').join(' ') }}</p>
            }
          </div>

          <button type="submit" class="btn btn-primary" [disabled]="recording()" [attr.aria-busy]="recording()">
            {{ recording() ? 'Recording…' : 'Record payment' }}
          </button>
        </form>
      } @else {
        <p class="muted closed-note">{{ closedNote(d) }}</p>
      }
      <!-- Outside the form: a payment that settles the invoice takes the form away, and the confirmation must stay. -->
      <aj-admin-status class="form-status" [state]="recordStatus()" reloadLabel="Reload this invoice" (reload)="stale.emit()" />
    </section>
  `,
})
export class InvoicePayments {
  private readonly api = inject(InvoiceApi);

  readonly detail = input.required<InvoiceDetail>();
  // The invoice as the API answered after a payment was recorded or removed.
  readonly changed = output<InvoiceDetail>();
  // A 409: the page should load the invoice again.
  readonly stale = output<void>();

  protected readonly methods = PAYMENT_METHODS;
  protected readonly methodLabels = PAYMENT_METHOD_LABELS;
  protected readonly referenceMax = REFERENCE_MAX;
  protected readonly noteMax = PAYMENT_NOTE_MAX;

  // The form's drafts: kept through a failed save, cleared by one that worked.
  protected readonly amount = signal('');
  protected readonly paidOn = signal(todayInChicago());
  protected readonly methodDraft = signal<PaymentMethod>('Check');
  protected readonly reference = signal('');
  protected readonly note = signal('');

  protected readonly recording = signal(false);
  protected readonly recordStatus = signal<AdminStatusState>({ kind: 'idle' });
  private readonly errors = signal<Readonly<Partial<Record<Field, readonly string[]>>>>({});

  protected readonly confirming = signal<string | null>(null);
  protected readonly removing = signal(false);
  protected readonly removeStatus = signal<AdminStatusState>({ kind: 'idle' });

  // The number alone: a new answer for the same invoice (a payment recorded) leaves the form and its confirmation as they are.
  private readonly invoiceNumber = computed(() => this.detail().invoiceNumber);

  constructor() {
    // Another invoice (the address changed): nothing typed for the last one is carried over.
    effect(() => {
      this.invoiceNumber();
      untracked(() => this.resetForm());
    });
  }

  protected errorsOf(field: Field): readonly string[] {
    return this.errors()[field] ?? [];
  }

  // The ids an input is described by: its hint, and its error when it has one.
  protected describedBy(field: Field, hint: string | null): string | null {
    const ids = [hint, this.errorsOf(field).length > 0 ? `${FIELDS[field].id}-error` : null].filter((id): id is string => id !== null);
    return ids.length > 0 ? ids.join(' ') : null;
  }

  protected money(amount: number): string {
    return formatMoney(amount);
  }

  protected day(payment: Payment): string {
    return dayLong(payment.paidOn);
  }

  protected method(payment: Payment): string {
    return paymentMethodLabel(payment.method);
  }

  protected closedNote(d: InvoiceDetail): string {
    switch (d.status) {
      case 'Draft':
        return 'Send the invoice before recording a payment.';
      case 'Paid':
        return 'This invoice is paid in full.';
      case 'Cancelled':
        return 'This invoice is cancelled, so it takes no payments.';
      default:
        return 'No payment can be recorded on this invoice now.';
    }
  }

  protected pickMethod(value: string): void {
    if (isPaymentMethod(value)) {
      this.methodDraft.set(value);
    }
  }

  // The API's balance, written out as text. Nothing is worked out here.
  protected payBalance(): void {
    this.amount.set(amountText(this.detail().balance));
    this.clearError('amount');
  }

  protected ask(payment: Payment): void {
    this.removeStatus.set({ kind: 'idle' });
    this.confirming.set(payment.id);
  }

  protected keep(): void {
    this.confirming.set(null);
  }

  protected async remove(payment: Payment): Promise<void> {
    const d = this.detail();
    if (this.removing()) {
      return;
    }
    this.removing.set(true);
    this.removeStatus.set({ kind: 'working', text: 'Removing the payment…' });
    const result = await this.api.removePayment(d.site, d.invoiceNumber, payment.id, d.updatedAt);
    if (this.detail().invoiceNumber !== d.invoiceNumber) {
      return;
    }
    this.removing.set(false);
    switch (result.kind) {
      case 'ok':
        this.confirming.set(null);
        this.removeStatus.set({ kind: 'done', text: `Removed the payment of ${formatMoney(payment.amount)}.` });
        this.changed.emit(result.value);
        return;
      case 'invalid':
        this.removeStatus.set({ kind: 'invalid', errors: [], other: result.other });
        return;
      default:
        this.removeStatus.set(statusOf(result, 'change'));
    }
  }

  protected async record(event: Event): Promise<void> {
    event.preventDefault();
    const d = this.detail();
    if (this.recording()) {
      return;
    }
    const found = this.checkShape();
    if (Object.keys(found).length > 0) {
      this.errors.set(found);
      this.recordStatus.set(this.invalidState(found, []));
      return;
    }
    this.recording.set(true);
    this.errors.set({});
    this.recordStatus.set({ kind: 'working', text: 'Recording the payment…' });
    const reference = this.reference().trim();
    const note = this.note().trim();
    const result = await this.api.addPayment(d.site, d.invoiceNumber, {
      expectedUpdatedAt: d.updatedAt,
      amount: Number(this.amount().trim()),
      paidOn: this.paidOn(),
      method: this.methodDraft(),
      ...(reference ? { reference } : {}),
      ...(note ? { note } : {}),
    });
    if (this.detail().invoiceNumber !== d.invoiceNumber) {
      return;
    }
    this.recording.set(false);
    switch (result.kind) {
      case 'ok': {
        const paid = result.value.status === 'Paid';
        this.resetForm();
        this.recordStatus.set({ kind: 'done', text: paid ? 'Payment recorded. The invoice is paid in full.' : 'Payment recorded.' });
        this.changed.emit(result.value);
        return;
      }
      case 'invalid': {
        const found: Partial<Record<Field, readonly string[]>> = {};
        for (const field of Object.keys(FIELDS) as Field[]) {
          const messages = result.byField[field];
          if (messages && messages.length > 0) {
            found[field] = messages;
          }
        }
        this.errors.set(found);
        this.recordStatus.set(this.invalidState(found, result.other));
        return;
      }
      default:
        this.recordStatus.set(statusOf(result, 'change'));
    }
  }

  // Shape only: the amount is dollars and cents, the date is a date. Whether it is too much, or too early, is the API's to say.
  private checkShape(): Partial<Record<Field, readonly string[]>> {
    const found: Partial<Record<Field, readonly string[]>> = {};
    if (!isAmountText(this.amount().trim())) {
      found.amount = [AMOUNT_SHAPE_SENTENCE];
    }
    if (this.paidOn() === '') {
      found.paidOn = [DATE_SENTENCE];
    }
    return found;
  }

  private invalidState(found: Partial<Record<Field, readonly string[]>>, other: readonly string[]): AdminStatusState {
    const errors: FormStatusError[] = [];
    for (const field of Object.keys(FIELDS) as Field[]) {
      for (const message of found[field] ?? []) {
        errors.push({ fieldId: FIELDS[field].id, label: FIELDS[field].label, message });
      }
    }
    return { kind: 'invalid', errors, other };
  }

  private clearError(field: Field): void {
    const rest = { ...this.errors() };
    delete rest[field];
    this.errors.set(rest);
  }

  private resetForm(): void {
    this.amount.set('');
    this.paidOn.set(todayInChicago());
    this.methodDraft.set('Check');
    this.reference.set('');
    this.note.set('');
    this.errors.set({});
    this.recordStatus.set({ kind: 'idle' });
    this.removeStatus.set({ kind: 'idle' });
    this.confirming.set(null);
    this.recording.set(false);
    this.removing.set(false);
  }
}
