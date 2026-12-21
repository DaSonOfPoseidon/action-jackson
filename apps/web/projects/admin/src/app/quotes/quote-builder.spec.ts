import { withInterceptors } from '@angular/common/http';
import { HttpTestingController, type TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { provideSite } from '@aj/shared';
import { adminUnauthorizedInterceptor } from '../session/unauthorized.interceptor';
import { CAMERA, DOORBELL, PANEL, UPDATED, builder, calculation, detail, line, problem, unpriced } from './quote-fixtures';
import { CALCULATE_DELAY, QuoteBuilder } from './quote-builder';
import { type BuilderInfo, type QuoteDetail } from './quote-models';

const turn = (ms = 0) => new Promise((resolve) => setTimeout(resolve, ms));
const BUILDER = '/api/admin/lan/quotes/builder';
const CALCULATE = '/api/admin/lan/quotes/12345678/calculate';
const LINES = '/api/admin/lan/quotes/12345678/lines';
const NEXT = '2026-11-21T10:00:00+00:00';

// The builder for a quote, with the catalog answered. `delay` is how long it waits after a change before asking for the price.
async function setup(quote: QuoteDetail = detail(), info: BuilderInfo = builder(), delay = 0) {
  TestBed.configureTestingModule({
    providers: [
      provideSite('admin', withInterceptors([adminUnauthorizedInterceptor])),
      provideHttpClientTesting(),
      provideRouter([]),
      { provide: CALCULATE_DELAY, useValue: delay },
    ],
  });
  const http = TestBed.inject(HttpTestingController);
  const fixture = TestBed.createComponent(QuoteBuilder);
  fixture.componentRef.setInput('detail', quote);
  const saved: QuoteDetail[] = [];
  let stale = 0;
  fixture.componentInstance.saved.subscribe((value) => saved.push(value));
  fixture.componentInstance.stale.subscribe(() => stale++);
  document.body.appendChild(fixture.nativeElement);
  await fixture.whenStable();
  const root = fixture.nativeElement as HTMLElement;
  // Twice: the first lets the page react to what changed (and start its timer), the second lets that timer and its call through.
  const settle = async () => {
    for (let pass = 0; pass < 2; pass++) {
      await turn();
      await fixture.whenStable();
    }
  };
  const $ = <T extends HTMLElement>(selector: string) => root.querySelector<T>(selector)!;
  const rows = () => [...root.querySelectorAll<HTMLElement>('li.line')];
  const fill = async (element: HTMLElement, value: string, event: 'input' | 'change' = 'input') => {
    (element as HTMLInputElement).value = value;
    element.dispatchEvent(new Event(event, { bubbles: true }));
    await settle();
  };
  const quantity = (i: number) => rows()[i].querySelector<HTMLInputElement>('input[id$="-quantity"]')!;
  const hours = (i: number) => rows()[i].querySelector<HTMLInputElement>('input[id$="-hours"]')!;
  const description = (i: number) => rows()[i].querySelector<HTMLInputElement>('input[id$="-description"]')!;
  const item = (i: number) => rows()[i].querySelector<HTMLSelectElement>('select')!;
  const button = (text: string) => [...root.querySelectorAll<HTMLButtonElement>('button')].find((b) => b.textContent!.trim() === text)!;
  const label = (selector: string) => $(selector).textContent!.replace(/\s+/g, ' ').trim();
  const open = async () => {
    http.expectOne(BUILDER).flush(info);
    await settle();
  };
  const priced = async (request: TestRequest, body: object = calculation()) => {
    request.flush(body);
    await settle();
  };
  const totals = () => label('.totals');
  return { fixture, root, http, saved, stale: () => stale, settle, $, rows, fill, quantity, hours, description, item, button, label, open, priced, totals };
}

describe('QuoteBuilder', () => {
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  describe('when it opens', () => {
    it('asks for the catalog of the quote\'s site, and shows the stored lines as they are, with the saved amounts and no price asked for', async () => {
      const { open, rows, quantity, item, totals, button, http, root } = await setup(detail({ lines: [line({ quantity: 2 })], subtotal: 100, total: 100, deposit: 20 }));
      expect(root.textContent).toContain('Loading the catalog…');
      await open();

      expect(rows()).toHaveLength(1);
      expect(item(0).value).toBe(CAMERA);
      expect(quantity(0).value).toBe('2');
      expect(totals()).toContain('Subtotal$100.00');
      expect(totals()).toContain('Total$100.00');
      expect(totals()).toContain('Deposit$20.00');
      expect(totals()).toContain('These are the saved amounts.');
      expect(button('Save lines and price').disabled).toBe(true);
      http.expectNone(CALCULATE);
    });

    it('says a quote with no lines is not priced, and shows its deposit, never a $0.00 price', async () => {
      const { open, root, totals } = await setup(unpriced());
      await open();

      expect(root.textContent).toContain('This quote has no lines yet, so it has no price.');
      expect(totals()).toContain('not priced yet: the total is not a price');
      expect(totals()).toContain('Deposit$200.00');
      expect(root.textContent).toContain('There are no lines on this quote.');
    });

    it('shows Not priced for the subtotal and the total of a quote with no lines, and still the deposit, never $0.00', async () => {
      const { open, totals } = await setup(unpriced());
      await open();

      expect(totals()).toContain('SubtotalNot priced');
      expect(totals()).toContain('TotalNot priced');
      expect(totals()).toContain('Deposit$200.00');
      expect(totals()).not.toContain('$0.00');
    });

    it('starts a stored line whose item can no longer be chosen with no item, says what it was, and asks for no price until it is fixed', async () => {
      const { open, item, root, http, fill, button, settle } = await setup(detail({ lines: [line({ catalogItemId: 'gone-item', description: 'Old camera' })] }));
      await open();

      expect(item(0).value).toBe('');
      expect(root.textContent).toContain('This line was "Old camera", which can\'t be chosen any more.');
      http.expectNone(CALCULATE);

      // Any change asks for a price only once every line is finished.
      await fill(root.querySelector('#builder-discount')!, '5');
      http.expectNone(CALCULATE);
      expect(root.textContent).toContain('Finish every line and the discount to see the price.');

      await fill(item(0), CAMERA, 'change');
      const request = http.expectOne(CALCULATE);
      expect(request.request.body).toEqual({ discountPercent: 5, lines: [{ catalogItemId: CAMERA, quantity: 2 }] });
      request.flush(calculation());
      await settle();
      expect(button('Save lines and price').disabled).toBe(false);
      expect(root.textContent).not.toContain('which can\'t be chosen any more');
    });

    it('says the catalog could not be loaded, with Try again, when the API fails', async () => {
      const { http, settle, root } = await setup();
      http.expectOne(BUILDER).flush(problem(503), { status: 503, statusText: 'Unavailable' });
      await settle();

      expect(root.querySelector('[role="alert"]')!.textContent).toContain("can't reach its server");
      root.querySelector<HTMLButtonElement>('[role="alert"] button')!.click();
      await settle();
      http.expectOne(BUILDER).flush(builder());
      await settle();

      expect(root.querySelectorAll('li.line')).toHaveLength(1);
    });
  });

  describe('the price', () => {
    it('is asked for after a change, with the lines in order and the discount, and the answer is what the page shows', async () => {
      const { open, fill, quantity, http, priced, totals, root, rows } = await setup();
      await open();

      await fill(quantity(0), '3');
      const request = http.expectOne(CALCULATE);
      expect(request.request.method).toBe('POST');
      expect(request.request.body).toEqual({ discountPercent: 0, lines: [{ catalogItemId: CAMERA, quantity: 3 }] });
      expect(root.textContent).toContain('Working out the price…');
      expect(totals()).not.toContain('$');
      await priced(
        request,
        calculation({ lines: [{ catalogItemId: CAMERA, description: 'Camera install', quantity: 3, unitPrice: 50, lineTotal: 150, isLabor: false, laborHours: null, unitCost: null, fee: null }], subtotal: 150, total: 150, deposit: 20 }),
      );

      expect(totals()).toContain('Total$150.00');
      expect(totals()).toContain('Deposit$20.00');
      expect(rows()[0].querySelector('.amount')!.textContent).toBe('3 at $50.00 = $150.00');
    });

    it('is asked for once after the last change of a run of changes, 500 ms later', async () => {
      const timeout = vi.spyOn(globalThis, 'setTimeout');
      // The default delay, not the test's.
      TestBed.configureTestingModule({
        providers: [provideSite('admin', withInterceptors([adminUnauthorizedInterceptor])), provideHttpClientTesting(), provideRouter([])],
      });
      const http = TestBed.inject(HttpTestingController);
      const fixture = TestBed.createComponent(QuoteBuilder);
      fixture.componentRef.setInput('detail', detail());
      document.body.appendChild(fixture.nativeElement);
      await fixture.whenStable();
      http.expectOne(BUILDER).flush(builder());
      await turn();
      await fixture.whenStable();
      await turn();
      await fixture.whenStable();
      const input = fixture.nativeElement.querySelector('input[id$="-quantity"]') as HTMLInputElement;
      input.value = '3';
      input.dispatchEvent(new Event('input', { bubbles: true }));
      await fixture.whenStable();
      input.value = '4';
      input.dispatchEvent(new Event('input', { bubbles: true }));
      await fixture.whenStable();

      expect(timeout.mock.calls.filter(([, delay]) => delay === 500).length).toBeGreaterThanOrEqual(1);
      // Nothing has been asked for yet: the delay has not passed.
      http.expectNone(CALCULATE);
      timeout.mockRestore();
    });

    it('is asked for once for changes made before the delay passes', async () => {
      const { open, quantity, http, priced, settle, fixture } = await setup(detail(), builder(), 40);
      await open();
      const input = quantity(0);
      input.value = '3';
      input.dispatchEvent(new Event('input', { bubbles: true }));
      await fixture.whenStable();
      input.value = '4';
      input.dispatchEvent(new Event('input', { bubbles: true }));
      await fixture.whenStable();
      http.expectNone(CALCULATE);
      await turn(80);
      await settle();

      const request = http.expectOne(CALCULATE);
      expect(request.request.body.lines[0].quantity).toBe(4);
      await priced(request);
    });

    it('drops an answer for older inputs, even when it comes last', async () => {
      const { open, fill, quantity, http, priced, totals } = await setup();
      await open();
      await fill(quantity(0), '3');
      const older = http.expectOne(CALCULATE);
      await fill(quantity(0), '5');
      const newer = http.expectOne(CALCULATE);
      expect(newer.request.body.lines[0].quantity).toBe(5);

      await priced(newer, calculation({ subtotal: 250, total: 250 }));
      await priced(older, calculation({ subtotal: 100, total: 100 }));

      expect(totals()).toContain('Total$250.00');
      expect(totals()).not.toContain('$100.00');
    });

    it('does not show an answer for older inputs while the newer ones are waited for', async () => {
      const { open, fill, quantity, http, priced, totals } = await setup();
      await open();
      await fill(quantity(0), '3');
      const older = http.expectOne(CALCULATE);
      await fill(quantity(0), '5');
      const newer = http.expectOne(CALCULATE);

      await priced(older, calculation({ total: 100 }));

      expect(totals()).not.toContain('$');
      expect(totals()).toContain('Working out the price…');
      await priced(newer, calculation({ total: 250 }));
      expect(totals()).toContain('Total$250.00');
    });

    it('takes the answer away the moment the inputs change, and never shows $0.00 in its place', async () => {
      const { open, fill, quantity, http, priced, totals, button } = await setup();
      await open();
      await fill(quantity(0), '3');
      await priced(http.expectOne(CALCULATE), calculation({ total: 100 }));
      expect(totals()).toContain('Total$100.00');
      expect(button('Save lines and price').disabled).toBe(false);

      await fill(quantity(0), '4');

      expect(totals()).not.toContain('$');
      expect(button('Save lines and price').disabled).toBe(true);
      await priced(http.expectOne(CALCULATE), calculation({ total: 200 }));
    });

    it('says it cannot tell, with Try again, when the API cannot be reached, and asks again on Try again', async () => {
      const { open, fill, quantity, http, priced, totals, root, settle, button } = await setup();
      await open();
      await fill(quantity(0), '3');
      http.expectOne(CALCULATE).flush(problem(503), { status: 503, statusText: 'Unavailable' });
      await settle();

      expect(totals()).toContain("can't reach its server");
      expect(totals()).not.toContain('$');
      expect(button('Save lines and price').disabled).toBe(true);
      root.querySelector<HTMLButtonElement>('.totals button')!.click();
      await settle();
      await priced(http.expectOne(CALCULATE), calculation({ total: 100 }));

      expect(totals()).toContain('Total$100.00');
    });

    it('says what the API said for a 429, and for a failure', async () => {
      const { open, fill, quantity, http, totals, settle } = await setup();
      await open();
      await fill(quantity(0), '3');
      http.expectOne(CALCULATE).flush(problem(429, { detail: 'Too many requests just now.' }), { status: 429, statusText: 'Too Many', headers: { 'Retry-After': '120' } });
      await settle();
      expect(totals()).toContain('Too many requests just now.');
      expect(totals()).toContain('try again in 2 minutes');

      await fill(quantity(0), '4');
      http.expectOne(CALCULATE).flush(problem(500), { status: 500, statusText: 'Server Error' });
      await settle();
      expect(totals()).toContain('The price could not be worked out. Try again.');
    });

    it('is not asked for while a line is not finished or a number is not a number, and says so', async () => {
      const { open, fill, quantity, http, button, root, settle, rows } = await setup();
      await open();

      button('Add a catalog line').click();
      await settle();
      http.expectNone(CALCULATE);
      expect(root.textContent).toContain('Finish every line and the discount to see the price.');

      await fill(quantity(0), 'two');
      http.expectNone(CALCULATE);
      expect(rows()[0].textContent).toContain('Enter a number, such as 2 or 1.5.');
      expect(quantity(0).getAttribute('aria-invalid')).toBe('true');
      await fill(quantity(0), '2');
      http.expectNone(CALCULATE);
      await fill(rows()[1].querySelector('select')!, DOORBELL, 'change');
      const request = http.expectOne((r) => r.url === CALCULATE);
      request.flush(calculation());
    });

    it('treats a blank or non-numeric discount as unfinished, with a message', async () => {
      const { open, fill, root, http } = await setup();
      await open();

      await fill(root.querySelector('#builder-discount')!, '');
      expect(root.textContent).toContain('Enter a number from 0 to 100.');
      await fill(root.querySelector('#builder-discount')!, '10%');
      expect(root.textContent).toContain('Enter a number from 0 to 100.');
      http.expectNone(CALCULATE);
    });
  });

  describe('the lines', () => {
    it('adds a catalog line with a select of the catalog items, and shows the item\'s price from the API', async () => {
      const { open, button, settle, rows, root } = await setup();
      await open();

      button('Add a catalog line').click();
      await settle();

      expect(rows()).toHaveLength(2);
      const options = [...rows()[1].querySelectorAll('option')].map((o) => o.textContent!.trim());
      expect(options).toEqual([
        'Choose an item',
        'Camera install ($50.00 per camera)',
        'Doorbell install ($50.00 per doorbell)',
        'Media panel install ($100.00 per panel)',
      ]);
      expect(root.textContent).toContain('Line 2: Catalog item');
    });

    it('adds a labor line, says the hourly rate the API gave, and asks for the price with the labor in the body', async () => {
      const { open, button, settle, fill, rows, description, hours, http, root, priced } = await setup(unpriced());
      await open();

      button('Add a labor line').click();
      await settle();
      expect(rows()[0].textContent).toContain('Labor is charged at $50.00 an hour.');
      expect(root.querySelector('#builder-title')).not.toBeNull();
      await fill(hours(0), '2.5');
      http.expectNone(CALCULATE);
      await fill(description(0), '  Run the cable  ');

      const request = http.expectOne(CALCULATE);
      expect(request.request.body).toEqual({ discountPercent: 0, lines: [{ labor: { description: 'Run the cable', hours: 2.5 } }] });
      await priced(request, calculation({ lines: [{ catalogItemId: null, description: 'Run the cable', quantity: 2.5, unitPrice: 50, lineTotal: 125, isLabor: true, laborHours: 2.5, unitCost: null, fee: null }], subtotal: 125, total: 125 }));
      expect(rows()[0].querySelector('.amount')!.textContent).toBe('2.5 at $50.00 = $125.00');
    });

    it('adds purchased equipment, asks for the price with its description, whole quantity and cost, and shows the price, our cost and the fee', async () => {
      const { open, button, settle, fill, rows, description, quantity, http, root, priced } = await setup(unpriced());
      await open();

      button('Add purchased equipment').click();
      await settle();
      expect(rows()[0].textContent).toContain('Line 1: Purchased equipment');
      // The percent is the API's, said in the hint, and the customer is told to see one price.
      expect(rows()[0].textContent).toContain("The customer's price includes our 10% acquisition and stocking fee.");
      const cost = rows()[0].querySelector<HTMLInputElement>('input[id$="-cost"]')!;
      expect(rows()[0].querySelector('label[for="' + cost.id + '"]')!.textContent).toBe('Our cost for one');
      await fill(description(0), '  Camera kit  ');
      await fill(quantity(0), '1');
      http.expectNone(CALCULATE);
      await fill(cost, '400');

      const request = http.expectOne(CALCULATE);
      expect(request.request.body).toEqual({ discountPercent: 0, lines: [{ equipment: { description: 'Camera kit', quantity: 1, unitCost: 400 } }] });
      await priced(
        request,
        calculation({
          lines: [{ catalogItemId: null, description: 'Camera kit', quantity: 1, unitPrice: 440, lineTotal: 440, isLabor: false, laborHours: null, unitCost: 400, fee: 40 }],
          subtotal: 440,
          total: 440,
          deposit: 20,
        }),
      );
      expect(rows()[0].querySelector('.amount')!.textContent).toBe('1 at $440.00 = $440.00');
      expect(rows()[0].textContent).toContain('Our cost $400.00 for one, fee $40.00');
      expect(root.querySelector('.totals')!.textContent).toContain('Total$440.00');
    });

    it('does not ask for a price while the equipment quantity is not whole, and says so', async () => {
      const { open, button, settle, fill, rows, description, quantity, http } = await setup(unpriced());
      await open();
      button('Add purchased equipment').click();
      await settle();
      const cost = rows()[0].querySelector<HTMLInputElement>('input[id$="-cost"]')!;
      await fill(description(0), 'Camera kit');
      await fill(quantity(0), '1.5');
      await fill(cost, '400');

      http.expectNone(CALCULATE);
      expect(rows()[0].textContent).toContain('Enter a whole number, such as 2.');
      expect(quantity(0).getAttribute('aria-invalid')).toBe('true');
    });

    it('offers no equipment line when the API gives no fee percent (a site without them)', async () => {
      const { open, root } = await setup(detail(), builder({ equipmentFeePercent: null }));
      await open();

      expect([...root.querySelectorAll('button')].some((b) => b.textContent!.includes('purchased equipment'))).toBe(false);
    });

    it('loads a saved equipment line as equipment with its cost, and sends it back with the cost when it is changed', async () => {
      const saved = detail({
        lines: [line({ id: 'e1', catalogItemId: null, description: 'Camera kit', quantity: 4, unitPrice: 110, lineTotal: 440, unitCost: 100, fee: 40 })],
        subtotal: 440,
        total: 440,
      });
      const { open, rows, description, quantity, http, fill } = await setup(saved);
      await open();

      expect(rows()[0].textContent).toContain('Line 1: Purchased equipment');
      expect(description(0).value).toBe('Camera kit');
      expect(quantity(0).value).toBe('4');
      expect(rows()[0].querySelector<HTMLInputElement>('input[id$="-cost"]')!.value).toBe('100');
      expect(rows()[0].textContent).toContain('Our cost $100.00 for one, fee $40.00');

      await fill(quantity(0), '5');
      expect(http.expectOne(CALCULATE).request.body).toEqual({
        discountPercent: 0,
        lines: [{ equipment: { description: 'Camera kit', quantity: 5, unitCost: 100 } }],
      });
    });

    it('loads a line with no item and no cost as a catalog line whose item is gone, not as equipment', async () => {
      const gone = detail({ lines: [line({ id: 'g1', catalogItemId: null, description: 'Gone item', quantity: 1, unitPrice: 10, lineTotal: 10 })], subtotal: 10, total: 10 });
      const { open, rows } = await setup(gone);
      await open();

      expect(rows()[0].textContent).toContain('Line 1: Catalog item');
      expect(rows()[0].textContent).toContain('This line was "Gone item"');
    });

    it('moves and removes an equipment line like any other, and keeps its cost with it', async () => {
      const saved = detail({
        lines: [line({ id: 'c1' }), line({ id: 'e1', catalogItemId: null, description: 'Camera kit', quantity: 1, unitPrice: 440, lineTotal: 440, unitCost: 400, fee: 40 })],
        subtotal: 540,
        total: 540,
      });
      const { open, rows, settle, root, http } = await setup(saved);
      await open();

      [...rows()[1].querySelectorAll<HTMLButtonElement>('button')].find((b) => b.textContent === 'Up')!.click();
      await settle();
      expect(rows()[0].textContent).toContain('Purchased equipment');
      expect(rows()[0].querySelector<HTMLInputElement>('input[id$="-cost"]')!.value).toBe('400');
      expect(rows()[1].textContent).toContain('Catalog item');

      [...rows()[0].querySelectorAll<HTMLButtonElement>('button')].find((b) => b.textContent === 'Remove')!.click();
      await settle();
      expect(rows()).toHaveLength(1);
      expect(root.textContent).not.toContain('Purchased equipment');
      for (const request of http.match(CALCULATE)) {
        request.flush(calculation());
      }
    });

    it('shows a 400 about an equipment field next to that field, and links it from the summary', async () => {
      const { open, button, settle, fill, rows, description, quantity, http, priced, root } = await setup(unpriced());
      await open();
      button('Add purchased equipment').click();
      await settle();
      const cost = rows()[0].querySelector<HTMLInputElement>('input[id$="-cost"]')!;
      await fill(description(0), 'Kit');
      await fill(quantity(0), '1');
      await fill(cost, '0');
      await priced(http.expectOne(CALCULATE), calculation());
      button('Save lines and price').click();
      await settle();

      http.expectOne(LINES).flush(problem(400, { errors: { 'lines[0].equipment.unitCost': ['The cost for one must be over 0.'] } }), { status: 400, statusText: 'Bad Request' });
      await settle();

      expect(rows()[0].textContent).toContain('The cost for one must be over 0.');
      expect(cost.getAttribute('aria-invalid')).toBe('true');
      expect(root.querySelector(`a[href="#${cost.id}"]`)).not.toBeNull();
    });

    it('cannot add a labor line when the site has no labor rate, and says why', async () => {
      const { open, button, root } = await setup(detail(), builder({ laborRate: null }));
      await open();

      expect(button('Add a labor line').disabled).toBe(true);
      expect(root.textContent).toContain('The labor rate is not set for this site, so labor lines can\'t be added.');
      expect(button('Add a catalog line').disabled).toBe(false);
    });

    it('moves a line up or down with buttons, removes one, and asks for the price in the new order', async () => {
      const lines = [line({ id: 'a', catalogItemId: CAMERA, quantity: 1 }), line({ id: 'b', catalogItemId: DOORBELL, quantity: 2 })];
      const { open, root, settle, http, priced, item, rows } = await setup(detail({ lines }));
      await open();

      root.querySelector<HTMLButtonElement>('button[aria-label="Move line 2 up"]')!.click();
      await settle();
      const reordered = http.expectOne(CALCULATE);
      expect(reordered.request.body.lines).toEqual([{ catalogItemId: DOORBELL, quantity: 2 }, { catalogItemId: CAMERA, quantity: 1 }]);
      await priced(reordered);
      expect([item(0).value, item(1).value]).toEqual([DOORBELL, CAMERA]);
      expect(root.querySelector<HTMLButtonElement>('button[aria-label="Move line 1 up"]')!.disabled).toBe(true);
      expect(root.querySelector<HTMLButtonElement>('button[aria-label="Move line 2 down"]')!.disabled).toBe(true);

      root.querySelector<HTMLButtonElement>('button[aria-label="Remove line 1"]')!.click();
      await settle();
      const removed = http.expectOne(CALCULATE);
      expect(removed.request.body.lines).toEqual([{ catalogItemId: CAMERA, quantity: 1 }]);
      await priced(removed);
      expect(rows()).toHaveLength(1);
    });

    it('is back to the saved amounts when the changes are undone', async () => {
      const { open, fill, quantity, http, priced, totals, button, settle } = await setup();
      await open();
      await fill(quantity(0), '3');
      await priced(http.expectOne(CALCULATE), calculation({ total: 150 }));

      await fill(quantity(0), '2');

      expect(totals()).toContain('These are the saved amounts.');
      expect(button('Save lines and price').disabled).toBe(true);
      http.expectNone(CALCULATE);
      await settle();
    });

    it('allows no more than 100 lines', async () => {
      const lines = Array.from({ length: 100 }, (_, i) => line({ id: `l${i}` }));
      const { open, button, root } = await setup(detail({ lines }));
      await open();

      expect(button('Add a catalog line').disabled).toBe(true);
      expect(button('Add a labor line').disabled).toBe(true);
      expect(root.textContent).toContain('A quote has at most 100 lines.');
    });

    it('sends the discount with the lines', async () => {
      const { open, fill, root, http, priced, totals } = await setup();
      await open();

      await fill(root.querySelector('#builder-discount')!, '12.5');
      const request = http.expectOne(CALCULATE);
      expect(request.request.body.discountPercent).toBe(12.5);
      await priced(request, calculation({ discountPercent: 12.5, subtotal: 100, total: 87.5 }));

      expect(totals()).toContain('Discount12.5%');
      expect(totals()).toContain('Total$87.50');
    });
  });

  describe('an empty set of lines', () => {
    it('is not priced either when it is the API\'s answer for what is typed: Not priced, and the deposit', async () => {
      const { open, root, http, priced, totals, settle } = await setup(detail({ lines: [line()], subtotal: 100, total: 100, deposit: 0 }));
      await open();

      root.querySelector<HTMLButtonElement>('[aria-label="Remove line 1"]')!.click();
      await settle();
      await priced(http.expectOne(CALCULATE), calculation({ lines: [], subtotal: 0, total: 0, deposit: 20, priced: false }));

      expect(totals()).toContain('SubtotalNot priced');
      expect(totals()).toContain('TotalNot priced');
      expect(totals()).toContain('Deposit$20.00');
      expect(totals()).not.toContain('$0.00');
      expect(root.textContent).toContain('not priced yet: the total is not a price');
    });
  });

  describe('a media panel the customer already has', () => {
    const existing = () =>
      detail({
        lines: [line({ catalogItemId: PANEL, description: 'Media panel install (existing panel)', quantity: 1, unitPrice: 0, lineTotal: 0, existingPanel: true })],
        subtotal: 0,
        total: 0,
      });
    const mark = (root: HTMLElement) => root.querySelector<HTMLInputElement>('input[type="checkbox"]');

    it('loads a stored panel at no charge with its box ticked, on the same line as its label, and sends it back as one', async () => {
      const { open, root, http, fill, quantity, priced, button, settle } = await setup(existing());
      await open();

      const box = mark(root)!;
      expect(box.checked).toBe(true);
      expect(root.querySelector(`label[for="${box.id}"]`)!.textContent).toContain('already has');
      // The box and its label share one row (one flex container, no wrap).
      expect(box.parentElement).toBe(root.querySelector(`label[for="${box.id}"]`)!.parentElement);
      expect(box.parentElement!.classList.contains('existing-line')).toBe(true);

      await fill(quantity(0), '2');
      const request = http.expectOne(CALCULATE);
      expect(request.request.body).toEqual({ discountPercent: 0, lines: [{ catalogItemId: PANEL, quantity: 2, existingPanel: true }] });
      await priced(request, calculation({ lines: [{ catalogItemId: PANEL, description: 'Media panel install (existing panel)', quantity: 2, unitPrice: 0, lineTotal: 0, isLabor: false, laborHours: null, unitCost: null, fee: null }], subtotal: 0, total: 0 }));
      button('Save lines and price').click();
      await settle();
      expect(http.expectOne(LINES).request.body.lines).toEqual([{ catalogItemId: PANEL, quantity: 2, existingPanel: true }]);
    });

    it('is offered only for an item the API says can be one, and a full-price panel line loads with the box clear', async () => {
      const full = detail({ lines: [line({ catalogItemId: PANEL, description: 'Media panel install', unitPrice: 100, lineTotal: 100 })] });
      const { open, root, item, fill, http, priced } = await setup(full);
      await open();

      expect(mark(root)).not.toBeNull();
      expect(mark(root)!.checked).toBe(false);
      await fill(item(0), CAMERA, 'change');
      expect(mark(root)).toBeNull();
      await priced(http.expectOne(CALCULATE));
    });

    it('asks for the panel at no charge when the box is ticked, and drops the mark when another item is chosen', async () => {
      const { open, root, http, item, fill, priced, settle } = await setup(detail({ lines: [line({ catalogItemId: PANEL, description: 'Media panel install', unitPrice: 100, lineTotal: 100 })] }));
      await open();

      mark(root)!.click();
      await settle();
      const ticked = http.expectOne(CALCULATE);
      expect(ticked.request.body.lines).toEqual([{ catalogItemId: PANEL, quantity: 2, existingPanel: true }]);
      await priced(ticked);

      await fill(item(0), CAMERA, 'change');
      const other = http.expectOne(CALCULATE);
      expect(other.request.body.lines).toEqual([{ catalogItemId: CAMERA, quantity: 2 }]);
      await priced(other);
      await fill(item(0), PANEL, 'change');
      // The panel again, without the mark, is what was saved: nothing to price, and the mark has not come back by itself.
      http.expectNone(CALCULATE);
      expect(mark(root)!.checked).toBe(false);
    });

    it('says why when the API refuses the mark on a line', async () => {
      const { open, root, http, settle, button, priced } = await setup(existing());
      await open();
      mark(root)!.click();
      await settle();
      await priced(http.expectOne(CALCULATE));
      button('Save lines and price').click();
      await settle();

      http.expectOne(LINES).flush(
        problem(400, { errors: { 'lines[0].existingPanel': ['Only a media panel can be marked as one the customer already has.'] } }),
        { status: 400, statusText: 'Bad Request' },
      );
      await settle();

      expect(root.textContent).toContain('Only a media panel can be marked as one the customer already has.');
    });
  });

  describe('saving', () => {
    it('is only possible with the API\'s price for what is typed, and puts the whole set with the status and version it saw', async () => {
      const { open, fill, quantity, http, priced, button, settle, saved, root } = await setup();
      await open();
      await fill(quantity(0), '3');
      await priced(http.expectOne(CALCULATE), calculation({ total: 150 }));

      button('Save lines and price').click();
      await settle();

      const request = http.expectOne(LINES);
      expect(request.request.method).toBe('PUT');
      expect(request.request.body).toEqual({
        expectedStatus: 'Pending',
        expectedUpdatedAt: UPDATED,
        discountPercent: 0,
        lines: [{ catalogItemId: CAMERA, quantity: 3 }],
      });
      expect(button('Saving…').disabled).toBe(true);
      const answer = detail({ lines: [line({ id: 'new', quantity: 3, lineTotal: 150 })], subtotal: 150, total: 150, updatedAt: NEXT });
      request.flush(answer);
      await settle();

      expect(saved).toEqual([answer]);
      expect(root.textContent).toContain('Saved: the lines and the price.');
    });

    it('goes back to the saved lines and amounts of the quote it is given next, and then has nothing to save', async () => {
      const { open, fill, quantity, http, priced, button, settle, fixture, totals, root } = await setup();
      await open();
      await fill(quantity(0), '3');
      await priced(http.expectOne(CALCULATE), calculation({ total: 150 }));
      button('Save lines and price').click();
      await settle();
      const answer = detail({ lines: [line({ id: 'new', quantity: 3, lineTotal: 150 })], subtotal: 150, total: 150, updatedAt: NEXT });
      http.expectOne(LINES).flush(answer);
      await settle();

      fixture.componentRef.setInput('detail', answer);
      await settle();

      expect(quantity(0).value).toBe('3');
      expect(totals()).toContain('Total$150.00');
      expect(totals()).toContain('These are the saved amounts.');
      expect(button('Save lines and price').disabled).toBe(true);
      expect(root.textContent).toContain('Saved: the lines and the price.');
    });

    it('keeps what was typed when someone else changed the quote (409), says the API\'s sentence, and Reload asks the page to reload', async () => {
      const { open, fill, quantity, http, priced, button, settle, root, stale } = await setup();
      await open();
      await fill(quantity(0), '3');
      await priced(http.expectOne(CALCULATE), calculation({ total: 150 }));
      button('Save lines and price').click();
      await settle();

      http.expectOne(LINES).flush(problem(409, { detail: 'This quote changed since you opened it; reload it.' }), { status: 409, statusText: 'Conflict' });
      await settle();

      expect(root.querySelector('[role="alert"]')!.textContent).toContain('This quote changed since you opened it; reload it.');
      expect(quantity(0).value).toBe('3');
      root.querySelector<HTMLButtonElement>('[role="alert"] button')!.click();
      expect(stale()).toBe(1);
    });

    it('puts the API\'s message on the field of the line it is about (400), links it in the summary and keeps the draft', async () => {
      const lines = [line({ id: 'a', catalogItemId: CAMERA }), line({ id: 'b', catalogItemId: DOORBELL, quantity: 1 })];
      const { open, fill, quantity, http, priced, button, settle, root, rows } = await setup(detail({ lines }));
      await open();
      await fill(quantity(1), '1.234');
      await priced(http.expectOne(CALCULATE), calculation());
      button('Save lines and price').click();
      await settle();

      http.expectOne(LINES).flush(problem(400, { errors: { 'lines[1].quantity': ['The quantity must have at most 2 decimals.'] } }), { status: 400, statusText: 'Bad Request' });
      await settle();

      const field = quantity(1);
      expect(rows()[1].textContent).toContain('The quantity must have at most 2 decimals.');
      expect(rows()[0].textContent).not.toContain('at most 2 decimals');
      expect(field.getAttribute('aria-invalid')).toBe('true');
      expect(field.getAttribute('aria-describedby')).toBe(`${field.id}-error`);
      expect(root.querySelector(`#${field.id}-error`)!.textContent).toContain('The quantity must have at most 2 decimals.');
      expect(root.querySelector('.notice h2')!.textContent).toBe('1 problem to fix');
      expect(root.querySelector('.notice a')!.textContent).toContain('Line 2 quantity: The quantity must have at most 2 decimals.');
      expect(field.value).toBe('1.234');
      expect(button('Save lines and price').disabled).toBe(true);
    });

    it('shows a 400 of the calculation on the field it is about, and says the price could not be worked out', async () => {
      const { open, fill, quantity, http, settle, rows, totals, root } = await setup();
      await open();
      await fill(quantity(0), '10000');

      http.expectOne(CALCULATE).flush(problem(400, { errors: { 'lines[0].quantity': ['The quantity must be at most 9999.99.'] } }), { status: 400, statusText: 'Bad Request' });
      await settle();

      expect(rows()[0].textContent).toContain('The quantity must be at most 9999.99.');
      expect(totals()).toContain('The price could not be worked out for these lines.');
      expect(totals()).not.toContain('$');
      // Typing again clears the message and asks again.
      await fill(quantity(0), '9999');
      expect(root.textContent).not.toContain('The quantity must be at most 9999.99.');
      http.expectOne(CALCULATE).flush(calculation());
    });

    it('keeps the draft and says so when the save cannot reach the API, and can be tried again', async () => {
      const { open, fill, quantity, http, priced, button, settle, root } = await setup();
      await open();
      await fill(quantity(0), '3');
      await priced(http.expectOne(CALCULATE), calculation({ total: 150 }));
      button('Save lines and price').click();
      await settle();

      http.expectOne(LINES).flush(problem(503), { status: 503, statusText: 'Unavailable' });
      await settle();

      expect(root.querySelector('[role="alert"]')!.textContent).toContain("can't reach its server");
      expect(quantity(0).value).toBe('3');
      expect(button('Save lines and price').disabled).toBe(false);
    });

    it('cannot be changed while it is being saved', async () => {
      const { open, fill, quantity, http, priced, button, settle, root } = await setup();
      await open();
      await fill(quantity(0), '3');
      await priced(http.expectOne(CALCULATE), calculation({ total: 150 }));
      button('Save lines and price').click();
      await settle();

      expect(root.querySelector<HTMLFieldSetElement>('fieldset')!.disabled).toBe(true);
      http.expectOne(LINES).flush(detail({ updatedAt: NEXT }));
      await settle();
      expect(root.querySelector<HTMLFieldSetElement>('fieldset')!.disabled).toBe(false);
    });
  });

  describe('a new version of the quote', () => {
    it('keeps what the admin typed when only the version changed (a status move), and saves against the new version', async () => {
      const { open, fill, quantity, http, priced, button, settle, fixture } = await setup();
      await open();
      await fill(quantity(0), '3');
      await priced(http.expectOne(CALCULATE), calculation({ total: 150 }));

      fixture.componentRef.setInput('detail', detail({ status: 'Reviewed', updatedAt: NEXT }));
      await settle();

      expect(quantity(0).value).toBe('3');
      http.expectNone(CALCULATE);
      button('Save lines and price').click();
      await settle();
      expect(http.expectOne(LINES).request.body).toMatchObject({ expectedStatus: 'Reviewed', expectedUpdatedAt: NEXT });
    });

    it('goes back to the stored lines when the lines are not the ones it started from (after a reload)', async () => {
      const { open, fill, quantity, fixture, settle, http, priced, totals } = await setup();
      await open();
      await fill(quantity(0), '3');
      await priced(http.expectOne(CALCULATE), calculation({ total: 150 }));

      fixture.componentRef.setInput('detail', detail({ lines: [line({ id: 'someone-elses', quantity: 7, lineTotal: 350 })], subtotal: 350, total: 350, updatedAt: NEXT }));
      await settle();

      expect(quantity(0).value).toBe('7');
      expect(totals()).toContain('Total$350.00');
      http.expectNone(CALCULATE);
    });
  });
});
