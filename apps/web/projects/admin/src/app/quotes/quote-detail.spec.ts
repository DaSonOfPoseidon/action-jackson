import { withInterceptors } from '@angular/common/http';
import { HttpTestingController, type TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, Router, convertToParamMap, provideRouter } from '@angular/router';
import { provideSite } from '@aj/shared';
import { BehaviorSubject } from 'rxjs';
import { adminUnauthorizedInterceptor } from '../session/unauthorized.interceptor';
import { CALCULATE_DELAY } from './quote-builder';
import { QuoteListMemory } from './quote-filters';
import { UPDATED, builder, carRequest, detail, line, problem, unpriced } from './quote-fixtures';
import { QuoteDetailPage } from './quote-detail';
import { answerFiles } from '../attachments/attachment-fixtures';

const turn = () => new Promise((resolve) => setTimeout(resolve, 0));
const URL = (site: string, number: string) => `/api/admin/${site}/quotes/${number}`;
const BUILDER = (site: string) => `/api/admin/${site}/quotes/builder`;
const NEXT = '2026-11-21T10:00:00+00:00';

async function setup(site = 'lan', number = '12345678') {
  const params$ = new BehaviorSubject(convertToParamMap({ site, quoteNumber: number }));
  TestBed.configureTestingModule({
    providers: [
      provideSite('admin', withInterceptors([adminUnauthorizedInterceptor])),
      provideHttpClientTesting(),
      provideRouter([]),
      { provide: ActivatedRoute, useValue: { snapshot: { paramMap: params$.value }, paramMap: params$ } },
      { provide: CALCULATE_DELAY, useValue: 0 },
    ],
  });
  const http = TestBed.inject(HttpTestingController);
  const fixture = TestBed.createComponent(QuoteDetailPage);
  document.body.appendChild(fixture.nativeElement);
  await fixture.whenStable();
  const root = fixture.nativeElement as HTMLElement;
  const settle = async () => {
    for (let pass = 0; pass < 2; pass++) {
      await turn();
      await fixture.whenStable();
    }
  };
  // Answers the quote, and the builder's catalog when the quote is one the page lets the admin edit.
  const open = async (body: { editable?: boolean; site?: string } = detail()) => {
    http.expectOne(URL(site, number)).flush(body);
    await settle();
    if (body.editable) {
      http.expectOne(BUILDER(body.site ?? site)).flush(builder());
      await settle();
    }
  };
  const $ = <T extends HTMLElement>(selector: string) => root.querySelector<T>(selector)!;
  const pick = async (value: string) => {
    const select = $<HTMLSelectElement>('#detail-status');
    select.value = value;
    select.dispatchEvent(new Event('change', { bubbles: true }));
    await settle();
  };
  const save = async (): Promise<TestRequest> => {
    $<HTMLButtonElement>('form button[type="submit"]').click();
    await settle();
    return http.expectOne({ method: 'PATCH', url: URL(site, number) });
  };
  const options = () => [...root.querySelectorAll<HTMLOptionElement>('#detail-status option')].map((o) => o.value);
  return { fixture, root, http, params$, settle, open, $, pick, save, options };
}

