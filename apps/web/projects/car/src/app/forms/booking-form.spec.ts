import { provideHttpClient, withFetch } from '@angular/common/http';
import { HttpTestingController, type TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { type ComponentFixture, TestBed } from '@angular/core/testing';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import { ApiClient, OFFLINE_COPY, SITE_KEY } from '@aj/shared';
import { BOOKING_KINDS, CAR_CONSULT, CAR_INSTALL, CAR_LIMITS } from '../data/options';
import { BookingForm } from './booking-form';

// 23:30 on Friday 2026-11-27 in Chicago, when it is already the 28th in UTC: the window must start on the 27th.
const NOW = new Date('2026-11-28T05:30:00Z');
const TODAY = '2026-11-27';

interface SetupOptions {
  quote?: string;
  email?: string;
}

// The form in a browser-like page (jsdom), with the API answered by the test. The clock is fake, so the day is fixed and the 500 ms
// wait for the install's length is a tick of it.
async function setup(options: SetupOptions = {}) {
  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout', 'Date'] });
  vi.setSystemTime(NOW);
  history.replaceState(options.email ? { email: options.email } : null, '');
  TestBed.configureTestingModule({
    providers: [
      provideHttpClient(withFetch()),
      provideHttpClientTesting(),
      provideRouter([]),
      { provide: SITE_KEY, useValue: 'car' },
      { provide: ActivatedRoute, useValue: { snapshot: { queryParamMap: convertToParamMap(options.quote === undefined ? {} : { quote: options.quote }) } } },
    ],
  });
  const fixture = TestBed.createComponent(BookingForm);
  document.body.appendChild(fixture.nativeElement);
  await fixture.whenStable();
  const http = TestBed.inject(HttpTestingController);
  const page = new Page(fixture);
  await page.settle();
  return { fixture, http, page };
}

class Page {
  constructor(private readonly fixture: ComponentFixture<BookingForm>) {}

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

  async click(selector: string): Promise<void> {
    this.$<HTMLElement>(selector).click();
    await this.settle();
  }

  async submit(): Promise<void> {
    this.submitButton.click();
    await this.settle();
  }

  async kind(value: string): Promise<void> {
    await this.click('#bf-kind-' + BOOKING_KINDS.findIndex((kind) => kind.value === value));
  }

  async day(date: string): Promise<void> {
    await this.click('#bf-day-' + date);
  }

  async time(value: string): Promise<void> {
    await this.click(`input[type="radio"][value="${value}"]`);
  }

  text(selector: string): string {
    return this.$(selector).textContent!.replace(/\s+/g, ' ').trim();
  }

  summaryLinks(): string[] {
    return Array.from(this.root.querySelectorAll('.summary a')).map((a) => a.textContent!.replace(/\s+/g, ' ').trim());
  }

  dayLabels(): string[] {
    return Array.from(this.root.querySelectorAll('button.bf-day')).map((b) => b.textContent!.trim());
  }

  timeLabels(): string[] {
    return Array.from(this.root.querySelectorAll('.bf-times label')).map((l) => l.textContent!.trim());
  }
}

const OPEN = [
  { date: '2026-11-27', starts: [] },
  { date: '2026-11-30', starts: ['08:00', '09:00', '10:00'] },
  { date: '2026-12-01', starts: ['08:00'] },
];

const BOOKED = { reference: '12345678', kind: 'car-install', startsAt: '2026-11-30T09:00:00-06:00', endsAt: '2026-11-30T12:00:00-06:00' };
const UUID = /^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/;
const NO_QUOTE = 'No quote matches that number and email.';

function expectLength(http: HttpTestingController): TestRequest {
  const req = http.expectOne('/api/car/appointments/length');
  expect(req.request.method).toBe('POST');
  return req;
}

function lengthIs(req: TestRequest, durationMinutes = 180): void {
  req.flush({ durationMinutes }, { status: 200, statusText: 'OK' });
}

function expectAvailability(http: HttpTestingController): TestRequest {
  const req = http.expectOne((r) => r.url === '/api/car/availability');
  expect(req.request.method).toBe('GET');
  return req;
}

function answer(req: TestRequest, days: readonly { date: string; starts: readonly string[] }[] = OPEN): void {
  req.flush({ timeZone: 'America/Chicago', days }, { status: 200, statusText: 'OK' });
}

function expectBook(http: HttpTestingController): TestRequest {
  const req = http.expectOne('/api/car/appointments');
  expect(req.request.method).toBe('POST');
  return req;
}

function problem(req: TestRequest, status: number, body: object, headers: Record<string, string> = {}): void {
  req.flush(body, { status, statusText: 'x', headers: { 'content-type': 'application/problem+json', ...headers } });
}

// The quote number and the email of an install, the settled 500 ms, and the API's length.
async function askLength(page: Page, http: HttpTestingController, minutes = 180): Promise<void> {
  await page.type('bf-quote-number', '12345678');
  await page.type('bf-email', 'ada@example.com');
  await page.tick(500);
  lengthIs(expectLength(http), minutes);
  await page.settle();
}

// A valid install: its quote, its length, the first day, its first time.
async function fillInstall(page: Page, http: HttpTestingController): Promise<void> {
  await page.kind(CAR_INSTALL);
  await askLength(page, http);
  answer(expectAvailability(http));
  await page.settle();
  await page.day('2026-11-30');
  await page.time('09:00');
}

// A valid consultation.
async function fillConsult(page: Page, http: HttpTestingController): Promise<void> {
  await page.type('bf-quote-number', '12345678');
  await page.type('bf-email', 'ada@example.com');
  await page.kind(CAR_CONSULT);
  answer(expectAvailability(http));
  await page.settle();
  await page.day('2026-11-30');
  await page.time('09:00');
}

describe('BookingForm', () => {
  afterEach(() => {
    vi.useRealTimers();
    TestBed.inject(HttpTestingController).verify();
    document.body.replaceChildren();
    history.replaceState(null, '');
  });

  it('has the booking kinds of the contract, and the two it needs are among them', async () => {
    const { page } = await setup();
    const labels = Array.from(page.root.querySelectorAll('input[id^="bf-kind-"] + span .bf-kind-name')).map((e) => e.textContent!.trim());
    expect(labels).toEqual(BOOKING_KINDS.map((k) => k.label));
    expect(BOOKING_KINDS.map((k) => k.value)).toEqual(expect.arrayContaining([CAR_CONSULT, CAR_INSTALL]));
  });

  it('puts every radio on the same line as its label', async () => {
    const { page, http } = await setup();
    await page.kind(CAR_CONSULT);
    answer(expectAvailability(http));
    await page.settle();
    await page.day('2026-11-30');
    const inputs = Array.from(page.root.querySelectorAll<HTMLInputElement>('input[type="radio"]'));
    expect(inputs.length).toBe(BOOKING_KINDS.length + 3);
    for (const input of inputs) {
      const label = input.closest('label');
      expect(label, input.id).not.toBeNull();
      expect(label!.querySelectorAll('input').length).toBe(1);
    }
  });

  it('is switched on once the app runs, makes no request by itself, and keeps the trap field out of reach', async () => {
    const { page, http } = await setup();
    expect(page.submitButton.disabled).toBe(false);
    expect(page.has('.cf-wait')).toBe(false);
    http.expectNone(() => true);
    expect(page.$('.cf-trap').getAttribute('aria-hidden')).toBe('true');
    expect(page.$<HTMLInputElement>('#bf-honeypot').tabIndex).toBe(-1);
    expect(page.$('#bf-notes').getAttribute('maxlength')).toBe(String(CAR_LIMITS.booking.notesLength));
    expect(page.$('#bf-quote-number').getAttribute('inputmode')).toBe('numeric');
  });

  describe('prefill', () => {
    it('takes the quote number from ?quote= when it is eight digits, and the email from the navigation state', async () => {
      const { page } = await setup({ quote: '12345678', email: 'ada@example.com' });
      expect(page.$<HTMLInputElement>('#bf-quote-number').value).toBe('12345678');
      expect(page.$<HTMLInputElement>('#bf-email').value).toBe('ada@example.com');
    });

    for (const quote of ['abc', '123456789', '1234567', '12 345678', '']) {
      it(`does not prefill the quote number from "${quote}"`, async () => {
        const { page } = await setup({ quote });
        expect(page.$<HTMLInputElement>('#bf-quote-number').value).toBe('');
      });
    }

    it('leaves the email empty without a state, and ignores a state that has no text email', async () => {
      const { page } = await setup();
      expect(page.$<HTMLInputElement>('#bf-email').value).toBe('');
      TestBed.resetTestingModule();
      document.body.replaceChildren();
      history.replaceState({ email: 42 }, '');
      const again = await setup();
      expect(again.page.$<HTMLInputElement>('#bf-email').value).toBe('');
    });

    it('asks for the length of an install as soon as a prefilled quote and email meet the install kind', async () => {
      const { page, http } = await setup({ quote: '12345678', email: 'ada@example.com' });
      http.expectNone(() => true);
      await page.kind(CAR_INSTALL);
      await page.tick(500);
      lengthIs(expectLength(http));
      await page.settle();
      answer(expectAvailability(http));
      await page.settle();
    });
  });

  describe('a consultation', () => {
    it('says it is one hour, asks no length, and asks for the open times of the contract kind with no length of its own', async () => {
      const { page, http } = await setup();
      await page.kind(CAR_CONSULT);
      expect(page.text('.bf-length')).toBe('A consultation takes 1 hour.');
      const req = expectAvailability(http);
      expect(req.request.params.get('from')).toBe(TODAY);
      expect(req.request.params.get('to')).toBe('2026-12-27');
      expect(req.request.params.get('kind')).toBe(CAR_CONSULT);
      expect(req.request.params.has('durationMinutes')).toBe(false);
      answer(req);
      await page.settle();
      await page.tick(1000);
      http.expectNone('/api/car/appointments/length');
    });

    it('books with the quote, the email, the kind, the day and the time, and no length', async () => {
      const { page, http } = await setup();
      await fillConsult(page, http);
      await page.type('bf-phone', ' 5735550100 ');
      await page.submit();
      const req = expectBook(http);
      expect(req.request.body).toEqual({
        quoteNumber: '12345678',
        email: 'ada@example.com',
        kind: CAR_CONSULT,
        date: '2026-11-30',
        time: '09:00',
        phone: '5735550100',
        honeypot: '',
      });
      expect('durationMinutes' in req.request.body).toBe(false);
      req.flush({ ...BOOKED, kind: CAR_CONSULT }, { status: 201, statusText: 'Created' });
      await page.settle();
    });
  });

  describe('the length of an install', () => {
    it('asks nothing until the quote number and the email are both valid, then once, 500 ms after the last change, with them trimmed', async () => {
      const { page, http } = await setup();
      await page.kind(CAR_INSTALL);
      await page.type('bf-quote-number', '1234567');
      await page.type('bf-email', 'ada@example');
      await page.tick(2000);
      http.expectNone(() => true);

      await page.type('bf-quote-number', ' 12345678 ');
      await page.type('bf-email', 'ada@example.org');
      await page.tick(499);
      http.expectNone(() => true);
      await page.type('bf-email', ' ada@example.com ');
      await page.tick(499);
      http.expectNone(() => true);
      await page.tick(1);
      const req = expectLength(http);
      expect(req.request.body).toEqual({ quoteNumber: '12345678', email: 'ada@example.com' });
      lengthIs(req, 180);
      await page.settle();
      expect(page.text('.bf-length')).toBe('This install takes about 3 hours.');
      answer(expectAvailability(http));
      await page.settle();
      // The settled pair is answered once: nothing more is asked while nothing changes.
      await page.tick(3000);
      http.expectNone(() => true);
    });

    for (const [minutes, words] of [
      [60, '1 hour'],
      [150, '2 hours 30 minutes'],
      [480, '8 hours'],
    ] as const) {
      it(`says a length of ${minutes} minutes from the answer as "${words}"`, async () => {
        const { page, http } = await setup({ quote: '12345678', email: 'ada@example.com' });
        await page.kind(CAR_INSTALL);
        await page.tick(500);
        lengthIs(expectLength(http), minutes);
        await page.settle();
        expect(page.text('.bf-length')).toBe(`This install takes about ${words}.`);
        answer(expectAvailability(http));
        await page.settle();
      });
    }

    it('asks for the open times of exactly that length, and books with no length of its own', async () => {
      const { page, http } = await setup();
      await page.kind(CAR_INSTALL);
      await askLength(page, http, 195);
      const req = expectAvailability(http);
      expect(req.request.params.get('kind')).toBe(CAR_INSTALL);
      expect(req.request.params.get('durationMinutes')).toBe('195');
      expect(req.request.params.get('from')).toBe(TODAY);
      answer(req);
      await page.settle();
      await page.day('2026-11-30');
      await page.time('09:00');
      await page.submit();
      const book = expectBook(http);
      expect(book.request.body).toEqual({
        quoteNumber: '12345678',
        email: 'ada@example.com',
        kind: CAR_INSTALL,
        date: '2026-11-30',
        time: '09:00',
        honeypot: '',
      });
      expect('durationMinutes' in book.request.body).toBe(false);
      book.flush(BOOKED, { status: 201, statusText: 'Created' });
      await page.settle();
    });

    it('shows no days and asks for none while there is no length: nothing typed, a failed answer, or a kind not yet chosen', async () => {
      const { page, http } = await setup();
      await page.kind(CAR_INSTALL);
      expect(page.text('.bf-length')).toBe('Enter your quote number and email to see how long the install takes.');
      expect(page.has('#bf-earlier')).toBe(false);
      expect(page.has('button.bf-day')).toBe(false);
      expect(page.text('#bf-slot')).toContain('once we know how long the install takes');
      http.expectNone(() => true);

      await page.type('bf-quote-number', '12345678');
      await page.type('bf-email', 'ada@example.com');
      await page.tick(500);
      // While the length is out, there are no days either.
      expect(page.text('.bf-length')).toBe('Checking how long the install takes…');
      expect(page.has('#bf-earlier')).toBe(false);
      problem(expectLength(http), 500, { title: 'Server error', status: 500 });
      await page.settle();
      expect(page.text('.bf-length')).toBe("We can't tell how long the install takes right now.");
      expect(page.has('#bf-earlier')).toBe(false);
      http.expectNone('/api/car/availability');
    });

    it('drops the answer of an older pair: the length shown, and the open times asked for, are the current pair\'s', async () => {
      const { page, http } = await setup();
      await page.kind(CAR_INSTALL);
      await page.type('bf-quote-number', '12345678');
      await page.type('bf-email', 'ada@example.com');
      await page.tick(500);
      const older = expectLength(http);
      // The email changes while the first call is out, and its answer comes after the second call went out.
      await page.type('bf-email', 'grace@example.com');
      // The new pair is waiting for its own call: the older call's answer is not the length shown.
      expect(page.text('.bf-length')).toBe('Checking how long the install takes…');
      await page.tick(500);
      const newer = expectLength(http);
      expect(newer.request.body).toEqual({ quoteNumber: '12345678', email: 'grace@example.com' });
      lengthIs(older, 120);
      await page.settle();
      expect(page.text('.bf-length')).toBe('Checking how long the install takes…');
      http.expectNone('/api/car/availability');
      lengthIs(newer, 240);
      await page.settle();
      expect(page.text('.bf-length')).toBe('This install takes about 4 hours.');
      const req = expectAvailability(http);
      expect(req.request.params.get('durationMinutes')).toBe('240');
      answer(req);
      await page.settle();
    });

    for (const body of [{ durationMinutes: 30 }, { durationMinutes: 481 }, { durationMinutes: 90.5 }, { durationMinutes: '180' }, {}, null]) {
      it(`does not take ${JSON.stringify(body)} for a length, and asks for no open times`, async () => {
        const { page, http } = await setup({ quote: '12345678', email: 'ada@example.com' });
        await page.kind(CAR_INSTALL);
        await page.tick(500);
        expectLength(http).flush(body, { status: 200, statusText: 'OK' });
        await page.settle();
        expect(page.text('.bf-length')).toBe("We can't tell how long the install takes right now.");
        http.expectNone('/api/car/availability');
      });
    }

    it('puts the API\'s 404 sentence on the quote number field, shows no length or days, and an edit clears it and asks again', async () => {
      const { page, http } = await setup();
      await page.kind(CAR_INSTALL);
      await page.type('bf-quote-number', '12345678');
      await page.type('bf-email', 'ada@example.com');
      await page.tick(500);
      problem(expectLength(http), 404, { title: 'Not Found', status: 404, detail: NO_QUOTE });
      await page.settle();
      expect(page.text('#bf-quote-number-error')).toBe(`Error: ${NO_QUOTE}`);
      expect(page.$('#bf-quote-number').getAttribute('aria-invalid')).toBe('true');
      expect(page.text('.bf-length')).toBe('Check the quote number and email to see how long the install takes.');
      expect(page.has('#bf-earlier')).toBe(false);
      http.expectNone('/api/car/availability');

      await page.type('bf-email', 'grace@example.com');
      expect(page.has('#bf-quote-number-error')).toBe(false);
      await page.tick(500);
      lengthIs(expectLength(http), 120);
      await page.settle();
      expect(page.text('.bf-length')).toBe('This install takes about 2 hours.');
      answer(expectAvailability(http));
      await page.settle();
    });

    it('takes the 404 sentence off the quote number when the kind goes back to a consultation, so it cannot block the booking', async () => {
      const { page, http } = await setup();
      await page.kind(CAR_INSTALL);
      await page.type('bf-quote-number', '12345678');
      await page.type('bf-email', 'ada@example.com');
      await page.tick(500);
      problem(expectLength(http), 404, { title: 'Not Found', status: 404, detail: NO_QUOTE });
      await page.settle();
      expect(page.has('#bf-quote-number-error')).toBe(true);
      await page.kind(CAR_CONSULT);
      expect(page.has('#bf-quote-number-error')).toBe(false);
      answer(expectAvailability(http));
      await page.settle();
      await page.day('2026-11-30');
      await page.time('09:00');
      await page.submit();
      const req = expectBook(http);
      expect(req.request.body.kind).toBe(CAR_CONSULT);
      req.flush({ ...BOOKED, kind: CAR_CONSULT }, { status: 201, statusText: 'Created' });
      await page.settle();
    });

    it('keeps the 404 sentence when an edit leaves the trimmed quote number and email the same, and asks nothing again', async () => {
      const { page, http } = await setup();
      await page.kind(CAR_INSTALL);
      await page.type('bf-quote-number', '12345678');
      await page.type('bf-email', 'ada@example.com');
      await page.tick(500);
      problem(expectLength(http), 404, { title: 'Not Found', status: 404, detail: NO_QUOTE });
      await page.settle();

      await page.type('bf-quote-number', '12345678 ');
      await page.tick(2000);
      expect(page.text('#bf-quote-number-error')).toBe(`Error: ${NO_QUOTE}`);
      expect(page.$('#bf-quote-number').getAttribute('aria-invalid')).toBe('true');
      expect(page.text('.bf-length')).toBe('Check the quote number and email to see how long the install takes.');
      http.expectNone('/api/car/appointments/length');

      await page.type('bf-email', ' ada@example.com');
      await page.tick(2000);
      expect(page.text('#bf-quote-number-error')).toBe(`Error: ${NO_QUOTE}`);
      expect(page.text('.bf-length')).toBe('Check the quote number and email to see how long the install takes.');
      http.expectNone('/api/car/appointments/length');
    });

    it('takes the 404 sentence off at once when the pair really changes, and shows the client error of an invalid number, not the old sentence', async () => {
      const { page, http } = await setup();
      await page.kind(CAR_INSTALL);
      await page.type('bf-quote-number', '12345678');
      await page.type('bf-email', 'ada@example.com');
      await page.tick(500);
      problem(expectLength(http), 404, { title: 'Not Found', status: 404, detail: NO_QUOTE });
      await page.settle();

      await page.type('bf-quote-number', '1234567');
      expect(page.root.textContent).not.toContain(NO_QUOTE);
      // The field is left: its own client error shows, not the API's old sentence.
      page.$('#bf-quote-number').dispatchEvent(new Event('blur'));
      await page.settle();
      expect(page.text('#bf-quote-number-error')).toBe('Error: Enter the 8-digit quote number.');
      await page.tick(2000);
      http.expectNone('/api/car/appointments/length');
      expect(page.root.textContent).not.toContain(NO_QUOTE);

      await page.type('bf-quote-number', '87654321');
      expect(page.has('#bf-quote-number-error')).toBe(false);
      expect(page.text('.bf-length')).toBe('Checking how long the install takes…');
      await page.tick(500);
      lengthIs(expectLength(http), 120);
      await page.settle();
      expect(page.text('.bf-length')).toBe('This install takes about 2 hours.');
      answer(expectAvailability(http));
      await page.settle();
    });

    it('keeps the 400 sentence on the email while an edit leaves the pair the same, and takes it off when the kind goes to a consultation', async () => {
      const { page, http } = await setup();
      await page.kind(CAR_INSTALL);
      await page.type('bf-quote-number', '12345678');
      await page.type('bf-email', 'ada@example.com');
      await page.tick(500);
      problem(expectLength(http), 400, { title: 'Validation', status: 400, errors: { email: ['Enter a valid email address.'] } });
      await page.settle();
      expect(page.text('#bf-email-error')).toBe('Error: Enter a valid email address.');

      await page.type('bf-email', 'ada@example.com ');
      await page.tick(2000);
      expect(page.text('#bf-email-error')).toBe('Error: Enter a valid email address.');
      http.expectNone('/api/car/appointments/length');

      await page.kind(CAR_CONSULT);
      expect(page.has('#bf-email-error')).toBe(false);
      answer(expectAvailability(http));
      await page.settle();
    });

    it('shows the refusal again with its panel, and asks again, when the kind comes back to the install with the same pair', async () => {
      const { page, http } = await setup();
      await page.kind(CAR_INSTALL);
      await page.type('bf-quote-number', '12345678');
      await page.type('bf-email', 'ada@example.com');
      await page.tick(500);
      problem(expectLength(http), 404, { title: 'Not Found', status: 404, detail: NO_QUOTE });
      await page.settle();
      await page.kind(CAR_CONSULT);
      expect(page.has('#bf-quote-number-error')).toBe(false);
      answer(expectAvailability(http));
      await page.settle();

      await page.kind(CAR_INSTALL);
      expect(page.text('#bf-quote-number-error')).toBe(`Error: ${NO_QUOTE}`);
      expect(page.text('.bf-length')).toBe('Check the quote number and email to see how long the install takes.');
      await page.tick(500);
      problem(expectLength(http), 404, { title: 'Not Found', status: 404, detail: NO_QUOTE });
      await page.settle();
      expect(page.text('#bf-quote-number-error')).toBe(`Error: ${NO_QUOTE}`);
    });

    it('puts a 400 of the length call on the field it names', async () => {
      const { page, http } = await setup();
      await page.kind(CAR_INSTALL);
      await page.type('bf-quote-number', '12345678');
      await page.type('bf-email', 'ada@example.com');
      await page.tick(500);
      problem(expectLength(http), 400, { title: 'Validation', status: 400, errors: { email: ['Enter a valid email address.'] } });
      await page.settle();
      expect(page.text('#bf-email-error')).toBe('Error: Enter a valid email address.');
      expect(page.has('#bf-earlier')).toBe(false);
    });

    it('says an offline answer is offline, shows no days, and Try again asks the same pair again', async () => {
      const { page, http } = await setup();
      await page.kind(CAR_INSTALL);
      await page.type('bf-quote-number', '12345678');
      await page.type('bf-email', 'ada@example.com');
      await page.tick(500);
      problem(expectLength(http), 503, { title: 'Service Unavailable', status: 503 });
      await page.settle();
      expect(page.text('.bf-length')).toBe(OFFLINE_COPY);
      expect(page.has('#bf-earlier')).toBe(false);
      await page.click('#bf-length-retry');
      const retry = expectLength(http);
      expect(retry.request.body).toEqual({ quoteNumber: '12345678', email: 'ada@example.com' });
      lengthIs(retry, 180);
      await page.settle();
      expect(page.text('.bf-length')).toBe('This install takes about 3 hours.');
      expect(page.has('#bf-length-retry')).toBe(false);
      answer(expectAvailability(http));
      await page.settle();
    });

    it('says a limit is a limit, with its wait', async () => {
      const { page, http } = await setup();
      await page.kind(CAR_INSTALL);
      await page.type('bf-quote-number', '12345678');
      await page.type('bf-email', 'ada@example.com');
      await page.tick(500);
      problem(expectLength(http), 429, { title: 'Too Many Requests', status: 429 }, { 'retry-after': '120' });
      await page.settle();
      expect(page.text('.bf-length')).toBe('Too many requests just now. You can try again in 2 minutes.');
      expect(page.has('#bf-earlier')).toBe(false);
    });

    it('forgets the length when the kind goes back to a consultation, and asks again when it returns to the install', async () => {
      const { page, http } = await setup();
      await page.kind(CAR_INSTALL);
      await askLength(page, http, 180);
      answer(expectAvailability(http));
      await page.settle();
      await page.kind(CAR_CONSULT);
      expect(expectAvailability(http).request.params.has('durationMinutes')).toBe(false);
      await page.kind(CAR_INSTALL);
      // The pair is already answered: its length and its days come back with no second length call.
      expect(page.text('.bf-length')).toBe('This install takes about 3 hours.');
      http.expectNone('/api/car/appointments/length');
      expect(http.match((r) => r.url === '/api/car/availability').length).toBeGreaterThan(0);
    });
  });

  describe('the chosen day and time', () => {
    it('are cleared when the kind changes, and the new kind\'s days are asked for', async () => {
      const { page, http } = await setup();
      await fillConsult(page, http);
      expect(page.$<HTMLInputElement>('input[name="bf-time"]:checked').value).toBe('09:00');
      await page.kind(CAR_INSTALL);
      expect(page.has('button.bf-day')).toBe(false);
      await askLength(page, http);
      answer(expectAvailability(http));
      await page.settle();
      expect(page.$('#bf-day-2026-11-30').getAttribute('aria-pressed')).toBe('false');
      expect(page.has('.bf-times')).toBe(false);
      await page.submit();
      http.expectNone('/api/car/appointments');
      expect(page.summaryLinks()).toEqual(['Day: Choose a day.']);
    });

    it('are cleared when the quote number or the email of an install changes, even when the new length is the same', async () => {
      const { page, http } = await setup();
      await fillInstall(page, http);
      expect(page.$<HTMLInputElement>('input[name="bf-time"]:checked').value).toBe('09:00');
      await page.type('bf-quote-number', '12345679');
      // At once: the open times of the old pair are gone, and so is the choice made from them.
      expect(page.has('button.bf-day')).toBe(false);
      await page.tick(500);
      lengthIs(expectLength(http), 180);
      await page.settle();
      answer(expectAvailability(http));
      await page.settle();
      expect(page.$('#bf-day-2026-11-30').getAttribute('aria-pressed')).toBe('false');
      await page.submit();
      http.expectNone('/api/car/appointments');

      await page.day('2026-11-30');
      await page.time('09:00');
      await page.type('bf-email', 'grace@example.com');
      expect(page.has('button.bf-day')).toBe(false);
      await page.tick(500);
      lengthIs(expectLength(http), 180);
      await page.settle();
      answer(expectAvailability(http));
      await page.settle();
      expect(page.$('#bf-day-2026-11-30').getAttribute('aria-pressed')).toBe('false');
    });

    it('are cleared when the window moves', async () => {
      const { page, http } = await setup();
      await fillConsult(page, http);
      await page.click('#bf-later');
      answer(expectAvailability(http), [{ date: '2026-12-29', starts: ['08:00'] }]);
      await page.settle();
      await page.click('#bf-earlier');
      answer(expectAvailability(http));
      await page.settle();
      expect(page.$('#bf-day-2026-11-30').getAttribute('aria-pressed')).toBe('false');
      expect(page.has('.bf-times')).toBe(false);
      await page.submit();
      http.expectNone('/api/car/appointments');
    });

    it('are cleared when a reload fails or is offline, and never sent', async () => {
      const { page, http } = await setup();
      await fillConsult(page, http);
      await page.click('#bf-later');
      problem(expectAvailability(http), 503, { title: 'Service Unavailable', status: 503 });
      await page.settle();
      expect(page.text('.bf-slots-live')).toBe(OFFLINE_COPY);
      await page.click('#bf-earlier');
      answer(expectAvailability(http));
      await page.settle();
      expect(page.$('#bf-day-2026-11-30').getAttribute('aria-pressed')).toBe('false');
      await page.submit();
      http.expectNone('/api/car/appointments');
      expect(page.summaryLinks()).toEqual(['Day: Choose a day.']);
    });

    describe('open times the edge wrote from its snapshot', () => {
      const SNAPSHOT = { 'X-Data-As-Of': '2026-11-23T18:00:00.0000000Z' };
      const NOTE = "These open times are from our last update, Monday, November 23, 2026 at 12:00 PM Central Time, because our booking system wasn't answering when we checked.";
      const snapshotAnswer = (req: TestRequest, headers: Record<string, string> = SNAPSHOT, days = OPEN): void =>
        req.flush({ timeZone: 'America/Chicago', days }, { status: 200, statusText: 'OK', headers });

      it('lists a consultation\'s days with a sentence that says when they are from', async () => {
        const { page, http } = await setup();
        await page.kind(CAR_CONSULT);
        snapshotAnswer(expectAvailability(http));
        await page.settle();
        expect(page.dayLabels().length).toBe(2);
        expect(page.text('.bf-slots-note')).toBe(NOTE);
        expect(page.text('.bf-slots-note')).not.toMatch(/saved|queued|email/i);
      });

      it('says "from our last update" with no time when the header is not the edge\'s form', async () => {
        const { page, http } = await setup();
        await page.kind(CAR_CONSULT);
        snapshotAnswer(expectAvailability(http), { 'X-Data-As-Of': 'x' });
        await page.settle();
        expect(page.text('.bf-slots-note')).toBe("These open times are from our last update because our booking system wasn't answering when we checked.");
      });

      it('says it with no days too, next to the "no open times" line', async () => {
        const { page, http } = await setup();
        await page.kind(CAR_CONSULT);
        snapshotAnswer(expectAvailability(http), SNAPSHOT, []);
        await page.settle();
        expect(page.text('.bf-slots-live')).toContain('No open times in this window.');
        expect(page.text('.bf-slots-live')).toContain(NOTE);
      });

      it('says it for an install whose length the API gave, and shows no note for the PC\'s own answer', async () => {
        const { page, http } = await setup();
        await page.kind(CAR_INSTALL);
        await askLength(page, http);
        snapshotAnswer(expectAvailability(http));
        await page.settle();
        expect(page.text('.bf-slots-note')).toBe(NOTE);
        await page.click('#bf-later');
        answer(expectAvailability(http));
        await page.settle();
        expect(page.has('.bf-slots-note')).toBe(false);
      });

      it('keeps the note with its own request: none while the next answer is awaited, and none after a failed reload', async () => {
        const { page, http } = await setup();
        await page.kind(CAR_CONSULT);
        snapshotAnswer(expectAvailability(http));
        await page.settle();
        await page.click('#bf-later');
        expect(page.text('.bf-slots-live')).toBe('Loading open times…');
        problem(expectAvailability(http), 503, { title: 'Service Unavailable', status: 503 });
        await page.settle();
        expect(page.text('.bf-slots-live')).toBe(OFFLINE_COPY);
        await page.click('#bf-earlier');
        snapshotAnswer(expectAvailability(http), { 'X-Data-As-Of': '2026-11-24T00:30:00Z' });
        await page.settle();
        expect(page.text('.bf-slots-note')).toContain('Monday, November 23, 2026 at 6:30 PM Central Time');
      });

      it('shows an install\'s existing length-unavailable state when the length call is refused offline (it is not an offline read)', async () => {
        const { page, http } = await setup();
        await page.kind(CAR_INSTALL);
        await page.type('bf-quote-number', '12345678');
        await page.type('bf-email', 'ada@example.com');
        await page.tick(500);
        problem(expectLength(http), 503, { title: 'Service Unavailable', status: 503 });
        await page.settle();
        expect(page.text('.bf-length')).toBe(OFFLINE_COPY);
        expect(page.has('.bf-slots-note')).toBe(false);
        http.expectNone('/api/car/availability');
      });
    });

    it('lets a failed list be asked again with Try again, and says a limit and an error', async () => {
      const { page, http } = await setup();
      await page.kind(CAR_CONSULT);
      problem(expectAvailability(http), 429, { title: 'Too Many Requests', status: 429 }, { 'retry-after': '30' });
      await page.settle();
      expect(page.text('.bf-slots-live')).toBe('Too many requests just now. You can try again in about a minute.');
      await page.click('#bf-slots-retry');
      problem(expectAvailability(http), 500, { title: 'Server error', status: 500 });
      await page.settle();
      expect(page.text('.bf-slots-live')).toBe("Open times can't be shown right now.");
      await page.click('#bf-slots-retry');
      answer(expectAvailability(http));
      await page.settle();
      expect(page.dayLabels()).toEqual(['Mon, Nov 30', 'Tue, Dec 1']);
    });

    it('keep the day, and drop a time the day no longer lists, when the list is asked again after a taken time', async () => {
      const { page, http } = await setup();
      await fillConsult(page, http);
      await page.submit();
      problem(expectBook(http), 409, { title: 'Conflict', status: 409, detail: "That time isn't available." });
      await page.settle();
      const again = expectAvailability(http);
      answer(again, [OPEN[0], { date: '2026-11-30', starts: ['08:00', '10:00'] }, OPEN[2]]);
      await page.settle();
      expect(page.$('#bf-day-2026-11-30').getAttribute('aria-pressed')).toBe('true');
      expect(page.timeLabels()).toEqual(['8:00 AM', '10:00 AM']);
      expect(page.has('input[name="bf-time"]:checked')).toBe(false);
      await page.submit();
      http.expectNone('/api/car/appointments');
      expect(page.summaryLinks()).toEqual(['Time: Choose a start time.']);
    });
  });

  describe('after a refused time', () => {
    it('asks the install\'s length again, and keeps the day when the length is the same', async () => {
      const { page, http } = await setup();
      await fillInstall(page, http);
      await page.submit();
      problem(expectBook(http), 409, { title: 'Conflict', status: 409, detail: "That time isn't available." });
      await page.settle();
      // The API reads the length again inside every booking, so the length on the page may be out of date: it is asked for again.
      lengthIs(expectLength(http), 180);
      await page.settle();
      const again = expectAvailability(http);
      expect(again.request.params.get('durationMinutes')).toBe('180');
      answer(again, [OPEN[0], { date: '2026-11-30', starts: ['08:00', '10:00'] }, OPEN[2]]);
      await page.settle();
      expect(page.text('.bf-length')).toBe('This install takes about 3 hours.');
      expect(page.$('#bf-day-2026-11-30').getAttribute('aria-pressed')).toBe('true');
      expect(page.timeLabels()).toEqual(['8:00 AM', '10:00 AM']);
    });

    it('asks for the open times of the new length, and drops the choice, when the length has changed', async () => {
      const { page, http } = await setup();
      await fillInstall(page, http);
      await page.submit();
      problem(expectBook(http), 409, { title: 'Conflict', status: 409, detail: "That time isn't available." });
      await page.settle();
      lengthIs(expectLength(http), 240);
      await page.settle();
      // Whatever was asked for the old length is dropped; the times of the new length are what the page shows.
      const reads = http.match((r) => r.url === '/api/car/availability');
      expect(reads.map((r) => r.request.params.get('durationMinutes')).at(-1)).toBe('240');
      for (const read of reads) {
        answer(read, [{ date: '2026-12-02', starts: ['13:00'] }]);
      }
      await page.settle();
      expect(page.text('.bf-length')).toBe('This install takes about 4 hours.');
      expect(page.dayLabels()).toEqual(['Wed, Dec 2']);
      expect(page.has('.bf-times')).toBe(false);
      await page.submit();
      http.expectNone('/api/car/appointments');
    });

    it('asks for no length after a refused time for a consultation, which has none', async () => {
      const { page, http } = await setup();
      await fillConsult(page, http);
      await page.submit();
      problem(expectBook(http), 409, { title: 'Conflict', status: 409, detail: "That time isn't available." });
      await page.settle();
      answer(expectAvailability(http));
      await page.settle();
      http.expectNone('/api/car/appointments/length');
    });
  });

  describe('the open times', () => {
    it('lists only the days that have times as buttons, and a chosen day shows its times in Central Time', async () => {
      const { page, http } = await setup();
      await page.kind(CAR_CONSULT);
      answer(expectAvailability(http));
      await page.settle();
      expect(page.dayLabels()).toEqual(['Mon, Nov 30', 'Tue, Dec 1']);
      expect(page.$('#bf-day-2026-11-30').getAttribute('aria-pressed')).toBe('false');
      expect(page.has('.bf-times')).toBe(false);
      await page.day('2026-11-30');
      expect(page.$('#bf-day-2026-11-30').getAttribute('aria-pressed')).toBe('true');
      expect(page.timeLabels()).toEqual(['8:00 AM', '9:00 AM', '10:00 AM']);
      expect(page.text('.bf-times legend')).toContain('Central Time');
      await page.day('2026-12-01');
      expect(page.timeLabels()).toEqual(['8:00 AM']);
    });

    it('says when a window has no open day, and offers the later days', async () => {
      const { page, http } = await setup();
      await page.kind(CAR_CONSULT);
      answer(expectAvailability(http), [{ date: '2026-11-30', starts: [] }]);
      await page.settle();
      expect(page.text('.bf-slots-live')).toBe('No open times in this window. Try the later days.');
    });

    it('moves the window by 31 days, never before today and never past 90 days ahead', async () => {
      const { page, http } = await setup();
      await page.kind(CAR_CONSULT);
      answer(expectAvailability(http));
      await page.settle();
      expect(page.$<HTMLButtonElement>('#bf-earlier').disabled).toBe(true);
      expect(page.$<HTMLButtonElement>('#bf-later').disabled).toBe(false);

      await page.click('#bf-later');
      const second = expectAvailability(http);
      expect([second.request.params.get('from'), second.request.params.get('to')]).toEqual(['2026-12-28', '2027-01-27']);
      answer(second, [{ date: '2026-12-29', starts: ['08:00'] }]);
      await page.settle();
      expect(page.$<HTMLButtonElement>('#bf-earlier').disabled).toBe(false);

      await page.click('#bf-later');
      const third = expectAvailability(http);
      expect([third.request.params.get('from'), third.request.params.get('to')]).toEqual(['2027-01-28', '2027-02-25']);
      answer(third, [{ date: '2027-02-01', starts: ['08:00'] }]);
      await page.settle();
      expect(page.$<HTMLButtonElement>('#bf-later').disabled).toBe(true);
    });

    it('keeps an install\'s length in the open-times request of every window', async () => {
      const { page, http } = await setup();
      await page.kind(CAR_INSTALL);
      await askLength(page, http, 240);
      answer(expectAvailability(http));
      await page.settle();
      await page.click('#bf-later');
      const next = expectAvailability(http);
      expect(next.request.params.get('durationMinutes')).toBe('240');
      expect(next.request.params.get('from')).toBe('2026-12-28');
      answer(next);
      await page.settle();
    });
  });

  describe('submitting', () => {
    it('shows what is missing, on the fields, and sends nothing', async () => {
      const { page, http } = await setup();
      await page.submit();
      expect(page.summaryLinks()).toEqual([
        'Quote number: Enter the 8-digit quote number.',
        'Email: Enter your email address.',
        'Appointment type: Choose a consultation or an install.',
        'Day: Choose a day.',
      ]);
      expect(page.text('#bf-quote-number-error')).toContain('Enter the 8-digit quote number.');
      http.expectNone(() => true);
    });

    it('asks for a day, then for a time', async () => {
      const { page, http } = await setup();
      await page.type('bf-quote-number', '12345678');
      await page.type('bf-email', 'ada@example.com');
      await page.kind(CAR_CONSULT);
      answer(expectAvailability(http));
      await page.settle();
      await page.submit();
      expect(page.summaryLinks()).toEqual(['Day: Choose a day.']);
      await page.day('2026-11-30');
      await page.submit();
      expect(page.summaryLinks()).toEqual(['Time: Choose a start time.']);
      http.expectNone('/api/car/appointments');
    });

    it('shows the number of notes characters allowed, and refuses more', async () => {
      const { page, http } = await setup();
      await fillConsult(page, http);
      await page.type('bf-notes', 'x'.repeat(CAR_LIMITS.booking.notesLength + 1));
      await page.submit();
      expect(page.summaryLinks()).toEqual([`Notes: Use at most ${CAR_LIMITS.booking.notesLength} characters.`]);
      http.expectNone('/api/car/appointments');
    });

    it('sends the trap field and an Idempotency-Key, and the same key for the same request, a new one when it changes', async () => {
      const { page, http } = await setup();
      await fillConsult(page, http);
      await page.submit();
      const first = expectBook(http);
      expect(first.request.headers.get('Idempotency-Key')).toMatch(UUID);
      expect(first.request.body.honeypot).toBe('');
      problem(first, 503, { title: 'Service Unavailable', status: 503 });
      await page.settle();
      expect(page.text('.notice')).toContain(OFFLINE_COPY);

      await page.submit();
      const retry = expectBook(http);
      expect(retry.request.headers.get('Idempotency-Key')).toBe(first.request.headers.get('Idempotency-Key'));
      problem(retry, 503, { title: 'Service Unavailable', status: 503 });
      await page.settle();

      await page.type('bf-notes', 'Park in the back.');
      await page.submit();
      const changed = expectBook(http);
      expect(changed.request.body.notes).toBe('Park in the back.');
      expect(changed.request.headers.get('Idempotency-Key')).toMatch(UUID);
      expect(changed.request.headers.get('Idempotency-Key')).not.toBe(first.request.headers.get('Idempotency-Key'));
      problem(changed, 503, { title: 'Service Unavailable', status: 503 });
      await page.settle();
    });

    it('sends one request at a time', async () => {
      const { page, http } = await setup();
      await fillConsult(page, http);
      await page.submit();
      expect(page.submitButton.disabled).toBe(true);
      await page.submit();
      const req = expectBook(http);
      req.flush(BOOKED, { status: 201, statusText: 'Created' });
      await page.settle();
    });

    it('shows the reference, the kind and the start and end from the 201, in Central Time, and promises no email or reminder', async () => {
      const { page, http } = await setup();
      await fillInstall(page, http);
      await page.submit();
      expect(page.text('.sending')).toBe('Sending…');
      expectBook(http).flush(BOOKED, { status: 201, statusText: 'Created' });
      await page.settle();
      expect(page.root.querySelector('form')).toBeNull();
      const sent = page.text('.cf-sent');
      expect(sent).toContain('Appointment booked');
      expect(sent).toContain('12345678');
      expect(sent).toContain('Install');
      expect(page.text('.bf-when div:nth-child(1)')).toBe('StartsMonday, November 30, 2026, 9:00 AM Central Time');
      expect(page.text('.bf-when div:nth-child(2)')).toBe('EndsMonday, November 30, 2026, 12:00 PM Central Time');
      expect(sent).not.toMatch(/within|inbox|e-?mail|remind|confirmation|check your/i);
      expect(document.activeElement).toBe(page.$('.cf-sent h2'));
    });

    it('shows only what the 201 holds: no start from a made-up instant, no reference that is not eight digits', async () => {
      const { page, http } = await setup();
      await fillConsult(page, http);
      await page.submit();
      expectBook(http).flush({ reference: 'abc', kind: 'nonsense', startsAt: 'tomorrow', endsAt: 5 }, { status: 201, statusText: 'Created' });
      await page.settle();
      const sent = page.text('.cf-sent');
      expect(sent).toContain('Your appointment was booked.');
      expect(sent).toContain('Consultation');
      expect(page.has('.bf-when')).toBe(false);
    });

    for (const status of [404, 409, 422]) {
      it(`shows a ${status} with its own sentence, and keeps what was typed`, async () => {
        const { page, http } = await setup();
        await fillConsult(page, http);
        await page.type('bf-notes', 'Gate code 1234');
        await page.submit();
        problem(expectBook(http), status, { title: 'x', status, detail: `Sentence for ${status}.` });
        await page.settle();
        expect(page.text('.notice')).toContain(`Sentence for ${status}.`);
        expect(page.$<HTMLInputElement>('#bf-quote-number').value).toBe('12345678');
        expect(page.$<HTMLTextAreaElement>('#bf-notes').value).toBe('Gate code 1234');
        if (status === 409) {
          // A taken time asks for the open times again.
          answer(expectAvailability(http));
          await page.settle();
        }
      });
    }

    it('shows the 24-hour limit with its own sentence and its wait', async () => {
      const { page, http } = await setup();
      await fillConsult(page, http);
      await page.submit();
      problem(expectBook(http), 429, { title: 'Too Many Requests', status: 429, detail: 'You already booked an appointment in the last 24 hours.' }, { 'retry-after': '3600' });
      await page.settle();
      expect(page.text('.notice')).toContain('You already booked an appointment in the last 24 hours.');
      expect(page.text('.notice')).toContain('You can try again in 60 minutes.');
    });

    it('puts a 400 on its fields, keeps every value, asks the open times again for a refused day, and clears a message by editing the field', async () => {
      const { page, http } = await setup();
      await fillConsult(page, http);
      await page.type('bf-phone', 'abc');
      await page.submit();
      problem(expectBook(http), 400, {
        title: 'Validation',
        status: 400,
        errors: { phone: ['Please enter a valid phone number.'], date: ['We have no appointments on that date.'] },
      });
      await page.settle();
      expect(page.text('#bf-phone-error')).toContain('Please enter a valid phone number.');
      expect(page.text('#bf-slot-error')).toContain('We have no appointments on that date.');
      expect(page.$<HTMLInputElement>('#bf-phone').value).toBe('abc');
      answer(expectAvailability(http), [{ date: '2026-12-01', starts: ['08:00'] }]);
      await page.settle();
      await page.type('bf-phone', '5735550100');
      expect(page.has('#bf-phone-error')).toBe(false);
    });

    it('says the kind of quote is wrong on the kind, and an edit of the quote number takes it away', async () => {
      const { page, http } = await setup();
      await fillConsult(page, http);
      await page.submit();
      problem(expectBook(http), 400, { title: 'Validation', status: 400, errors: { kind: ['Install needs a Car install quote.'] } });
      await page.settle();
      expect(page.text('#bf-kind-error')).toContain('Install needs a Car install quote.');
      await page.type('bf-quote-number', '12345679');
      expect(page.has('#bf-kind-error')).toBe(false);
    });

    it('says a field the form has no place for as one generic sentence, never the API\'s key or text', async () => {
      const { page, http } = await setup();
      await fillConsult(page, http);
      await page.submit();
      problem(expectBook(http), 400, { title: 'Validation', status: 400, errors: { durationMinutes: ['Duration must be between 60 and 480 minutes.'] } });
      await page.settle();
      expect(page.text('.summary')).toContain('Part of your request could not be accepted.');
      expect(page.text('.summary')).not.toContain('durationMinutes');
    });
  });

  describe('when the edge queued the request while the PC is down', () => {
    const QUEUED_BODY = { queued: true, kind: 'car-consult', startsAt: '2026-11-30T15:00:00Z', endsAt: '2026-11-30T16:00:00Z' };
    const QUEUED_HEADERS = { 'X-Queued': 'true', 'Cache-Control': 'no-store' };

    function queue(req: TestRequest, body: object = QUEUED_BODY, headers: Record<string, string> = QUEUED_HEADERS): void {
      req.flush(body, { status: 202, statusText: 'Accepted', headers });
    }

    it('says the request is received and the time is not confirmed, with no reference and no word of booked', async () => {
      const { page, http } = await setup();
      await fillConsult(page, http);
      await page.submit();
      queue(expectBook(http));
      await page.settle();
      expect(page.root.querySelector('form')).toBeNull();
      expect(page.text('.cf-sent h2')).toBe('Request received');
      const paragraphs = Array.from(page.root.querySelectorAll('.cf-sent p')).map((p) => p.textContent!.replace(/\s+/g, ' ').trim());
      expect(paragraphs).toEqual([
        'We have your booking request for Consultation, Monday, November 30, 2026, 9:00 AM Central Time.',
        "This time isn't confirmed yet: our booking system isn't answering right now. We'll email you once it's back, to confirm it or to find another time.",
      ]);
      const sent = page.text('.cf-sent');
      // Nothing in the view, the title or what a screen reader hears says booked or confirmed, but the one sentence that says it is not confirmed.
      expect(sent.replace("isn't confirmed yet", '').replace('to confirm it', '')).not.toMatch(/book(ed)?\b|confirm|reference|number|\bends\b|\bstarts\b/i);
      expect(page.root.querySelector('.cf-sent strong, .cf-sent dl')).toBeNull();
      expect(page.root.querySelector('.cf-sent [aria-label]')).toBeNull();
      expect(page.root.querySelector('.cf-sent a[href="/"]')).not.toBeNull();
    });

    it('moves focus to the heading and turns the banner on', async () => {
      const { page, http } = await setup();
      await fillConsult(page, http);
      await page.submit();
      queue(expectBook(http));
      await page.settle();
      expect(document.activeElement).toBe(page.$('.cf-sent h2'));
      expect(TestBed.inject(ApiClient).online()).toBe(false);
    });

    it('leaves the time out when the answer has no usable start, and the kind when it has none the page knows', async () => {
      const { page, http } = await setup();
      await fillConsult(page, http);
      await page.submit();
      queue(expectBook(http), { queued: true, kind: 'nonsense', startsAt: 'tomorrow', endsAt: 5 });
      await page.settle();
      // The kind falls back to the one chosen on the page, as for a 201.
      expect(page.text('.cf-sent')).toContain('We have your booking request for Consultation.');
      expect(page.text('.cf-sent')).toContain("It isn't confirmed yet: our booking system isn't answering right now.");
      expect(page.text('.cf-sent')).not.toContain('Central Time');
    });

    it('takes a reference in the body as nothing', async () => {
      const { page, http } = await setup();
      await fillConsult(page, http);
      await page.submit();
      queue(expectBook(http), { ...QUEUED_BODY, reference: '12345678' });
      await page.settle();
      expect(page.text('.cf-sent')).not.toContain('12345678');
    });

    it.each([
      ['a 202 without X-Queued', 202, {}],
      ['a 202 with X-Queued: false', 202, { 'X-Queued': 'false' }],
      ['a 201 with X-Queued: true', 201, { 'X-Queued': 'true' }],
    ])('keeps the ordinary confirmation for %s', async (_name, status, headers) => {
      const { page, http } = await setup();
      await fillConsult(page, http);
      await page.submit();
      expectBook(http).flush(BOOKED, { status, statusText: 'x', headers });
      await page.settle();
      expect(page.text('.cf-sent h2')).toBe('Appointment booked');
      expect(page.text('.cf-sent')).toContain('12345678');
      expect(page.root.querySelector('.cf-queued')).toBeNull();
    });

    it("shows a refusal the edge made (X-Queued: false) with its own sentence, refreshes the times of a 409 and keeps the form", async () => {
      const { page, http } = await setup();
      await fillConsult(page, http);
      await page.submit();
      problem(expectBook(http), 409, { title: 'Conflict', status: 409, detail: 'That time was just taken.' }, { 'X-Queued': 'false' });
      await page.settle();
      expect(page.text('.notice')).toContain('That time was just taken.');
      expect(page.root.querySelector('form')).not.toBeNull();
      expect(page.root.querySelector('.cf-queued')).toBeNull();
      answer(expectAvailability(http));
      await page.settle();
    });
  });
});
