import { withInterceptors } from '@angular/common/http';
import { HttpTestingController, type TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { provideSite } from '@aj/shared';
import { adminUnauthorizedInterceptor } from '../session/unauthorized.interceptor';
import { UPDATED, detail, draft, payment, problem } from './invoice-fixtures';
import { type InvoiceDetail } from './invoice-models';
import { InvoicePayments } from './invoice-payments';

const turn = () => new Promise((resolve) => setTimeout(resolve, 0));
const NUMBER = 'INV-2026-0001';
const PAYMENTS = `/api/admin/lan/invoices/${NUMBER}/payments`;
const ONE = '0198f3a0-0000-7000-8000-0000000000b1';
const TWO = '0198f3a0-0000-7000-8000-0000000000b2';

async function setup(initial: InvoiceDetail = detail()) {
  TestBed.configureTestingModule({
    providers: [provideSite('admin', withInterceptors([adminUnauthorizedInterceptor])), provideHttpClientTesting(), provideRouter([])],
  });
  const http = TestBed.inject(HttpTestingController);
  const fixture = TestBed.createComponent(InvoicePayments);
  fixture.componentRef.setInput('detail', initial);
  const changed: InvoiceDetail[] = [];
  let stale = 0;
  fixture.componentInstance.changed.subscribe((value) => changed.push(value));
  fixture.componentInstance.stale.subscribe(() => stale++);
  document.body.appendChild(fixture.nativeElement);
  await fixture.whenStable();
  const root = fixture.nativeElement as HTMLElement;
  const settle = async () => {
    await turn();
    await fixture.whenStable();
  };
  const $ = <T extends HTMLElement>(selector: string) => root.querySelector<T>(selector)!;
  const type = async (selector: string, value: string) => {
    const field = $<HTMLInputElement | HTMLTextAreaElement>(selector);
    field.value = value;
    field.dispatchEvent(new Event('input', { bubbles: true }));
    await settle();
  };
  const submit = async (): Promise<TestRequest | null> => {
    $<HTMLButtonElement>('form.record button[type="submit"]').click();
    await settle();
    return http.match({ method: 'POST', url: PAYMENTS })[0] ?? null;
  };
  return { fixture, root, http, settle, $, type, submit, changed, stale: () => stale };
}

describe('InvoicePayments', () => {
  afterEach(() => {
    vi.useRealTimers();
    TestBed.inject(HttpTestingController).verify();
  });

  describe('the ledger', () => {
    it('lists the payments in the order the API sent, with their date, method, reference, note and amount', async () => {
      const { root } = await setup(
        detail({
          payments: [
            payment({ id: ONE, amount: 20, paidOn: '2026-11-18', method: 'BankTransfer', reference: 'TRN 77', note: 'wire' }),
            payment({ id: TWO, amount: 30.5, paidOn: '2026-11-21', method: 'Cash', reference: null, note: null }),
          ],
        }),
      );

      const rows = [...root.querySelectorAll('tbody tr')].map((tr) => tr.textContent!.replace(/\s+/g, ' ').trim());
      expect(rows[0]).toContain('Nov 18, 2026');
      expect(rows[0]).toContain('Bank transfer');
      expect(rows[0]).toContain('TRN 77');
      expect(rows[0]).toContain('wire');
      expect(rows[0]).toContain('$20.00');
      expect(rows[1]).toContain('Nov 21, 2026');
      expect(rows[1]).toContain('Cash');
      expect(rows[1]).toContain('None');
      expect(rows[1]).toContain('$30.50');
    });

    it('says no payment has been recorded when there is none', async () => {
      const { root } = await setup(draft());

      expect(root.textContent).toContain('No payment has been recorded on this invoice.');
      expect(root.querySelector('table')).toBeNull();
    });
  });

  describe('the form', () => {
    it('is offered when the API says a payment may be recorded, with the amount as a text field for decimals', async () => {
      const { root, $ } = await setup();

      const amount = $<HTMLInputElement>('#pay-amount');
      expect(amount.type).toBe('text');
      expect(amount.getAttribute('inputmode')).toBe('decimal');
      expect(root.querySelector('label[for="pay-amount"]')!.textContent).toBe('Amount');
      expect($<HTMLInputElement>('#pay-date').type).toBe('date');
      expect([...$<HTMLSelectElement>('#pay-method').options].map((o) => o.textContent!.trim())).toEqual(['Cash', 'Check', 'Card', 'Bank transfer', 'Other']);
      expect(root.querySelector('label[for="pay-reference"]')).not.toBeNull();
      expect(root.querySelector('label[for="pay-note"]')).not.toBeNull();
    });

    it.each([
      ['Draft', draft(), 'Send the invoice before recording a payment.'],
      ['Paid', detail({ status: 'Paid', canRecordPayment: false, balance: 0, allowedStatuses: [] }), 'This invoice is paid in full.'],
      ['Cancelled', detail({ status: 'Cancelled', canRecordPayment: false, allowedStatuses: [], payments: [] }), 'This invoice is cancelled, so it takes no payments.'],
    ])('is not offered for a %s invoice, and the page says why', async (_status, invoice, sentence) => {
      const { root } = await setup(invoice);

      expect(root.querySelector('form.record')).toBeNull();
      expect(root.querySelector('#pay-amount')).toBeNull();
      expect(root.textContent).toContain(sentence);
    });

    it('starts the date at today in Chicago, not in UTC', async () => {
      // 23:30 on 1 December in Chicago is already 2 December in UTC.
      vi.useFakeTimers({ toFake: ['Date'] });
      vi.setSystemTime(new Date('2026-12-02T05:30:00Z'));
      const { $ } = await setup();

      expect($<HTMLInputElement>('#pay-date').value).toBe('2026-12-01');
    });

    it('writes the API\'s balance into the amount when Pay the balance is pressed, and works nothing out', async () => {
      // The balance is not total less paid on purpose: whatever the API says is what the field gets.
      const { root, $, settle } = await setup(detail({ total: 100, paid: 40, balance: 12.3 }));

      const button = [...root.querySelectorAll<HTMLButtonElement>('form.record button')].find((b) => b.textContent!.includes('Pay the balance'))!;
      expect(button.textContent).toContain('$12.30');
      button.click();
      await settle();

      expect($<HTMLInputElement>('#pay-amount').value).toBe('12.30');
    });

    it('checks only the shape of an amount, and sends nothing for one that is not dollars and cents', async () => {
      const { root, http, $, type, submit } = await setup();
      for (const bad of ['', 'abc', '12.345', '-5', '1,000', '$5']) {
        await type('#pay-amount', bad);
        expect(await submit()).toBeNull();
        expect($<HTMLInputElement>('#pay-amount').getAttribute('aria-invalid')).toBe('true');
        expect(root.querySelector('#pay-amount-error')!.textContent).toContain('Enter the amount in dollars and cents');
      }
      http.expectNone(PAYMENTS);
    });

    it('asks for the date when it is empty', async () => {
      const { root, $, type, submit } = await setup();
      await type('#pay-amount', '5');
      await type('#pay-date', '');

      expect(await submit()).toBeNull();
      expect($<HTMLInputElement>('#pay-date').getAttribute('aria-invalid')).toBe('true');
      expect(root.querySelector('#pay-date-error')!.textContent).toContain('Choose the date');
    });

    it('records a payment with the version, the amount as a number, the date, the method and the trimmed text', async () => {
      const { $, type, submit, settle, http } = await setup();
      await type('#pay-amount', ' 25.50 ');
      await type('#pay-date', '2026-11-22');
      const method = $<HTMLSelectElement>('#pay-method');
      method.value = 'BankTransfer';
      method.dispatchEvent(new Event('change', { bubbles: true }));
      await type('#pay-reference', '  TRN 77  ');
      await type('#pay-note', ' wire ');

      const request = (await submit())!;
      expect(request.request.body).toEqual({ expectedUpdatedAt: UPDATED, amount: 25.5, paidOn: '2026-11-22', method: 'BankTransfer', reference: 'TRN 77', note: 'wire' });
      request.flush(detail({ updatedAt: '2026-11-23T10:00:00+00:00' }), { status: 201, statusText: 'Created' });
      await settle();

      expect(http.match(() => true)).toHaveLength(0);
    });

    it('leaves out a blank reference and a blank note', async () => {
      const { type, submit } = await setup();
      await type('#pay-amount', '5');
      await type('#pay-reference', '   ');

      const request = (await submit())!;
      expect(Object.keys(request.request.body as object).sort()).toEqual(['amount', 'expectedUpdatedAt', 'method', 'paidOn']);
      request.flush(detail(), { status: 201, statusText: 'Created' });
    });

    it('hands the API\'s new detail to the page, clears the form and says so', async () => {
      const { root, $, type, submit, settle, changed } = await setup();
      await type('#pay-amount', '10');
      await type('#pay-reference', 'x');
      const next = detail({ paid: 50, balance: 50, updatedAt: '2026-11-23T10:00:00+00:00' });

      (await submit())!.flush(next, { status: 201, statusText: 'Created' });
      await settle();

      expect(changed).toEqual([next]);
      expect($<HTMLInputElement>('#pay-amount').value).toBe('');
      expect($<HTMLInputElement>('#pay-reference').value).toBe('');
      expect(root.querySelector('.confirm')!.textContent).toBe('Payment recorded.');
    });

    it('keeps its confirmation when the page gives it the invoice it answered with, and starts over for another invoice', async () => {
      const { fixture, root, $, type, submit, settle } = await setup();
      await type('#pay-amount', '10');
      const next = detail({ paid: 50, balance: 50, updatedAt: '2026-11-23T10:00:00+00:00' });

      (await submit())!.flush(next, { status: 201, statusText: 'Created' });
      await settle();
      fixture.componentRef.setInput('detail', next);
      await settle();
      expect(root.querySelector('.confirm')!.textContent).toBe('Payment recorded.');

      await type('#pay-amount', '5');
      fixture.componentRef.setInput('detail', detail({ invoiceNumber: 'INV-2026-0002' }));
      await settle();

      expect($<HTMLInputElement>('#pay-amount').value).toBe('');
      expect(root.querySelector('.confirm')).toBeNull();
    });

    it('keeps its confirmation after a payment that settles the invoice takes the form away', async () => {
      const { fixture, root, type, submit, settle } = await setup();
      await type('#pay-amount', '60');
      const paid = detail({ status: 'Paid', paid: 100, balance: 0, canRecordPayment: false, allowedStatuses: [] });

      (await submit())!.flush(paid, { status: 201, statusText: 'Created' });
      await settle();
      fixture.componentRef.setInput('detail', paid);
      await settle();

      expect(root.querySelector('form.record')).toBeNull();
      expect(root.querySelector('.form-status .confirm')!.textContent).toBe('Payment recorded. The invoice is paid in full.');
    });

    it('says the invoice is paid in full when the answer is Paid', async () => {
      const { root, type, submit, settle } = await setup();
      await type('#pay-amount', '60');

      (await submit())!.flush(detail({ status: 'Paid', paid: 100, balance: 0, canRecordPayment: false, allowedStatuses: [] }), { status: 201, statusText: 'Created' });
      await settle();

      expect(root.querySelector('.confirm')!.textContent).toBe('Payment recorded. The invoice is paid in full.');
    });

    it('does not compare the amount with the balance: it sends 500 against a balance of 60 and shows the API\'s sentence on the field', async () => {
      const { root, $, type, submit, settle } = await setup();
      await type('#pay-amount', '500');
      await type('#pay-reference', 'keep me');

      const request = (await submit())!;
      expect((request.request.body as { amount: number }).amount).toBe(500);
      request.flush(problem(400, { errors: { amount: ['The payment is more than the balance of $60.00.'] } }), { status: 400, statusText: 'Bad Request' });
      await settle();

      expect(root.querySelector('#pay-amount-error')!.textContent).toContain('The payment is more than the balance of $60.00.');
      expect($<HTMLInputElement>('#pay-amount').getAttribute('aria-invalid')).toBe('true');
      expect($<HTMLInputElement>('#pay-amount').getAttribute('aria-describedby')).toContain('pay-amount-error');
      expect(root.querySelector('[role="alert"] a')!.textContent).toContain('Amount: The payment is more than the balance of $60.00.');
      // What was typed is still there.
      expect($<HTMLInputElement>('#pay-amount').value).toBe('500');
      expect($<HTMLInputElement>('#pay-reference').value).toBe('keep me');
    });

    it('puts the API\'s messages for the date, the method, the reference and the note on their fields', async () => {
      const { root, $, type, submit, settle } = await setup();
      await type('#pay-amount', '5');
      (await submit())!.flush(
        problem(400, {
          errors: {
            paidOn: ['The payment date can\'t be after today.'],
            method: ['Choose a payment method from the list.'],
            reference: ['The reference must be at most 100 characters.'],
            note: ['The note must be at most 500 characters.'],
          },
        }),
        { status: 400, statusText: 'Bad Request' },
      );
      await settle();

      expect(root.querySelector('#pay-date-error')!.textContent).toContain("can't be after today");
      expect(root.querySelector('#pay-method-error')!.textContent).toContain('Choose a payment method');
      expect(root.querySelector('#pay-reference-error')!.textContent).toContain('at most 100');
      expect(root.querySelector('#pay-note-error')!.textContent).toContain('at most 500');
      expect($<HTMLSelectElement>('#pay-method').getAttribute('aria-invalid')).toBe('true');
    });

    it('says what the API said for a 409 and asks the page to reload when Reload is pressed, keeping what was typed', async () => {
      const { root, $, type, submit, settle, stale } = await setup();
      await type('#pay-amount', '5');

      (await submit())!.flush(problem(409, { detail: 'This invoice changed since you opened it; reload it.' }), { status: 409, statusText: 'Conflict' });
      await settle();

      expect(root.querySelector('.notice')!.textContent).toContain('This invoice changed since you opened it; reload it.');
      expect($<HTMLInputElement>('#pay-amount').value).toBe('5');
      root.querySelector<HTMLButtonElement>('.notice button')!.click();
      expect(stale()).toBe(1);
    });

    it('says it cannot reach the server, and keeps what was typed, when the API is down', async () => {
      const { root, $, type, submit, settle } = await setup();
      await type('#pay-amount', '5');

      (await submit())!.flush(problem(503), { status: 503, statusText: 'Unavailable' });
      await settle();

      expect(root.querySelector('.form-status [role="alert"]')!.textContent).toContain("can't reach its server");
      expect($<HTMLInputElement>('#pay-amount').value).toBe('5');
    });

    it('is not sent twice by a second press while the first is out', async () => {
      const { $, type, settle, http } = await setup();
      await type('#pay-amount', '5');
      const button = $<HTMLButtonElement>('form.record button[type="submit"]');
      button.click();
      button.click();
      await settle();

      http.expectOne({ method: 'POST', url: PAYMENTS }).flush(detail(), { status: 201, statusText: 'Created' });
    });
  });

  describe('removing a payment', () => {
    const twoPayments = () => detail({ payments: [payment({ id: ONE, amount: 40 }), payment({ id: TWO, amount: 20, method: 'Cash', reference: null })] });

    it('asks in the page, never with window.confirm, and Keep it cancels', async () => {
      const confirm = vi.spyOn(window, 'confirm');
      const { root, settle, http } = await setup(twoPayments());

      root.querySelector<HTMLButtonElement>('tbody tr .actions button')!.click();
      await settle();

      expect(root.querySelector('tbody tr .ask')!.textContent).toContain('Remove this payment?');
      expect(root.querySelector('tbody tr .ask')!.getAttribute('aria-label')).toBe('Remove the payment of $40.00');
      expect(root.querySelectorAll('.ask')).toHaveLength(1);
      root.querySelector<HTMLButtonElement>('.ask .btn-quiet')!.click();
      await settle();

      expect(root.querySelector('.ask')).toBeNull();
      expect(confirm).not.toHaveBeenCalled();
      http.expectNone(() => true);
    });

    it('names the payment on each Remove button for a screen reader', async () => {
      const { root } = await setup(twoPayments());

      const names = [...root.querySelectorAll('tbody tr .actions button')].map((b) => b.textContent!.replace(/\s+/g, ' ').trim());
      expect(names).toEqual(['Remove the payment of $40.00 on Nov 21, 2026', 'Remove the payment of $20.00 on Nov 21, 2026']);
    });

    it('deletes the payment with the invoice\'s version and hands the API\'s new detail to the page', async () => {
      const { root, http, settle, changed } = await setup(twoPayments());
      root.querySelectorAll<HTMLButtonElement>('tbody tr .actions button')[1].click();
      await settle();

      root.querySelector<HTMLButtonElement>('.ask .btn-primary')!.click();
      await settle();
      const request = http.expectOne({ method: 'DELETE', url: `${PAYMENTS}/${TWO}` });
      expect(request.request.body).toEqual({ expectedUpdatedAt: UPDATED });
      const next = detail({ payments: [payment({ id: ONE })], paid: 40, balance: 60, updatedAt: '2026-11-23T10:00:00+00:00' });
      request.flush(next);
      await settle();

      expect(changed).toEqual([next]);
      expect(root.querySelector('.confirm')!.textContent).toBe('Removed the payment of $20.00.');
      expect(root.querySelector('.ask')).toBeNull();
    });

    it('says what the API said for a 409 and asks the page to reload, and keeps the payment listed', async () => {
      const { root, http, settle, stale } = await setup(twoPayments());
      root.querySelector<HTMLButtonElement>('tbody tr .actions button')!.click();
      await settle();
      root.querySelector<HTMLButtonElement>('.ask .btn-primary')!.click();
      await settle();

      http.expectOne({ method: 'DELETE', url: `${PAYMENTS}/${ONE}` }).flush(problem(409, { detail: 'This invoice changed since you opened it; reload it.' }), { status: 409, statusText: 'Conflict' });
      await settle();

      expect(root.querySelector('.ledger-status .notice')!.textContent).toContain('This invoice changed since you opened it; reload it.');
      expect(root.querySelectorAll('tbody tr')).toHaveLength(2);
      root.querySelector<HTMLButtonElement>('.ledger-status .notice button')!.click();
      expect(stale()).toBe(1);
    });

    it('is not sent twice by a second press while the first is out', async () => {
      const { root, http, settle } = await setup(twoPayments());
      root.querySelector<HTMLButtonElement>('tbody tr .actions button')!.click();
      await settle();
      const yes = root.querySelector<HTMLButtonElement>('.ask .btn-primary')!;
      yes.click();
      yes.click();
      await settle();

      http.expectOne({ method: 'DELETE', url: `${PAYMENTS}/${ONE}` }).flush(detail());
    });
  });
});