describe('QuoteDetailPage', () => {
  afterEach(() => {
    const http = TestBed.inject(HttpTestingController);
    answerFiles(http);
    http.verify();
  });

  describe('the quote', () => {
    it('loads the quote named by the address and says who, which number, which site and which status', async () => {
      const { http, root, settle } = await setup('car', '87654321');
      expect(root.textContent).toContain('Loading the quote…');
      http.expectOne(URL('car', '87654321')).flush(detail({ site: 'car', quoteNumber: '87654321', status: 'Approved', editable: false, allowedStatuses: ['Reviewed', 'Rejected', 'Completed'] }));
      await settle();

      expect(root.querySelector('h1')!.textContent).toBe('Jane Smith');
      const identity = root.querySelector('.identity')!.textContent!;
      expect(identity).toContain('Quote 87654321');
      expect(identity).toContain('Car audio');
      expect(identity).toContain('Approved');
    });

    it('shows the customer, with a mailto link and a link that dials, and what they asked for', async () => {
      const { open, root } = await setup();
      await open(detail({ editable: false }));

      expect(root.querySelector('a[href="mailto:jane@example.test"]')).not.toBeNull();
      expect(root.querySelector('a[href="tel:5551234567"]')!.textContent).toBe('(555) 123-4567');
      const text = root.textContent!;
      expect(text).toContain('12 Main St · Springfield, IL · 62704');
      expect(text).toContain('Walk-in attic');
      expect(text).toContain('Media Panel');
      expect(text).toContain('Nov 20, 2026, 3:30 PM');
    });

    it('says a whole-home customer\'s answers, only the ones given', async () => {
      const wholeHome = {
        scope: { networking: true, security: false, voip: true },
        internetSpeed: '1 Gbps',
        hasOwnEquipment: false,
        equipmentDescription: null,
        networkingBrand: 'Ubiquiti',
        securityBrand: null,
        surveyPreference: null,
        networkingDetails: null,
        securityDetails: null,
        voipDetails: null,
        notes: 'Call before coming',
      };
      const { open, root } = await setup();
      await open(unpriced({ editable: false, status: 'Rejected', request: { address: null, homeInfo: null, centralization: null, wholeHome, car: null } }));

      const text = root.textContent!;
      expect(text).toContain('Networking, VoIP');
      expect(text).toContain('1 Gbps');
      expect(text).toContain('Ubiquiti');
      expect(text).toContain('Call before coming');
      expect(text).not.toContain('Security brand');
    });

    it('says a car customer\'s request in words: the vehicle, the services, the equipment and the description, as text', async () => {
      const { open, root } = await setup('car', '87654321');
      await open(carRequest({ quoteNumber: '87654321', editable: false, status: 'Rejected' }));

      const rows = [...root.querySelectorAll('.facts dt')].map((dt) => [dt.textContent, dt.nextElementSibling!.textContent]);
      expect(rows).toContainEqual(['Vehicle', '2019 Ford F-150 XLT']);
      expect(rows).toContainEqual(['Services', 'Car audio, Lighting and accessories']);
      expect(rows).toContainEqual(['Equipment', 'We supply the parts']);
      expect(rows).toContainEqual(['Description', 'Head unit and a <i>backup</i> camera']);
      // The description is text, never markup.
      expect(root.querySelector('.request-value i')).toBeNull();
      // Nothing of lan's is asked: no home, no address, no attic.
      expect(root.textContent).not.toContain('Home age');
      expect(root.textContent).not.toContain('Attic access');
      expect(root.textContent).not.toContain('The quote has no details from the customer.');
    });

    it('shows a car request as not priced, with the car\'s own kind label, and offers the builder to price it', async () => {
      const { open, root, $ } = await setup('car', '87654321');
      await open(carRequest({ quoteNumber: '87654321' }));

      expect(root.textContent).toContain('Car install');
      expect(root.textContent).toContain('Not priced');
      expect($('#detail-status')).not.toBeNull();
      expect(root.querySelector('aj-quote-builder')).not.toBeNull();
    });

    it('shows a car customer\'s vehicle even with only the year given, and a car part with nothing says so', async () => {
      const { open, root } = await setup('car', '87654321');
      await open(
        carRequest({
          quoteNumber: '87654321',
          editable: false,
          request: { address: null, homeInfo: null, centralization: null, wholeHome: null, car: { vehicle: { year: 2019, make: null, model: null, trim: null }, services: [], equipment: null, description: null } },
        }),
      );

      const rows = [...root.querySelectorAll('.facts dt')].map((dt) => [dt.textContent, dt.nextElementSibling!.textContent]);
      expect(rows).toContainEqual(['Vehicle', '2019']);
      expect(rows.map((row) => row[0])).not.toContain('Equipment');
      expect(rows.map((row) => row[0])).not.toContain('Description');
    });

    it('is not found, with no call, for a site or number that cannot name a quote', async () => {
      for (const [site, number] of [['main', '12345678'], ['lan', '1234567'], ['lan', 'builder'], ['LAN', '12345678']]) {
        TestBed.resetTestingModule();
        const { root, http, settle } = await setup(site, number);
        await settle();

        expect(root.textContent).toContain('Quote not found');
        http.expectNone(() => true);
      }
    });

    it('is not found for a 404', async () => {
      const { http, root, settle } = await setup();
      http.expectOne(URL('lan', '12345678')).flush(problem(404), { status: 404, statusText: 'Not Found' });
      await settle();

      expect(root.textContent).toContain('Quote not found');
    });

    it('says it could not load, with Try again, for a 503, and shows the quote after the retry', async () => {
      const { http, root, settle } = await setup();
      http.expectOne(URL('lan', '12345678')).flush(problem(503), { status: 503, statusText: 'Unavailable' });
      await settle();

      expect(root.querySelector('[role="alert"]')!.textContent).toContain("can't reach its server");
      root.querySelector<HTMLButtonElement>('[role="alert"] button')!.click();
      await settle();
      http.expectOne(URL('lan', '12345678')).flush(detail({ editable: false }));
      await settle();

      expect(root.querySelector('h1')!.textContent).toBe('Jane Smith');
    });

    it('links back to the list the admin came from', async () => {
      const { open, root } = await setup();
      TestBed.inject(QuoteListMemory).params.set({ site: 'lan', status: 'Pending' });
      await open(detail({ editable: false }));

      expect(root.querySelector('.back a')!.getAttribute('href')).toBe('/quotes?site=lan&status=Pending');
    });

    it('lists the appointments booked against it as links to them, newest first as the API sent them', async () => {
      const { open, root } = await setup();
      await open(
        detail({
          editable: false,
          appointments: [
            { id: '0198f3a0-0000-7000-8000-00000000b002', startsAt: '2026-12-02T15:00:00+00:00', status: 'Scheduled' },
            { id: '0198f3a0-0000-7000-8000-00000000b001', startsAt: '2026-11-25T15:00:00+00:00', status: 'Cancelled' },
          ],
        }),
      );

      const links = [...root.querySelectorAll('.appointments a')];
      expect(links.map((a) => a.getAttribute('href'))).toEqual(['/appointments/lan/0198f3a0-0000-7000-8000-00000000b002', '/appointments/lan/0198f3a0-0000-7000-8000-00000000b001']);
      expect(root.querySelector('.appointments')!.textContent).toContain('Scheduled');
      expect(root.querySelector('.appointments')!.textContent).toContain('Cancelled');
    });

    it('says no appointment is booked when there is none', async () => {
      const { open, root } = await setup();
      await open(detail({ editable: false }));

      expect(root.textContent).toContain('No appointment is booked against this quote.');
    });
  });

  describe('the lines and the amounts', () => {
    it('shows the builder, and not the fixed lines, when the API says the quote is editable', async () => {
      const { open, root } = await setup();
      await open(detail());

      expect(root.querySelector('aj-quote-builder')).not.toBeNull();
      expect(root.querySelector('.fixed-note')).toBeNull();
    });

    it('shows the fixed lines and amounts, and says why they cannot be changed, when it is not editable', async () => {
      const { open, root, http } = await setup();
      await open(
        detail({
          status: 'Approved',
          editable: false,
          allowedStatuses: ['Reviewed', 'Rejected', 'Completed'],
          lines: [line({ description: 'Camera install', quantity: 2.5, unitPrice: 50, lineTotal: 125 }), line({ id: 'l2', description: 'Survey', isLabor: true, laborHours: 1.5, quantity: 1.5, unitPrice: 47.33, lineTotal: 71 })],
          subtotal: 196,
          discountPercent: 10,
          total: 176.4,
          deposit: 20,
        }),
      );

      expect(root.querySelector('aj-quote-builder')).toBeNull();
      http.expectNone(BUILDER('lan'));
      expect(root.querySelector('.fixed-note')!.textContent).toBe("This quote is approved, so its lines and price can't be changed.");
      const rows = [...root.querySelectorAll('tbody tr')].map((tr) => tr.textContent!.replace(/\s+/g, ' ').trim());
      expect(rows[0]).toBe('Camera install 2.5$50.00$125.00');
      expect(rows[1]).toContain('Survey (labor)');
      const amounts = root.querySelector('.amounts')!.textContent!;
      expect(amounts).toContain('Subtotal$196.00');
      expect(amounts).toContain('Discount10%');
      expect(amounts).toContain('Total$176.40');
      expect(amounts).toContain('Deposit$20.00');
    });

    it('tags a purchased equipment line and shows what we paid and the fee, for the admin, on a fixed quote', async () => {
      const { open, root } = await setup();
      await open(
        detail({
          status: 'Approved',
          editable: false,
          allowedStatuses: ['Reviewed', 'Rejected', 'Completed'],
          lines: [line({ id: 'e1', catalogItemId: null, description: 'Camera kit', quantity: 1, unitPrice: 440, lineTotal: 440, unitCost: 400, fee: 40 }), line({ id: 'c1' })],
          subtotal: 540,
          total: 540,
        }),
      );

      const rows = [...root.querySelectorAll('tbody tr')].map((tr) => tr.textContent!.replace(/\s+/g, ' ').trim());
      expect(rows[0]).toContain('Camera kit (equipment)');
      expect(rows[0]).toContain('Our cost $400.00 for one, fee $40.00');
      expect(rows[0]).toContain('$440.00');
      // The description and what we paid are one block in one cell (a cell is a flex row on a phone: each child would sit beside the next).
      const cell = root.querySelector('tbody tr td')!;
      expect(cell.children).toHaveLength(1);
      expect(cell.children[0].classList.contains('line-name')).toBe(true);
      expect(cell.querySelector('.cost')!.parentElement).toBe(cell.children[0]);
      expect(rows[1]).not.toContain('equipment');
      expect(rows[1]).not.toContain('Our cost');
    });

    it('says Not priced, never $0.00, for a quote with no lines, and still shows its deposit', async () => {
      const { open, root } = await setup();
      await open(unpriced({ status: 'Rejected', editable: false, allowedStatuses: ['Pending'] }));

      const amounts = root.querySelector('.amounts')!.textContent!;
      expect(amounts).toContain('Subtotal');
      expect(amounts).toContain('Not priced');
      expect(amounts).not.toContain('$0.00');
      expect(amounts).toContain('Deposit$200.00');
      expect(root.textContent).toContain('This quote has no lines, so it has no price.');
    });

    it('takes the API\'s new detail from the builder when it saves', async () => {
      const { open, root, http, settle, fixture } = await setup();
      await open(detail());
      const builderComponent = fixture.debugElement.query((el) => el.name === 'aj-quote-builder');
      const saved = detail({ lines: [line({ id: 'fresh', quantity: 5, lineTotal: 250 })], subtotal: 250, total: 250, updatedAt: NEXT });

      builderComponent.componentInstance.saved.emit(saved);
      await settle();

      expect(root.querySelector<HTMLInputElement>('input[id$="-quantity"]')!.value).toBe('5');
      expect(root.textContent).toContain('Total$250.00');
      answerFiles(http);
      http.expectNone(() => true);
    });

    it('reloads the quote when the builder asks to after a 409', async () => {
      const { open, http, settle, fixture, root } = await setup();
      await open(detail());
      const builderComponent = fixture.debugElement.query((el) => el.name === 'aj-quote-builder');

      builderComponent.componentInstance.stale.emit();
      await settle();

      http.expectOne(URL('lan', '12345678')).flush(detail({ updatedAt: NEXT, status: 'Reviewed' }));
      await settle();
      http.expectOne(BUILDER('lan')).flush(builder());
      await settle();
      expect(root.querySelector('.identity')!.textContent).toContain('Reviewed');
    });
  });

  describe('the status', () => {
    it('offers the current status and exactly the moves the API listed', async () => {
      const { open, options, root } = await setup();
      await open(detail({ allowedStatuses: ['Approved', 'Rejected'] }));

      expect(options()).toEqual(['Pending', 'Approved', 'Rejected']);
      expect(root.querySelector('#detail-status option')!.textContent).toContain('Pending (current)');
      expect(root.querySelector<HTMLButtonElement>('form button[type="submit"]')!.disabled).toBe(true);
    });

    it('has nothing to pick for a completed quote, and says it is final', async () => {
      const { open, root } = await setup();
      await open(detail({ status: 'Completed', editable: false, allowedStatuses: [] }));

      expect(root.querySelector<HTMLSelectElement>('#detail-status')!.disabled).toBe(true);
      expect(root.querySelector('#status-hint')!.textContent).toContain('A completed quote is final');
    });

    it('sends the status and version the admin saw with the pick, and shows the API\'s answer', async () => {
      const { open, pick, save, http, settle, root, $ } = await setup();
      await open(detail());
      await pick('Reviewed');
      expect($<HTMLButtonElement>('form button[type="submit"]').disabled).toBe(false);

      const request = await save();

      expect(request.request.body).toEqual({ expectedStatus: 'Pending', expectedUpdatedAt: UPDATED, status: 'Reviewed' });
      expect($<HTMLButtonElement>('form button[type="submit"]').textContent).toContain('Saving…');
      request.flush(detail({ status: 'Reviewed', updatedAt: NEXT, allowedStatuses: ['Pending', 'Approved', 'Rejected', 'Completed'] }));
      await settle();

      expect(root.querySelector('.identity')!.textContent).toContain('Reviewed');
      expect(root.querySelector('.confirm')!.textContent).toBe('Saved: moved from Pending to Reviewed.');
      expect(root.querySelector<HTMLSelectElement>('#detail-status')!.value).toBe('Reviewed');
      expect($<HTMLButtonElement>('form button[type="submit"]').disabled).toBe(true);
    });

    it('hides the builder and shows the fixed lines once the quote is approved', async () => {
      const { open, pick, save, settle, root, http } = await setup();
      await open(detail({ status: 'Reviewed', allowedStatuses: ['Pending', 'Approved', 'Rejected', 'Completed'] }));
      await pick('Approved');

      const request = await save();
      request.flush(detail({ status: 'Approved', editable: false, updatedAt: NEXT, allowedStatuses: ['Reviewed', 'Rejected', 'Completed'] }));
      await settle();

      expect(root.querySelector('aj-quote-builder')).toBeNull();
      expect(root.querySelector('.fixed-note')!.textContent).toContain('This quote is approved');
      answerFiles(http);
      http.expectNone(() => true);
    });

    it('shows the API\'s sentence with a Reload button for a 409, and Reload loads the quote again', async () => {
      const { open, pick, save, settle, root, http } = await setup();
      await open(detail({ allowedStatuses: ['Approved', 'Rejected'] }));
      await pick('Rejected');

      const request = await save();
      request.flush(problem(409, { detail: 'This quote has a booked appointment. Cancel the appointment first.' }), { status: 409, statusText: 'Conflict' });
      await settle();

      expect(root.querySelector('[role="alert"]')!.textContent).toContain('This quote has a booked appointment. Cancel the appointment first.');
      root.querySelector<HTMLButtonElement>('[role="alert"] button')!.click();
      await settle();
      http.expectOne(URL('lan', '12345678')).flush(detail({ updatedAt: NEXT }));
      await settle();
      http.expectOne(BUILDER('lan')).flush(builder());
      await settle();
      expect(root.querySelector('[role="alert"] .notice')).toBeNull();
    });

    it('puts the API\'s message for the status on the select for a 400', async () => {
      const { open, pick, save, settle, root } = await setup();
      await open(detail());
      await pick('Reviewed');

      const request = await save();
      request.flush(problem(400, { errors: { status: ['Choose a status from the list.'] } }), { status: 400, statusText: 'Bad Request' });
      await settle();

      expect(root.querySelector('#status-error')!.textContent).toContain('Choose a status from the list.');
      expect(root.querySelector('#detail-status')!.getAttribute('aria-invalid')).toBe('true');
      expect(root.querySelector('.notice h2')!.textContent).toBe('1 problem to fix');
    });

    it('says it could not save, and keeps the pick, when the API cannot be reached', async () => {
      const { open, pick, save, settle, root } = await setup();
      await open(detail());
      await pick('Reviewed');

      const request = await save();
      request.flush(problem(503), { status: 503, statusText: 'Unavailable' });
      await settle();

      expect(root.querySelector('[role="alert"]')!.textContent).toContain("can't reach its server");
      expect(root.querySelector<HTMLSelectElement>('#detail-status')!.value).toBe('Reviewed');
    });

    it('is not found when the API says the quote is gone as it is saved', async () => {
      const { open, pick, save, settle, root } = await setup();
      await open(detail());
      await pick('Reviewed');

      const request = await save();
      request.flush(problem(404), { status: 404, statusText: 'Not Found' });
      await settle();

      expect(root.textContent).toContain('Quote not found');
    });
  });

  describe('the invoice panel', () => {
    const MAKE = (site = 'lan', number = '12345678') => `/api/admin/${site}/quotes/${number}/invoice`;
    const approved = (overrides: object = {}) => detail({ status: 'Approved', editable: false, allowedStatuses: ['Reviewed', 'Rejected', 'Completed'], canInvoice: true, ...overrides });
    const panel = (root: HTMLElement) => root.querySelector('section[aria-labelledby="invoice-title"]')!;

    it('offers Create invoice when the API says one may be made, and says nothing is sent to the customer', async () => {
      const { open, root } = await setup();
      await open(approved());

      expect(panel(root).querySelector('button')!.textContent!.trim()).toBe('Create invoice');
      expect(panel(root).textContent).toContain('Nothing is sent to the customer.');
    });

    it('sends the status and version of the quote it saw, and goes to the invoice the API made', async () => {
      const navigate = vi.fn().mockResolvedValue(true);
      const { open, root, http, settle } = await setup();
      vi.spyOn(TestBed.inject(Router), 'navigate').mockImplementation(navigate);
      await open(approved());

      panel(root).querySelector<HTMLButtonElement>('button')!.click();
      await settle();
      const request = http.expectOne({ method: 'POST', url: MAKE() });
      expect(request.request.body).toEqual({ expectedStatus: 'Approved', expectedUpdatedAt: UPDATED });
      request.flush(
        {
          site: 'lan', invoiceNumber: 'INV-2026-0007', quoteNumber: '12345678', status: 'Draft',
          customer: { name: 'Jane Smith', email: 'jane@example.test', phone: null },
          lines: [], subtotal: 100, discountPercent: 0, total: 100, paid: 0, balance: 100, issuedOn: null, dueOn: null, notes: null,
          payments: [], allowedStatuses: ['Sent', 'Cancelled'], canRecordPayment: false, canEditDueDate: true, pastDue: false,
          createdAt: '2026-11-23T12:00:00+00:00', updatedAt: '2026-11-23T12:00:00+00:00',
        },
        { status: 201, statusText: 'Created' },
      );
      await settle();

      expect(navigate).toHaveBeenCalledWith(['/invoices', 'lan', 'INV-2026-0007']);
    });

    it('is not sent twice by a second press while the first is out', async () => {
      const { open, root, http, settle } = await setup();
      vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
      await open(approved());
      const button = panel(root).querySelector<HTMLButtonElement>('button')!;
      button.click();
      button.click();
      await settle();

      http.expectOne({ method: 'POST', url: MAKE() }).flush(problem(500), { status: 500, statusText: 'Server Error' });
    });

    it('says the API\'s sentence for a 409, with Reload this quote, which loads the quote again', async () => {
      const { open, root, http, settle } = await setup();
      await open(approved());
      panel(root).querySelector<HTMLButtonElement>('button')!.click();
      await settle();

      http.expectOne({ method: 'POST', url: MAKE() }).flush(problem(409, { detail: 'This quote already has invoice INV-2026-0003.' }), { status: 409, statusText: 'Conflict' });
      await settle();

      expect(panel(root).querySelector('.notice')!.textContent).toContain('This quote already has invoice INV-2026-0003.');
      const reload = [...panel(root).querySelectorAll<HTMLButtonElement>('.notice button')].find((b) => b.textContent!.includes('Reload this quote'))!;
      reload.click();
      await settle();
      http.expectOne(URL('lan', '12345678')).flush(approved({ canInvoice: false, invoice: { invoiceNumber: 'INV-2026-0003', status: 'Sent' } }));
      await settle();

      expect(panel(root).querySelector('a')!.getAttribute('href')).toBe('/invoices/lan/INV-2026-0003');
      expect(panel(root).querySelector('.notice')).toBeNull();
    });

    it('shows the live invoice as a link with its status in words, and no Create invoice button', async () => {
      const { open, root } = await setup();
      await open(approved({ canInvoice: false, invoice: { invoiceNumber: 'INV-2026-0003', status: 'Overdue' } }));

      expect(panel(root).querySelector('a')!.getAttribute('href')).toBe('/invoices/lan/INV-2026-0003');
      expect(panel(root).textContent).toContain('Overdue');
      expect(panel(root).querySelector('button')).toBeNull();
    });

    it('offers exactly the moves the API listed for a quote with an invoice', async () => {
      const { open, options } = await setup();
      await open(approved({ canInvoice: false, allowedStatuses: ['Completed'], invoice: { invoiceNumber: 'INV-2026-0003', status: 'Draft' } }));

      expect(options()).toEqual(['Approved', 'Completed']);
    });

    it('says why there is no invoice for an approved quote that has no price', async () => {
      const { open, root } = await setup();
      await open(unpriced({ status: 'Approved', editable: false, allowedStatuses: ['Reviewed', 'Rejected', 'Completed'], canInvoice: false }));

      expect(panel(root).querySelector('button')).toBeNull();
      expect(panel(root).textContent).toContain('no price yet');
    });

    it('says an invoice can be made once the quote is approved, before it is', async () => {
      const { open, root } = await setup();
      await open(detail({ editable: false }));

      expect(panel(root).querySelector('button')).toBeNull();
      expect(panel(root).textContent).toContain('once the customer has approved the quote');
    });
  });
});
