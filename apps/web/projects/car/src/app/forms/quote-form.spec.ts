import { provideHttpClient, withFetch } from '@angular/common/http';
import { HttpTestingController, type TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { type ComponentFixture, TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { OFFLINE_COPY, SITE_KEY } from '@aj/shared';
import { CAR_EQUIPMENT, CAR_LIMITS, CAR_QUOTE_KIND, CAR_SERVICES, WE_SUPPLY } from '../data/options';
import { newestVehicleYear } from './form-support';
import { QuoteForm } from './quote-form';

// The form in a browser-like page (jsdom), with the API answered by the test. The page never calls the API by itself.
async function setup() {
  // Only the clock's timers are fake: the price is asked for 500 ms after a change, and no test waits that long in real time.
  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
  TestBed.configureTestingModule({
    providers: [provideHttpClient(withFetch()), provideHttpClientTesting(), provideRouter([]), { provide: SITE_KEY, useValue: 'car' }],
  });
  const fixture = TestBed.createComponent(QuoteForm);
  document.body.appendChild(fixture.nativeElement);
  await fixture.whenStable();
  const http = TestBed.inject(HttpTestingController);
  return { fixture, http, page: new Page(fixture) };
}

class Page {
  constructor(private readonly fixture: ComponentFixture<QuoteForm>) {}

  get root(): HTMLElement {
    return this.fixture.nativeElement as HTMLElement;
  }

  $<T extends HTMLElement = HTMLElement>(selector: string): T {
    const found = this.root.querySelector<T>(selector);
    if (!found) {
      throw new Error(`no element matches ${selector}`);
    }
    return found;
  }

  has(selector: string): boolean {
    return this.root.querySelector(selector) !== null;
  }

  get submitButton(): HTMLButtonElement {
    return this.$<HTMLButtonElement>('button[type="submit"]');
  }

  // A turn of the event loop: the answer of a request reaches the component through promises.
  async settle(): Promise<void> {
    await vi.advanceTimersByTimeAsync(0);
    await this.fixture.whenStable();
  }

  // Moves the fake clock, then lets the component and its promises catch up.
  async tick(ms: number): Promise<void> {
    await vi.advanceTimersByTimeAsync(ms);
    await this.fixture.whenStable();
    await this.settle();
  }

  async type(id: string, value: string): Promise<void> {
    const input = this.$<HTMLInputElement | HTMLTextAreaElement>('#' + id);
    input.value = value;
    input.dispatchEvent(new Event('input', { bubbles: true }));
    await this.settle();
  }

  async click(id: string): Promise<void> {
    this.$<HTMLInputElement>('#' + id).click();
    await this.settle();
  }

  async submit(): Promise<void> {
    this.submitButton.click();
    await this.settle();
  }

  // The vehicle, a service and who supplies the parts: what the price needs.
  async fillPriceable(equipment = 0): Promise<void> {
    await this.type('qf-year', '2019');
    await this.type('qf-make', 'Honda');
    await this.type('qf-model', 'Civic');
    await this.click('qf-service-0');
    await this.click(`qf-equipment-${equipment}`);
  }

  async fillValid(): Promise<void> {
    await this.fillPriceable();
    await this.type('qf-name', 'Ada Lovelace');
    await this.type('qf-email', 'ada@example.com');
  }

  summaryLinks(): string[] {
    return Array.from(this.root.querySelectorAll('.summary a')).map((a) => a.textContent!.replace(/\s+/g, ' ').trim());
  }

  text(selector: string): string {
    return this.$(selector).textContent!.replace(/\s+/g, ' ').trim();
  }
}

const money = (n: number) => new Intl.NumberFormat('en-US', { style: 'currency', currency: 'USD' }).format(n);

const CALCULATED = {
  priced: true,
  lines: [
    { description: 'Head unit', quantity: 1, unitPrice: 299.99, lineTotal: 299.99 },
    { description: 'Labor: Car audio', quantity: 2.5, unitPrice: 50, lineTotal: 125 },
  ],
  subtotal: 424.99,
  total: 424.99,
  deposit: 0,
};
const NOT_PRICED = { priced: false, lines: [], subtotal: null, total: null, deposit: 0 };
const PRICED_CREATED = { quoteNumber: '10203040', kind: 'car-install', priced: true, subtotal: 424.99, total: 424.99, deposit: 0 };
const REQUEST_CREATED = { quoteNumber: '50607080', kind: 'car-install', priced: false, subtotal: null, total: null, deposit: 0 };

function expectCreate(http: HttpTestingController): TestRequest {
  const req = http.expectOne('/api/car/quotes');
  expect(req.request.method).toBe('POST');
  return req;
}

function expectCalculate(http: HttpTestingController): TestRequest {
  const req = http.expectOne('/api/car/quotes/calculate');
  expect(req.request.method).toBe('POST');
  return req;
}

function ok(req: TestRequest, body: object): void {
  req.flush(body, { status: req.request.url.endsWith('calculate') ? 200 : 201, statusText: 'x' });
}

function problem(req: TestRequest, status: number, body: object, headers: Record<string, string> = {}): void {
  req.flush(body, { status, statusText: 'x', headers: { 'content-type': 'application/problem+json', ...headers } });
}

describe('the car quote options', () => {
  it('know the one equipment answer that can be priced at once, and the contract still lists it', () => {
    expect(CAR_EQUIPMENT.map((o) => o.value)).toContain(WE_SUPPLY);
  });
});

describe('the car QuoteForm', () => {
  afterEach(() => {
    TestBed.inject(HttpTestingController).verify();
    document.body.replaceChildren();
    vi.useRealTimers();
  });

  it('lists the services and the equipment answers of the contract, from contracts/car-options.json and nowhere else', async () => {
    const { page } = await setup();
    const texts = (selector: string) => Array.from(page.root.querySelectorAll(selector)).map((e) => e.textContent!.trim());
    expect(texts('input[id^="qf-service-"] + span')).toEqual(CAR_SERVICES.map((o) => o.label));
    expect(texts('input[id^="qf-equipment-"] + span')).toEqual(CAR_EQUIPMENT.map((o) => o.label));
  });

  it('is switched on once the app runs, and makes no request by itself', async () => {
    const { page, http } = await setup();
    expect(page.submitButton.disabled).toBe(false);
    expect(page.root.querySelector('.cf-wait')).toBeNull();
    await page.tick(2000);
    http.expectNone(() => true);
  });

  it('puts every checkbox and radio on the same line as its label', async () => {
    const { page } = await setup();
    const choices = page.root.querySelectorAll('label.cf-choice');
    expect(choices.length).toBe(CAR_SERVICES.length + CAR_EQUIPMENT.length);
    for (const choice of Array.from(choices)) {
      expect(choice.querySelectorAll('input').length).toBe(1);
      expect(choice.querySelector('span')!.textContent!.trim().length).toBeGreaterThan(0);
    }
  });

  it('keeps the trap field out of the tab order and the accessibility tree', async () => {
    const { page } = await setup();
    const trap = page.$('.cf-trap');
    expect(trap.getAttribute('aria-hidden')).toBe('true');
    const input = page.$<HTMLInputElement>('input[name="honeypot"]');
    expect(input.tabIndex).toBe(-1);
    expect(input.closest('.cf-trap')).toBe(trap);
  });

  it('gives the texts their limits from the contract', async () => {
    const { page } = await setup();
    expect(page.$('#qf-make').getAttribute('maxlength')).toBe(String(CAR_LIMITS.make.max));
    expect(page.$('#qf-model').getAttribute('maxlength')).toBe(String(CAR_LIMITS.model.max));
    expect(page.$('#qf-trim').getAttribute('maxlength')).toBe(String(CAR_LIMITS.trim.max));
    expect(page.$('#qf-description').getAttribute('maxlength')).toBe(String(CAR_LIMITS.textLength));
  });

  describe('client checks', () => {
    it('lists what is missing in the order of the page, focuses the summary and sends nothing', async () => {
      const { page, http } = await setup();
      await page.submit();
      expect(page.summaryLinks()).toEqual([
        `Year: Enter a year from ${CAR_LIMITS.vehicleYearMin} to ${newestVehicleYear()}.`,
        'Make: Enter the make.',
        'Model: Enter the model.',
        'Services: Choose at least one service.',
        'Parts: Tell us who supplies the parts.',
        'Name: Enter your name.',
        'Email: Enter your email address.',
      ]);
      expect(document.activeElement).toBe(page.$('.summary'));
      expect(page.text('#qf-name-error')).toBe('Error: Enter your name.');
      expect(page.$('#qf-phone').getAttribute('aria-invalid')).toBeNull();
      http.expectNone(() => true);
    });

    it('checks only the shape of an email', async () => {
      const { page, http } = await setup();
      await page.fillValid();
      await page.type('qf-email', 'not-an-email');
      await page.submit();
      expect(page.summaryLinks()).toEqual(['Email: Enter a valid email address.']);
      http.expectNone(() => true);
    });

    it('focuses the first checkbox from the services link and the first radio from the parts link', async () => {
      const { page } = await setup();
      await page.submit();
      const links = Array.from(page.root.querySelectorAll<HTMLElement>('.summary a'));
      links.find((a) => a.textContent!.startsWith('Services'))!.click();
      expect(document.activeElement).toBe(page.$('#qf-service-0'));
      links.find((a) => a.textContent!.startsWith('Parts'))!.click();
      expect(document.activeElement).toBe(page.$('#qf-equipment-0'));
    });

    it('takes 1 and 4 services', async () => {
      const { page, http } = await setup();
      await page.fillValid();
      await page.tick(500);
      ok(expectCalculate(http), NOT_PRICED);
      await page.settle();
      await page.submit();
      const one = expectCreate(http);
      expect(one.request.body.services).toEqual([CAR_SERVICES[0].value]);
      problem(one, 500, { title: 'x' });
      await page.settle();
      for (let i = 1; i < CAR_SERVICES.length; i += 1) {
        await page.click(`qf-service-${i}`);
      }
      await page.submit();
      const all = expectCreate(http);
      expect(all.request.body.services).toEqual(CAR_SERVICES.map((o) => o.value));
      ok(all, REQUEST_CREATED);
      await page.settle();
      // The form is done: a change that was waiting for its price is not asked for.
      await page.tick(2000);
    });
  });

  describe('a valid quote', () => {
    it('posts what the API takes: trimmed, the year a number, the kind, optional fields left out, services in the contract order, the trap field empty', async () => {
      const { page, http } = await setup();
      await page.type('qf-year', ' 2019 ');
      await page.type('qf-make', ' Honda ');
      await page.type('qf-model', ' Civic ');
      // Clicked in the reverse of the contract's order.
      await page.click('qf-service-2');
      await page.click('qf-service-0');
      await page.click('qf-equipment-1');
      await page.type('qf-name', '  Ada Lovelace ');
      await page.type('qf-email', ' ada@example.com ');
      await page.tick(500);
      ok(expectCalculate(http), NOT_PRICED);
      await page.settle();
      await page.submit();
      const req = expectCreate(http);
      expect(req.request.headers.get('Content-Type')).toBe('application/json');
      expect(JSON.parse(JSON.stringify(req.request.body))).toEqual({
        customer: { name: 'Ada Lovelace', email: 'ada@example.com' },
        kind: CAR_QUOTE_KIND,
        vehicle: { year: 2019, make: 'Honda', model: 'Civic' },
        services: [CAR_SERVICES[0].value, CAR_SERVICES[2].value],
        equipment: CAR_EQUIPMENT[1].value,
        honeypot: '',
      });
      expect(typeof req.request.body.vehicle.year).toBe('number');
      ok(req, REQUEST_CREATED);
      await page.settle();
    });

    it('sends the optional fields when they are filled', async () => {
      const { page, http } = await setup();
      await page.fillValid();
      await page.type('qf-phone', '(573) 555-0100');
      await page.type('qf-trim', 'EX-L');
      await page.type('qf-description', 'A 4-channel amp and two door speakers.');
      await page.tick(500);
      ok(expectCalculate(http), NOT_PRICED);
      await page.settle();
      await page.submit();
      const req = expectCreate(http);
      expect(req.request.body.customer.phone).toBe('(573) 555-0100');
      expect(req.request.body.vehicle.trim).toBe('EX-L');
      expect(req.request.body.description).toBe('A 4-channel amp and two door speakers.');
      ok(req, REQUEST_CREATED);
      await page.settle();
    });

    it('shows the number of a priced quote and its total from the 201, not from the price panel, and says the number is needed to book', async () => {
      const { page, http } = await setup();
      await page.fillValid();
      await page.tick(500);
      // The panel's answer differs from the created quote's on purpose: the confirmation must show the 201's.
      ok(expectCalculate(http), { ...CALCULATED, subtotal: 111, total: 111 });
      await page.settle();
      await page.submit();
      expect(page.text('.sending')).toBe('Sending…');
      expect(page.submitButton.disabled).toBe(true);
      ok(expectCreate(http), PRICED_CREATED);
      await page.settle();
      expect(page.root.querySelector('form')).toBeNull();
      const sent = page.text('.cf-sent');
      expect(sent).toContain('Quote created');
      expect(sent).toContain('10203040');
      expect(sent).toContain('need it to book');
      expect(sent).toContain(`Total ${money(424.99)}`);
      expect(sent).not.toContain(money(111));
      expect(sent).not.toMatch(/within|hours|inbox|email(ed)? (was|has been)|confirmation|check your/i);
      expect(document.activeElement).toBe(page.$('.cf-sent h2'));
    });

    it('links the confirmation to the booking page with the number in the address and the email in the router state, never in the address', async () => {
      const { page, http } = await setup();
      await page.fillValid();
      await page.tick(500);
      ok(expectCalculate(http), CALCULATED);
      await page.settle();
      await page.submit();
      ok(expectCreate(http), PRICED_CREATED);
      await page.settle();
      const link = page.$<HTMLAnchorElement>('.cf-sent a.btn:not(.ghost)');
      expect(link.textContent!.trim()).toBe('Book an appointment');
      expect(link.getAttribute('href')).toBe('/book?quote=10203040');
      expect(link.getAttribute('href')).not.toContain('ada');
      const router = TestBed.inject(Router);
      const navigate = vi.spyOn(router, 'navigateByUrl').mockResolvedValue(true);
      link.click();
      expect(navigate.mock.calls[0][1]).toMatchObject({ state: { email: 'ada@example.com' } });
    });

    it('passes on the email the quote was made with, not one typed while it was being sent', async () => {
      const { page, http } = await setup();
      await page.fillValid();
      await page.tick(500);
      ok(expectCalculate(http), CALCULATED);
      await page.settle();
      await page.submit();
      const create = expectCreate(http);
      expect(create.request.body.customer.email).toBe('ada@example.com');
      await page.type('qf-email', 'someone.else@example.com');
      ok(create, PRICED_CREATED);
      await page.settle();
      const navigate = vi.spyOn(TestBed.inject(Router), 'navigateByUrl').mockResolvedValue(true);
      page.$<HTMLAnchorElement>('.cf-sent a.btn:not(.ghost)').click();
      expect(navigate.mock.calls[0][1]).toMatchObject({ state: { email: 'ada@example.com' } });
    });

    it('offers no link to the booking page when the answer has no number to book with', async () => {
      const { page, http } = await setup();
      await page.fillValid();
      await page.tick(500);
      ok(expectCalculate(http), CALCULATED);
      await page.settle();
      await page.submit();
      ok(expectCreate(http), { kind: 'car-install', priced: false });
      await page.settle();
      expect(page.has('.cf-sent a[href^="/book"]')).toBe(false);
    });

    it('shows a quote that is a request as a request, with its number and no amount', async () => {
      const { page, http } = await setup();
      await page.fillValid();
      await page.tick(500);
      ok(expectCalculate(http), NOT_PRICED);
      await page.settle();
      await page.submit();
      ok(expectCreate(http), REQUEST_CREATED);
      await page.settle();
      const sent = page.text('.cf-sent');
      expect(sent).toContain('50607080');
      expect(sent).toContain('Your quote is a request. We price it, and will follow up.');
      expect(sent).not.toContain('$');
      expect(page.has('.cf-sent .qf-amount')).toBe(false);
    });

    for (const [name, body] of [
      ['an empty answer', {}],
      ['a number that is not eight digits', { quoteNumber: '<b>1</b>' }],
      ['a number that is not text', { quoteNumber: 10203040 }],
      ['no body', null],
      ['a priced quote whose total is text', { quoteNumber: '10203040', priced: true, total: '5', deposit: 0 }],
    ] as const) {
      it(`shows no amount and no invented number for ${name}`, async () => {
        const { page, http } = await setup();
        await page.fillValid();
        await page.tick(500);
        ok(expectCalculate(http), NOT_PRICED);
        await page.settle();
        await page.submit();
        ok(expectCreate(http), body as object);
        await page.settle();
        expect(page.text('.cf-sent')).not.toContain('$');
        if ((body as { quoteNumber?: unknown } | null)?.quoteNumber !== '10203040') {
          expect(page.root.querySelector('.cf-sent strong')).toBeNull();
          expect(page.text('.cf-sent')).toContain('Your quote was created.');
        }
      });
    }

    it('sends once for a double click', async () => {
      const { page, http } = await setup();
      await page.fillValid();
      await page.tick(500);
      ok(expectCalculate(http), NOT_PRICED);
      await page.settle();
      page.submitButton.click();
      page.submitButton.click();
      page.root.querySelector('form')!.dispatchEvent(new Event('submit', { cancelable: true }));
      await page.settle();
      ok(expectCreate(http), REQUEST_CREATED);
      await page.settle();
    });

    it('never lets the browser submit the form itself', async () => {
      const { page } = await setup();
      const event = new Event('submit', { cancelable: true, bubbles: true });
      page.$('form').dispatchEvent(event);
      await page.settle();
      expect(event.defaultPrevented).toBe(true);
      expect(page.$('form').getAttribute('method')).toBe('post');
    });
  });

  describe('the live price', () => {
    it('asks nothing, and says what to do, until the vehicle, a service and the parts are given', async () => {
      const { page, http } = await setup();
      await page.tick(2000);
      expect(page.text('.qf-price')).toContain('Enter your vehicle, choose a service and tell us who supplies the parts to see the price.');
      await page.type('qf-year', '2019');
      await page.type('qf-make', 'Honda');
      await page.type('qf-model', 'Civic');
      await page.click('qf-service-0');
      await page.tick(2000);
      // No equipment answer yet.
      http.expectNone(() => true);
      await page.click('qf-equipment-0');
      await page.tick(500);
      ok(expectCalculate(http), CALCULATED);
      await page.settle();
    });

    it('asks nothing for a year the contract refuses, or a make that is only spaces', async () => {
      const { page, http } = await setup();
      await page.fillPriceable();
      await page.tick(500);
      ok(expectCalculate(http), CALCULATED);
      await page.settle();
      await page.type('qf-year', '1949');
      await page.tick(2000);
      await page.type('qf-year', '2019');
      await page.type('qf-make', '   ');
      await page.tick(2000);
      http.expectNone(() => true);
      expect(page.text('.qf-price')).toContain('Enter your vehicle');
    });

    it('calls calculate once, 500 ms after the last change, with only the vehicle, the services and the equipment', async () => {
      const { page, http } = await setup();
      await page.type('qf-year', '2019');
      await page.type('qf-make', 'Honda');
      await page.type('qf-model', 'Civic');
      await page.type('qf-trim', 'EX');
      await page.click('qf-service-0');
      await page.click('qf-equipment-0');
      await page.tick(400);
      await page.type('qf-trim', 'EX-L');
      await page.tick(400);
      http.expectNone(() => true);
      await page.tick(100);
      const req = expectCalculate(http);
      expect(req.request.body).toEqual({
        vehicle: { year: 2019, make: 'Honda', model: 'Civic', trim: 'EX-L' },
        services: [CAR_SERVICES[0].value],
        equipment: CAR_EQUIPMENT[0].value,
      });
      ok(req, CALCULATED);
      await page.settle();
    });

    it('does not ask again for what the visitor types elsewhere (the name, the phone, the description)', async () => {
      const { page, http } = await setup();
      await page.fillPriceable();
      await page.tick(500);
      ok(expectCalculate(http), CALCULATED);
      await page.settle();
      await page.type('qf-name', 'Ada');
      await page.type('qf-phone', '5735550100');
      await page.type('qf-description', 'More');
      await page.tick(2000);
      http.expectNone(() => true);
    });

    it('lists the lines, subtotal and total exactly as the API returned them, formatted and nothing more', async () => {
      const { page, http } = await setup();
      await page.fillPriceable();
      await page.tick(500);
      ok(expectCalculate(http), { ...CALCULATED, subtotal: 500, total: 424.99 });
      await page.settle();
      const panel = page.text('.qf-price');
      expect(panel).toContain('Head unit');
      expect(panel).toContain(`1 × ${money(299.99)}`);
      expect(panel).toContain(money(299.99));
      expect(panel).toContain(`2.5 × ${money(50)}`);
      expect(panel).toContain(money(125));
      // The page adds nothing: it shows the API's subtotal (not the sum of the lines) and its total.
      expect(page.text('.qf-sum [data-row="subtotal"] dd')).toBe(money(500));
      expect(page.text('.qf-sum [data-row="total"] dd')).toBe(money(424.99));
      expect(page.has('.qf-sum [data-row="deposit"]')).toBe(false);
      expect(page.text('.qf-price-announce')).toBe(`Total ${money(424.99)}.`);
    });

    it('shows a deposit only when the API sends one above 0', async () => {
      const { page, http } = await setup();
      await page.fillPriceable();
      await page.tick(500);
      ok(expectCalculate(http), { ...CALCULATED, deposit: 40 });
      await page.settle();
      expect(page.text('.qf-sum [data-row="deposit"] dd')).toBe(money(40));
    });

    it('says a quote that is not priced is a request, never $0, and says why only for the parts answers', async () => {
      const { page, http } = await setup();
      await page.fillPriceable();
      await page.tick(500);
      ok(expectCalculate(http), NOT_PRICED);
      await page.settle();
      let panel = page.text('.qf-price');
      expect(panel).toContain('This one comes to us as a request, and we price it.');
      expect(panel).not.toContain('$');
      expect(panel).not.toContain('always a request');
      expect(page.has('.qf-sum')).toBe(false);
      expect(page.text('.qf-price-announce')).toContain('request');

      await page.click('qf-equipment-1');
      await page.tick(500);
      ok(expectCalculate(http), NOT_PRICED);
      await page.settle();
      panel = page.text('.qf-price');
      expect(panel).toContain('A quote with your own parts, or with parts you are not sure about, is always a request.');
      expect(panel).not.toContain('$');
    });

    it('drops an answer that arrives after the inputs changed again, and shows only the newest', async () => {
      const { page, http } = await setup();
      await page.fillPriceable();
      await page.tick(500);
      const first = expectCalculate(http);
      await page.type('qf-make', 'Toyota');
      await page.tick(500);
      const second = expectCalculate(http);
      ok(second, { ...CALCULATED, subtotal: 370.35, total: 370.35 });
      await page.settle();
      ok(first, { ...CALCULATED, subtotal: 111, total: 111 });
      await page.settle();
      expect(page.text('.qf-price')).toContain(money(370.35));
      expect(page.text('.qf-price')).not.toContain(money(111));
    });

    it('does not show an older price as current once the inputs changed: it says the price is updating', async () => {
      const { page, http } = await setup();
      await page.fillPriceable();
      await page.tick(500);
      ok(expectCalculate(http), CALCULATED);
      await page.settle();
      expect(page.text('.qf-price')).toContain(money(424.99));
      await page.type('qf-model', 'Accord');
      expect(page.text('.qf-price')).not.toContain(money(424.99));
      expect(page.text('.qf-price')).toContain('Updating the price');
      expect(page.text('.qf-price-announce')).toBe('');
      await page.tick(500);
      ok(expectCalculate(http), NOT_PRICED);
      await page.settle();
      expect(page.text('.qf-price')).toContain('request');
      expect(page.text('.qf-price')).not.toContain(money(424.99));
    });

    it('asks nothing again when the inputs return to the ones already priced', async () => {
      const { page, http } = await setup();
      await page.fillPriceable();
      await page.tick(500);
      ok(expectCalculate(http), CALCULATED);
      await page.settle();
      await page.type('qf-model', 'Accord');
      await page.tick(200);
      await page.type('qf-model', 'Civic');
      await page.tick(2000);
      http.expectNone(() => true);
      expect(page.text('.qf-price')).toContain(money(424.99));
    });

    it('drops the answer of a request that was out when the inputs returned to the ones already priced', async () => {
      const { page, http } = await setup();
      await page.fillPriceable();
      await page.tick(500);
      ok(expectCalculate(http), CALCULATED);
      await page.settle();
      await page.type('qf-model', 'Accord');
      await page.tick(500);
      const pending = expectCalculate(http);
      await page.type('qf-model', 'Civic');
      await page.tick(2000);
      http.expectNone(() => true);
      ok(pending, { ...CALCULATED, subtotal: 600, total: 600 });
      await page.settle();
      expect(page.text('.qf-price')).toContain(money(424.99));
      expect(page.text('.qf-price')).not.toContain(money(600));
      expect(page.text('.qf-price')).not.toContain('Updating the price');
    });

    it('says the price cannot be shown, never $0, for an offline answer, and offers to try again', async () => {
      const { page, http } = await setup();
      await page.fillPriceable();
      await page.tick(500);
      problem(expectCalculate(http), 503, { title: 'Service unavailable' }, { 'retry-after': '30' });
      await page.settle();
      expect(page.text('.qf-price')).toContain("The price can't be shown right now.");
      expect(page.text('.qf-price')).not.toContain('$');
      expect(page.text('.qf-price-announce')).toContain("The price can't be shown right now.");
      page.$('.qf-price-retry').click();
      await page.settle();
      ok(expectCalculate(http), CALCULATED);
      await page.settle();
      expect(page.text('.qf-price')).toContain(money(424.99));
      expect(page.has('.qf-price-retry')).toBe(false);
    });

    describe('an answer the edge wrote from its snapshot', () => {
      const SNAPSHOT = { 'X-Data-As-Of': '2026-11-23T18:00:00.0000000Z' };
      const NOTE = "This answer is from our last update, Monday, November 23, 2026 at 12:00 PM Central Time, because our booking system wasn't answering when we checked.";
      const snapshot = (req: TestRequest, body: object, headers: Record<string, string> = SNAPSHOT): void =>
        req.flush(body, { status: 200, statusText: 'OK', headers });

      it('says a price is from the last update, and when, next to the price', async () => {
        const { page, http } = await setup();
        await page.fillPriceable();
        await page.tick(500);
        snapshot(expectCalculate(http), CALCULATED);
        await page.settle();
        expect(page.text('.qf-price')).toContain(money(424.99));
        expect(page.text('.qf-price-asof')).toBe(NOTE);
        expect(page.text('.qf-price-announce')).toContain(NOTE);
        expect(page.text('.qf-price-asof')).not.toMatch(/saved|queued|email/i);
      });

      it('says the request sentence together with the note (the fresh database has no vehicle prices)', async () => {
        const { page, http } = await setup();
        await page.fillPriceable();
        await page.tick(500);
        snapshot(expectCalculate(http), NOT_PRICED);
        await page.settle();
        expect(page.text('.qf-price')).toContain('This one comes to us as a request, and we price it.');
        expect(page.text('.qf-price-asof')).toBe(NOTE);
        expect(page.text('.qf-price')).not.toContain('$');
      });

      it('says "from our last update" with no time when the header is not the edge\'s form', async () => {
        const { page, http } = await setup();
        await page.fillPriceable();
        await page.tick(500);
        snapshot(expectCalculate(http), CALCULATED, { 'X-Data-As-Of': 'later' });
        await page.settle();
        expect(page.text('.qf-price-asof')).toBe("This answer is from our last update because our booking system wasn't answering when we checked.");
      });

      it('shows no such sentence for the PC\'s own answer', async () => {
        const { page, http } = await setup();
        await page.fillPriceable();
        await page.tick(500);
        ok(expectCalculate(http), CALCULATED);
        await page.settle();
        expect(page.has('.qf-price-asof')).toBe(false);
      });

      it('keeps the note with its own answer: none while the next answer is awaited, none on a live answer, and its own on a snapshot one', async () => {
        const { page, http } = await setup();
        await page.fillPriceable();
        await page.tick(500);
        snapshot(expectCalculate(http), CALCULATED);
        await page.settle();
        expect(page.has('.qf-price-asof')).toBe(true);

        await page.click('qf-equipment-1');
        expect(page.has('.qf-price-asof')).toBe(false);
        await page.tick(500);
        expect(page.has('.qf-price-asof')).toBe(false);
        ok(expectCalculate(http), NOT_PRICED);
        await page.settle();
        expect(page.has('.qf-price-asof')).toBe(false);

        await page.click('qf-equipment-0');
        await page.tick(500);
        snapshot(expectCalculate(http), CALCULATED, { 'X-Data-As-Of': '2026-11-24T00:30:00Z' });
        await page.settle();
        expect(page.text('.qf-price-asof')).toContain('Monday, November 23, 2026 at 6:30 PM Central Time');
      });

      it('shows no sentence for a refusal the edge wrote (a 429 carries the header)', async () => {
        const { page, http } = await setup();
        await page.fillPriceable();
        await page.tick(500);
        problem(expectCalculate(http), 429, { title: 'Too many' }, SNAPSHOT);
        await page.settle();
        expect(page.text('.qf-price')).toContain("The price can't be shown right now.");
        expect(page.has('.qf-price-asof')).toBe(false);
      });
    });

    for (const [name, answer] of [
      ['a 400', { status: 400, body: { title: 'Invalid', errors: { 'vehicle.year': ['x'] } } }],
      ['a 429', { status: 429, body: { title: 'Too many' } }],
      ['a 500', { status: 500, body: { title: 'Boom' } }],
      ['an answer with no priced flag', { status: 200, body: { lines: [], subtotal: null, total: null, deposit: 0 } }],
      ['a priced answer with no lines', { status: 200, body: { priced: true, lines: [], subtotal: 1, total: 1, deposit: 0 } }],
      ['a priced answer with a text for a total', { status: 200, body: { priced: true, lines: CALCULATED.lines, subtotal: '1', total: '1', deposit: 0 } }],
      ['a priced answer with a line with no price', { status: 200, body: { priced: true, lines: [{ description: 'x', quantity: 1 }], subtotal: 1, total: 1, deposit: 0 } }],
    ] as const) {
      it(`says the price cannot be shown for ${name}, never $0`, async () => {
        const { page, http } = await setup();
        await page.fillPriceable();
        await page.tick(500);
        expectCalculate(http).flush(answer.body, { status: answer.status, statusText: 'x', headers: { 'content-type': 'application/problem+json' } });
        await page.settle();
        expect(page.text('.qf-price')).toContain("The price can't be shown right now.");
        expect(page.text('.qf-price')).not.toContain('$');
      });
    }
  });

  describe('when the API says no', () => {
    async function readyToSend() {
      const made = await setup();
      await made.page.fillValid();
      await made.page.type('qf-phone', 'abc1234');
      await made.page.tick(500);
      ok(expectCalculate(made.http), NOT_PRICED);
      await made.page.settle();
      return made;
    }

    it('marks the fields of a 400 by their JSON path, keeps every value, and clears a field when it is edited', async () => {
      const { page, http } = await readyToSend();
      await page.submit();
      problem(expectCreate(http), 400, {
        title: 'Invalid',
        errors: { 'customer.phone': ['Please enter a valid phone number.'], 'vehicle.model': ['Model is too long.'], services: ['Pick up to 4 services.'] },
      });
      await page.settle();
      expect(page.text('#qf-phone-error')).toBe('Error: Please enter a valid phone number.');
      expect(page.text('#qf-model-error')).toBe('Error: Model is too long.');
      expect(page.text('#qf-services-error')).toBe('Error: Pick up to 4 services.');
      expect(page.summaryLinks()).toEqual(['Model: Model is too long.', 'Services: Pick up to 4 services.', 'Phone: Please enter a valid phone number.']);
      expect(document.activeElement).toBe(page.$('.summary'));
      expect(page.$<HTMLInputElement>('#qf-name').value).toBe('Ada Lovelace');
      expect(page.$<HTMLInputElement>('#qf-year').value).toBe('2019');
      expect(page.$<HTMLInputElement>('#qf-service-0').checked).toBe(true);
      expect(page.$<HTMLInputElement>('#qf-equipment-0').checked).toBe(true);
      expect(page.submitButton.disabled).toBe(false);

      await page.type('qf-phone', '5735550100');
      expect(page.root.querySelector('#qf-phone-error')).toBeNull();
    });

    it('drops the errors of fields that were edited while the request was out, and keeps the others', async () => {
      const { page, http } = await readyToSend();
      await page.submit();
      const req = expectCreate(http);
      await page.type('qf-phone', '5735550100');
      problem(req, 400, {
        title: 'Invalid',
        errors: { 'customer.phone': ['Please enter a valid phone number.'], 'customer.email': ['Enter a valid email address.'] },
      });
      await page.settle();
      expect(page.root.querySelector('#qf-phone-error')).toBeNull();
      expect(page.text('#qf-email-error')).toBe('Error: Enter a valid email address.');
      expect(page.summaryLinks()).toEqual(['Email: Enter a valid email address.']);
    });

    it('shows no raw key or server text for an error that belongs to no field (the kind, the trap field)', async () => {
      const { page, http } = await readyToSend();
      await page.submit();
      problem(expectCreate(http), 400, { title: 'Invalid', errors: { kind: ['Choose a kind.'], honeypot: ['Bot detection triggered.'] } });
      await page.settle();
      expect(page.root.textContent).not.toMatch(/honeypot|Bot detection|Choose a kind/i);
      expect(page.text('.summary')).toContain('Part of your request could not be accepted');
    });

    it('shows the 429 sentence and how long to wait, and keeps the input', async () => {
      const { page, http } = await readyToSend();
      await page.submit();
      problem(expectCreate(http), 429, { title: 'Too Many Requests', detail: 'Too many quote requests. Please try again later.' }, { 'retry-after': '600' });
      await page.settle();
      expect(page.text('[role="alert"]')).toContain('Too many quote requests. Please try again later.');
      expect(page.text('[role="alert"]')).toContain('try again in 10 minutes');
      expect(page.submitButton.disabled).toBe(false);
      expect(page.$<HTMLInputElement>('#qf-name').value).toBe('Ada Lovelace');
    });

    for (const answer of ['503', 'network'] as const) {
      it(`says offline for ${answer === '503' ? 'a 503' : 'no answer'}, and keeps the input`, async () => {
        const { page, http } = await readyToSend();
        await page.submit();
        const req = expectCreate(http);
        if (answer === '503') {
          problem(req, 503, { title: 'Service unavailable' }, { 'retry-after': '30' });
        } else {
          req.error(new ProgressEvent('error'));
        }
        await page.settle();
        expect(page.text('[role="alert"]')).toContain(OFFLINE_COPY);
        expect(page.submitButton.disabled).toBe(false);
        expect(page.$<HTMLInputElement>('#qf-email').value).toBe('ada@example.com');
      });
    }

    for (const status of [413, 415, 500]) {
      it(`takes a ${status} as a generic failure with the contact line, never showing the server text`, async () => {
        const { page, http } = await readyToSend();
        await page.submit();
        problem(expectCreate(http), status, { title: 'Stack trace here', detail: 'secret detail' });
        await page.settle();
        const alert = page.text('[role="alert"]');
        expect(alert).toContain('Your request could not be sent');
        expect(alert).toContain('actionjacksoninstalls.com');
        expect(alert).not.toMatch(/Stack trace|secret detail/);
        expect(page.submitButton.disabled).toBe(false);
      });
    }
  });
});
