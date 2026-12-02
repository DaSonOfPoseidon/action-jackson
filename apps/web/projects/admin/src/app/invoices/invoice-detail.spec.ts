import { withInterceptors } from '@angular/common/http';
import { HttpTestingController, type TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import { provideSite } from '@aj/shared';
import { BehaviorSubject } from 'rxjs';
import { adminUnauthorizedInterceptor } from '../session/unauthorized.interceptor';
import { InvoiceListMemory } from './invoice-filters';
import { UPDATED, detail, draft, line, payment, problem } from './invoice-fixtures';
import { InvoiceDetailPage } from './invoice-detail';
import { type InvoiceDetail } from './invoice-models';
import { answerFiles } from '../attachments/attachment-fixtures';

const turn = () => new Promise((resolve) => setTimeout(resolve, 0));
const URL = (site: string, number: string) => `/api/admin/${site}/invoices/${number}`;
const NEXT = '2026-11-21T10:00:00+00:00';

async function setup(site = 'lan', number = 'INV-2026-0001') {
  const params$ = new BehaviorSubject(convertToParamMap({ site, invoiceNumber: number }));
  TestBed.configureTestingModule({
    providers: [
      provideSite('admin', withInterceptors([adminUnauthorizedInterceptor])),
      provideHttpClientTesting(),
      provideRouter([]),
      { provide: ActivatedRoute, useValue: { snapshot: { paramMap: params$.value }, paramMap: params$ } },
    ],
  });
  const http = TestBed.inject(HttpTestingController);
  const fixture = TestBed.createComponent(InvoiceDetailPage);
  document.body.appendChild(fixture.nativeElement);
  await fixture.whenStable();
  const root = fixture.nativeElement as HTMLElement;
  const settle = async () => {
    for (let pass = 0; pass < 2; pass++) {
      await turn();
      await fixture.whenStable();
    }
  };
  const open = async (body: InvoiceDetail = detail()) => {
    http.expectOne(URL(site, number)).flush(body);
    await settle();
  };
  const $ = <T extends HTMLElement>(selector: string) => root.querySelector<T>(selector)!;
  const pick = async (value: string) => {
    const select = $<HTMLSelectElement>('#detail-status');
    select.value = value;
    select.dispatchEvent(new Event('change', { bubbles: true }));
    await settle();
  };
  const type = async (selector: string, value: string) => {
    const field = $<HTMLInputElement | HTMLTextAreaElement>(selector);
    field.value = value;
    field.dispatchEvent(new Event('input', { bubbles: true }));
    await settle();
  };
  const save = async (): Promise<TestRequest> => {
    $<HTMLButtonElement>('.manage form button[type="submit"]').click();
    await settle();
    return http.expectOne({ method: 'PATCH', url: URL(site, number) });
  };
  const options = () => [...root.querySelectorAll<HTMLOptionElement>('#detail-status option')].map((o) => o.value);
  return { fixture, root, http, params$, settle, open, $, pick, type, save, options };
}

describe('InvoiceDetailPage', () => {
  afterEach(() => {
    vi.useRealTimers();
    const http = TestBed.inject(HttpTestingController);
    answerFiles(http);
    http.verify();
  });

  describe('the invoice', () => {
    it('loads the invoice named by the address and says who, which number, which site and which status', async () => {
      const { http, root, settle } = await setup('car', 'INV-2026-0042');
      expect(root.textContent).toContain('Loading the invoice…');
      http.expectOne(URL('car', 'INV-2026-0042')).flush(detail({ site: 'car', invoiceNumber: 'INV-2026-0042', status: 'Overdue', pastDue: true, allowedStatuses: [] }));
      await settle();

      expect(root.querySelector('h1')!.textContent).toBe('Jane Smith');
      const identity = root.querySelector('.identity')!.textContent!;
      expect(identity).toContain('Invoice INV-2026-0042');
      expect(identity).toContain('Car audio');
      expect(identity).toContain('Overdue');
      expect(identity).toContain('Past due');
    });

    it('shows no Past due word for an invoice the API does not say is past due', async () => {
      const { open, root } = await setup();
      await open(detail({ pastDue: false }));

      expect(root.querySelector('.identity')!.textContent).not.toContain('Past due');
    });

    it('shows the customer with a mailto link and a link that dials, and the quote it came from as a link', async () => {
      const { open, root } = await setup();
      await open();

      expect(root.querySelector('a[href="mailto:jane@example.test"]')).not.toBeNull();
      expect(root.querySelector('a[href="tel:5551234567"]')!.textContent).toBe('(555) 123-4567');
      expect(root.querySelector('a[href="/quotes/lan/12345678"]')!.textContent).toBe('12345678');
    });

    it('says the issue and due days in Chicago, and Not issued yet and Not set for a draft', async () => {
      const { open, root } = await setup();
      await open(detail({ issuedOn: '2026-11-20', dueOn: '2026-12-04' }));
      const facts = root.querySelector('.facts-column')!.textContent!;
      expect(facts).toContain('Nov 20, 2026');
      expect(facts).toContain('Dec 4, 2026');

      TestBed.resetTestingModule();
      const second = await setup();
      await second.open(draft());
      expect(second.root.querySelector('.facts-column')!.textContent).toContain('Not issued yet');
      expect(second.root.querySelector('.facts-column')!.textContent).toContain('Not set');
    });

    it('is not found, with no call, for a site or number that cannot name an invoice', async () => {
      for (const [site, number] of [['main', 'INV-2026-0001'], ['lan', 'INV-2026-001'], ['lan', '12345678'], ['LAN', 'INV-2026-0001'], ['lan', 'inv-2026-0001']]) {
        TestBed.resetTestingModule();
        const { root, http, settle } = await setup(site, number);
        await settle();

        expect(root.textContent).toContain('Invoice not found');
        http.expectNone(() => true);
      }
    });

    it('is not found for a 404', async () => {
      const { http, root, settle } = await setup();
      http.expectOne(URL('lan', 'INV-2026-0001')).flush(problem(404), { status: 404, statusText: 'Not Found' });
      await settle();

      expect(root.textContent).toContain('Invoice not found');
    });

    it('says it could not load, with Try again, for a 503, and shows the invoice after the retry', async () => {
      const { http, root, settle } = await setup();
      http.expectOne(URL('lan', 'INV-2026-0001')).flush(problem(503), { status: 503, statusText: 'Unavailable' });
      await settle();

      expect(root.querySelector('[role="alert"]')!.textContent).toContain("can't reach its server");
      root.querySelector<HTMLButtonElement>('[role="alert"] button')!.click();
      await settle();
      http.expectOne(URL('lan', 'INV-2026-0001')).flush(detail());
      await settle();

      expect(root.querySelector('h1')!.textContent).toBe('Jane Smith');
    });

    it('links back to the list the admin came from', async () => {
      const { open, root } = await setup();
      TestBed.inject(InvoiceListMemory).params.set({ site: 'lan', status: 'Overdue' });
      await open();

      expect(root.querySelector('.back a')!.getAttribute('href')).toBe('/invoices?site=lan&status=Overdue');
    });
  });

  describe('the lines and the amounts', () => {
    it('shows the lines read-only, with every amount as the API sent it', async () => {
      const { open, root } = await setup();
      await open(
        detail({
          lines: [line(), line({ id: 'b', description: 'Extra labor', isLabor: true, quantity: 2.5, laborHours: 2.5, unitPrice: 45, lineTotal: 112.5 })],
          subtotal: 212.5,
          discountPercent: 10,
          total: 191.25,
          paid: 40,
          balance: 151.25,
        }),
      );

      const rows = [...root.querySelectorAll('tbody tr')].map((tr) => tr.textContent!.replace(/\s+/g, ' ').trim());
      expect(rows[0]).toContain('Camera install');
      expect(rows[0]).toContain('$100.00');
      expect(rows[1]).toContain('Extra labor');
      expect(rows[1]).toContain('(labor)');
      expect(rows[1]).toContain('2.5');
      expect(rows[1]).toContain('$112.50');
      const amounts = root.querySelector('.amounts')!.textContent!.replace(/\s+/g, '');
      expect(amounts).toContain('Subtotal$212.50');
      expect(amounts).toContain('Discount10%');
      expect(amounts).toContain('Total$191.25');
      expect(amounts).toContain('Paid$40.00');
      expect(amounts).toContain('Balance$151.25');
      expect(root.querySelector('.layout input[type="number"]')).toBeNull();
    });

    it('does no arithmetic: a balance that is not total less paid is shown as the API sent it', async () => {
      const { open, root } = await setup();
      await open(detail({ total: 100, paid: 40, balance: 12.34 }));

      const amounts = root.querySelector('.amounts')!.textContent!.replace(/\s+/g, '');
      expect(amounts).toContain('Balance$12.34');
      expect(amounts).not.toContain('$60.00');
    });

    it('says the lines are copied from the quote and are not worked out again', async () => {
      const { open, root } = await setup();
      await open();

      expect(root.textContent).toContain('copied from quote 12345678');
    });
  });

  describe('the manage panel', () => {
    it('offers the current status and exactly the moves the API listed', async () => {
      const { open, options } = await setup();
      await open(draft({ allowedStatuses: ['Sent', 'Cancelled'] }));

      expect(options()).toEqual(['Draft', 'Sent', 'Cancelled']);
    });

    it('disables the status select, and says why, when the API lists no move', async () => {
      const { open, $, root } = await setup();
      await open(detail({ status: 'Paid', allowedStatuses: [], canRecordPayment: false, balance: 0, paid: 100 }));

      expect($<HTMLSelectElement>('#detail-status').disabled).toBe(true);
      expect(root.querySelector('#status-hint')!.textContent).toContain('remove a payment to reopen it');
    });

    it('disables the due date, and says so, when the API says it cannot be changed', async () => {
      const { open, $, root } = await setup();
      await open(detail({ status: 'Cancelled', allowedStatuses: [], canRecordPayment: false, canEditDueDate: false, payments: [] }));

      expect($<HTMLInputElement>('#detail-due').disabled).toBe(true);
      expect(root.querySelector('#due-hint')!.textContent).toContain("can't be changed");
    });

    it('fills the fields from the invoice and has Save changes off until something changes', async () => {
      const { open, $ } = await setup();
      await open(detail({ dueOn: '2026-12-04', notes: 'Net 14.' }));

      expect($<HTMLInputElement>('#detail-due').value).toBe('2026-12-04');
      expect($<HTMLTextAreaElement>('#detail-notes').value).toBe('Net 14.');
      expect($<HTMLButtonElement>('.manage button[type="submit"]').disabled).toBe(true);
    });

    it('sends the status and version it saw with a move, and shows what the API answered', async () => {
      const { open, pick, save, $, root, settle, options } = await setup();
      await open(draft({ dueOn: '2026-12-15' }));
      await pick('Sent');

      const request = await save();
      expect(request.request.body).toEqual({ expectedStatus: 'Draft', expectedUpdatedAt: UPDATED, status: 'Sent' });
      request.flush(detail({ status: 'Sent', dueOn: '2026-12-15', issuedOn: '2026-11-23', allowedStatuses: ['Cancelled'], updatedAt: NEXT }));
      await settle();

      expect(root.querySelector('.identity')!.textContent).toContain('Sent');
      expect(root.querySelector('.save-status .confirm')!.textContent).toBe('Saved: moved from draft to sent.');
      expect(options()).toEqual(['Sent', 'Cancelled']);
      expect($<HTMLSelectElement>('#detail-status').value).toBe('Sent');
      expect($<HTMLButtonElement>('.manage button[type="submit"]').disabled).toBe(true);
    });

    it('sends the due date it was given only when it changed', async () => {
      const { open, type, save } = await setup();
      await open(detail({ dueOn: '2026-12-04' }));
      await type('#detail-due', '2026-12-20');

      const request = await save();
      expect(request.request.body).toEqual({ expectedStatus: 'Sent', expectedUpdatedAt: UPDATED, dueOn: '2026-12-20' });
      request.flush(detail({ dueOn: '2026-12-20', updatedAt: NEXT }));
    });

    it('sends notes as typed, and a blank text clears them', async () => {
      const { open, type, save, settle } = await setup();
      await open(detail({ notes: 'old' }));
      await type('#detail-notes', '');

      const request = await save();
      expect(request.request.body).toEqual({ expectedStatus: 'Sent', expectedUpdatedAt: UPDATED, notes: '' });
      request.flush(detail({ notes: null, updatedAt: NEXT }));
      await settle();
    });

    it('takes the notes the API stored (trimmed) when the box still holds what was sent, so the page is not left unsaved', async () => {
      const { open, type, save, settle, $ } = await setup();
      await open(detail({ notes: 'old' }));
      await type('#detail-notes', 'Call first\n');

      const request = await save();
      expect(request.request.body).toEqual({ expectedStatus: 'Sent', expectedUpdatedAt: UPDATED, notes: 'Call first\n' });
      request.flush(detail({ notes: 'Call first', updatedAt: NEXT }));
      await settle();

      expect($<HTMLTextAreaElement>('#detail-notes').value).toBe('Call first');
      expect($<HTMLButtonElement>('.manage button[type="submit"]').disabled).toBe(true);
    });

    it('shows no notes after whitespace-only notes replaced the old ones (the API stores none)', async () => {
      const { open, type, save, settle, $ } = await setup();
      await open(detail({ notes: 'old' }));
      await type('#detail-notes', '   ');

      (await save()).flush(detail({ notes: null, updatedAt: NEXT }));
      await settle();

      expect($<HTMLTextAreaElement>('#detail-notes').value).toBe('');
      expect($<HTMLButtonElement>('.manage button[type="submit"]').disabled).toBe(true);
    });

    it('keeps notes typed while the save was out', async () => {
      const { open, type, save, settle, $ } = await setup();
      await open(detail({ notes: 'old' }));
      await type('#detail-notes', 'sent text\n');

      const request = await save();
      await type('#detail-notes', 'typed after sending');
      request.flush(detail({ notes: 'sent text', updatedAt: NEXT }));
      await settle();

      expect($<HTMLTextAreaElement>('#detail-notes').value).toBe('typed after sending');
    });

    it('is not unsaved after only trailing whitespace was typed: the API would store the same text', async () => {
      const { open, type, $ } = await setup();
      await open(detail({ notes: 'Net 14.' }));
      await type('#detail-notes', 'Net 14.  \n');

      expect($<HTMLButtonElement>('.manage button[type="submit"]').disabled).toBe(true);
    });

    it('does not send a cleared due date: a due date is changed, not removed', async () => {
      const { open, type, $ } = await setup();
      await open(detail({ dueOn: '2026-12-04' }));
      await type('#detail-due', '');

      expect($<HTMLButtonElement>('.manage button[type="submit"]').disabled).toBe(true);
    });

    describe('sending a draft', () => {
      it('suggests a due date a fortnight from today in Chicago, and says it is a suggestion', async () => {
        // 23:30 on 1 December in Chicago is already 2 December in UTC: today there is the 1st, and 14 days on is the 15th.
        vi.useFakeTimers({ toFake: ['Date'] });
        vi.setSystemTime(new Date('2026-12-02T05:30:00Z'));
        const { open, pick, $, root } = await setup();
        await open(draft());
        expect($<HTMLInputElement>('#detail-due').value).toBe('');

        await pick('Sent');

        expect($<HTMLInputElement>('#detail-due').value).toBe('2026-12-15');
        expect(root.querySelector('.notice-soft')!.textContent).toContain('This date is a suggestion: 14 days from today');
      });

      it('sends the suggested date with the move', async () => {
        vi.useFakeTimers({ toFake: ['Date'] });
        vi.setSystemTime(new Date('2026-11-23T18:00:00Z'));
        const { open, pick, save } = await setup();
        await open(draft());
        await pick('Sent');

        const request = await save();

        expect(request.request.body).toEqual({ expectedStatus: 'Draft', expectedUpdatedAt: UPDATED, status: 'Sent', dueOn: '2026-12-07' });
        request.flush(detail({ updatedAt: NEXT }));
      });

      it('keeps a due date the admin chose, and stops calling it a suggestion once they edit it', async () => {
        vi.useFakeTimers({ toFake: ['Date'] });
        vi.setSystemTime(new Date('2026-11-23T18:00:00Z'));
        const { open, pick, type, $, root } = await setup();
        await open(draft());
        await type('#detail-due', '2027-01-15');
        await pick('Sent');

        expect($<HTMLInputElement>('#detail-due').value).toBe('2027-01-15');
        expect(root.querySelector('.notice-soft')).toBeNull();

        await pick('Draft');
        await type('#detail-due', '');
        await pick('Sent');
        expect(root.querySelector('.notice-soft')).not.toBeNull();
        await type('#detail-due', '2027-02-01');
        expect(root.querySelector('.notice-soft')).toBeNull();
      });

      it('takes the suggested date back when the admin picks the current status again, so Save has nothing to send', async () => {
        const { open, pick, $, root } = await setup();
        await open(draft());
        await pick('Sent');
        expect(root.querySelector('.notice-soft')).not.toBeNull();

        await pick('Draft');

        expect($<HTMLInputElement>('#detail-due').value).toBe('');
        expect(root.querySelector('.notice-soft')).toBeNull();
        expect($<HTMLButtonElement>('.manage button[type="submit"]').disabled).toBe(true);
      });

      it('offers no suggestion when the invoice already has a due date', async () => {
        const { open, pick, $, root } = await setup();
        await open(draft({ dueOn: '2026-12-30' }));
        await pick('Sent');

        expect($<HTMLInputElement>('#detail-due').value).toBe('2026-12-30');
        expect(root.querySelector('.notice-soft')).toBeNull();
      });
    });

    describe('when a save does not work', () => {
      it('says what the API said for a 409, with Reload this invoice, which loads the invoice again and starts the fields over', async () => {
        const { open, type, save, settle, http, root, $ } = await setup();
        await open();
        await type('#detail-notes', 'my note');

        (await save()).flush(problem(409, { detail: 'This invoice changed since you opened it; reload it.' }), { status: 409, statusText: 'Conflict' });
        await settle();

        expect(root.querySelector('.save-status .notice')!.textContent).toContain('This invoice changed since you opened it; reload it.');
        expect($<HTMLTextAreaElement>('#detail-notes').value).toBe('my note');
        root.querySelector<HTMLButtonElement>('.save-status .notice button')!.click();
        await settle();
        http.expectOne(URL('lan', 'INV-2026-0001')).flush(detail({ notes: 'someone else wrote this', updatedAt: NEXT }));
        await settle();

        expect($<HTMLTextAreaElement>('#detail-notes').value).toBe('someone else wrote this');
        expect(root.querySelector('.save-status .notice')).toBeNull();
      });

      it('puts a 400\'s message on the field it is about, and keeps everything typed', async () => {
        const { open, pick, type, save, settle, root, $ } = await setup();
        await open(draft());
        await pick('Sent');
        await type('#detail-due', '2026-12-31');
        await type('#detail-notes', 'keep this');

        (await save()).flush(problem(400, { errors: { dueOn: ['The due date must be on or after the date the invoice is issued.'] } }), { status: 400, statusText: 'Bad Request' });
        await settle();

        expect(root.querySelector('#detail-due-error')!.textContent).toContain('on or after the date the invoice is issued');
        expect($<HTMLInputElement>('#detail-due').getAttribute('aria-invalid')).toBe('true');
        expect($<HTMLInputElement>('#detail-due').getAttribute('aria-describedby')).toContain('detail-due-error');
        expect(root.querySelector('[role="alert"] a')!.getAttribute('href')).toBe('#detail-due');
        expect($<HTMLSelectElement>('#detail-status').value).toBe('Sent');
        expect($<HTMLInputElement>('#detail-due').value).toBe('2026-12-31');
        expect($<HTMLTextAreaElement>('#detail-notes').value).toBe('keep this');
      });

      it('clears the field messages once the admin edits again', async () => {
        const { open, pick, type, save, settle, root } = await setup();
        await open(draft());
        await pick('Sent');
        (await save()).flush(problem(400, { errors: { dueOn: ['Choose a due date.'] } }), { status: 400, statusText: 'Bad Request' });
        await settle();
        expect(root.querySelector('#detail-due-error')).not.toBeNull();

        await type('#detail-due', '2026-12-31');

        expect(root.querySelector('#detail-due-error')).toBeNull();
      });

      it('keeps what was typed when the API is down', async () => {
        const { open, type, save, settle, root, $ } = await setup();
        await open();
        await type('#detail-notes', 'still here');

        (await save()).flush(problem(503), { status: 503, statusText: 'Unavailable' });
        await settle();

        expect(root.querySelector('.save-status [role="alert"]')!.textContent).toContain("can't reach its server");
        expect($<HTMLTextAreaElement>('#detail-notes').value).toBe('still here');
        expect($<HTMLButtonElement>('.manage button[type="submit"]').disabled).toBe(false);
      });

      it('is not sent twice by a second press while the first is out', async () => {
        const { open, type, settle, http, $ } = await setup();
        await open();
        await type('#detail-notes', 'x');
        const button = $<HTMLButtonElement>('.manage button[type="submit"]');
        button.click();
        button.click();
        await settle();

        http.expectOne({ method: 'PATCH', url: URL('lan', 'INV-2026-0001') }).flush(detail({ notes: 'x', updatedAt: NEXT }));
      });
    });
  });

  describe('the payments panel', () => {
    it('is on the page with the ledger of the invoice', async () => {
      const { open, root } = await setup();
      await open(detail({ payments: [payment()] }));

      expect(root.querySelector('aj-invoice-payments')).not.toBeNull();
      expect(root.querySelector('aj-invoice-payments tbody')!.textContent).toContain('CHK 1042');
    });

    it('takes the invoice the API answers after a payment, and leaves what was typed in the manage panel alone', async () => {
      const { open, type, root, http, settle, $ } = await setup();
      await open(detail({ total: 100, paid: 40, balance: 60 }));
      await type('#detail-notes', 'typed while paying');
      await type('#pay-amount', '10');

      root.querySelector<HTMLButtonElement>('form.record button[type="submit"]')!.click();
      await settle();
      http
        .expectOne({ method: 'POST', url: `${URL('lan', 'INV-2026-0001')}/payments` })
        .flush(detail({ paid: 50, balance: 50, payments: [payment(), payment({ id: 'x', amount: 10 })], updatedAt: NEXT }), { status: 201, statusText: 'Created' });
      await settle();

      expect(root.querySelector('.amounts')!.textContent!.replace(/\s+/g, '')).toContain('Balance$50.00');
      expect(root.querySelectorAll('aj-invoice-payments tbody tr')).toHaveLength(2);
      expect($<HTMLTextAreaElement>('#detail-notes').value).toBe('typed while paying');
      expect(root.querySelector('aj-invoice-payments .form-status .confirm')!.textContent).toBe('Payment recorded.');
    });

    it('loads the invoice again when the payments panel meets a 409 and Reload is pressed', async () => {
      const { open, type, root, http, settle } = await setup();
      await open();
      await type('#pay-amount', '10');
      root.querySelector<HTMLButtonElement>('form.record button[type="submit"]')!.click();
      await settle();
      http.expectOne({ method: 'POST', url: `${URL('lan', 'INV-2026-0001')}/payments` }).flush(problem(409, { detail: 'This invoice changed since you opened it; reload it.' }), { status: 409, statusText: 'Conflict' });
      await settle();

      root.querySelector<HTMLButtonElement>('.form-status .notice button')!.click();
      await settle();

      http.expectOne(URL('lan', 'INV-2026-0001')).flush(detail({ updatedAt: NEXT }));
    });
  });
});
